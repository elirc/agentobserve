using System.Text.Json;
using Pulse;

static void Check(bool value, string label)
{
    if (!value) throw new Exception($"FAIL {label}");
    Console.WriteLine($"PASS {label}");
}

const string needle = "A%'\n&?=+\t";
var filter = new Filter("test", 123, 124, "log", "svc", "audit", "WARN", needle, Limit: 30_000);
var (sql, parameters) = ColumnStore.Predicate(filter);
Check(!sql.Contains(needle) && sql.Contains(" AND (position") && sql.Contains("ts < {end:Int64}")
    && parameters["needle"] == needle && parameters["take"] == "20000", "typed half-open search bounds");
Check(ColumnStore.Url(parameters).Contains("param_needle=A%25%27%5Cn%26%3F%3D%2B%5Ct"), "escaped query parameter transport");
Check(Settings.Sql("control").Contains("revision") && Settings.Sql("events").Contains("ReplacingMergeTree"),
    "embedded bootstrap statements");

var data = Enumerable.Range(0, 2048).Select(i => new Sample(i < 1700 ? "a" : "b", i, "log", "svc", "audit",
    Message: new string('x', 1500))).ToList();
var records = ClusterStore.Records(data).ToList();
Check(records.Count >= 5 && records.All(r => r.Body.Length <= 768 * 1024), "bounded broker records");
Check(records.SelectMany(r => JsonSerializer.Deserialize<Sample[]>(r.Body)!).SequenceEqual(data)
    && records.All(r => JsonSerializer.Deserialize<Sample[]>(r.Body)!.All(e => e.Project == r.Key)),
    "partition affinity, ordering and lossless chunks");
Check(!ClusterStore.Records([]).Any(), "empty batch");

static async Task<bool> ConfirmsWrite(int status, string body, bool exceptionHeader = false)
{
    using var reply = new HttpResponseMessage((System.Net.HttpStatusCode)status) { Content = new StringContent(body) };
    if (exceptionHeader) reply.Headers.Add("X-ClickHouse-Exception-Code", "241");
    try { await ColumnStore.ConfirmWrite(reply); return true; }
    catch (HttpRequestException) { return false; }
}
Check(await ConfirmsWrite(200, ""), "empty synchronous ClickHouse acknowledgment");
Check(!await ConfirmsWrite(202, "") && !await ConfirmsWrite(307, "") && !await ConfirmsWrite(500, ""),
    "pending, redirected and rejected writes stay retryable");
Check(!await ConfirmsWrite(200, "Code: 241. DB::Exception") && !await ConfirmsWrite(200, "<html>sign in</html>")
    && !await ConfirmsWrite(200, "", true), "late exceptions and proxy success bodies cannot advance offsets");

if (args.Contains("--postgres"))
{
    // Restrict control-state writes to a fresh temporary database with a test-only name.
    var db = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PULSE_POSTGRES"));
    Check(db.Host == "127.0.0.1" && db.Database == "pulse_disposable_probe", "isolated database target");
    var owner = new ClusterState();
    var stale = new ClusterState();
    Check(owner.Read() == null && stale.Read() == null, "empty control snapshot");
    var workspace = JsonSerializer.Serialize(new { payload = new string('z', 10_000_000) });
    owner.Save(workspace);
    Check(JsonDocument.Parse(owner.Read()!).RootElement.GetProperty("payload").GetString()!.Length == 10_000_000,
        "10 MB control snapshot round trip");
    stale.Read();
    owner.Save("{}");
    bool conflict = false;
    try { stale.Save("{}"); }
    catch (InvalidOperationException) { conflict = true; }
    Check(conflict, "revision conflict detected");
    var retention = new Retention();
    int mutations = 0;
    Task Mutate(long _) { mutations++; return Task.CompletedTask; }
    await retention.Advance("probe", 100_000_000, Mutate);
    await retention.Advance("probe", 90_000_000, Mutate);
    await retention.Advance("probe", 100_000_001, Mutate);
    Check(await retention.Cutoff("probe") == 100_000_001 && mutations == 1, "monotonic cutoff and deferred cleanup");
}

if (!args.Contains("--live")) return;
var project = $"probe-{Guid.NewGuid():N}";
var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
var row = new Sample(project, ts, "metric", "probe", "q.depth", 4, Tags: new() { ["zone"] = "utc" });
var query = new Filter(project, ts, ts+1, "metric", Text: "UTC");
await using var store = new ClusterStore();
await store.WriteAsync([row, row]);
for (var i = 0; i < 60; i++)
{
    if ((await store.SearchAsync(query)).Count == 1) break;
    await Task.Delay(500);
}
Check((await store.SearchAsync(query)).Single().Tags!["zone"] == "utc", "Kafka to ClickHouse and replay dedup");
Check((await store.AggregateAsync(query, 60_000)).Single().Sum == 4, "aggregate after replay");
Check((await store.UsageAsync(project)) is { Series: 1, Events: 1, Bytes: > 0 }, "retained usage");
await store.TrimAsync(project, ts+1);
Check((await store.SearchAsync(query)).Count == 0, "immediate retention cutoff");
Check((await store.UsageAsync(project)).Events == 0, "cache cannot bypass retention");
