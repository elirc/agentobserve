using Microsoft.Data.Sqlite;
using System.IO.Compression;
using System.Text.Json;

namespace Pulse;

/// <summary>
/// Embedded store, one SQLite writer plus snapshot readers. Blocks are append-only
/// until retention and contain at most one UTC day, signal and project.
/// </summary>
public sealed class LocalStore : IStore
{
    readonly string connectionString;
    readonly SqliteConnection writer;
    readonly object gate = new();

    public LocalStore(string path)
    {
        var memory = path == ":memory:";
        connectionString = new SqliteConnectionStringBuilder {
            DataSource = memory ? Guid.NewGuid().ToString() : path,
            Mode = memory ? SqliteOpenMode.Memory : SqliteOpenMode.ReadWriteCreate,
            Cache = memory ? SqliteCacheMode.Shared : SqliteCacheMode.Private,
            Pooling = false
        }.ToString();
        writer = new(connectionString);
        writer.Open();
        using var cmd = writer.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS blocks(
                id INTEGER PRIMARY KEY, project TEXT NOT NULL, kind TEXT NOT NULL,
                lo INTEGER NOT NULL, hi INTEGER NOT NULL, n INTEGER NOT NULL,
                bytes INTEGER NOT NULL, payload BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS time_idx ON blocks(project,hi DESC);
            CREATE INDEX IF NOT EXISTS signal_idx ON blocks(project,kind,hi DESC);
            CREATE TABLE IF NOT EXISTS series(
                project TEXT NOT NULL, fingerprint TEXT NOT NULL, last_seen INTEGER NOT NULL,
                PRIMARY KEY(project, fingerprint)) WITHOUT ROWID;
            """;
        cmd.ExecuteNonQuery();
    }

    static void Pack(SqliteCommand cmd, Sample[] data)
    {
        using var block = new MemoryStream();
        using (var zip = new GZipStream(block, CompressionLevel.Fastest, leaveOpen:true))
            JsonSerializer.Serialize(zip, data);
        cmd.CommandText = """
            INSERT INTO blocks(project,kind,lo,hi,n,bytes,payload)
            VALUES($p,$k,$lo,$hi,$n,$bytes,$payload)
            """;
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$p",data[0].Project);
        cmd.Parameters.AddWithValue("$k",data[0].Kind);
        cmd.Parameters.AddWithValue("$lo",data.Min(e=>e.Ts));
        cmd.Parameters.AddWithValue("$hi",data.Max(e=>e.Ts));
        cmd.Parameters.AddWithValue("$n",data.Length);
        cmd.Parameters.AddWithValue("$bytes",block.Length);
        cmd.Parameters.AddWithValue("$payload",block.ToArray());
        cmd.ExecuteNonQuery();
    }

    static Sample[] Unpack(byte[] payload)
    {
        using var zip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Sample[]>(zip)!;
    }

    public Task WriteAsync(IReadOnlyList<Sample> batch)
    {
        lock (gate)
        {
            using var tx = writer.BeginTransaction();
            using var cmd = writer.CreateCommand();
            cmd.Transaction = tx;
            foreach (var partition in batch.GroupBy(s => (s.Project, s.Kind, Day:s.Ts / 86_400_000)))
            {
                foreach (var rows in partition.Chunk(1024))
                    Pack(cmd,rows);
                if (partition.Key.Kind != "metric") continue;
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    INSERT INTO series(project,fingerprint,last_seen) VALUES($p,$id,$ts)
                    ON CONFLICT(project,fingerprint) DO UPDATE SET last_seen=MAX(last_seen,excluded.last_seen)
                    """;
                cmd.Parameters.AddWithValue("$p",partition.Key.Project);
                var id = cmd.Parameters.Add("$id",SqliteType.Text);
                var ts = cmd.Parameters.Add("$ts",SqliteType.Integer);
                foreach (var series in partition.GroupBy(Identity.Series))
                {
                    id.Value = series.Key;
                    ts.Value = series.Max(s=>s.Ts);
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
        return Task.CompletedTask;
    }

    static bool Matches(Filter f, Sample e)
    {
        if (e.Ts < f.From || e.Ts >= f.To ||
            f.Name != "" && e.Name != f.Name ||
            f.Service != "" && e.Service != f.Service ||
            f.Severity != "" && e.Severity != f.Severity ||
            f.TraceId != "" && e.TraceId != f.TraceId) return false;
        if (f.Text == "") return true;
        bool Contains(string v) => v.Contains(f.Text,StringComparison.OrdinalIgnoreCase);
        return Contains(e.Name) || Contains(e.Message) || Contains(e.Service) ||
            e.Tags?.Any(kv=>Contains(kv.Key) || Contains(kv.Value)) == true;
    }

    IEnumerable<Sample> Scan(Filter f, Func<long,bool>? stop=null)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT hi,payload FROM blocks WHERE project=$p AND hi >= $from AND lo < $to" +
            (f.Kind == "" ? "" : " AND kind=$kind") + " ORDER BY hi DESC";
        cmd.Parameters.AddWithValue("$p",f.Project);
        cmd.Parameters.AddWithValue("$from",f.From);
        cmd.Parameters.AddWithValue("$to",f.To);
        if (f.Kind != "") cmd.Parameters.AddWithValue("$kind",f.Kind);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (stop?.Invoke(reader.GetInt64(0)) == true) yield break;
            foreach (var sample in Unpack((byte[])reader[1]))
                if (Matches(f,sample)) yield return sample;
        }
    }

    public Task<List<Sample>> SearchAsync(Filter filter)
    {
        int n = Math.Clamp(filter.Limit,1,20_000);
        var queue = new PriorityQueue<Sample,long>();
        foreach (var s in Scan(filter, hi=>queue.Count==n && hi<=queue.Peek().Ts))
        {
            if (queue.Count<n) queue.Enqueue(s,s.Ts);
            else if (s.Ts>queue.Peek().Ts) queue.EnqueueDequeue(s,s.Ts);
        }
        return Task.FromResult(queue.UnorderedItems.Select(i=>i.Element).OrderByDescending(s=>s.Ts).ToList());
    }

    sealed class Stats(int capacity)
    {
        readonly List<double> values = [];
        long count, errors;
        double sum, max = double.NegativeInfinity;
        public void Add(Sample s)
        {
            count++;
            if (s.Severity=="ERROR") errors++;
            sum += s.Value;
            max = Math.Max(max,s.Value);
            // Reservoir sampling caps a very hot bucket while preserving exact count/sum/max.
            if (values.Count<capacity) values.Add(s.Value);
            else
            {
                long i = Random.Shared.NextInt64(count);
                if (i < values.Count) values[(int)i] = s.Value;
            }
        }
        public Bucket Result((long Ts,string Service,string Name) key)
        {
            values.Sort();
            double p95 = values[(int)Math.Ceiling(values.Count*0.95)-1];
            return new(key.Ts,key.Service,key.Name,count,errors,sum/count,p95,max,sum);
        }
    }

    public Task<List<Bucket>> AggregateAsync(Filter filter,long stepMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepMs);
        int n = Math.Clamp(filter.Limit,1,20_000);
        int capacity = Math.Min(4096,2_000_000/n);
        // Retain only newest n groups. Old blocks can be skipped as soon as
        // their upper timestamp is earlier than the oldest surviving bucket.
        var groups = new Dictionary<(long Ts,string Service,string Name),Stats>();
        var oldest = new PriorityQueue<(long Ts,string Service,string Name),long>();
        foreach (var s in Scan(filter, hi=>groups.Count==n && hi<oldest.Peek().Ts))
        {
            var key = (Ts:s.Ts/stepMs*stepMs, s.Service, s.Name);
            if (!groups.TryGetValue(key,out var stats))
            {
                if (groups.Count == n)
                {
                    if (key.Ts<=oldest.Peek().Ts) continue;
                    groups.Remove(oldest.Dequeue());
                }
                oldest.Enqueue(key,key.Ts);
                groups.Add(key,stats=new(capacity));
            }
            stats.Add(s);
        }
        return Task.FromResult(groups.Select(kv=>kv.Value.Result(kv.Key))
            .OrderByDescending(b=>b.Ts).ThenBy(b=>b.Service).ThenBy(b=>b.Name).ToList());
    }

    public Task<Usage> UsageAsync(string project)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(n),0),COALESCE(SUM(bytes),0),
              (SELECT COUNT(*) FROM series WHERE project=$p) FROM blocks WHERE project=$p
            """;
        cmd.Parameters.AddWithValue("$p",project);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return Task.FromResult(new Usage(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2)));
    }

    public Task TrimAsync(string project,long before)
    {
        lock (gate)
        {
            using var tx = writer.BeginTransaction();
            using var cmd = writer.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM blocks WHERE project=$p AND hi<$before;
                DELETE FROM series WHERE project=$p AND last_seen<$before;
                """;
            cmd.Parameters.AddWithValue("$p",project);
            cmd.Parameters.AddWithValue("$before",before);
            cmd.ExecuteNonQuery();
            // Out-of-order data can leave blocks straddling the cutoff.
            cmd.CommandText = "SELECT id FROM blocks WHERE project=$p AND lo<$before";
            List<long> ids = [];
            using (var reader=cmd.ExecuteReader())
                while (reader.Read()) ids.Add(reader.GetInt64(0));
            foreach (long id in ids)
            {
                cmd.CommandText = "DELETE FROM blocks WHERE id=$id RETURNING payload";
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$id",id);
                var data = Unpack((byte[])cmd.ExecuteScalar()!).Where(s=>s.Ts>=before).ToArray();
                if (data.Length>0) Pack(cmd,data);
            }
            tx.Commit();
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()=>writer.DisposeAsync();
}
