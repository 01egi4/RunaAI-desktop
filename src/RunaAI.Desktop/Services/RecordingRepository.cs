using Microsoft.Data.Sqlite;

namespace RunaAI.Desktop.Services;

public sealed record RecordingRow(
    long Id,
    string Title,
    DateTimeOffset CreatedAt,
    long DurationMs,
    string? AudioPath,
    string Transcript,
    DateTimeOffset? TranscribedAt,
    string? EngineId);

public sealed class RecordingRepository
{
    private const int SchemaVersion = 2;
    private readonly string _connectionString;

    public RecordingRepository(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
        Migrate();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Migrate()
    {
        using var connection = Open();
        using var version = connection.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        var current = Convert.ToInt32(version.ExecuteScalar());
        if (current >= SchemaVersion) return;

        if (current < 1)
        {
            using var create = connection.CreateCommand();
            create.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS recordings (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    created_at INTEGER NOT NULL,
                    duration_ms INTEGER NOT NULL,
                    audio_path TEXT NULL,
                    transcript TEXT NOT NULL DEFAULT '',
                    transcribed_at INTEGER NULL
                );
                PRAGMA user_version = 1;
                """;
            create.ExecuteNonQuery();
        }

        if (current < 2)
        {
            using var addEngine = connection.CreateCommand();
            addEngine.CommandText = """
                ALTER TABLE recordings ADD COLUMN engine TEXT NULL;
                UPDATE recordings SET engine = 'whisper-lv-large' WHERE transcribed_at IS NOT NULL;
                PRAGMA user_version = 2;
                """;
            addEngine.ExecuteNonQuery();
        }
    }

    public List<RecordingRow> GetAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, created_at, duration_ms, audio_path, transcript, transcribed_at, engine
            FROM recordings ORDER BY created_at DESC
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<RecordingRow>();
        while (reader.Read())
        {
            rows.Add(new RecordingRow(
                reader.GetInt64(0),
                reader.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)),
                reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6)),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }
        return rows;
    }

    public RecordingRow Insert(string title, DateTimeOffset createdAt, long durationMs, string audioPath)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO recordings (title, created_at, duration_ms, audio_path)
            VALUES ($title, $created, $duration, $audio);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$created", createdAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$duration", durationMs);
        command.Parameters.AddWithValue("$audio", audioPath);
        var id = Convert.ToInt64(command.ExecuteScalar());
        return new RecordingRow(id, title, createdAt, durationMs, audioPath, "", null, null);
    }

    /// <summary>Saves a transcript. Pass a time and engine for a new transcription, or nulls to keep them (manual edits).</summary>
    public void UpdateTranscript(long id, string transcript, DateTimeOffset? transcribedAt, string? engineId = null)
    {
        Execute(
            """
            UPDATE recordings SET transcript = $text, transcribed_at = COALESCE($at, transcribed_at),
                engine = COALESCE($engine, engine) WHERE id = $id
            """,
            ("$id", id),
            ("$text", transcript),
            ("$at", transcribedAt?.ToUnixTimeMilliseconds()),
            ("$engine", engineId));
    }

    public void UpdateTitle(long id, string title) =>
        Execute("UPDATE recordings SET title = $title WHERE id = $id", ("$id", id), ("$title", title));

    public void ClearAudio(long id) =>
        Execute("UPDATE recordings SET audio_path = NULL WHERE id = $id", ("$id", id));

    public void Delete(long id) =>
        Execute("DELETE FROM recordings WHERE id = $id", ("$id", id));

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        command.ExecuteNonQuery();
    }
}
