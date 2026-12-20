using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Lab;

bool record = args is ["--record", _], test = args is ["--self-test"];
int selected = 0;
if (args.Length > 0 && !test && !record && args is not ["--all"] &&
    !(args is ["--case", var n] && int.TryParse(n, out selected) && selected is >= 1 and <= 30))
{
    Console.Error.WriteLine("Use --case 1..30 | --all | --record <path> | --self-test");
    return 2;
}
if (args.Length == 0) selected = 1;

using var http = new HttpClient(new SocketsHttpHandler {
    ActivityHeadersPropagator = null, AllowAutoRedirect = false, UseProxy = false
}) { Timeout = TimeSpan.FromSeconds(20) };

using var worker = new Worker();
await using var service = HostApp();
await using var edge = HostApp();
var runKey = Guid.NewGuid().ToString("N");
var route = "/" + runKey + "/{id:int}/{turn:int}";
int running = 0;
service.MapPost(route, async (int id, int turn, HttpContext context) =>
{
    if (!ActivityContext.TryParse(context.Request.Headers["traceparent"], null, true, out var parent)
        || turn is < 0 or > 4 || id is < 1 or > 30)
        return Results.BadRequest();
    if (Interlocked.Exchange(ref running, 1) != 0) return Results.StatusCode(429);
    try
    {
        var outcome = await worker.Handle(Catalog.Cases[id - 1], turn, parent);
        return Results.Json(outcome, statusCode: outcome.Code);
    }
    finally { Interlocked.Exchange(ref running, 0); }
});
await service.StartAsync();

edge.MapPost(route, async (int id, int turn) =>
{
    string trace = ActivityTraceId.CreateRandom().ToHexString();
    string root = ActivitySpanId.CreateRandom().ToHexString();
    using var req = new HttpRequestMessage(HttpMethod.Post, $"{service.Urls.Single()}/{runKey}/{id}/{turn}");
    req.Headers.Add("traceparent", $"00-{trace}-{root}-01");
    long start = Request.Clock(), timer = Stopwatch.GetTimestamp();
    using var response = await http.SendAsync(req);
    var outcome = await response.Content.ReadFromJsonAsync<Outcome>() ?? throw new Exception("Missing worker response");
    if (outcome.Code != (int)response.StatusCode || outcome.Events.Any(e => e.TraceId != trace))
        throw new Exception("Worker lost propagation or status");
    var s = Catalog.Cases[id - 1];
    outcome.Events.Add(new(start, "span", "storefront", "POST " + s.Route, Request.Elapsed(timer),
        outcome.Code >= 500 ? "ERROR" : outcome.Code >= 400 ? "WARN" : "INFO",
        $"HTTP {outcome.Code}", trace, root, "", new() { ["http.route"] = s.Route, ["http.response.status_code"] = outcome.Code.ToString() }));
    return Results.Json(outcome, statusCode: outcome.Code);
});
int received = 0;
if (test)
{
    edge.MapPost("/v1/{signal}", async (string signal, HttpContext ctx) =>
    {
        var resource = signal switch { "logs" => "resourceLogs", "metrics" => "resourceMetrics", "traces" => "resourceSpans", _ => "" };
        using var body = await JsonDocument.ParseAsync(ctx.Request.Body);
        if (body.RootElement.GetProperty(resource).GetArrayLength() == 0) throw new Exception("Empty OTLP request");
        Interlocked.Increment(ref received);
        return Results.Json(new {});
    });
}
await edge.StartAsync();
string target = test ? edge.Urls.Single() : (Environment.GetEnvironmentVariable("PULSE_URL") ?? "http://localhost:5080").TrimEnd('/');
var results = new List<Investigation>();
foreach (var s in Catalog.Cases.Where(c => selected == 0 || selected == c.Id))
{
    // Exclude one unmeasured warm-up so JIT and SQLite initialization cannot dominate the control.
    using (var warm = await http.PostAsync($"{edge.Urls.Single()}/{runKey}/{s.Id}/0", null))
        warm.EnsureSuccessStatusCode();
    var events = new List<Observation>();
    for (var turn = 0; turn < 5; turn++)
    {
        using var response = await http.PostAsync($"{edge.Urls.Single()}/{runKey}/{s.Id}/{turn}", null);
        var outcome = await response.Content.ReadFromJsonAsync<Outcome>() ?? throw new Exception("Missing edge response");
        var root = outcome.Events.Single(e => e.Kind == "span" && e.ParentId == "");
        foreach (var e in outcome.Events)
        {
            // Retain measured timings inside each trace. Spread requests out in replays only.
            long ts = record ? -300_000 + turn * 60_000 + e.Ts - root.Ts : e.Ts;
            events.Add(e with { Ts = ts, Tags = new(e.Tags) { ["lab.case"] = s.Id.ToString() } });
        }
    }
    Validate(s, events);
    if (!record) await Export.Send(http, target, events, test);
    results.Add(new(s.Id, s.Title, s.Brief, s.Service, s.Solution, s.Keywords, events));
    Console.WriteLine($"{s.Id:00} {s.Title} ({events.Count} observations)");
}
if (record)
{
    using var stream = File.Create(args[1]);
    await JsonSerializer.SerializeAsync(stream, results, JsonSerializerOptions.Web);
}
if (test)
{
    if (received != 90 || results.Count != 30) throw new Exception("Export count mismatch");
    Console.WriteLine($"PASS: 30 cases, 150 HTTP traces, {received} OTLP requests, {results.Sum(x => x.Events.Count)} observations");
}
return 0;

static WebApplication HostApp()
{
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
    return builder.Build();
}

static void Validate(Scenario s, List<Observation> events)
{
    void Assert(bool ok)
    {
        if (!ok) throw new Exception("Invariant failed for " + s.Id);
    }
    Assert(s.Keywords.Length > 0 && events.Select(e => e.TraceId).Distinct().Count() == 5);
    foreach (var group in events.GroupBy(e => e.TraceId))
    {
        var spans = group.Where(x => x.Kind == "span").ToDictionary(e => e.SpanId);
        Assert(group.Key.Length == 32 && spans.Count >= 3 && spans.Values.Count(e => e.ParentId == "") == 1);
        Assert(group.Any(e => e.Kind == "log") && group.Any(e => e.Kind == "metric"));
        Assert(group.All(e => spans.ContainsKey(e.SpanId) && (e.ParentId == "" || spans.ContainsKey(e.ParentId))));
    }
    string signal = s.Failure switch
    {
        Failure.Locks => "lock.cancelled_waits", Failure.Retention => "app.retained_bytes",
        Failure.Queue => "queue.depth", Failure.Lookups => "db.calls", Failure.Intermittent => "request.failed",
        _ => "worker.duration_ms"
    };
    var values = events.Where(e => e.Name == signal).Select(e => e.Value).ToArray();
    Assert(values.Length == 5);
    if (s.Failure == Failure.Latency) Assert(values[3] >= 35);
    else
    {
        Assert(values[1] > values[0] && values[0] == values[4]);
        if (s.Failure is Failure.Locks or Failure.Intermittent) Assert(values[3] == values[1]);
        else Assert(values[3] > values[2] && values[2] > values[1]);
    }
}

record Investigation(int Id, string Title, string Brief, string Service, string Solution, string[] Keywords, List<Observation> Events);
