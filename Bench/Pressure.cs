using System.Diagnostics;
using System.Text.Json;
using Pulse;

static class Pressure
{
    // Compare equal accepted volumes in opposite orders. Each trial has an independent
    // project and fresh limiter, but runs against the same open SQLite store.
    public static async Task Run()
    {
        var filename=Path.Combine(Path.GetTempPath(),$"pulse-comparison-{Guid.NewGuid():N}.db");
        try
        {
            await using var store=new LocalStore(filename);
            for(int iteration=-1;iteration<4;iteration++)
            {
                int[] sizes=iteration%2==0 ? [50,10000] : [10000,50];
                foreach(int distinct in sizes)
                {
                    await using var pipe=new Pipeline(store);
                    var project=$"trial-{iteration}-{distinct}";
                    var batches=Enumerable.Range(0,10000)
                        .Select(i=>new Sample(project,i,"metric","worker","depth",i%100,
                            Tags:new(){{"partition",(i%distinct).ToString()}})).Chunk(1000).ToArray();
                    var timer=Stopwatch.StartNew();
                    int accepted=0;
                    foreach(var batch in batches) accepted+=await pipe.SubmitAsync(batch);
                    timer.Stop();
                    var usage=await store.UsageAsync(project);
                    if(accepted!=10000 || usage.Events!=accepted || usage.Series!=distinct)
                        throw new Exception("Unequal cardinality trial");
                    if(iteration>=0)
                        Console.WriteLine(JsonSerializer.Serialize(new {phase="matched_cardinality",
                            iteration,distinct,accepted,ms=Math.Round(timer.Elapsed.TotalMilliseconds,3),
                            compressedBytes=usage.Bytes}));
                }
            }
        }
        finally
        {
            foreach(var path in new[]{filename,filename+"-shm",filename+"-wal"}) File.Delete(path);
        }
    }
}
