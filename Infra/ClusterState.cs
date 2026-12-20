using Npgsql;
using NpgsqlTypes;

namespace Pulse;

internal static class Settings
{
    public static string Get(string name, string? fallback = null) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } s ? s
        : fallback ?? throw new InvalidOperationException($"Missing {name}");

    public static string Sql(string name)
    {
        using var stream = typeof(ClusterState).Assembly.GetManifestResourceStream($"Infra.deploy.{name}.sql")
            ?? throw new InvalidOperationException("Missing embedded schema");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static NpgsqlConnection Open()
    {
        var connection = new NpgsqlConnection(Get("PULSE_POSTGRES"));
        connection.Open();
        return connection;
    }
}

/// <summary>Single-writer control state. Revisions detect overlapping deployments.</summary>
public sealed class ClusterState
{
    private long _revision;
    private readonly Lock _gate = new();

    public ClusterState()
    {
        using var db = Settings.Open();
        using var create = new NpgsqlCommand(Settings.Sql("control"), db);
        create.ExecuteNonQuery();
    }

    public string? Read()
    {
        lock (_gate)
        {
            using var db = Settings.Open();
            using var cmd = new NpgsqlCommand("SELECT revision, state::text FROM pulse_control WHERE singleton", db);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) { _revision = 0; return null; }
            _revision = r.GetInt64(0);
            return r.GetString(1);
        }
    }

    public void Save(string json)
    {
        lock (_gate)
        {
            using var db = Settings.Open();
            using var cmd = new NpgsqlCommand(_revision == 0
                ? "INSERT INTO pulse_control (state) VALUES ($1) ON CONFLICT DO NOTHING RETURNING revision"
                : """
                  UPDATE pulse_control SET state = $1, revision = revision + 1, saved_at = now()
                  WHERE singleton AND revision = $2 RETURNING revision
                  """, db);
            cmd.Parameters.Add(new() { Value = json, NpgsqlDbType = NpgsqlDbType.Jsonb });
            if (_revision > 0) cmd.Parameters.AddWithValue(_revision);
            _revision = cmd.ExecuteScalar() as long?
                ?? throw new InvalidOperationException("Control state changed concurrently. Stop the second writer and restart.");
        }
    }
}

internal sealed class Retention
{
    public async Task<long> Cutoff(string project)
    {
        await using var db = new NpgsqlConnection(Settings.Get("PULSE_POSTGRES"));
        await db.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT cutoff_ms FROM pulse_retention WHERE project = $1", db);
        cmd.Parameters.AddWithValue(project);
        return await cmd.ExecuteScalarAsync() as long? ?? 0;
    }

    public async Task Advance(string project, long before, Func<long, Task> clean)
    {
        // Commit the logical cutoff before touching the analytical database.
        // Late Kafka replays cannot restore previously expired events.
        await using var db = new NpgsqlConnection(Settings.Get("PULSE_POSTGRES"));
        await db.OpenAsync();
        await using var save = new NpgsqlCommand("""
            INSERT INTO pulse_retention (project, cutoff_ms) VALUES ($1, $2)
            ON CONFLICT (project) DO UPDATE SET cutoff_ms = greatest(pulse_retention.cutoff_ms, excluded.cutoff_ms)
            RETURNING cutoff_ms, cleaned_ms
            """, db);
        save.Parameters.AddWithValue(project);
        save.Parameters.AddWithValue(before);
        long cutoff;
        await using (var r = await save.ExecuteReaderAsync())
        {
            await r.ReadAsync();
            cutoff = r.GetInt64(0);
            if (cutoff - r.GetInt64(1) < TimeSpan.FromHours(6).TotalMilliseconds) return;
        }
        await clean(cutoff);
        await using var mark = new NpgsqlCommand("""
            UPDATE pulse_retention SET cleaned_ms = greatest(cleaned_ms, $2) WHERE project = $1
            """, db);
        mark.Parameters.AddWithValue(project);
        mark.Parameters.AddWithValue(cutoff);
        await mark.ExecuteNonQueryAsync();
    }
}
