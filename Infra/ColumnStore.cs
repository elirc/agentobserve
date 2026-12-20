using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Pulse;

internal sealed class ColumnStore : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly SemaphoreSlim _queries = new(4);
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        // Redirects can forward ClickHouse-specific credential headers and change a POST to a GET.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.GZip,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        MaxConnectionsPerServer = 8
    })
    {
        BaseAddress = new Uri(Settings.Get("PULSE_CLICKHOUSE")),
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 1024 * 1024
    };

    public ColumnStore()
    {
        _client.DefaultRequestHeaders.Add("X-ClickHouse-User", Settings.Get("PULSE_CH_USER", "pulse"));
        _client.DefaultRequestHeaders.Add("X-ClickHouse-Key", Settings.Get("PULSE_CH_PASSWORD"));
    }

    public Task Create() => Command(Settings.Sql("events"));
    public Task Probe() => Command("SELECT 1 FROM events WHERE 0 FORMAT Null");
    public Task Delete(string project, long before) => Command(
        "ALTER TABLE events DELETE WHERE project = {project:String} AND ts < {before:Int64}",
        new() { ["project"] = project, ["before"] = before.ToString() });

    // Never interpolate telemetry into SQL. ClickHouse reads String parameters in escaped format.
    internal static string Url(Dictionary<string, string>? parameters)
    {
        var path = "?database=pulse&output_format_json_quote_64bit_integers=0&enable_http_compression=1"
            + "&max_execution_time=8&max_threads=2&max_memory_usage=268435456&wait_end_of_query=1";
        if (parameters != null)
            foreach (var (key, value) in parameters)
            {
                var escaped = value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t")
                    .Replace("\r", "\\r").Replace("\0", "\\0");
                path += "&param_" + key + "=" + Uri.EscapeDataString(escaped);
            }
        return path;
    }

    private static void RequireOk(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.OK || response.Headers.Contains("X-ClickHouse-Exception-Code"))
            throw new HttpRequestException("ClickHouse did not confirm the operation.", null, response.StatusCode);
    }

    internal static async Task ConfirmWrite(HttpResponseMessage response)
    {
        // DDL, mutations and synchronous INSERTs produce no result rows. Never commit Kafka
        // offsets for a proxy's 200 login page or a late exception appended to the HTTP body.
        RequireOk(response);
        if (!string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync()))
            throw new HttpRequestException("Unexpected ClickHouse write response.");
    }

    private async Task Command(string sql, Dictionary<string, string>? parameters = null)
    {
        using var body = new StringContent(sql, Encoding.UTF8, "text/plain");
        using var response = await _client.PostAsync(Url(parameters), body);
        await ConfirmWrite(response);
    }

    public async Task Insert(IEnumerable<Sample> events)
    {
        using var bytes = new MemoryStream();
        int count = 0;
        using (var compressed = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        {
            foreach (var e in events)
            {
                var row = new
                {
                    e.Project, e.Ts, e.Kind, e.Service, e.Name, e.Value, e.Severity, e.Message, e.TraceId,
                    e.SpanId, e.ParentId, Tags = e.Tags ?? [], EventId = Identity.Key(e),
                    SeriesId = e.Kind == "metric" ? Identity.Series(e) : "",
                    LogicalBytes = JsonSerializer.SerializeToUtf8Bytes(e, Json).Length
                };
                JsonSerializer.Serialize(compressed, row, Json);
                compressed.WriteByte((byte)'\n');
                count++;
            }
        }
        if (count == 0) return;
        bytes.Position = 0;
        using var body = new StreamContent(bytes);
        body.Headers.ContentEncoding.Add("gzip");
        using var response = await _client.PostAsync(Url(null) + "&async_insert=0&query=INSERT%20INTO%20events%20FORMAT%20JSONEachRow", body);
        await ConfirmWrite(response);
    }

    internal static (string Where, Dictionary<string, string> Params) Predicate(Filter f)
    {
        var where = "project = {project:String} AND ts >= {start:Int64} AND ts < {end:Int64}";
        var p = new Dictionary<string, string>
        {
            ["project"] = f.Project, ["start"] = f.From.ToString(), ["end"] = f.To.ToString(),
            ["take"] = Math.Clamp(f.Limit, 1, 20_000).ToString()
        };
        foreach (var (column, value) in new[] { ("kind", f.Kind), ("service", f.Service), ("name", f.Name),
                     ("severity", f.Severity), ("trace_id", f.TraceId) })
        {
            if (string.IsNullOrEmpty(value)) continue;
            p[column] = value;
            where += $" AND {column} = {{{column}:String}}";
        }
        if (!string.IsNullOrEmpty(f.Text))
        {
            p["needle"] = f.Text;
            where += """
                 AND (positionCaseInsensitiveUTF8(message,{needle:String}) > 0
                 OR positionCaseInsensitiveUTF8(service,{needle:String}) > 0
                 OR positionCaseInsensitiveUTF8(name,{needle:String}) > 0
                 OR arrayExists(x -> positionCaseInsensitiveUTF8(x,{needle:String}) > 0, mapKeys(tags))
                 OR arrayExists(x -> positionCaseInsensitiveUTF8(x,{needle:String}) > 0, mapValues(tags)))
                """;
        }
        return (where, p);
    }

    public Task<List<Sample>> Search(Filter f)
    {
        var (where, p) = Predicate(f);
        return Query<Sample>($$"""
            SELECT project, ts, kind, service, name, value, severity, message, trace_id, span_id, parent_id, tags
            FROM events FINAL WHERE {{where}} ORDER BY ts DESC, event_id LIMIT {take:UInt32} FORMAT JSONEachRow
            """, p);
    }

    public Task<List<Bucket>> Aggregate(Filter f, long stepMs)
    {
        var (where, p) = Predicate(f);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepMs);
        p["step"] = stepMs.ToString();
        // Keep the bucket alias distinct from ts in WHERE, which ClickHouse expands globally.
        return Query<Bucket>($$"""
            SELECT bucket AS ts, service, name, n AS count, errors, mean, p95, peak AS max, total AS sum FROM (
                SELECT intDiv(ts, {step:Int64}) * {step:Int64} AS bucket, service, name,
                       count() AS n, countIf(severity = 'ERROR') AS errors, avg(value) AS mean,
                       quantileTDigest(0.95)(value) AS p95, max(value) AS peak, sum(value) AS total
                FROM events FINAL WHERE {{where}} GROUP BY bucket, service, name
                ORDER BY bucket DESC, service, name LIMIT {take:UInt32}
            ) ORDER BY ts DESC, service, name FORMAT JSONEachRow
            """, p);
    }

    public async Task<Usage> Usage(string project, long cutoff)
    {
        var rows = await Query<Usage>("""
            SELECT count() AS events, sum(logical_bytes) AS bytes, uniqExactIf(series_id, kind = 'metric') AS series
            FROM events FINAL WHERE project = {project:String} AND ts >= {cutoff:Int64} FORMAT JSONEachRow
            """, new() { ["project"] = project, ["cutoff"] = cutoff.ToString() });
        return rows.Single();
    }

    private async Task<List<T>> Query<T>(string sql, Dictionary<string, string> parameters)
    {
        if (!await _queries.WaitAsync(TimeSpan.FromSeconds(2)))
            throw new TimeoutException("Analytical query slots full");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Post, Url(parameters))
            {
                Content = new StringContent(sql, Encoding.UTF8, "text/plain")
            };
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            RequireOk(response);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(deadline.Token));
            var result = new List<T>();
            int bytes = 0;
            while (await reader.ReadLineAsync(deadline.Token) is { } line)
            {
                bytes += Encoding.UTF8.GetByteCount(line);
                if (bytes > 16 * 1024 * 1024)
                    throw new InvalidDataException("Query exceeds 16 MiB. Narrow the range or reduce the row limit.");
                result.Add(JsonSerializer.Deserialize<T>(line, Json) ?? throw new InvalidDataException());
            }
            return result;
        }
        catch (JsonException)
        {
            // A malformed backend result is a dependency failure. Do not echo stored fields.
            throw new HttpRequestException("Invalid analytical response.");
        }
        finally { _queries.Release(); }
    }

    public void Dispose() { _client.Dispose(); _queries.Dispose(); }
}
