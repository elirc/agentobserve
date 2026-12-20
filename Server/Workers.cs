namespace Pulse;

public static class Signals
{
    public record Reading(double? Value, double? Short = null, double? Long = null);
    public static async Task<Reading> Read(IStore store, Project project, Rule rule, long end)
    {
        if (rule.Metric != "slo.burn")
            return new(await Value(store, project.Id, rule, end));
        var objective = project.Objectives.Single(o => o.Id == rule.ObjectiveId);
        double tolerance = 100 - objective.Target;
        var failures = rule with { Metric = "span.error_pct" };
        var recent = failures with { Minutes = Math.Max(1, rule.Minutes / 6) };
        var shortBurn = await Value(store, project.Id, recent, end) / tolerance;
        var longBurn = await Value(store, project.Id, failures, end) / tolerance;
        // The smaller burn must clear the threshold. Empty windows cannot resolve an incident.
        double? limiting = shortBurn is double s && longBurn is double l ? Math.Min(s, l) : null;
        return new(limiting, shortBurn, longBurn);
    }
    public static async Task<double?> Value(IStore store, string project, Rule rule, long end)
    {
        var span = rule.Metric is "span.error_pct" or "span.p95";
        var rows = await store.AggregateAsync(new(project, end - rule.Minutes * 60000L, end, span ? "span" : "metric",
            rule.Service, span ? "" : rule.Metric, Limit: 20000), 86400000L);
        var count = rows.Sum(r => r.Count);
        if (count == 0 || rows.Count >= 20000) return null;
        return rule.Metric switch
        {
            "span.error_pct" => 100.0 * rows.Sum(r => r.Errors) / count,
            "span.p95" => rows.Max(r => r.P95),
            _ => rows.Sum(r => r.Sum) / count
        };
    }
    public static void Evaluate(Project p, string id, Reading reading, long now)
    {
        var idx = p.Rules.FindIndex(r => r.Id == id && r.Enabled);
        if (idx < 0) return;
        var r = p.Rules[idx];
        var value = reading.Value;
        bool firing = value == null ? r.Firing : value > r.Threshold;
        p.Rules[idx] = r with { Last = value, Checked = now, Firing = firing, ShortValue = reading.Short, LongValue = reading.Long };
        var incident = p.Incidents.Find(i => i.RuleId == id && i.Status != "Resolved");
        if (firing && !r.Firing)
        {
            var reason = r.Metric == "slo.burn"
                ? $"Budget burn {reading.Short:0.##}× over {Math.Max(1, r.Minutes / 6)}m and {reading.Long:0.##}× over {r.Minutes}m exceeded {r.Threshold}×"
                : $"{r.Metric} = {value:0.###} > {r.Threshold} over {r.Minutes} min";
            if (incident == null)
            {
                incident = new(Control.Id(), r.Name, r.Service, r.Severity, "Open", now, "", [new(now, reason)], r.Id);
                p.Incidents.Insert(0, incident);
                Control.Notify(p, incident, r.Route, r.Name);
            }
            else if (incident.Status == "Monitoring")
            {
                incident.Timeline.Add(new(now, "Reopened · " + reason));
                p.Incidents[p.Incidents.IndexOf(incident)] = incident with { Status = "Open" };
                Control.Notify(p, incident, r.Route, "Reopened · " + r.Name);
            }
        }
        if (!firing && r.Firing && incident != null)
        {
            incident.Timeline.Add(new(now, "Recovered · threshold cleared"));
            p.Incidents[p.Incidents.IndexOf(incident)] = incident with { Status = "Monitoring" };
            Control.Notify(p, incident, r.Route, "Recovered · " + r.Name);
        }
    }

    public static async Task<object> Slo(IStore store, string project, Objective obj)
    {
        var now = Control.Now;
        var data = await store.AggregateAsync(new(project, now - 86400000L * obj.Days, now, "span", obj.Service, Limit: 20000), 86400000);
        long total = data.Sum(x => x.Count), bad = data.Sum(x => x.Errors);
        double allowed = (100 - obj.Target) * total / 100;
        return new { obj.Id, total, bad, allowed, truncated = data.Count == 20000 };
    }
}

public sealed class DeliveryWorker(Control control, ILogger<DeliveryWorker> log) : BackgroundService
{
    static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(4) };
    async Task Deliver(string project, Notice n, CancellationToken cancel)
    {
        var url = Control.Webhook(n.Route);
        bool ok = false;
        try
        {
            if (url != null)
            {
                using var result = await client.PostAsJsonAsync(url, new { project, n.Id, n.IncidentId, n.Message, n.Ts }, cancel);
                ok = result.IsSuccessStatusCode;
            }
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { }
        control.Change(w =>
        {
            var p = w.Find(project);
            var i = p.Notices.FindIndex(a => a.Id == n.Id);
            if (i >= 0 && p.Notices[i] == n) p.Notices[i] = n with
            {
                Attempts = n.Attempts + 1,
                Status = ok ? "Delivered" : n.Attempts >= 4 ? "Failed" : "Pending",
                Next = Control.Now + 30000 * (1 << n.Attempts)
            };
        });
    }

    protected override async Task ExecuteAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                var now = Control.Now;
                foreach (var p in control.Read().Projects)
                    foreach (var n in p.Notices.Where(n => n.Status == "Pending" && n.Next <= now).OrderBy(n => n.Ts).Take(8))
                        await Deliver(p.Id, n, cancel);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                log.LogWarning("Delivery loop will retry. Failure type {Type}", e.GetType().Name);
            }
            await Task.Delay(5000, cancel);
        }
    }
}

public sealed class Worker(IStore store, Pipeline pipeline, Control control, bool seed, ILogger<Worker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken cancel)
    {
        Dictionary<string,long> trims = [];
        long demo = Control.Now + 30000;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                long now = Control.Now;
                if (seed && now >= demo) { await Demo.Backfill(store, pipeline); demo = now + 30000; }
                foreach (var p in control.Read().Projects)
                {
                    if (now >= trims.GetValueOrDefault(p.Id))
                    {
                        try
                        {
                            await store.TrimAsync(p.Id, now - p.Retention * 86400000L);
                            trims[p.Id] = now + 3600000;
                        }
                        catch (Exception e) when (!cancel.IsCancellationRequested)
                        {
                            log.LogWarning("Expiration failed for {Project}, retrying next sweep ({Type})", p.Id, e.GetType().Name);
                        }
                    }
                    var values = new List<(string Id, Signals.Reading Value)>();
                    foreach (var r in p.Rules.Where(r => r.Enabled))
                    {
                        cancel.ThrowIfCancellationRequested();
                        try
                        {
                            values.Add((r.Id, await Signals.Read(store, p, r, now)));
                        }
                        catch (Exception e) when (!cancel.IsCancellationRequested)
                        {
                            log.LogWarning("Evaluation failed for {Rule} ({Type})", r.Id, e.GetType().Name);
                        }
                    }
                    if (values.Count > 0) control.Change(w =>
                    {
                        foreach (var v in values) Signals.Evaluate(w.Find(p.Id), v.Id, v.Value, now);
                    });
                }
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                log.LogWarning("Background task will retry. Failure type {Type}", e.GetType().Name);
            }
            await Task.Delay(15000, cancel);
        }
    }
}
