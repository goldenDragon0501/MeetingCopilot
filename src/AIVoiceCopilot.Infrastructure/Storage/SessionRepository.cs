using AIVoiceCopilot.Core.Transcript;
using Microsoft.Data.Sqlite;

namespace AIVoiceCopilot.Infrastructure.Storage;

public sealed record StoredSession(long Id, DateTimeOffset StartedAt, string? Topic, int SegmentCount);

/// <summary>
/// Optional local persistence (off by default). Stores transcript text and revealed responses only; raw audio is
/// never stored. Sessions can be deleted individually or all at once.
/// </summary>
public sealed class SessionRepository : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SessionRepository(string? path = null)
    {
        path ??= Path.Combine(SettingsStore.Folder, "sessions.db");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Execute("""
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS sessions(
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                started_at TEXT NOT NULL,
                topic TEXT);
            CREATE TABLE IF NOT EXISTS segments(
                session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                segment_id INTEGER NOT NULL,
                speaker INTEGER NOT NULL,
                text TEXT NOT NULL,
                start_ms INTEGER NOT NULL,
                wall_clock TEXT NOT NULL,
                PRIMARY KEY(session_id, segment_id));
            CREATE TABLE IF NOT EXISTS responses(
                session_id INTEGER NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                created_at TEXT NOT NULL,
                question TEXT NOT NULL,
                answer TEXT NOT NULL,
                follow_up_1 TEXT,
                follow_up_2 TEXT,
                model TEXT);
            """);
    }

    public async Task<long> StartSessionAsync(string? topic)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT INTO sessions(started_at, topic) VALUES($t, $topic); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$topic", (object?)topic ?? DBNull.Value);
            return (long)(await cmd.ExecuteScalarAsync())!;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Upsert so that user edits replace the stored text; duplicate inserts are impossible by key.</summary>
    public async Task SaveSegmentAsync(long sessionId, TranscriptSegment s)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO segments(session_id, segment_id, speaker, text, start_ms, wall_clock)
                VALUES($s, $id, $sp, $text, $start, $wall)
                ON CONFLICT(session_id, segment_id) DO UPDATE SET text = excluded.text;
                """;
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$id", s.Id);
            cmd.Parameters.AddWithValue("$sp", (int)s.Speaker);
            cmd.Parameters.AddWithValue("$text", s.Text);
            cmd.Parameters.AddWithValue("$start", (long)s.Start.TotalMilliseconds);
            cmd.Parameters.AddWithValue("$wall", s.WallClock.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }
        finally { _gate.Release(); }
    }

    public async Task SaveResponseAsync(long sessionId, string question, string answer, IReadOnlyList<string> followUps, string? model)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                INSERT INTO responses(session_id, created_at, question, answer, follow_up_1, follow_up_2, model)
                VALUES($s, $t, $q, $a, $f1, $f2, $m);
                """;
            cmd.Parameters.AddWithValue("$s", sessionId);
            cmd.Parameters.AddWithValue("$t", DateTimeOffset.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$q", question);
            cmd.Parameters.AddWithValue("$a", answer);
            cmd.Parameters.AddWithValue("$f1", followUps.Count > 0 ? followUps[0] : DBNull.Value);
            cmd.Parameters.AddWithValue("$f2", followUps.Count > 1 ? followUps[1] : DBNull.Value);
            cmd.Parameters.AddWithValue("$m", (object?)model ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<StoredSession>> ListSessionsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.started_at, s.topic, (SELECT COUNT(*) FROM segments g WHERE g.session_id = s.id)
                FROM sessions s ORDER BY s.id DESC;
                """;
            var list = new List<StoredSession>();
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                list.Add(new StoredSession(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3)));
            return list;
        }
        finally { _gate.Release(); }
    }

    public async Task<int> CountSegmentsAsync(long sessionId)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM segments WHERE session_id = $s;";
            cmd.Parameters.AddWithValue("$s", sessionId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteSessionAsync(long sessionId)
    {
        await _gate.WaitAsync();
        try
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id = $s;";
            cmd.Parameters.AddWithValue("$s", sessionId);
            await cmd.ExecuteNonQueryAsync();
        }
        finally { _gate.Release(); }
    }

    public async Task DeleteAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Execute("DELETE FROM responses; DELETE FROM segments; DELETE FROM sessions; VACUUM;");
        }
        finally { _gate.Release(); }
    }

    private void Execute(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        _db.Dispose();
        _gate.Dispose();
    }
}
