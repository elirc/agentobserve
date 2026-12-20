using System.Net.Http.Headers;
using System.Text.Json;

namespace Lab;

static class Export
{
    static string Nano(long ms) => (ms * 1_000_000).ToString();
    static object Attribute(string key, string value) => new { key, value = new { stringValue = value } };
    static object[] Attributes(Observation e) => e.Tags.Select(kv => Attribute(kv.Key, kv.Value)).ToArray();

    public static async Task Send(HttpClient http, string target, List<Observation> data, bool test)
    {
        var scope = new { name = "pulse.demo", version = "1.0.0" };
        static object Resource(string service) => new { attributes = new[] { Attribute("service.name", service) } };
        IEnumerable<IGrouping<string, Observation>> Services(string kind) => data.Where(e => e.Kind == kind).GroupBy(e => e.Service);
        async Task Post(string signal, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{target}/v1/{signal}");
            var token = test ? null : Environment.GetEnvironmentVariable("PULSE_TOKEN");
            if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Add("x-pulse-project", Environment.GetEnvironmentVariable("PULSE_PROJECT") ?? "prod");
            request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadAsStringAsync();
            if (!string.IsNullOrWhiteSpace(result))
            {
                using var json = JsonDocument.Parse(result);
                if (json.RootElement.TryGetProperty("partialSuccess", out var partial) &&
                    partial.EnumerateObject().Any(p => p.Name.StartsWith("rejected") && p.Value.ToString() != "0"))
                    throw new Exception($"Partial OTLP rejection for {signal}");
            }
        }
        await Post("traces", new {
            resourceSpans = Services("span").Select(g => new {
                resource = Resource(g.Key),
                scopeSpans = new[] { new { scope, spans = g.Select(e => new {
                    e.TraceId, e.SpanId, parentSpanId = e.ParentId, e.Name, kind = 2,
                    startTimeUnixNano = Nano(e.Ts), endTimeUnixNano = (e.Ts * 1_000_000 + (long)(e.Value * 1_000_000)).ToString(),
                    status = new { code = e.Severity == "INFO" ? 1 : 2, message = e.Message },
                    attributes = Attributes(e)
                }) } }
            })
        });
        await Post("logs", new {
            resourceLogs = Services("log").Select(g => new {
                resource = Resource(g.Key),
                scopeLogs = new[] { new { scope, logRecords = g.Select(e => new {
                    timeUnixNano = Nano(e.Ts), severityText = e.Severity, severityNumber = e.Severity switch { "ERROR" => 17, "WARN" => 13, _ => 9 },
                    body = new { stringValue = e.Message }, e.TraceId, e.SpanId, attributes = Attributes(e)
                }) } }
            })
        });
        await Post("metrics", new {
            resourceMetrics = Services("metric").Select(g => new {
                resource = Resource(g.Key),
                scopeMetrics = new[] { new { scope, metrics = g.GroupBy(e => e.Name).Select(m => new {
                    name = m.Key, gauge = new { dataPoints = m.Select(e => new {
                        timeUnixNano = Nano(e.Ts), asDouble = e.Value, attributes = Attributes(e),
                        exemplars = new[] { new { e.TraceId, e.SpanId, timeUnixNano = Nano(e.Ts), asDouble = e.Value } }
                    }) }
                }) } }
            })
        });
    }
}
