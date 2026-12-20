using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Pulse;

public static class Identity
{
    static Dictionary<string,string>? Canonical(Dictionary<string,string>? tags) =>
        tags?.Count>0 ? tags.OrderBy(t=>t.Key,StringComparer.Ordinal).ToDictionary() : null;

    public static string Key(Sample s) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(s with { Tags=Canonical(s.Tags) })));

    public static string Series(Sample s) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { s.Service,s.Name,Tags=Canonical(s.Tags) })));
}

public static class Sanitize
{
    const string Mask = "[REDACTED]";
    const string Sensitive = @"pass(?:word|wd)?|pwd|secret|token|access[_-]?key|api[_-]?key|auth(?:orization)?|cookie|session|credit[_-]?card|ssn|email|phone|user[._-]?id|connection[_-]?string|private[_-]?key";
    static readonly Regex SensitiveKey = new(Sensitive, RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Compiled);
    static readonly Regex Secrets = new(
        """(?:(?:""" + Sensitive + """)["']?\s*[:=]\s*(?:"[^"]*"|'[^']*'|(?:basic\s+|bearer\s+)?[^&,;\s]+)|\b(?:basic|bearer)\s+[^\s,;]+|://[^\s/@]+:[^\s/@]+@|[\w.+-]+@[\w.-]+\.[\w.-]+|\b(?:AKIA[A-Z\d]{16}|gh[pousr]_\w{20,}|sk-[\w-]{16,}|eyJ[\w-]+\.[\w-]+\.[\w-]+)\b|\b\d{3}-\d{2}-\d{4}\b|\b(?:\d[ -]?){13,19}\b)""",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    static string Clean(string value,int length)
    {
        if (value.Length==0) return "";
        if (value.Length>8192) return Mask;
        // Common operation names without any delimiters, numeric identifiers or
        // auth schemes cannot match the patterns below.
        if (value.Length<=length && !value.AsSpan().ContainsAny("@:=-_0123456789") &&
            !value.Contains("eyJ",StringComparison.OrdinalIgnoreCase) &&
            !value.Contains("bearer",StringComparison.OrdinalIgnoreCase) &&
            !value.Contains("basic",StringComparison.OrdinalIgnoreCase))
            return value;
        try
        {
            string safe=Secrets.Replace(value,Mask);
            return safe.Length<=length ? safe : safe[..length];
        }
        catch (RegexMatchTimeoutException) { return Mask; }
    }

    public static Sample Scrub(Sample s)
    {
        if (s.Kind is not ("log" or "metric" or "span") || !double.IsFinite(s.Value) ||
            s.Ts is <0 or >=4_102_444_800_000 ||
            string.IsNullOrWhiteSpace(s.Project) || s.Project.Length>128)
            throw new InvalidDataException("Invalid event fields");
        Dictionary<string,string>? tags=null;
        if (s.Tags?.Count>0)
        {
            tags=new(StringComparer.Ordinal);
            foreach (var (k,v) in s.Tags.Take(32))
            {
                if (k.Length is <1 or >96) continue;
                tags[Clean(k,96)] = SensitiveKey.IsMatch(k) ? Mask : Clean(v,256);
            }
        }
        // Hexadecimal trace context identifiers are not free-form text. Preserve numeric IDs.
        static string Id(string v,int width)=> v.Length==width && v.All(char.IsAsciiHexDigit)
            ? v.ToLowerInvariant() : Clean(v,width);
        return s with {
            Name=Clean(s.Name,160),Service=Clean(s.Service,96),Message=Clean(s.Message,2048),
            Severity=s.Severity switch { "DEBUG" or "WARN" or "ERROR" => s.Severity, _ => "INFO" },
            TraceId=Id(s.TraceId,32),SpanId=Id(s.SpanId,16),ParentId=Id(s.ParentId,16),
            Tags=tags
        };
    }
}

/// <summary>Accepted counts normalized rows. Rejected counts input metric points.</summary>
public record ExportResult(int Accepted,int Rejected,byte[] Body);

/// <summary>Process-local pipeline totals. Row counters advance after the store acknowledges a batch.</summary>
public record IntakeStats(long Accepted,long CardinalityRejected,long Sampled,long Duplicates,
    long OverloadedBatches,long FailedBatches,int QueueDepth,int QueueCapacity,int QueuedBytes,int QueueByteCapacity);

/// <summary>A single consumer owns deduplication, series admission and write ordering.</summary>
public sealed class Pipeline : IAsyncDisposable
{
    public const int MaxBatch = 2048, MaxBody = 4*1024*1024;
    const int MaxBytes = 32*1024*1024, MaxQueued = 16;
    readonly Channel<Pending> queue = Channel.CreateBounded<Pending>(new BoundedChannelOptions(MaxQueued)
        { SingleReader=true, FullMode=BoundedChannelFullMode.Wait });
    readonly SemaphoreSlim parsing = new(4);
    readonly IStore store;
    readonly Task consumer;
    readonly double sampleRate;
    readonly HashSet<string> known=new();
    readonly Queue<string> recent=new();
    readonly Dictionary<string,HashSet<string>> series=new();
    long window;
    long acceptedRows, cardinalityRejected, sampledRows, duplicateRows, overloadedBatches, failedBatches;
    int queuedBytes, seriesCount;
    readonly record struct Admission(int Accepted,int Rejected);
    record Pending(List<Sample> Data,Dictionary<int,int>? HistogramLengths,int Bytes,TaskCompletionSource<Admission> Result);

    public Pipeline(IStore store)
    {
        this.store=store;
        sampleRate=double.TryParse(Environment.GetEnvironmentVariable("PULSE_TRACE_SAMPLE_RATE"),
            NumberStyles.Float,CultureInfo.InvariantCulture,out var rate) && rate is >=0 and <=1 ? rate : 1;
        consumer=Task.Run(Consume);
    }

    public IntakeStats Snapshot()=>new(
        Interlocked.Read(ref acceptedRows),Interlocked.Read(ref cardinalityRejected),
        Interlocked.Read(ref sampledRows),Interlocked.Read(ref duplicateRows),
        Interlocked.Read(ref overloadedBatches),Interlocked.Read(ref failedBatches),
        queue.Reader.Count,MaxQueued,Volatile.Read(ref queuedBytes),MaxBytes);

    public async Task<int> IngestAsync(string project,string kind,Stream body,bool gzip,bool protobuf) =>
        (await IngestWithResultAsync(project,kind,body,gzip,protobuf)).Accepted;

    public async Task<ExportResult> IngestWithResultAsync(string project,string kind,Stream body,bool gzip,bool protobuf)
    {
        if (!parsing.Wait(0))
        {
            Interlocked.Increment(ref overloadedBatches);
            return new(-1,0,[]);
        }
        Task<Admission> submitted;
        try
        {
            using var unzip=gzip ? new GZipStream(body,CompressionMode.Decompress,leaveOpen:true) : null;
            using var request=new MemoryStream();
            byte[] chunk=new byte[16*1024];
            int n;
            while ((n=await (unzip??body).ReadAsync(chunk))!=0)
            {
                if (request.Length+n>MaxBody) throw new InvalidDataException("OTLP body limit exceeded");
                request.Write(chunk,0,n);
            }
            var decoded=Otlp.Decode(project,kind,request.ToArray(),protobuf);
            submitted=Enqueue(decoded.Rows,decoded.HistogramLengths);
        }
        finally { parsing.Release(); }
        var result=await submitted;
        return new(result.Accepted,result.Rejected,
            result.Accepted<0 ? [] : Otlp.Reply(result.Rejected,protobuf));
    }

    public async Task<int> SubmitAsync(IReadOnlyList<Sample> batch) =>
        (await Enqueue(batch,null)).Accepted;

    bool Reserve(int bytes)
    {
        int current;
        do
        {
            current=Volatile.Read(ref queuedBytes);
            if (current+bytes>MaxBytes) return false;
        } while (Interlocked.CompareExchange(ref queuedBytes,current+bytes,current)!=current);
        return true;
    }

    Task<Admission> Enqueue(IReadOnlyList<Sample> batch,Dictionary<int,int>? histogramLengths)
    {
        if (batch.Count>MaxBatch) throw new InvalidDataException("Batch too large");
        int bytes=0;
        List<Sample> clean=new(batch.Count);
        foreach(var raw in batch)
        {
            var s=Sanitize.Scrub(raw);
            bytes += 512+2*(s.Project.Length+s.Message.Length+s.Name.Length+s.Service.Length);
            if (s.Tags is not null)
                foreach (var (k,v) in s.Tags) bytes += 128+2*(k.Length+v.Length);
            if (bytes>MaxBytes) throw new InvalidDataException("Decoded batch too large");
            clean.Add(s);
        }
        if (Reserve(bytes))
        {
            var result=new TaskCompletionSource<Admission>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (queue.Writer.TryWrite(new(clean,histogramLengths,bytes,result))) return result.Task;
            Interlocked.Add(ref queuedBytes,-bytes);
        }
        Interlocked.Increment(ref overloadedBatches);
        return Task.FromResult(new Admission(-1,0));
    }

    bool KeepTrace(Sample s)
    {
        if (s.Kind!="span" || sampleRate>=1) return true;
        var key=s.TraceId=="" ? s.SpanId : s.TraceId;
        var hash=SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(hash)<sampleRate*4294967296d;
    }

    bool AdmitSeries(Sample s,List<(HashSet<string> set,string id)> added)
    {
        if (!series.TryGetValue(s.Project,out var set))
        {
            if (seriesCount>=50_000) return false;
            series[s.Project]=set=[];
        }
        string id=Identity.Series(s);
        if (set.Contains(id)) return true;
        if (set.Count>=10_000 || seriesCount>=50_000) return false;
        set.Add(id);
        added.Add((set,id));
        seriesCount++;
        return true;
    }

    void RollbackSeries(List<(HashSet<string> set,string id)> added,int mark)
    {
        for (int i=added.Count-1;i>=mark;i--)
        {
            var (set,id)=added[i];
            set.Remove(id);
            seriesCount--;
        }
        added.RemoveRange(mark,added.Count-mark);
    }

    async Task Consume()
    {
        await foreach (var pending in queue.Reader.ReadAllAsync())
        {
            // Stage admissions so a failed write remains retryable.
            List<string> keys=[];
            List<(HashSet<string> set,string id)> added=[];
            try
            {
                long current=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/3600;
                if (window!=current) { series.Clear(); window=current; seriesCount=0; }
                List<Sample> ready=new(pending.Data.Count);
                int rejected=0,droppedRows=0,sampled=0,duplicates=0;
                for (int start=0,end;start<pending.Data.Count;start=end)
                {
                    int length=pending.HistogramLengths?.GetValueOrDefault(start,1)??1;
                    end=start+length;
                    if (!KeepTrace(pending.Data[start])) { sampled++; continue; }
                    if (pending.Data[start].Kind=="metric")
                    {
                        int mark=added.Count;
                        int i=start;
                        while(i<end && AdmitSeries(pending.Data[i],added)) i++;
                        if (i!=end)
                        {
                            RollbackSeries(added,mark);
                            rejected++;
                            droppedRows+=length;
                            continue;
                        }
                    }
                    for (int i=start;i<end;i++)
                    {
                        var s=pending.Data[i];
                        var key=Identity.Key(s);
                        if (!known.Add(key)) { duplicates++; continue; }
                        keys.Add(key);
                        ready.Add(s);
                    }
                }
                if (ready.Count!=0) await store.WriteAsync(ready);
                foreach (var key in keys)
                {
                    recent.Enqueue(key);
                    if (recent.Count>50_000) known.Remove(recent.Dequeue());
                }
                Interlocked.Add(ref acceptedRows,ready.Count);
                Interlocked.Add(ref cardinalityRejected,droppedRows);
                Interlocked.Add(ref sampledRows,sampled);
                Interlocked.Add(ref duplicateRows,duplicates);
                Interlocked.Add(ref queuedBytes,-pending.Bytes);
                pending.Result.TrySetResult(new(ready.Count,rejected));
            }
            catch (Exception ex)
            {
                foreach (var key in keys) known.Remove(key);
                RollbackSeries(added,0);
                Interlocked.Increment(ref failedBatches);
                Interlocked.Add(ref queuedBytes,-pending.Bytes);
                pending.Result.TrySetException(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        await consumer;
    }
}
