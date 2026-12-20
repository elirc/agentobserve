namespace Pulse;

// Unix milliseconds throughout. Kind = log | metric | span. Severity = INFO | WARN | ERROR | DEBUG.
// Name = metric/operation/event name. Value = metric sample or span duration in ms.
public record Sample(string Project, long Ts, string Kind, string Service, string Name, double Value = 0,
    string Severity = "INFO", string Message = "", string TraceId = "", string SpanId = "",
    string ParentId = "", Dictionary<string,string>? Tags = null);
public record Filter(string Project, long From, long To, string Kind = "", string Service = "",
    string Name = "", string Severity = "", string Text = "", string TraceId = "", int Limit = 200);
public record Bucket(long Ts, string Service, string Name, long Count, long Errors, double Mean, double P95, double Max, double Sum);
public record Usage(long Events, long Bytes, long Series);
public interface IStore : IAsyncDisposable
{
    Task WriteAsync(IReadOnlyList<Sample> batch);
    Task<List<Sample>> SearchAsync(Filter filter);
    Task<List<Bucket>> AggregateAsync(Filter filter, long stepMs);
    Task<Usage> UsageAsync(string project);
    Task TrimAsync(string project, long before);
}
