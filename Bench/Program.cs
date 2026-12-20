using System.Diagnostics;
using System.Text.Json;
using Pulse;

if (args.Contains("--test")) { await Checks.Run(); return; }
if (args is ["--recover"]) { await Recovery.Measure(); return; }
if (args is ["--pressure"]) { await Pressure.Run(); return; }
if (args is ["--fault-worker",var nonce]) { await Recovery.WriteAndExit(nonce); return; }
var total = args.Length == 0 ? 100_000 : int.Parse(args[0]);
if (total is < 1_000 or > 100_000_000 || total%1000!=0)
    throw new ArgumentException("Pass 1,000..100,000,000 in multiples of 1,000");
string filename = Path.Combine(Path.GetTempPath(),$"pulse-{Guid.NewGuid():N}.db");
long Disk() => new[] {filename,filename+"-wal",filename+"-shm"}
    .Sum(path=>File.Exists(path) ? new FileInfo(path).Length : 0L);
const long start = 1_800_000_000_000;
const string project="bench";
string[] services=["checkout","catalog","inventory","payments"];
Dictionary<string,string> labels=new(){{"region","west"}};
Sample Generate(int i)
{
    var service=services[i%4];
    string trace=(i/10+1).ToString("x32");
    return (i%10) switch
    {
        0 or 1=>new(project,start+i,"metric",service,"latency.ms",i%300,Tags:labels),
        2 or 3=>new(project,start+i,"span",service,"GET /orders",i%300,
            TraceId:trace,SpanId:(i+1).ToString("x16")),
        _=>new(project,start+i,"log",service,"request",0,i%101==0?"ERROR":"INFO",
            "Order request completed",trace)
    };
}
double Round(double n)=>Math.Round(n,3);
void Output(object result)=>Console.WriteLine(JsonSerializer.Serialize(result));
var process=Process.GetCurrentProcess();
try
{
    LocalStore store=new(filename);
    var pipe=new Pipeline(store);
    Output(new{phase="start",utc=DateTimeOffset.UtcNow,total,
        runtime=Environment.Version.ToString(),os=Environment.OSVersion.ToString(),
        logicalProcessors=Environment.ProcessorCount,commitSize=1000});
    var cpu=process.TotalProcessorTime;
    var watch=Stopwatch.StartNew();
    long jsonEstimate=0;
    int accepted=0;
    for (int i=0;i<total;i+=1000)
    {
        Sample[] rows=Enumerable.Range(i,1000).Select(Generate).ToArray();
        if (i%100_000==0)
            jsonEstimate+=(long)JsonSerializer.SerializeToUtf8Bytes(rows).Length*Math.Min((total-i)/1000,100);
        accepted+=await pipe.SubmitAsync(rows);
        if ((i+1000)%1_000_000==0)
            Output(new{phase="checkpoint",accepted,seconds=Round(watch.Elapsed.TotalSeconds),diskBytes=Disk()});
    }
    watch.Stop();
    double cpuSeconds=(process.TotalProcessorTime-cpu).TotalSeconds;
    process.Refresh();
    var usage=await store.UsageAsync(project);
    if (usage.Events!=total || accepted!=total) throw new Exception($"Expected {total}, got {usage.Events}");
    Output(new{phase="ingest",accepted,usage,wallSeconds=Round(watch.Elapsed.TotalSeconds),
        eventsPerSec=Round(total/watch.Elapsed.TotalSeconds),cpuSeconds=Round(cpuSeconds),
        meanCpuCores=Round(cpuSeconds/watch.Elapsed.TotalSeconds),
        peakWorkingSetBytes=process.PeakWorkingSet64,diskBytes=Disk(),jsonEstimate,
        gzipRatioEstimate=Round((double)jsonEstimate/usage.Bytes)});
    // A clean restart with empty process-level caches, not a crash or a power-loss test.
    await pipe.DisposeAsync();
    await store.DisposeAsync();
    watch.Restart();
    store=new LocalStore(filename);
    pipe=new Pipeline(store);
    var last=(await store.SearchAsync(new(project,start,start+total,"log",Limit:1))).Single();
    watch.Stop();
    Output(new{phase="reopen",firstReadMs=Round(watch.Elapsed.TotalMilliseconds),
        newestTimestamp=last.Ts,diskBytes=Disk()});
    if(last.Ts!=start+total-1) throw new Exception("Lost latest record");
    foreach(var query in new[]{"search","aggregate"})
    {
        List<double> samples=[];
        for(int j=0;j<41;j++)
        {
            long end=start+total-(long)j*997%Math.Max(1,total/2);
            int count;
            watch.Restart();
            if(query=="search")
                count=(await store.SearchAsync(new(project,end-60000,end,"log",Text:"Order",Limit:100))).Count;
            else
                count=(await store.AggregateAsync(new(project,end-60000,end,"metric"),5000)).Count;
            watch.Stop();
            if(count==0) throw new Exception("Empty result");
            if(j>0) samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        Output(new{phase=query,samples=samples.Count,p50Ms=Round(samples[19]),p95Ms=Round(samples[37]),
            maxMs=Round(samples[^1])});
    }
    foreach(var distinct in new[] { 50, 20_000 })
    {
        string scope=$"cardinality-{distinct}";
        watch.Restart();
        int saved=0;
        for(int b=0;b<20;b++)
            saved+=await pipe.SubmitAsync(Enumerable.Range(b*1000,1000)
                .Select(i=>new Sample(scope,start+i,"metric","worker","depth",i%100,
                    Tags:new(){{"partition",(i%distinct).ToString()}})).ToArray());
        watch.Stop();
        Output(new{phase="cardinality",distinct,offered=20_000,saved,
            series=(await store.UsageAsync(scope)).Series,ms=Round(watch.Elapsed.TotalMilliseconds)});
    }
    var burst=Enumerable.Range(0,64).Select(b=>Enumerable.Range(b*256,256)
        .Select(i=>new Sample("burst",start+i,"log","worker","work")).ToArray()).ToArray();
    using var startGate=new ManualResetEventSlim();
    var pressure=burst.Select(batch=>Task.Run(async ()=>
    {
        startGate.Wait();
        return await pipe.SubmitAsync(batch);
    })).ToArray();
    watch.Restart();
    startGate.Set();
    int[] results=await Task.WhenAll(pressure);
    watch.Stop();
    double drainMs=watch.Elapsed.TotalMilliseconds;
    watch.Restart();
    int retry=0;
    for(int b=0;b<burst.Length;b++) if(results[b]==-1) retry+=await pipe.SubmitAsync(burst[b]);
    watch.Stop();
    long committed=(await store.UsageAsync("burst")).Events;
    Output(new{phase="burst",offered=burst.Length*256,backpressuredBatches=results.Count(r=>r==-1),
        retry,committed,drainMs=Round(drainMs),retryMs=Round(watch.Elapsed.TotalMilliseconds)});
    if(committed!=burst.Length*256) throw new Exception("Burst recovery lost events");
    await pipe.DisposeAsync();
    await store.DisposeAsync();
}
finally
{
    foreach (var path in new[]{filename,filename+"-wal",filename+"-shm"})
        File.Delete(path);
}
