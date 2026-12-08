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

    [Fact]
    public void A_persona_switched_back_to_is_the_one_restored_after_a_restart()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        string firstId;
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
            rotation.Retired += p => store.SavePersona(p);
            rotation.Rotated += _ => store.SavePersona(rotation.Current);
            store.SavePersona(rotation.Current);
            firstId = rotation.Current.Id;
            var first = rotation.Current;

            time.Advance(TimeSpan.FromDays(1));
            rotation.RotateNow(); // a newer persona, created later
            time.Advance(TimeSpan.FromDays(1));
            rotation.SwitchTo(store.LoadPersonas().Single(p => p.Id == firstId));
            Assert.Equal(firstId, rotation.Current.Id);
        }

        time.Advance(TimeSpan.FromDays(5));
        using var reopened = StateStore.Open(DbPath, new FakeProtector()).Store!;
        var saved = reopened.LoadPersonas();
        Assert.Equal(2, saved.Count);
        var restored = new PersonaRotation(new PersonaGenerator(), time, new Random(2), PersonaRotation.LastActive(saved));
        Assert.Equal(firstId, restored.Current.Id);
    }

    [Fact]
    public void Switching_to_the_oldest_of_a_full_store_never_prunes_the_live_persona()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        using var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
        rotation.Retired += p => store.SavePersona(p);
        rotation.Rotated += _ => store.SavePersona(rotation.Current);
        store.SavePersona(rotation.Current);
        var oldest = rotation.Current;
        for (var i = 1; i < StateStore.PersonasKept; i++)
        {
            time.Advance(TimeSpan.FromHours(1));
            rotation.RotateNow();
        }

        Assert.Equal(StateStore.PersonasKept, store.LoadPersonas().Count);
        time.Advance(TimeSpan.FromHours(1));
        rotation.SwitchTo(store.LoadPersonas().Single(p => p.Id == oldest.Id));

        var saved = store.LoadPersonas();
        Assert.Equal(StateStore.PersonasKept, saved.Count);
        Assert.Equal(oldest.Id, PersonaRotation.LastActive(saved)!.Id);

        // A new persona after that pushes out the oldest-created one, which is no longer live.
        time.Advance(TimeSpan.FromHours(1));
        var fresh = rotation.RotateNow();
        saved = store.LoadPersonas();
        Assert.Equal(fresh.Id, PersonaRotation.LastActive(saved)!.Id);
        Assert.DoesNotContain(saved, p => p.Id == oldest.Id);
    }

    [Fact]
    public void Self_report_saved_before_gender_existed_still_loads()
    {
        var report = StateStore.ParseSelfReport("""{"ageRange":"AGE_35_44","profession":"TEACHER","region":"UK","interests":["PETS"]}""")!;
        Assert.Equal(("AGE_35_44", "TEACHER", "UK"), (report.AgeRange, report.Profession, report.Region));
        Assert.Equal([Category.Pets], report.Interests);
        Assert.Null(report.Gender);
    }

    [Fact]
    public void Self_report_and_ad_imports_round_trip_encrypted()
    {
        var at = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            Assert.Null(store.LoadSelfReport());
            store.SaveSelfReport(new SelfReport("AGE_35_44", "TEACHER", "UK", [Category.Pets, Category.Music], "FEMALE"));
            store.AddAdSnapshot(new AdProfileSnapshot(at.AddDays(1), "Meta", ["Fashion"], [Category.Fashion]));
            store.AddAdSnapshot(new AdProfileSnapshot(at, "Google", ["Video Games", "Astrology"], [Category.Gaming]));
        }

        var raw = File.ReadAllText(DbPath, System.Text.Encoding.Latin1);
        Assert.DoesNotContain("TEACHER", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("FEMALE", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Astrology", raw, StringComparison.Ordinal);

        var reopened = StateStore.Open(DbPath, new FakeProtector());
        Assert.Equal(StateOpenStatus.Ok, reopened.Status);
        using (var store = reopened.Store!)
        {
            var report = store.LoadSelfReport()!;
            Assert.Equal(("AGE_35_44", "TEACHER", "UK"), (report.AgeRange, report.Profession, report.Region));
            Assert.Equal([Category.Pets, Category.Music], report.Interests);
            Assert.Equal("FEMALE", report.Gender);
            var snapshots = store.LoadAdSnapshots();
            Assert.Equal(["Google", "Meta"], snapshots.Select(s => s.Platform)); // oldest first
            Assert.Equal(["Video Games", "Astrology"], snapshots[0].Labels);
            Assert.Equal([Category.Gaming], snapshots[0].Categories);
            Assert.Equal(at, snapshots[0].At);

            store.SaveSelfReport(null);
            store.DeleteAdSnapshots();
            Assert.Null(store.LoadSelfReport());
            Assert.Empty(store.LoadAdSnapshots());
        }
    }

    [Fact]
    public void Keeps_only_the_newest_ad_imports()
    {
        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var store = StateStore.Open(DbPath, new FakeProtector()).Store!;
        store.AddAdSnapshot(new AdProfileSnapshot(at, "Meta", ["Fashion"], [Category.Fashion]));
        for (var i = 0; i < AdProfileHistory.PerPlatform + 5; i++)
        {
            store.AddAdSnapshot(new AdProfileSnapshot(at.AddDays(i), "Google", ["Pets"], [Category.Pets]));
        }

        var kept = store.LoadAdSnapshots();
        Assert.Equal(AdProfileHistory.PerPlatform + 1, kept.Count); // pruned per platform: Meta's one stays
        Assert.Equal("Meta", kept[0].Platform);
        Assert.Equal(at.AddDays(5), kept[1].At);

        store.AddAdSnapshot(new AdProfileSnapshot(at.AddDays(400), "Google", ["Pets"], [Category.Pets]));
        Assert.Single(store.LoadAdSnapshots()); // everything older than the retention went
    }

    [Fact]
    public void A_self_report_without_its_key_is_not_mistaken_for_a_fresh_database()
    {
        using (var store = StateStore.Open(DbPath, new FakeProtector()).Store!)
        {
            store.SaveSelfReport(new SelfReport("AGE_25_34", null, null, []));
        }

        using (var connection = new SqliteConnection($"Data Source={DbPath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM meta WHERE key = 'data_key'";
            command.ExecuteNonQuery();
        }

        var result = StateStore.Open(DbPath, new FakeProtector());
        Assert.Equal(StateOpenStatus.Reset, result.Status);
        result.Store!.Dispose(); // Windows can't delete an open database in the test cleanup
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
