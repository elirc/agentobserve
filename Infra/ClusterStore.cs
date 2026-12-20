using Confluent.Kafka;
using Confluent.Kafka.Admin;
using StackExchange.Redis;
using System.Diagnostics;
using System.Text.Json;

namespace Pulse;

/// <summary>Kafka acknowledges intake. One consumer loop persists and replays telemetry.</summary>
public sealed class ClusterStore : IStore
{
    private const string Topic = "pulse.events.v1";
    private const int RecordLimit = 768 * 1024;
    private readonly ColumnStore _columns = new();
    private readonly Retention _retention = new();
    private readonly ConnectionMultiplexer _redis;
    private readonly IProducer<string, byte[]> _producer;
    private readonly ConsumerConfig _reader;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private volatile bool _healthy;
    public bool IsHealthy => _healthy && !_worker.IsCompleted;

    public ClusterStore()
    {
        using (var db = Settings.Open())
        using (var create = new Npgsql.NpgsqlCommand(Settings.Sql("control"), db))
            create.ExecuteNonQuery();
        _columns.Create().GetAwaiter().GetResult();
        var kafka = new ClientConfig { BootstrapServers = Settings.Get("PULSE_KAFKA") };
        if (Environment.GetEnvironmentVariable("PULSE_BROKER_USER") is { Length: > 0 } user)
        {
            kafka.SecurityProtocol = SecurityProtocol.SaslSsl;
            kafka.SaslMechanism = SaslMechanism.ScramSha512;
            kafka.SaslUsername = user;
            kafka.SaslPassword = Settings.Get("PULSE_BROKER_PASSWORD");
        }
        if (Settings.Get("PULSE_CREATE_TOPIC", "1") == "1")
            EnsureTopic(kafka).GetAwaiter().GetResult();
        _producer = new ProducerBuilder<string, byte[]>(new ProducerConfig(kafka.ToDictionary())
        {
            Acks = Acks.All, EnableIdempotence = true, LingerMs = 15,
            CompressionType = CompressionType.Zstd, MessageTimeoutMs = 8000,
            QueueBufferingMaxKbytes = 32 * 1024
        }).Build();
        _reader = new ConsumerConfig(kafka.ToDictionary())
        {
            GroupId = "pulse.clickhouse.v1", EnableAutoCommit = false, EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Earliest, QueuedMaxMessagesKbytes = 16384,
            FetchMaxBytes = 8 * 1024 * 1024, MaxPartitionFetchBytes = 1024 * 1024
        };
        var options = ConfigurationOptions.Parse(Settings.Get("PULSE_REDIS"));
        options.AbortOnConnectFail = false;
        options.AsyncTimeout = 500;
        _redis = ConnectionMultiplexer.Connect(options);
        _worker = Task.Run(() => Drain(_stop.Token));
    }

    private static async Task EnsureTopic(ClientConfig config)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig(config.ToDictionary())).Build();
        try
        {
            await admin.CreateTopicsAsync([new TopicSpecification
            {
                Name = Topic, NumPartitions = 6, ReplicationFactor = short.Parse(Settings.Get("PULSE_REPLICATION", "1")),
                Configs = new() { ["retention.ms"] = "21600000", ["retention.bytes"] = "536870912" }
            }], new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(12) });
        }
        catch (CreateTopicsException ex) when (ex.Results.All(x => x.Error.Code == ErrorCode.TopicAlreadyExists)) { }
    }

    // A bounded record keeps consumer memory independent of the caller's overall batch size.
    internal static IEnumerable<(string Key, byte[] Body)> Records(IReadOnlyList<Sample> batch)
    {
        using var buffer = new MemoryStream();
        string key = "";
        foreach (var row in batch)
        {
            byte[] next = JsonSerializer.SerializeToUtf8Bytes(row);
            if (next.Length + 2 > RecordLimit) throw new InvalidDataException("Oversize Kafka event");
            if (buffer.Length > 0 && (key != row.Project || buffer.Length + next.Length + 2 > RecordLimit))
            {
                buffer.WriteByte((byte)']');
                yield return (key, buffer.ToArray());
                buffer.SetLength(0);
            }
            key = row.Project;
            buffer.WriteByte(buffer.Length == 0 ? (byte)'[' : (byte)',');
            buffer.Write(next);
        }
        if (buffer.Length == 0) yield break;
        buffer.WriteByte((byte)']');
        yield return (key, buffer.ToArray());
    }

    public async Task WriteAsync(IReadOnlyList<Sample> batch)
    {
        foreach (var (key, body) in Records(batch))
            await _producer.ProduceAsync(Topic, new Message<string, byte[]> { Key = key, Value = body }, _stop.Token);
    }

    private async Task Drain(CancellationToken token)
    {
        int delay = 1;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var reader = new ConsumerBuilder<string, byte[]>(_reader).Build();
                reader.Subscribe(Topic);
                try
                {
                    var idle = Stopwatch.StartNew();
                    while (!token.IsCancellationRequested)
                    {
                        var first = reader.Consume(TimeSpan.FromMilliseconds(500));
                        if (first == null)
                        {
                            if (!_healthy || idle.ElapsedMilliseconds >= 15_000)
                            {
                                var assigned = reader.Assignment;
                                if (assigned.Count == 0) { _healthy = false; continue; }
                                reader.QueryWatermarkOffsets(assigned[0], TimeSpan.FromSeconds(3));
                                // An idle Kafka poll alone cannot tell whether queries and inserts can run.
                                await _retention.Cutoff("prod");
                                await _columns.Probe();
                                _healthy = true;
                                delay = 1;
                                idle.Restart();
                            }
                            continue;
                        }
                        var timer = Stopwatch.StartNew();
                        var records = new List<ConsumeResult<string, byte[]>> { first };
                        var size = first.Message.Value.Length;
                        while (size < 4 * 1024 * 1024 && records.Count < 256 && timer.ElapsedMilliseconds < 800)
                        {
                            var next = reader.Consume(TimeSpan.FromMilliseconds(100));
                            if (next != null)
                            {
                                size += next.Message.Value.Length;
                                records.Add(next);
                            }
                        }
                        var limits = new Dictionary<string, long>();
                        foreach (var project in records.Select(x => x.Message.Key).Distinct())
                            limits[project] = await _retention.Cutoff(project);
                        var events = records.SelectMany(x =>
                            (JsonSerializer.Deserialize<Sample[]>(x.Message.Value) ?? throw new InvalidDataException())
                                .Where(e => e.Ts >= limits[e.Project]));
                        // Keep out-of-order exports below ClickHouse's partitions-per-block limit.
                        foreach (var group in events.GroupBy(e => e.Ts / (64L * 86_400_000)))
                            await _columns.Insert(group);
                        // A crash between insert and commit replays this batch. FINAL hides it immediately.
                        reader.Commit(records.GroupBy(x => x.TopicPartition)
                            .Select(g => new TopicPartitionOffset(g.Key, g.Last().Offset + 1)));
                        _healthy = true;
                        idle.Restart();
                        delay = 1;
                    }
                }
                finally { reader.Close(); }
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                _healthy = false;
                Console.Error.WriteLine($"Cluster sink unavailable ({ex.GetType().Name}), retrying in {delay}s. Offsets preserved.");
                await Task.Delay(TimeSpan.FromSeconds(delay), token);
                delay = Math.Min(30, delay * 2);
            }
        }
    }

    private async Task<Filter> Visible(Filter f) =>
        f with { From = Math.Max(f.From, await _retention.Cutoff(f.Project)) };

    public async Task<List<Sample>> SearchAsync(Filter f) => await _columns.Search(await Visible(f));
    public async Task<List<Bucket>> AggregateAsync(Filter f, long stepMs) =>
        await _columns.Aggregate(await Visible(f), stepMs);

    public async Task<Usage> UsageAsync(string project)
    {
        long cutoff = await _retention.Cutoff(project);
        string key = $"pulse:v1:usage:{project}:{cutoff}";
        if (_redis.IsConnected)
        {
            try
            {
                var hit = await _redis.GetDatabase().StringGetAsync(key);
                if (hit.HasValue && JsonSerializer.Deserialize<Usage>(hit.ToString()) is { } usage) return usage;
            }
            catch (Exception ex) when (ex is RedisException or JsonException) { }
        }
        var result = await _columns.Usage(project, cutoff);
        if (_redis.IsConnected)
        {
            try { await _redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(result), TimeSpan.FromSeconds(15)); }
            catch (RedisException) { }
        }
        return result;
    }

    public Task TrimAsync(string project, long before) =>
        _retention.Advance(project, before, cutoff => _columns.Delete(project, cutoff));

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _worker; }
        catch (OperationCanceledException) { }
        finally
        {
            _producer.Dispose();
            _redis.Dispose();
            _columns.Dispose();
            _stop.Dispose();
        }
    }
}
