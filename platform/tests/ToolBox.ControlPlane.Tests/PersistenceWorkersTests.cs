using System.Reflection;
using System.Text.RegularExpressions;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Persistence;
using ToolBox.ControlPlane.Security;
using ToolBox.ControlPlane.Workers;

namespace ToolBox.ControlPlane.Tests;

public class PersistenceWorkersTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    // ---- SQLite ----

    [Fact]
    public void Connection_uses_WAL_busy_timeout_and_foreign_keys()
    {
        using var c = _env.Db.Open();
        Assert.Equal("wal", Scalar(c, "PRAGMA journal_mode"));
        Assert.Equal("5000", Scalar(c, "PRAGMA busy_timeout"));
        Assert.Equal("1", Scalar(c, "PRAGMA foreign_keys"));
    }

    [Fact]
    public void Schema_has_g1_tables_and_current_version()
    {
        using var c = _env.Db.Open();
        foreach (var t in new[] { "workers", "enrollment_tokens", "enrollments", "executions", "execution_events", "audit", "schema_version" })
            Assert.Equal("1", Scalar(c, $"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='{t}'"));
        Assert.Equal(SqliteDatabase.SchemaVersion.ToString(), Scalar(c, "SELECT version FROM schema_version"));
    }

    private static string Scalar(Microsoft.Data.Sqlite.SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar())!;
    }

    [Fact]
    public void AuditStore_exposes_no_update_or_delete()
    {
        var methods = typeof(AuditStore).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
        var bad = new Regex("update|delete|remove|clear|truncate|drop|set|edit|modify|purge", RegexOptions.IgnoreCase);
        Assert.DoesNotContain(methods, m => bad.IsMatch(m.Name));
        Assert.Contains(methods, m => m.Name == "Append");
    }

    [Fact]
    public void Audit_is_append_only_and_listed_newest_first()
    {
        _env.Audit.Append("p", "k", "a1", "t1");
        _env.Audit.Append("p", "k", "a2", "t2", "{\"x\":1}");
        var l = _env.Audit.List();
        Assert.Equal(new[] { "a2", "a1" }, l.Select(x => x.Action).ToArray());
        Assert.Equal("{\"x\":1}", l[0].DetailJson);
    }

    // ---- credential ----

    [Fact]
    public void Secrets_are_43_char_base64url_and_unique()
    {
        var a = Hashing.NewSecret();
        Assert.Equal(43, a.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", a);
        Assert.NotEqual(a, Hashing.NewSecret());
        Assert.Equal(8, Hashing.Short(Hashing.Sha256Hex(a)).Length);
    }

    [Fact]
    public void Credential_is_stored_hashed_and_lookup_works_including_revoked()
    {
        var w = _env.RegisterWorker("w1", "my-credential");
        using (var c = _env.Db.Open())
        {
            var stored = Scalar(c, "SELECT credential_hash FROM workers WHERE id='w1'");
            Assert.NotEqual("my-credential", stored);
            Assert.Equal(Hashing.Sha256Hex("my-credential"), stored);
        }
        Assert.Equal("w1", _env.Workers.FindByCredential("my-credential")!.Id);
        Assert.Null(_env.Workers.FindByCredential("wrong"));
        Assert.Null(_env.Workers.FindByCredential(""));
        Assert.True(_env.Workers.Revoke("w1"));
        Assert.False(_env.Workers.Revoke("w1"));
        Assert.Equal(WorkerStatus.Revoked, _env.Workers.FindByCredential("my-credential")!.Status);
        Assert.NotNull(_env.Workers.Get("w1")!.RevokedAt);
    }

    [Fact]
    public void Capabilities_round_trip_and_touch_updates_last_seen_and_pid()
    {
        var w = _env.RegisterWorker("w1");
        Assert.True(WorkerStore.Provides(w.CapabilitiesJson, "probe.identity", 1));
        Assert.False(WorkerStore.Provides(w.CapabilitiesJson, "probe.identity", 2));
        Assert.False(WorkerStore.Provides(null, "probe.identity", 1));
        _env.Workers.TouchSeen("w1", 777);
        _env.Workers.TouchSeen("w1");
        var got = _env.Workers.Get("w1")!;
        Assert.Equal(777, got.LastPid);
        Assert.Equal(_env.Clock.UnixMs, got.LastSeenAt);
    }

    // ---- enrollment ----

    [Fact]
    public void Token_is_hashed_limited_by_uses_and_expiry()
    {
        var (token, _) = _env.Enrollments.CreateToken("local-user", 15, 2);
        using (var c = _env.Db.Open())
            Assert.NotEqual(token, Scalar(c, "SELECT token_hash FROM enrollment_tokens"));
        Assert.True(_env.Enrollments.TryConsumeToken(token));
        Assert.True(_env.Enrollments.TryConsumeToken(token));
        Assert.False(_env.Enrollments.TryConsumeToken(token));
        Assert.False(_env.Enrollments.TryConsumeToken("unknown"));
        Assert.False(_env.Enrollments.TryConsumeToken(""));

        var (t2, _) = _env.Enrollments.CreateToken("local-user", 1, 5);
        _env.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(_env.Enrollments.TryConsumeToken(t2));
    }

    [Fact]
    public void Token_consumption_is_atomic_under_parallel_use()
    {
        var (token, _) = _env.Enrollments.CreateToken("local-user", 15, 3);
        var ok = 0;
        Parallel.For(0, 20, _ => { if (_env.Enrollments.TryConsumeToken(token)) Interlocked.Increment(ref ok); });
        Assert.Equal(3, ok);
    }

    private static NewEnrollment NE() => new("host", "HOST", "Interactive", "windows", "x86_64", "0.1.0");

    [Fact]
    public void Enrollment_flow_approve_claim_once_and_poll_secret()
    {
        var (id, secret) = _env.Enrollments.Create(NE());
        Assert.Equal("pending", _env.Enrollments.Get(id)!.Status);
        Assert.True(_env.Enrollments.VerifyPollSecret(id, secret));
        Assert.False(_env.Enrollments.VerifyPollSecret(id, "bad"));
        Assert.False(_env.Enrollments.VerifyPollSecret("missing", secret));

        Assert.False(_env.Enrollments.TryClaim(id, "w1")); // chưa approve
        Assert.True(_env.Enrollments.Decide(id, true, "local-user"));
        Assert.False(_env.Enrollments.Decide(id, false, "local-user")); // đã quyết định
        Assert.True(_env.Enrollments.TryClaim(id, "w1"));
        Assert.False(_env.Enrollments.TryClaim(id, "w2")); // chỉ một lần
        var e = _env.Enrollments.Get(id)!;
        Assert.Equal("claimed", e.Status);
        Assert.Equal("w1", e.WorkerId);
    }

    [Fact]
    public void Parallel_claim_has_one_winner()
    {
        var (id, _) = _env.Enrollments.Create(NE());
        _env.Enrollments.Decide(id, true, "local-user");
        var wins = 0;
        Parallel.For(0, 10, i => { if (_env.Enrollments.TryClaim(id, "w" + i)) Interlocked.Increment(ref wins); });
        Assert.Equal(1, wins);
    }

    [Fact]
    public void Rejected_or_expired_enrollment_cannot_be_claimed_or_approved()
    {
        var (rej, _) = _env.Enrollments.Create(NE());
        Assert.True(_env.Enrollments.Decide(rej, false, "local-user"));
        Assert.False(_env.Enrollments.TryClaim(rej, "w"));

        var (old, _) = _env.Enrollments.Create(NE());
        _env.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.False(_env.Enrollments.Decide(old, true, "local-user"));
        Assert.Equal(1, _env.Enrollments.ExpireOld());
        Assert.Equal("expired", _env.Enrollments.Get(old)!.Status);
        Assert.Single(_env.Enrollments.List("expired"));
    }

    // ---- principals ----

    [Fact]
    public void Principals_created_once_keys_hashed_and_authenticate_by_kind()
    {
        var store = new PrincipalStore(_env.Options);
        var keys = File.ReadAllLines(store.DevKeysPath).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(PrincipalKind.Human, store.Authenticate(keys["local-user"])!.Kind);
        Assert.Equal(PrincipalKind.Agent, store.Authenticate(keys["local-agent"])!.Kind);
        Assert.Equal("local-agent", store.Authenticate(keys["local-agent"])!.Name);
        Assert.Null(store.Authenticate("wrong"));
        Assert.Null(store.Authenticate(null));
        Assert.Null(store.Authenticate(""));
        Assert.DoesNotContain(keys["local-user"], File.ReadAllText(store.PrincipalsPath));

        var again = new PrincipalStore(_env.Options); // nạp lại, không tạo key mới
        Assert.NotNull(again.Authenticate(keys["local-user"]));
        Assert.Equal(keys["local-user"], File.ReadAllLines(store.DevKeysPath).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1])["local-user"]);
    }

    // ---- WorkerSessions ----

    [Fact]
    public void New_session_replaces_and_closes_the_old_one()
    {
        var sessions = new WorkerSessions();
        var s1 = new WorkerSession("w1", 1);
        var s2 = new WorkerSession("w1", 2);
        Assert.Null(sessions.Register(s1));
        Assert.True(sessions.TryGet("w1", out var got) && ReferenceEquals(got, s1));
        Assert.Same(s1, sessions.Register(s2));
        Assert.True(s1.IsClosed);
        Assert.True(s1.Aborted.IsCancellationRequested);
        Assert.True(sessions.TryGet("w1", out got) && ReferenceEquals(got, s2));

        Assert.False(sessions.Remove(s1)); // session cũ không gỡ nhầm session mới
        Assert.True(sessions.IsOnline("w1"));
        Assert.True(sessions.Remove(s2));
        Assert.False(sessions.TryGet("w1", out _));
        Assert.False(sessions.Remove("w1"));
    }

    [Fact]
    public void Remove_by_worker_id_closes_the_session()
    {
        var sessions = new WorkerSessions();
        var s = new WorkerSession("w1", 1);
        sessions.Register(s);
        Assert.Equal(new[] { "w1" }, sessions.OnlineWorkerIds.ToArray());
        Assert.True(sessions.Remove("w1"));
        Assert.True(s.IsClosed);
        Assert.Empty(sessions.OnlineWorkerIds);
    }

    [Fact]
    public async Task SendAsync_stamps_header_and_sequence_and_close_rejects()
    {
        var s = new WorkerSession("w1", 1);
        Assert.True(await s.SendAsync(new ControlMessage { HelloAck = new HelloAck { Accepted = true } }));
        Assert.True(await s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "j" } }));
        Assert.True(s.Reader.TryRead(out var m1));
        Assert.True(s.Reader.TryRead(out var m2));
        Assert.Equal(1u, m1!.ProtocolMajor);
        Assert.Equal(1ul, m1.Sequence);
        Assert.Equal(2ul, m2!.Sequence);
        Assert.False(string.IsNullOrEmpty(m1.MessageId));
        Assert.NotEqual(m1.MessageId, m2.MessageId);
        Assert.True(m1.SentAtUnixMs > 0);

        await s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "last" } });
        s.Close();
        Assert.False(await s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "x" } }));
        Assert.True(s.Reader.TryRead(out var last)); // hàng đợi còn lại vẫn xả được
        Assert.Equal("last", last!.Cancel.JobId);
        Assert.False(await s.Reader.WaitToReadAsync());
    }

    [Fact]
    public async Task Channel_is_bounded_at_1024_and_blocked_send_is_released_by_read_or_close()
    {
        var s = new WorkerSession("w1", 1);
        for (var i = 0; i < WorkerSession.ChannelCapacity; i++)
            Assert.True(await s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "j" } }));
        Assert.Equal(1024, WorkerSession.ChannelCapacity);

        var blocked = s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "blocked" } }).AsTask();
        await Task.Delay(150);
        Assert.False(blocked.IsCompleted);
        Assert.True(s.Reader.TryRead(out _));
        Assert.True(await blocked.WaitAsync(TimeSpan.FromSeconds(5)));

        var blocked2 = s.SendAsync(new ControlMessage { Cancel = new CancelJob { JobId = "blocked2" } }).AsTask();
        await Task.Delay(150);
        Assert.False(blocked2.IsCompleted);
        s.Close();
        Assert.False(await blocked2.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
