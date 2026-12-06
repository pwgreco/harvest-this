using System.Security.Cryptography;
using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;
using HarvestThis.Core.State;
using HarvestThis.Core.Targeting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.State;

public sealed class StateStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harvest-this-tests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "state.db");

    /// <summary>Stands in for DPAPI: a marker plus XOR, and a different "user" can't unwrap.</summary>
    private sealed class FakeProtector(byte user = 0x5a) : IKeyProtector
    {
        public byte[] Protect(byte[] data) => [user, .. data.Select(b => (byte)(b ^ user))];

        public byte[] Unprotect(byte[] data) => data.Length > 0 && data[0] == user
            ? data.Skip(1).Select(b => (byte)(b ^ user)).ToArray()
            : throw new CryptographicException("wrong user");
    }

    private static Persona MakePersona(string id, DateTimeOffset created) =>
        new(id, "tech_worker", "AGE_25_34", "ENGINEER", "US_WEST", [Category.Technology, Category.Gaming], created, created.AddDays(45));

    private static ActivityEntry Entry(DateTimeOffset at, string query) =>
        new(at, "search", NoiseKind.Search, query, "www.bing.com", ExecutionOutcome.Success);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Creates_then_reopens_with_personas_and_activity()
    {
        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(-5));
        var created = StateStore.Open(DbPath, new FakeProtector());
        Assert.Equal(StateOpenStatus.Created, created.Status);
        using (var store = created.Store!)
        {
            store.SavePersona(MakePersona("p1", now.AddDays(-10)));
            store.SavePersona(MakePersona("p2", now));
            store.AppendActivity(Entry(now.AddMinutes(-5), "trail running shoes"));
            store.AppendActivity(Entry(now, "mesh wifi"));
        }

        var reopened = StateStore.Open(DbPath, new FakeProtector());
        Assert.Equal(StateOpenStatus.Ok, reopened.Status);
        using var again = reopened.Store!;
        var personas = again.LoadPersonas();
        Assert.Equal(["p2", "p1"], personas.Select(p => p.Id));
        Assert.Equal(MakePersona("p2", now).Interests, personas[0].Interests);
        Assert.Equal(now.AddDays(45), personas[0].ActiveUntil);

        var activity = again.LoadActivity(now.AddDays(-1), 10);
        Assert.Equal(["mesh wifi", "trail running shoes"], activity.Select(a => a.Query));
        Assert.Equal(now, activity[0].At);
        Assert.Equal(now.Offset, activity[0].At.Offset);
    }

    [Fact]
    public void Sensitive_fields_are_not_stored_in_plain_text()
    {
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            store.SavePersona(MakePersona("p1", DateTimeOffset.UnixEpoch));
            store.AppendActivity(Entry(DateTimeOffset.UnixEpoch, "very distinctive decoy query"));
        }

        SqliteConnection.ClearAllPools();
        var bytes = File.ReadAllText(DbPath, System.Text.Encoding.Latin1);
        Assert.DoesNotContain("very distinctive decoy query", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain("ENGINEER", bytes, StringComparison.Ordinal);
        Assert.DoesNotContain("TECHNOLOGY", bytes, StringComparison.Ordinal);
    }

    [Fact]
    public void A_database_another_user_cannot_unwrap_is_set_aside()
    {
        using (var store = StateStore.Open(DbPath, new FakeProtector(0x11)).Store!)
        {
            store.SavePersona(MakePersona("p1", DateTimeOffset.UnixEpoch));
        }

        var result = StateStore.Open(DbPath, new FakeProtector(0x22));
        Assert.Equal(StateOpenStatus.Reset, result.Status);
        Assert.True(File.Exists(DbPath + ".bad"));
        using var store2 = result.Store!;
        Assert.Empty(store2.LoadPersonas());
    }

    [Fact]
    public void A_corrupt_file_is_set_aside_and_replaced()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(DbPath, "this is not a sqlite database at all, just junk text padding padding");
        var result = StateStore.Open(DbPath, new FakeProtector());
        Assert.Equal(StateOpenStatus.Reset, result.Status);
        result.Store!.Dispose();
    }

    [Fact]
    public void A_tampered_row_is_skipped_not_fatal()
    {
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            store.SavePersona(MakePersona("p1", DateTimeOffset.UnixEpoch));
            store.SavePersona(MakePersona("p2", DateTimeOffset.UnixEpoch.AddDays(1)));
        }

        // Swap p1's ciphertext into p2's row: the context (row id) no longer matches.
        using (var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE personas SET data = (SELECT data FROM personas WHERE id = 'p1') WHERE id = 'p2'";
            command.ExecuteNonQuery();
        }

        using var reopened = StateStore.Open(DbPath, new FakeProtector()).Store!;
        Assert.Equal(["p1"], reopened.LoadPersonas().Select(p => p.Id));
    }

    [Fact]
    public void Old_personas_and_activity_are_pruned()
    {
        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        using var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        for (var i = 0; i < StateStore.PersonasKept + 5; i++)
        {
            store.SavePersona(MakePersona("p" + i, now.AddDays(i)));
        }

        Assert.Equal(StateStore.PersonasKept, store.LoadPersonas().Count);
        Assert.Equal("p" + (StateStore.PersonasKept + 4), store.LoadPersonas()[0].Id);

        store.AppendActivity(Entry(now - StateStore.ActivityRetention - TimeSpan.FromHours(1), "old"));
        store.AppendActivity(Entry(now, "new"));
        store.PruneActivity(now);
        Assert.Equal(["new"], store.LoadActivity(DateTimeOffset.UnixEpoch, 100).Select(a => a.Query));
    }

    [Fact]
    public void Long_sessions_prune_as_they_go()
    {
        var now = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        using var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        store.AppendActivity(Entry(now - StateStore.ActivityRetention - TimeSpan.FromDays(1), "ancient"));
        for (var i = 0; i < StateStore.PruneEvery; i++)
        {
            store.AppendActivity(Entry(now.AddSeconds(i), "q" + i));
        }

        Assert.DoesNotContain(store.LoadActivity(DateTimeOffset.UnixEpoch, 10_000), e => e.Query == "ancient");
    }

    [Fact]
    public void Saving_the_same_persona_twice_updates_it()
    {
        using var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        var p = MakePersona("p1", DateTimeOffset.UnixEpoch);
        store.SavePersona(p);
        store.SavePersona(p with { Region = "UK" });
        Assert.Equal("UK", Assert.Single(store.LoadPersonas()).Region);
    }

    [Fact]
    public void Use_after_dispose_throws_object_disposed()
    {
        var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        store.Dispose();
        store.Dispose(); // idempotent
        Assert.Throws<ObjectDisposedException>(() => store.LoadPersonas());
    }

    [Fact]
    public void Field_cipher_round_trips_and_binds_context()
    {
        using var cipher = new FieldCipher(FieldCipher.NewKey());
        var data = cipher.Encrypt("hello", "ctx:1");
        Assert.Equal("hello", cipher.Decrypt(data, "ctx:1"));
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt(data, "ctx:2"));
        data[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => cipher.Decrypt(data, "ctx:1"));
        Assert.NotEqual(cipher.Encrypt("hello", "c"), cipher.Encrypt("hello", "c")); // fresh nonce
    }

    [Fact]
    public void Restored_persona_survives_a_restart_through_rotation()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        string firstId;
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
            store.SavePersona(rotation.Current);
            firstId = rotation.Current.Id;
        }

        time.Advance(TimeSpan.FromDays(5));
        using var reopened = StateStore.Open(DbPath, new FakeProtector()).Store!;
        var restored = new PersonaRotation(new PersonaGenerator(), time, new Random(2), reopened.LoadPersonas()[0]);
        Assert.Equal(firstId, restored.Current.Id);
    }
}

public class ActivityLogPersistenceTests
{
    [Fact]
    public void Restore_lists_entries_and_counts_only_today()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var log = new ActivityLog(time);
        var recorded = 0;
        log.Recorded += _ => recorded++;
        log.Restore(
        [
            new ActivityEntry(time.GetLocalNow().AddHours(-1), "search", NoiseKind.Search, "today", "h", ExecutionOutcome.Success),
            new ActivityEntry(time.GetLocalNow().AddDays(-1), "search", NoiseKind.Search, "yesterday", "h", ExecutionOutcome.Blocked),
        ]);

        Assert.Equal(["today", "yesterday"], log.Recent().Select(e => e.Query));
        Assert.Equal(new ActivityTotals(1, 0, 0, 0), log.Today());
        Assert.Equal(0, recorded);
    }

    [Fact]
    public void Record_raises_recorded_and_a_throwing_handler_is_contained()
    {
        var time = new FakeTimeProvider();
        var log = new ActivityLog(time);
        ActivityEntry? saved = null;
        log.Recorded += _ => throw new IOException("disk full");
        log.Recorded += e => saved = e;
        log.Record(new NoiseAction(NoiseKind.Search, new Uri("https://www.bing.com/search?q=x"), "search", "x"), ExecutionOutcome.Success);
        Assert.Equal("x", saved?.Query);
        Assert.Equal("www.bing.com", saved?.Host);
    }
}

public sealed class StateStoreFailureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "harvest-this-tests", Guid.NewGuid().ToString("N"));

    private string DbPath => Path.Combine(_dir, "state.db");

    private sealed class PlainProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) => data;

        public byte[] Unprotect(byte[] data) => data;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private void SetMeta(string key, byte[] value)
    {
        using var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE meta SET value = $v WHERE key = $k";
        command.Parameters.AddWithValue("$k", key);
        command.Parameters.AddWithValue("$v", value);
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData("schema_version", 2)]
    [InlineData("data_key", 7)]
    public void Malformed_metadata_resets_instead_of_throwing(string key, int length)
    {
        StateStore.Open(DbPath, new PlainProtector()).Store!.Dispose();
        SetMeta(key, new byte[length]);
        var result = StateStore.Open(DbPath, new PlainProtector());
        Assert.Equal(StateOpenStatus.Reset, result.Status);
        result.Store!.Dispose();
    }

    [Fact]
    public void Data_without_its_key_resets()
    {
        using (var store = StateStore.Open(DbPath, new PlainProtector()).Store!)
        {
            store.AppendActivity(new ActivityEntry(DateTimeOffset.UnixEpoch, "search", NoiseKind.Search, "q", "h", ExecutionOutcome.Success));
        }

        using (var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM meta WHERE key = 'data_key'";
            command.ExecuteNonQuery();
        }

        var result = StateStore.Open(DbPath, new PlainProtector());
        Assert.Equal(StateOpenStatus.Reset, result.Status);
        result.Store!.Dispose();
    }

    [Fact]
    public void A_protector_that_fails_unexpectedly_gives_unavailable_not_a_crash()
    {
        var result = StateStore.Open(DbPath, new ThrowingProtector());
        Assert.Equal(StateOpenStatus.Unavailable, result.Status);
        Assert.Null(result.Store);
    }

    [Fact]
    public void An_unopenable_path_is_unavailable_and_nothing_is_set_aside()
    {
        Directory.CreateDirectory(DbPath); // a directory where the file should be
        var result = StateStore.Open(DbPath, new PlainProtector());
        Assert.Equal(StateOpenStatus.Unavailable, result.Status);
        Assert.False(File.Exists(DbPath + ".bad"));
    }

    private sealed class ThrowingProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) => throw new PlatformNotSupportedException("no DPAPI");

        public byte[] Unprotect(byte[] data) => throw new PlatformNotSupportedException("no DPAPI");
    }
}
