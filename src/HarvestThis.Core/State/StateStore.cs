using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Targeting;
using Microsoft.Data.Sqlite;

namespace HarvestThis.Core.State;

public enum StateOpenStatus
{
    /// <summary>Opened an existing database.</summary>
    Ok,

    /// <summary>No database yet; a new one was created.</summary>
    Created,

    /// <summary>The database was unreadable (corrupt, or its key can't be unwrapped by this user); it was set aside as <c>.bad</c> and a new one created.</summary>
    Reset,

    /// <summary>Couldn't open or create the database at all; the app runs without persistence.</summary>
    Unavailable,
}

public sealed record StateOpenResult(StateStore? Store, StateOpenStatus Status, string? Error = null);

/// <summary>
/// Encrypted local state (storage decision in docs/ROADMAP.md): SQLite at
/// <c>%APPDATA%\harvest-this\state.db</c>. Sensitive fields (the persona, each activity entry) are
/// AES-256-GCM encrypted under a random data key, which is stored wrapped by
/// <see cref="IKeyProtector"/> (DPAPI on Windows). Only row ids, persona creation times and
/// activity timestamps are plain, for ordering and retention. Nothing here leaves the machine.
/// Thread-safe: one connection, guarded by a lock.
/// </summary>
public sealed class StateStore : IDisposable
{
    internal const int SchemaVersion = 1;
    public const int PersonasKept = 10;
    public static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(30);
    public const int MaxActivityRows = 20_000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }, // names, so reordering an enum can't corrupt old rows
    };

    private readonly SqliteConnection _connection;
    private readonly FieldCipher _cipher;
    private readonly Lock _lock = new();
    private bool _disposed;
    private int _appendsSincePrune;
    internal const int PruneEvery = 500;

    private StateStore(SqliteConnection connection, FieldCipher cipher)
    {
        _connection = connection;
        _cipher = cipher;
    }

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "harvest-this", "state.db");

    /// <summary>Opens or creates the database. Never throws: failures come back as a status.</summary>
    /// <remarks>
    /// Only real unreadability (a corrupt or non-SQLite file, a key this account can't unwrap, bad
    /// metadata) resets the database. Transient errors (locked, disk full, read-only, I/O) leave
    /// the file alone and return <see cref="StateOpenStatus.Unavailable"/> for this session.
    /// </remarks>
    public static StateOpenResult Open(string path, IKeyProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        var existed = File.Exists(path);
        try
        {
            return new StateOpenResult(OpenCore(path, protector), existed ? StateOpenStatus.Ok : StateOpenStatus.Created);
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // The data is lost either way; keep the file (one generation) for inspection and start fresh.
            try
            {
                SqliteConnection.ClearAllPools();
                File.Move(path, path + ".bad", overwrite: true);
                foreach (var suffix in new[] { "-journal", "-wal", "-shm" })
                {
                    File.Delete(path + suffix); // a stale journal must not be replayed into the new database
                }

                return new StateOpenResult(OpenCore(path, protector), StateOpenStatus.Reset, ex.Message);
            }
#pragma warning disable CA1031 // Startup must survive anything here (native load failures included).
            catch (Exception retry)
            {
                return new StateOpenResult(null, StateOpenStatus.Unavailable, retry.Message);
            }
        }
        catch (Exception ex)
        {
            return new StateOpenResult(null, StateOpenStatus.Unavailable, ex.Message);
        }
#pragma warning restore CA1031
    }

    private static bool IsUnreadable(Exception ex) => ex switch
    {
        SqliteException sql => sql.SqliteErrorCode is 11 or 26, // SQLITE_CORRUPT, SQLITE_NOTADB
        CryptographicException or InvalidDataException or JsonException => true,
        _ => false,
    };

    private static StateStore OpenCore(string path, IKeyProtector protector)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS personas (id TEXT PRIMARY KEY, created_at INTEGER NOT NULL, data BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS activity (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, data BLOB NOT NULL);
                CREATE INDEX IF NOT EXISTS activity_at ON activity (at);
                CREATE TABLE IF NOT EXISTS self_report (id INTEGER PRIMARY KEY CHECK (id = 1), data BLOB NOT NULL);
                CREATE TABLE IF NOT EXISTS ad_snapshots (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, data BLOB NOT NULL);
                """);

            var version = ReadMeta(connection, "schema_version");
            if (version is not null && version.Length != sizeof(int))
            {
                throw new InvalidDataException("state.db has a malformed schema version.");
            }

            if (version is not null && BitConverter.ToInt32(version) > SchemaVersion)
            {
                throw new InvalidDataException("state.db was written by a newer version of harvest-this.");
            }

            WriteMeta(connection, "schema_version", BitConverter.GetBytes(SchemaVersion));

            byte[] key;
            if (ReadMeta(connection, "data_key") is { } wrapped)
            {
                key = protector.Unprotect(wrapped);
                if (key.Length != FieldCipher.KeySize)
                {
                    CryptographicOperations.ZeroMemory(key);
                    throw new InvalidDataException("state.db has a malformed data key.");
                }
            }
            else if (HasRows(connection))
            {
                // Encrypted rows without their key: unreadable, not a fresh database.
                throw new InvalidDataException("state.db has data but no key.");
            }
            else
            {
                key = FieldCipher.NewKey();
                WriteMeta(connection, "data_key", protector.Protect(key));
            }

            try
            {
                return new StateStore(connection, new FieldCipher(key));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void SavePersona(Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        var json = JsonSerializer.Serialize(PersonaRecord.From(persona), Json);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var data = _cipher.Encrypt(json, PersonaContext(persona.Id)); // AesGcm isn't documented thread-safe
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO personas (id, created_at, data) VALUES ($id, $created, $data)
                ON CONFLICT (id) DO UPDATE SET created_at = excluded.created_at, data = excluded.data;
                DELETE FROM personas WHERE id NOT IN (SELECT id FROM personas ORDER BY created_at DESC LIMIT $keep);
                """;
            command.Parameters.AddWithValue("$id", persona.Id);
            command.Parameters.AddWithValue("$created", persona.CreatedAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$data", data);
            command.Parameters.AddWithValue("$keep", PersonasKept);
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Saved personas, newest first. Rows that fail to decrypt or parse are skipped.</summary>
    public IReadOnlyList<Persona> LoadPersonas()
    {
        var rows = new List<(string Id, string Json)>();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT id, data FROM personas ORDER BY created_at DESC";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                rows.Add((id, TryDecrypt((byte[])reader.GetValue(1), PersonaContext(id)) ?? string.Empty));
            }
        }

        var personas = new List<Persona>();
        foreach (var (id, json) in rows)
        {
            if (TryParse(json, j => JsonSerializer.Deserialize<PersonaRecord>(j, Json)?.ToPersona()) is { } persona && persona.Id == id)
            {
                personas.Add(persona);
            }
        }

        return personas;
    }

    public void AppendActivity(ActivityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var at = entry.At.ToUnixTimeMilliseconds();
        var json = JsonSerializer.Serialize(ActivityRecord.From(entry), Json);
        bool prune;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var data = _cipher.Encrypt(json, ActivityContext(at));
            using var command = _connection.CreateCommand();
            command.CommandText = "INSERT INTO activity (at, data) VALUES ($at, $data)";
            command.Parameters.AddWithValue("$at", at);
            command.Parameters.AddWithValue("$data", data);
            command.ExecuteNonQuery();
            prune = ++_appendsSincePrune >= PruneEvery;
        }

        if (prune)
        {
            PruneActivity(entry.At); // keep retention and the row cap during long sessions too
        }
    }

    /// <summary>The newest activity entries at or after <paramref name="since"/>, newest first.</summary>
    public IReadOnlyList<ActivityEntry> LoadActivity(DateTimeOffset since, int max)
    {
        var rows = new List<string>();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT at, data FROM activity WHERE at >= $since ORDER BY at DESC, id DESC LIMIT $max";
            command.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$max", max);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var at = reader.GetInt64(0);
                rows.Add(TryDecrypt((byte[])reader.GetValue(1), ActivityContext(at)) ?? string.Empty);
            }
        }

        var entries = new List<ActivityEntry>();
        foreach (var json in rows)
        {
            if (TryParse(json, j => JsonSerializer.Deserialize<ActivityRecord>(j, Json)?.ToEntry()) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>Deletes activity older than the retention window and beyond the row cap.</summary>
    public void PruneActivity(DateTimeOffset now)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = """
                DELETE FROM activity WHERE at < $cutoff;
                DELETE FROM activity WHERE id NOT IN (SELECT id FROM activity ORDER BY at DESC, id DESC LIMIT $max);
                """;
            command.Parameters.AddWithValue("$cutoff", (now - ActivityRetention).ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$max", MaxActivityRows);
            command.ExecuteNonQuery();
            _appendsSincePrune = 0;
        }
    }

    /// <summary>Saves what the user told the app about themselves; null deletes it.</summary>
    public void SaveSelfReport(SelfReport? report)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            if (report is null)
            {
                command.CommandText = "DELETE FROM self_report";
            }
            else
            {
                var json = JsonSerializer.Serialize(SelfReportRecord.From(report), Json);
                command.CommandText = "INSERT INTO self_report (id, data) VALUES (1, $data) ON CONFLICT (id) DO UPDATE SET data = excluded.data";
                command.Parameters.AddWithValue("$data", _cipher.Encrypt(json, "self_report.data:1"));
            }

            command.ExecuteNonQuery();
        }
    }

    public SelfReport? LoadSelfReport()
    {
        string? json;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT data FROM self_report WHERE id = 1";
            json = command.ExecuteScalar() is byte[] data ? TryDecrypt(data, "self_report.data:1") : null;
        }

        return json is null ? null : ParseSelfReport(json);
    }

    /// <summary>Decrypted self-report JSON to a sanitized report; older rows without newer fields still load.</summary>
    internal static SelfReport? ParseSelfReport(string json) =>
        TryParse(json, j => JsonSerializer.Deserialize<SelfReportRecord>(j, Json)?.ToSelfReport());

    /// <summary>
    /// Adds an imported ad profile, then prunes to what <see cref="AdProfileHistory.Keep"/> keeps
    /// as of the new import's time. Rows that no longer decrypt or parse are pruned too.
    /// </summary>
    public void AddAdSnapshot(AdProfileSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var at = snapshot.At.ToUnixTimeMilliseconds();
        var json = JsonSerializer.Serialize(AdSnapshotRecord.From(snapshot), Json);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var transaction = _connection.BeginTransaction();
            using (var insert = _connection.CreateCommand())
            {
                insert.CommandText = "INSERT INTO ad_snapshots (at, data) VALUES ($at, $data)";
                insert.Parameters.AddWithValue("$at", at);
                insert.Parameters.AddWithValue("$data", _cipher.Encrypt(json, AdSnapshotContext(at)));
                insert.ExecuteNonQuery();
            }

            var rows = ReadAdSnapshotRows();
            var kept = new HashSet<AdProfileSnapshot>(
                AdProfileHistory.Keep(rows.Select(r => r.Snapshot).OfType<AdProfileSnapshot>(), snapshot.At),
                ReferenceEqualityComparer.Instance);
            foreach (var (id, row) in rows)
            {
                if (row is null || !kept.Contains(row))
                {
                    using var delete = _connection.CreateCommand();
                    delete.CommandText = "DELETE FROM ad_snapshots WHERE id = $id";
                    delete.Parameters.AddWithValue("$id", id);
                    delete.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    /// <summary>Imported ad profiles, oldest first. Rows that fail to decrypt or parse are skipped.</summary>
    public IReadOnlyList<AdProfileSnapshot> LoadAdSnapshots()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return [.. ReadAdSnapshotRows().Select(r => r.Snapshot).OfType<AdProfileSnapshot>()];
        }
    }

    // Caller holds _lock. Null where a row fails to decrypt or parse.
    private List<(long Id, AdProfileSnapshot? Snapshot)> ReadAdSnapshotRows()
    {
        var rows = new List<(long Id, long At, byte[] Data)>();
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "SELECT id, at, data FROM ad_snapshots ORDER BY at, id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetInt64(0), reader.GetInt64(1), (byte[])reader.GetValue(2)));
            }
        }

        return [.. rows.Select(r => (r.Id, TryDecrypt(r.Data, AdSnapshotContext(r.At)) is { } json
            ? TryParse(json, j => JsonSerializer.Deserialize<AdSnapshotRecord>(j, Json)?.ToSnapshot())
            : null))];
    }

    /// <summary>Deletes every imported ad profile.</summary>
    public void DeleteAdSnapshots()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM ad_snapshots";
            command.ExecuteNonQuery();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection.Dispose();
            _cipher.Dispose();
        }
    }

    private string? TryDecrypt(byte[] data, string context)
    {
        try
        {
            return _cipher.Decrypt(data, context);
        }
        catch (CryptographicException)
        {
            return null; // tampered or misplaced row: skip it
        }
    }

    // A row that decrypts but doesn't parse (or holds out-of-range values) is skipped, never fatal.
    private static T? TryParse<T>(string json, Func<string, T?> parse)
        where T : class
    {
        if (json.Length == 0)
        {
            return null;
        }

        try
        {
            return parse(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string PersonaContext(string id) => "personas.data:" + id;

    private static string AdSnapshotContext(long at) => "ad_snapshots.data:" + at.ToString(CultureInfo.InvariantCulture);

    private static string ActivityContext(long at) => "activity.data:" + at.ToString(CultureInfo.InvariantCulture);

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool HasRows(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM personas) OR EXISTS (SELECT 1 FROM activity) OR EXISTS (SELECT 1 FROM self_report) OR EXISTS (SELECT 1 FROM ad_snapshots)";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    private static byte[]? ReadMeta(SqliteConnection connection, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as byte[];
    }

    private static void WriteMeta(SqliteConnection connection, string key, byte[] value)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    // Field names follow fauxx's SyntheticPersona (epoch-millisecond times, category names) so a
    // sync format could be added later.
    private sealed record PersonaRecord(
        string Id,
        string Archetype,
        string AgeRange,
        string Profession,
        string Region,
        IReadOnlyList<string> Interests,
        long CreatedAt,
        long ActiveUntil)
    {
        public static PersonaRecord From(Persona p) => new(
            p.Id, p.Archetype, p.AgeRange, p.Profession, p.Region,
            p.Interests.Select(i => i.DataName()).ToList(),
            p.CreatedAt.ToUnixTimeMilliseconds(), p.ActiveUntil.ToUnixTimeMilliseconds());

        public Persona? ToPersona()
        {
            var interests = (Interests ?? [])
                .Select(n => Categories.TryParseDataName(n, out var c) ? (Category?)c : null)
                .OfType<Category>()
                .ToList();
            return string.IsNullOrEmpty(Id) || interests.Count == 0
                ? null
                : new Persona(Id, Archetype ?? string.Empty, AgeRange ?? string.Empty, Profession ?? string.Empty, Region ?? string.Empty,
                    interests, DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt), DateTimeOffset.FromUnixTimeMilliseconds(ActiveUntil));
        }
    }

    private sealed record ActivityRecord(long At, int OffsetMinutes, string Source, NoiseKind Kind, string? Query, string Host, ExecutionOutcome Outcome)
    {
        public static ActivityRecord From(ActivityEntry e) => new(
            e.At.ToUnixTimeMilliseconds(), (int)e.At.Offset.TotalMinutes, e.Source, e.Kind, e.Query, e.Host, e.Outcome);

        public ActivityEntry ToEntry() => new(
            DateTimeOffset.FromUnixTimeMilliseconds(At).ToOffset(TimeSpan.FromMinutes(OffsetMinutes)), Source, Kind, Query, Host, Outcome);
    }

    private sealed record SelfReportRecord(string? AgeRange, string? Profession, string? Region, IReadOnlyList<string> Interests, string? Gender = null)
    {
        public static SelfReportRecord From(SelfReport r) => new(r.AgeRange, r.Profession, r.Region, [.. r.Interests.Select(c => c.DataName())], r.Gender);

        public SelfReport ToSelfReport() => new SelfReport(
            AgeRange, Profession, Region,
            [.. (Interests ?? []).Select(n => Categories.TryParseDataName(n, out var c) ? (Category?)c : null).OfType<Category>()],
            Gender).Sanitized();
    }

    private sealed record AdSnapshotRecord(long At, string Platform, IReadOnlyList<string> Labels, IReadOnlyList<string> Categories)
    {
        public static AdSnapshotRecord From(AdProfileSnapshot s) =>
            new(s.At.ToUnixTimeMilliseconds(), s.Platform, s.Labels, [.. s.Categories.Select(c => c.DataName())]);

        public AdProfileSnapshot? ToSnapshot() => Platform is null ? null : new AdProfileSnapshot(
            DateTimeOffset.FromUnixTimeMilliseconds(At),
            Platform,
            Labels ?? [],
            [.. (Categories ?? []).Select(n => Targeting.Categories.TryParseDataName(n, out var c) ? (Category?)c : null).OfType<Category>()]);
    }
}
