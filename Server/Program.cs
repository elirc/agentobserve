using System.Text.Json;
using System.IO.Compression;
using Pulse;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://127.0.0.1:5080");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = Pipeline.MaxBody);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
bool cluster = Environment.GetEnvironmentVariable("PULSE_CLUSTER") == "1";
bool seed = Environment.GetEnvironmentVariable("PULSE_SEED") != "0";
var token = Environment.GetEnvironmentVariable("PULSE_TOKEN");
if (cluster && string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("PULSE_TOKEN required for cluster");
var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("PULSE_DATA") ?? Path.Combine(builder.Environment.ContentRootPath, ".pulse"));
Directory.CreateDirectory(directory);
builder.Services.AddSingleton<IStore>(_ => cluster ? new ClusterStore() : new LocalStore(Path.Combine(directory, "events.db")));
builder.Services.AddSingleton(sp => new Pipeline(sp.GetRequiredService<IStore>()));
builder.Services.AddSingleton(_ => new Control(directory, cluster, seed));
builder.Services.AddSingleton<Training>();
builder.Services.AddHostedService(sp => new Worker(sp.GetRequiredService<IStore>(), sp.GetRequiredService<Pipeline>(),
    sp.GetRequiredService<Control>(), seed, sp.GetRequiredService<ILogger<Worker>>()));
builder.Services.AddHostedService<DeliveryWorker>();
var app = builder.Build();
var store = app.Services.GetRequiredService<IStore>();
var control = app.Services.GetRequiredService<Control>();
var pipeline = app.Services.GetRequiredService<Pipeline>();
var catalog = app.Services.GetRequiredService<Training>();
if (seed) await Demo.Backfill(store, pipeline);
var reads = new SemaphoreSlim(4);

app.UseResponseCompression();
app.Use(async (ctx, next) =>
{
    var request = ctx.Request;
    bool api = request.Path.StartsWithSegments("/api"), ingest = request.Path.StartsWithSegments("/v1");
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    if (!api && !ingest) { await next(); return; }
    ctx.Response.Headers.CacheControl = "no-store";
    if (string.IsNullOrWhiteSpace(token))
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote == null || !System.Net.IPAddress.IsLoopback(remote) || request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]"))
        { ctx.Response.StatusCode = 403; return; }
    }
    else if (request.Headers.Authorization.ToString() != "Bearer " + token)
    { ctx.Response.StatusCode = 401; return; }
    bool read = api && request.Method == "GET";
    if (read && !reads.Wait(0)) { ctx.Response.StatusCode = 429; ctx.Response.Headers.RetryAfter = "2"; return; }
    try { await next(); }
    catch (Exception e) when (!ctx.Response.HasStarted)
    {
        int code = e switch
        {
            BadHttpRequestException b => b.StatusCode,
            InvalidDataException or JsonException or FormatException or OverflowException => 400,
            _ => 503
        };
        ctx.Response.StatusCode = code;
        if (code == 503)
        {
            ctx.Response.Headers.RetryAfter = "3";
            app.Logger.LogWarning("Request failed with {Type}", e.GetType().Name);
        }
        await ctx.Response.WriteAsJsonAsync(new { error = code == 503 ? "Store temporarily unavailable" : api && e is InvalidDataException ? e.Message : "Invalid request" });
    }
    finally { if (read) reads.Release(); }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/health", () => store is ClusterStore c && !c.IsHealthy ? Results.StatusCode(503) : Results.Ok(new { status = "ready" }));
app.MapPost("/v1/{signal}", async (HttpContext ctx, string signal) =>
{
    var req = ctx.Request;
    string kind = signal switch { "logs" => "log", "traces" => "span", "metrics" => "metric", _ => "" };
    if (kind == "") return Results.NotFound();
    string project = req.Headers["x-pulse-project"].FirstOrDefault() ?? "prod";
    control.Read().Find(project);
    string mime = req.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
    bool binary = mime == "application/x-protobuf";
    var encoding = req.Headers.ContentEncoding.ToString().ToLowerInvariant();
    if (!binary && mime != "application/json" || encoding is not ("" or "gzip" or "identity")) return Results.StatusCode(415);
    var result = await pipeline.IngestWithResultAsync(project, kind, req.Body, encoding == "gzip", binary);
    if (result.Accepted < 0) { ctx.Response.Headers.RetryAfter = "2"; return Results.StatusCode(429); }
    ctx.Response.Headers["x-pulse-accepted"] = result.Accepted.ToString();
    return Results.Bytes(result.Body, binary ? "application/x-protobuf" : "application/json");
});
app.MapGet("/api/state", (string project) =>
{
    var w = control.Read();
    return new
    {
        project = w.Find(project),
        w.Orgs,
        projects = w.Projects.Select(p => new { p.Id, p.Org, p.Name }),
        routes = Control.Routes.Select(name => new { name, external = Control.Webhook(name) != null }),
        cluster,
        seed,
        now = Control.Now
    };
});
app.MapPost("/api/action", (ActionInput input) => new { id = control.Apply(input) });
app.MapGet("/api/usage", async (string project) =>
{
    control.Read().Find(project);
    using var proc = System.Diagnostics.Process.GetCurrentProcess();
    return new
    {
        intake = pipeline.Snapshot(),
        storage = await store.UsageAsync(project),
        workingSet = proc.WorkingSet64,
        cpuSeconds = proc.TotalProcessorTime.TotalSeconds,
        managed = GC.GetTotalMemory(false),
        started = proc.StartTime.ToUniversalTime()
    };
});
app.MapGet("/api/objectives", async (string project) =>
{
    var results = new List<object>();
    foreach (var o in control.Read().Find(project).Objectives)
        results.Add(await Signals.Slo(store, project, o));
    return results;
});
app.MapGet("/api/labs", () => catalog.Index());
app.MapGet("/api/course", () => Course.Weeks);
app.MapGet("/api/labs/{id:int}", (string project, int id) => catalog.Open(id, control.Read().Find(project)));
app.MapPost("/api/diagnose", (Diagnosis d) => { catalog.Submit(control, d); return Results.Ok(new { saved = true }); });

Filter Parse(HttpRequest req)
{
    string Q(string name) => req.Query[name].ToString();
    long Num(string name, long alt) => string.IsNullOrEmpty(Q(name)) ? alt : long.Parse(Q(name));
    var p = control.Read().Find(Q("project"));
    long now = Control.Now, to = Num("to", now + 1), from = Num("from", to - 3600000);
    Control.Require(from < to && from >= 0 && to - from <= 86400000L * 7 && to <= now + 60000, "Use an interval of at most seven days");
    from = Math.Max(from, now - 86400000L * p.Retention);
    Control.Require(Q("kind") is "" or "log" or "metric" or "span");
    Control.Require(req.QueryString.Value!.Length <= 2048, "Query too long");
    return new(p.Id, from, to, Q("kind"), Q("service"), Q("name"), Q("severity"), Q("text"), Q("traceId"), (int)Math.Clamp(Num("limit", 200), 1, 20000));
}
app.MapGet("/api/search", (HttpRequest req) =>
{
    var q = Parse(req);
    return store.SearchAsync(q with { Limit = Math.Min(q.Limit, 2000) });
});
app.MapGet("/api/aggregate", (HttpRequest req) =>
{
    var step = long.TryParse(req.Query["step"], out long s) ? s : 60000;
    Control.Require(step >= 1000 && step <= 86400000);
    return store.AggregateAsync(Parse(req), step);
});
app.MapGet("/api/overview", async (HttpRequest req) =>
{
    var q = Parse(req) with { Limit = 20000 };
    var step = Math.Max(60000L, (long)Math.Ceiling((q.To - q.From) / 7200000.0) * 60000);
    var metrics = await store.AggregateAsync(q with { Kind = "metric" }, step);
    var spans = await store.AggregateAsync(q with { Kind = "span" }, step);
    return new { metrics, spans, step, from = q.From, to = q.To, truncated = metrics.Count == q.Limit || spans.Count == q.Limit };
});
app.MapFallbackToFile("index.html");
await app.RunAsync();
