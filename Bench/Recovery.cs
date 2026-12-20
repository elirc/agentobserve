using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Pulse;

static class Recovery
{
    const int Total=5_000;
    const int ExitAfterAck=73;
    static string FilePath(string nonce)=>Path.Combine(Path.GetTempPath(),
        $"pulse-recovery-{Guid.ParseExact(nonce,"N"):N}.db");

    // Isolate the fault in a short-lived process writing private synthetic data.
    // Refuse existing files. Exit intentionally bypasses SQLite connection disposal.
    public static async Task WriteAndExit(string nonce)
    {
        string path=FilePath(nonce);
        using(File.Open(path,FileMode.CreateNew,FileAccess.Write)) {}
        var store=new LocalStore(path);
        var pipeline=new Pipeline(store);
        for(int start=0;start<Total;start+=500)
        {
            var rows=Enumerable.Range(start,500)
                .Select(i=>new Sample("recovery",i,"log","checkout","request")).ToArray();
            if(await pipeline.SubmitAsync(rows)!=500) throw new Exception("Incomplete acknowledgment");
        }
        Environment.Exit(ExitAfterAck);
    }

    public static async Task Measure()
    {
        string nonce=Guid.NewGuid().ToString("N");
        string db=FilePath(nonce);
        var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--fault-worker");
        start.ArgumentList.Add(nonce);
        using var child=Process.Start(start)??throw new Exception("Fault worker did not start");
        await child.WaitForExitAsync();
        if(child.ExitCode!=ExitAfterAck) throw new Exception("Child exited before acknowledgment");
        try
        {
            long wal=new FileInfo(db+"-wal").Length;
            if(wal==0) throw new Exception("Expected uncheckpointed WAL");
            var timer=Stopwatch.StartNew();
            await using var reopened=new LocalStore(db);
            var result=await reopened.SearchAsync(new("recovery",0,Total,"log",Limit:Total));
            timer.Stop();
            if(result.Count!=Total || !result.Select(s=>(int)s.Ts).SequenceEqual(Enumerable.Range(0,Total).Reverse()))
                throw new Exception("Missing or duplicate recovered event");
            Console.WriteLine(JsonSerializer.Serialize(new {
                phase="unclean_reopen",acknowledged=Total,recovered=result.Count,walBytes=wal,
                firstFullReadMs=Math.Round(timer.Elapsed.TotalMilliseconds,3)
            }));
        }
        finally
        {
            foreach(var path in new[]{db,db+"-shm",db+"-wal"}) File.Delete(path);
        }
    }
}
