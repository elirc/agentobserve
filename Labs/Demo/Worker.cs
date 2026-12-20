using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Lab;

record Observation(long Ts, string Kind, string Service, string Name, double Value, string Severity, string Message,
    string TraceId, string SpanId, string ParentId, Dictionary<string, string> Tags);

record Outcome(int Code, List<Observation> Events);

sealed class Request(Scenario scenario, ActivityContext context)
{
    public readonly List<Observation> Events = [];
    public Dictionary<string, string> Labels { get; } = new() { ["http.route"] = scenario.Route };
    readonly string trace = context.TraceId.ToHexString();
    readonly string span = ActivitySpanId.CreateRandom().ToHexString();
    readonly long start = Clock();
    readonly long stopwatch = Stopwatch.GetTimestamp();

    public static long Clock() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static double Elapsed(long then) => Math.Max(0.001, Math.Round(Stopwatch.GetElapsedTime(then).TotalMilliseconds, 3));
    static string Severity(int code) => code >= 500 ? "ERROR" : code >= 400 ? "WARN" : "INFO";

    public void Log(string message, int code = 200) =>
        Events.Add(new(Clock(), "log", scenario.Service, "worker.report", 0, Severity(code), message, trace, span, "", new(Labels)));

    public void Gauge(string name, double value) =>
        Events.Add(new(Clock(), "metric", scenario.Service, name, value, "INFO", "", trace, span, "", new(Labels)));

    public void Child(string service, string name, long ts, long timer, string message, int code = 200) =>
        Events.Add(new(ts, "span", service, name, Elapsed(timer), Severity(code), message,
            trace, ActivitySpanId.CreateRandom().ToHexString(), span, new(Labels)));

    public Outcome Finish(int code)
    {
        Labels["http.response.status_code"] = code.ToString();
        double ms = Elapsed(stopwatch);
        Events.Add(new(start, "span", scenario.Service, "POST " + scenario.Route, ms, Severity(code), "HTTP " + code,
            trace, span, context.SpanId.ToHexString(), new(Labels)));
        Gauge("worker.duration_ms", ms);
        return new(code, Events);
    }
}

// One worker instance per run. All state is bounded by five requests per scenario.
sealed class Worker : IDisposable
{
    readonly List<byte[]> exports = [];
    readonly Dictionary<int, byte[]> sessions = [];
    readonly List<MemoryStream> readers = [];
    readonly Queue<byte[]> history = [];
    readonly Queue<int> pending = [];
    event Action? Refreshed;
    int tickets;
    int retained;
    int processed;

    public async Task<Outcome> Handle(Scenario s, int turn, ActivityContext parent)
    {
        var r = new Request(s, parent);
        // A clean baseline, three requests during the incident, then a fresh worker.
        bool impaired = turn is >= 1 and <= 3;
        if (!impaired) Reset();
        var code = 200;
        switch (s.Failure)
        {
            case Failure.Retention: Retain(r, s, turn, impaired); break;
            case Failure.Lookups: await Lookups(r, s, impaired ? 3 + turn * 2 : 1); break;
            case Failure.Latency: await Dependencies(r, s, impaired, turn); break;
            case Failure.Locks: code = await Contend(r, s, impaired); break;
            case Failure.Queue: await Enqueue(r, s, impaired); break;
            case Failure.Intermittent: code = await Route(r, s, impaired && turn % 2 == 1); break;
        }
        return r.Finish(code);
    }

    void Retain(Request r, Scenario s, int turn, bool impaired)
    {
        var start = Request.Clock();
        var timer = Stopwatch.GetTimestamp();
        var data = new byte[(1 + s.Variant) * 128 * 1024];
        Array.Fill(data, (byte)turn);
        if (impaired)
        {
            switch (s.Variant)
            {
                case 0: exports.Add(data); break;
                case 1: sessions[turn] = data; break;
                case 2: Refreshed += () => GC.KeepAlive(data); break;
                case 3: readers.Add(new MemoryStream(data)); break;
                case 4: history.Enqueue(data); break;
            }
            retained += data.Length;
        }
        Refreshed?.Invoke();
        int count = exports.Count + sessions.Count + (Refreshed?.GetInvocationList().Length ?? 0) + readers.Count + history.Count;
        r.Child(s.Service, s.Component + ".complete", start, timer, "completed");
        r.Log($"{s.Component} completed size_bytes={data.Length} entries={count} active=0");
        r.Gauge("app.retained_bytes", retained);
        r.Gauge("app.entries", count);
    }

    static async Task Lookups(Request r, Scenario s, int size)
    {
        // Private in-memory database. A costly query shape is sufficient even when the DB is fast.
        using var db = new SqliteConnection("Data Source=:memory:;Pooling=False");
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "CREATE TABLE item(id INTEGER PRIMARY KEY, value TEXT);" +
            "WITH RECURSIVE seq(v) AS (SELECT 1 UNION ALL SELECT v+1 FROM seq WHERE v<12) " +
            "INSERT INTO item SELECT v, 'synthetic' FROM seq;";
        query.ExecuteNonQuery();
        query.CommandText = "SELECT id FROM item ORDER BY id LIMIT $count";
        query.Parameters.AddWithValue("$count", size);
        var ids = new List<int>();
        var start = Request.Clock();
        var timer = Stopwatch.GetTimestamp();
        // Emulate the same network hop for each real SQLite read.
        await Task.Delay(5);
        using (var rows = query.ExecuteReader())
            while (rows.Read()) ids.Add(rows.GetInt32(0));
        r.Child(s.Service + "-db", "SELECT list", start, timer, $"rows={ids.Count}");
        int calls = 1;
        string[] facets = s.Variant switch
        {
            2 => ["role", "permission"], 4 => ["tax", "rate", "exemption"], _ => [s.Component]
        };
        query.Parameters.Clear();
        query.CommandText = "SELECT value FROM item WHERE id=$id";
        var param = query.Parameters.Add("$id", SqliteType.Integer);
        foreach (int key in ids)
        {
            param.Value = s.Variant == 1 ? 1 : key;
            foreach (var facet in facets)
            {
                start = Request.Clock();
                timer = Stopwatch.GetTimestamp();
                await Task.Delay(5);
                _ = query.ExecuteScalar() ?? throw new InvalidOperationException("Missing seed row");
                calls++;
                r.Child(s.Service + "-db", "SELECT " + facet, start, timer, $"key={param.Value}");
            }
        }
        r.Log($"rows={ids.Count} distinct_keys={(s.Variant == 1 ? 1 : ids.Count)} statements={calls} lookup={s.Component}");
        r.Gauge("db.calls", calls);
        r.Gauge("result.rows", ids.Count);
    }

    static async Task Dependencies(Request r, Scenario s, bool impaired, int turn)
    {
        var slow = 38 + turn * 9;
        async Task Call(string service, string operation, int ms)
        {
            long start = Request.Clock(), timer = Stopwatch.GetTimestamp();
            await Task.Delay(ms);
            r.Child(service, operation, start, timer, "ok");
        }
        int count = 1;
        string detail = "";
        switch (s.Variant)
        {
            case 0:
                await Call("thumbnail", "resize", impaired ? slow : 3);
                detail = impaired ? "width=4096" : "width=256";
                break;
            case 1:
                await Call("fx-cache", "get", 2);
                if (impaired) { await Call("fx-provider", "convert", slow); count++; }
                detail = impaired ? "cache=miss" : "cache=hit";
                break;
            case 2:
                if (impaired) { await Call("carrier", "connect", slow); count++; }
                await Call("carrier", "label", 2);
                detail = impaired ? "client=fresh" : "client=reused";
                break;
            case 3:
                await Call("partner-a", "check", 5);
                if (impaired) { await Call("partner-b", "check", slow); count++; }
                detail = "region=central";
                break;
            case 4:
                count = impaired ? 4 : 1;
                for (int i = 0; i < count; i++) await Call("quality", "validate", 12);
                detail = $"checks={count}";
                break;
        }
        r.Log($"{s.Component} completed calls={count} {detail}");
        r.Gauge("dependency.calls", count);
    }

    static async Task<int> Contend(Request r, Scenario s, bool impaired)
    {
        string[] peer = ["bin-b", "alias", "receipt", "ticket", "audit"];
        string a = s.Variant == 0 ? "bin-a" : s.Component, b = peer[s.Variant];
        using var first = new SemaphoreSlim(1);
        using var second = new SemaphoreSlim(1);
        using var watchdog = new CancellationTokenSource();
        await first.WaitAsync();
        if (impaired) await second.WaitAsync();
        // Both owners hold their first lock before either waiter starts.
        long start = Request.Clock(), timer = Stopwatch.GetTimestamp();
        int code = 200;
        try
        {
            watchdog.CancelAfter(65);
            var forward = second.WaitAsync(watchdog.Token);
            var reverse = impaired ? first.WaitAsync(watchdog.Token) : Task.CompletedTask;
            await Task.WhenAll(forward, reverse);
        }
        catch (OperationCanceledException) when (watchdog.IsCancellationRequested)
        {
            r.Log($"task=A holds={a} waiting={b} task=B holds={b} waiting={a} watchdog_ms=65 rollback", 503);
            code = 503;
        }
        finally
        {
            first.Release();
            second.Release();
        }
        r.Child(s.Service, "lock.acquire " + b, start, timer, "A", code);
        if (impaired) r.Child(s.Service, "lock.acquire " + a, start, timer, "B", code);
        if (code == 200) r.Log($"task=A acquired={a},{b} committed");
        r.Gauge("lock.cancelled_waits", code == 200 ? 0 : 2);
        return code;
    }

    async Task Enqueue(Request r, Scenario s, bool impaired)
    {
        int[] capacity = [1, 2, 3, 2, 4];
        int arrived = impaired ? (s.Variant is 2 or 3 ? 2 : 7 + s.Variant) : 1;
        int copies = impaired && s.Variant is 2 or 3 ? 4 : 1;
        for (int i = 0; i < arrived; i++)
        {
            for (int j = 0; j < copies; j++)
                pending.Enqueue(s.Variant == 3 ? tickets : tickets * 4 + j);
            tickets++;
        }
        int completed = 0;
        var start = Request.Clock();
        var timer = Stopwatch.GetTimestamp();
        while (completed < capacity[s.Variant] && pending.TryDequeue(out _))
        {
            await Task.Delay(2);
            completed++;
            processed++;
        }
        r.Child(s.Component + "-worker", "consume", start, timer, $"completed={completed}");
        r.Log($"input={arrived} enqueued={arrived * copies} unique={(s.Variant == 3 ? arrived : arrived * copies)} completed={completed} total_processed={processed} pending={pending.Count}");
        r.Gauge("queue.depth", pending.Count);
        r.Gauge("queue.enqueued", arrived * copies);
        r.Gauge("queue.completed", completed);
    }

    static async Task<int> Route(Request r, Scenario s, bool bad)
    {
        (string value, int status, string message) = s.Variant switch
        {
            0 => bad ? ("canary", 503, "readiness=false") : ("stable", 200, "readiness=true"),
            1 => bad ? ("exhausted", 429, "remaining=0 retry_after_s=3") : ("open", 200, "remaining=1"),
            2 => bad ? ("v1", 422, "missing required column sku") : ("v2", 200, "all required columns present"),
            3 => bad ? ("cold", 504, "work_ms=120 deadline_ms=40") : ("warm", 200, "work_ms=4 deadline_ms=40"),
            _ => bad ? ("west", 502, "upstream unavailable") : ("east", 200, "upstream available")
        };
        r.Labels[s.Component] = value;
        var start = Request.Clock();
        var timer = Stopwatch.GetTimestamp();
        if (s.Variant == 3)
        {
            using var deadline = new CancellationTokenSource(40);
            try { await Task.Delay(bad ? 120 : 4, deadline.Token); status = 200; }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { status = 504; }
        }
        r.Child(s.Component + "-backend", "check", start, timer, message, status);
        r.Log($"{s.Component}={value} status={status} {message}", status);
        r.Gauge("request.failed", status == 200 ? 0 : 1);
        return status;
    }

    void Reset()
    {
        foreach (var reader in readers) reader.Dispose();
        readers.Clear();
        history.Clear();
        sessions.Clear();
        exports.Clear();
        pending.Clear();
        tickets = retained = processed = 0;
        Refreshed = null;
    }

    public void Dispose() => Reset();
}
