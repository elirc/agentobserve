using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using Pulse;

static class Checks
{
    static void Expect(bool condition,string message)
    {
        if(!condition) throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }

    public static async Task Run()
    {
        Environment.SetEnvironmentVariable("PULSE_TRACE_SAMPLE_RATE","1");
        await using var store = new LocalStore(":memory:");
        await using var pipe = new Pipeline(store);
        const string resource="""{"attributes":[{"key":"service.name","value":{"stringValue":"cart"}}]}""";
        const string id="12345678901234567890123456789012";
        const string sid="abcdabcdabcdabcd";
        const string logBody="""{"timeUnixNano":"1000000000","traceId":"12345678901234567890123456789012","spanId":"abcdabcdabcdabcd","severityNumber":17,"body":{"stringValue":"token=secret42 someone@example.com https://usr:pwd@host/path anything Authorization: Bearer abc123"},"attributes":[{"key":"db.password","value":{"stringValue":"raw-secret"}},{"key":"region","value":{"stringValue":"west"}}]}""";
        string logs="{\"resourceLogs\":[{\"resource\":"+resource+",\"scopeLogs\":[{\"logRecords\":["+logBody+"]}]}]}";
        const string span="""{"resourceSpans":[{"scopeSpans":[{"spans":[{"traceId":"12345678901234567890123456789012","spanId":"abcdabcdabcdabcd","name":"checkout","startTimeUnixNano":"3000000000","endTimeUnixNano":"3005000000","status":{"code":2}}]}]}]}""";
        const string metric="""
            {"resourceMetrics":[{"scopeMetrics":[{"metrics":[
            {"name":"requests","sum":{"dataPoints":[{"asInt":"42","timeUnixNano":"1000000000"}]}},
            {"name":"depth","gauge":{"dataPoints":[{"asDouble":4.5,"timeUnixNano":"2000000000"}]}},
            {"name":"latency","histogram":{"dataPoints":[{"count":"3","sum":6.5,"timeUnixNano":"3000000000",
            "explicitBounds":[5],"bucketCounts":["2","1"]}]}}
            ]}]}]}
            """;
        async Task<int> Send(string kind, string json, bool gzip=false)
        {
            using var stream=new MemoryStream();
            if(gzip)
            {
                using var zip=new GZipStream(stream,CompressionLevel.Fastest,true);
                zip.Write(Encoding.UTF8.GetBytes(json));
            }
            else stream.Write(Encoding.UTF8.GetBytes(json));
            stream.Position=0;
            return await pipe.IngestAsync("p",kind,stream,gzip,false);
        }
        Expect(await Send("log",logs,true)==1,"gzip and OTLP JSON log");
        int duplicate=await Send("log",logs);
        if (duplicate!=0)
        {
            foreach (var record in await store.SearchAsync(new("p",0,long.MaxValue)))
                Console.Error.WriteLine($"Synthetic sample {Identity.Key(record)} @ {record.Ts}, message length {record.Message.Length}");
        }
        Expect(duplicate==0,"duplicate suppressed");
        Expect(await Send("span",span)==1,"OTLP JSON span");
        Expect(await Send("metric",metric)==6,"sum, gauge and histogram conversion");
        var rows=await store.SearchAsync(new("p",0,4000,TraceId:id));
        Expect(rows.Count==2 && rows[0].Value==5 && rows.All(r=>r.SpanId==sid && r.Severity=="ERROR"),
            "hex trace correlation, severity and duration");
        var raw=JsonSerializer.Serialize(rows);
        Expect(!new[]{"secret42","someone@example.com","usr:pwd","abc123","raw-secret"}.Any(raw.Contains),
            "redact credentials and PII before storage");
        Expect((await store.SearchAsync(new("p",0,2000,"log","cart",Text:"WEST"))).Count==1,
            "case-insensitive tag filter");
        var proto=JsonParser.Default.Parse<ExportTraceServiceRequest>(span
            .Replace(id,Convert.ToBase64String(Convert.FromHexString(id)))
            .Replace(sid,Convert.ToBase64String(Convert.FromHexString(sid))));
        Expect(await pipe.IngestAsync("q","span",new MemoryStream(proto.ToByteArray()),false,true)==1,
            "OTLP protobuf span and independent project dedup");
        Expect((await store.UsageAsync("q")).Events==1,"project isolation");
        var binaryLogs=JsonParser.Default.Parse<ExportLogsServiceRequest>(logs
            .Replace(id,Convert.ToBase64String(Convert.FromHexString(id)))
            .Replace(sid,Convert.ToBase64String(Convert.FromHexString(sid))));
        var repeated=await pipe.IngestWithResultAsync("p","log",new MemoryStream(binaryLogs.ToByteArray()),false,true);
        Expect(repeated.Accepted==0 && repeated.Rejected==0 && repeated.Body.Length==0,
            "binary and JSON produce identical identities");
        Expect(pipe.Snapshot() is {Accepted:9,Duplicates:2,CardinalityRejected:0,QueuedBytes:0},
            "deduplicated rows are counted separately from rejected data");
        foreach (var body in new[]{"bad","[]",new string('x',Pipeline.MaxBody+1)})
        {
            try { await Send("log",body,true); throw new Exception("Invalid input accepted"); }
            catch(InvalidDataException) {}
        }
        Expect(true,"malformed and oversize payload rejection");
        var sequence=Enumerable.Range(1,100).Select(i=>new Sample("r",i,"metric","cart","latency",i)).ToArray();
        await pipe.SubmitAsync(sequence.Reverse().ToArray());
        var bucket=(await store.AggregateAsync(new("r",1,101),200)).Single();
        Expect(bucket.Count==100 && bucket.P95==95 && bucket.Sum==5050 && bucket.Mean==50.5,
            "percentile, sum and average");
        Expect((await store.SearchAsync(new("r",1,91,Limit:2))).Select(s=>s.Ts).SequenceEqual([90L,89L]),
            "exclusive upper bound, newest first and limit");
        await store.TrimAsync("r",50);
        Expect((await store.UsageAsync("r")).Events==51,"partial block retention");
        await store.TrimAsync("r",101);
        Expect(await store.UsageAsync("r")==new Usage(0,0,0),"complete block and series retention");
        int n=0;
        foreach (var batch in Enumerable.Range(0,9997).Select(i=>new Sample("c",i,"metric","worker","depth",
            Tags:new(){{"partition",i.ToString()}})).Chunk(1000))
            n+=await pipe.SubmitAsync(batch);
        // Two scalar points fit. Only one slot remains for a four-row histogram,
        // so none of its rows should be committed or consume series quota.
        var jsonResult=await pipe.IngestWithResultAsync("c","metric",
            new MemoryStream(Encoding.UTF8.GetBytes(metric)),false,false);
        using var bodyJson=JsonDocument.Parse(jsonResult.Body);
        var partialJson=bodyJson.RootElement.GetProperty("partialSuccess");
        Expect(jsonResult.Accepted==2 && jsonResult.Rejected==1 &&
            partialJson.GetProperty("rejectedDataPoints").GetString()=="1" &&
            !string.IsNullOrWhiteSpace(partialJson.GetProperty("errorMessage").GetString()) &&
            (await store.UsageAsync("c")).Series==9999,
            "OTLP JSON counts one rejected histogram and no incomplete histogram is stored");
        var mixed=JsonParser.Default.Parse<ExportMetricsServiceRequest>(metric.Replace("\"depth\"","\"next\""));
        var binaryResult=await pipe.IngestWithResultAsync("c","metric",
            new MemoryStream(mixed.ToByteArray()),false,true);
        var partialProto=ExportMetricsServiceResponse.Parser.ParseFrom(binaryResult.Body).PartialSuccess;
        Expect(binaryResult.Accepted==1 && binaryResult.Rejected==1 &&
            partialProto is {RejectedDataPoints:1} && partialProto.ErrorMessage.Length>0,
            "OTLP protobuf admits the last scalar, excludes a duplicate and rejects one histogram");
        int extra=await pipe.SubmitAsync(Enumerable.Range(10000,1000)
            .Select(i=>new Sample("c",i,"metric","worker","depth",Tags:new(){{"partition",i.ToString()}}))
            .ToArray());
        Expect(n==9997 && extra==0 && (await store.UsageAsync("c")).Series==10000,"10k hourly metric series cap");
        Expect(pipe.Snapshot() is {CardinalityRejected:1008,Duplicates:3},
            "usage tracks dropped normalized rows, separate from OTLP input-point counts");
        Environment.SetEnvironmentVariable("PULSE_TRACE_SAMPLE_RATE","0");
        await using var sampled=new Pipeline(store);
        Expect(await sampled.SubmitAsync(rows)==1,"sampling drops spans, retains logs");
        Expect(sampled.Snapshot() is {Accepted:1,Sampled:1,CardinalityRejected:0},"sampling counter");
        await using var fault=new PausedStore();
        await using var waiting=new Pipeline(fault);
        var first=waiting.SubmitAsync([sequence[0]]);
        await fault.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var buffered=Enumerable.Range(1,16).Select(i=>waiting.SubmitAsync([sequence[i]])).ToArray();
        int overflow=await waiting.SubmitAsync([sequence[50]]);
        var saturated=waiting.Snapshot();
        fault.Release.SetResult();
        Expect(overflow==-1,"bounded queue signals overload");
        Expect(saturated is {QueueDepth:16,QueueCapacity:16,OverloadedBatches:1,QueuedBytes:>0}
            && saturated.QueuedBytes<=saturated.QueueByteCapacity,"queue gauges and overload counter");
        try { await first; throw new Exception("Failed store was acknowledged"); }
        catch(IOException) {}
        await Task.WhenAll(buffered);
        Expect(await waiting.SubmitAsync([sequence[0]])==1,"failed write remains retryable");
        Expect(waiting.Snapshot() is {Accepted:17,FailedBatches:1,QueueDepth:0,QueuedBytes:0,Duplicates:0},
            "failed batch does not inflate committed row totals or retain queue memory");
    }

    sealed class PausedStore : IStore
    {
        public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task WriteAsync(IReadOnlyList<Sample> batch)
        {
            if(Started.TrySetResult())
            {
                await Release.Task;
                throw new IOException("Synthetic write failure");
            }
        }
        public Task<List<Sample>> SearchAsync(Filter filter)=>throw new NotSupportedException();
        public Task<List<Bucket>> AggregateAsync(Filter filter,long stepMs)=>throw new NotSupportedException();
        public Task<Usage> UsageAsync(string p)=>throw new NotSupportedException();
        public Task TrimAsync(string p,long before)=>throw new NotSupportedException();
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
