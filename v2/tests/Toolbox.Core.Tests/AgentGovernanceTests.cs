using Toolbox.Core.Agents;
using Toolbox.Core.Data;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-501: chuyển ca từ v1 <c>AgentStoreTests</c> (AgentStore, ProposalStore, ActivityLog), <c>RunApprovalsTests</c> và
/// <c>RunApprovalsAskTests</c> sang SQLite. Ca v1 về file JSON hỏng không còn nghĩa (SQLite), thay bằng ca migration.
/// </summary>
public sealed class AgentGovernanceTests
{
    private static readonly Dictionary<string, string?> Args = new() { ["project"] = "/repo", ["task"] = "build" };

    // ---- AgentStore (v1 AgentStore_*) ----

    [Fact]
    public void AgentStore_chua_co_thi_rong()
    {
        using var db = new TestDb();
        Assert.Empty(new AgentStore(db.Conn).All());
        Assert.Null(new AgentStore(db.Conn).Find("khong-co"));
    }

    [Fact]
    public void AgentStore_them_roi_doc_lai_giu_du_lieu()
    {
        using var db = new TestDb();
        var store = new AgentStore(db.Conn);
        var dir = Path.Combine(Path.GetTempPath(), "du-an-a");
        var a = store.Add("Claude Code", dir, AgentMode.Auto);
        var loaded = new AgentStore(db.Conn).Find("claude code")!; // tên không phân biệt hoa thường
        Assert.Equal(a.Id, loaded.Id);
        Assert.Equal(AgentMode.Auto, loaded.Mode);
        Assert.False(loaded.IsGlobal);
        Assert.Equal(Path.GetFullPath(dir), loaded.ProjectPath);
        Assert.True(loaded.CanSee(dir));
        Assert.False(loaded.CanSee(Path.Combine(Path.GetTempPath(), "du-an-b")));
        Assert.True(DateTime.UtcNow - loaded.CreatedAt < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void AgentStore_thieu_ten_hoac_trung_ten_thi_nem_loi()
    {
        using var db = new TestDb();
        var store = new AgentStore(db.Conn);
        Assert.Throws<ArgumentException>(() => store.Add(" ", null));
        store.Add("codex", null);
        Assert.Throws<InvalidOperationException>(() => store.Add("Codex", null));
    }

    [Fact]
    public void AgentStore_agent_toan_may_thay_moi_du_an_va_mac_dinh_hoi()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("Toàn máy", null);
        Assert.True(a.IsGlobal);
        Assert.True(a.CanSee("/bat-ky"));
        Assert.Equal(AgentMode.Ask, a.Mode);
    }

    [Fact]
    public void AgentStore_doi_quyen_va_pham_vi_nguoi_doc_sau_thay_ngay()
    {
        using var db = new TestDb();
        var store = new AgentStore(db.Conn);
        var a = store.Add("cursor", null, AgentMode.Auto);
        Assert.True(store.SetMode(a.Id, AgentMode.Deny));
        Assert.True(store.SetScope(a.Id, "/repo"));
        var again = new AgentStore(db.Conn).Get(a.Id)!;
        Assert.Equal(AgentMode.Deny, again.Mode);
        Assert.Equal(Path.GetFullPath("/repo"), again.ProjectPath);
        Assert.True(store.SetScope(a.Id, null));
        Assert.True(store.Get(a.Id)!.IsGlobal);
        Assert.False(store.SetMode(999, AgentMode.Auto));
    }

    [Fact]
    public void AgentStore_touch_ghi_lan_cuoi_va_client_bo_qua_id_la()
    {
        using var db = new TestDb();
        var store = new AgentStore(db.Conn);
        var a = store.Add("claude", null);
        Assert.False(AgentPresence.IsConnected(a, DateTime.UtcNow));
        store.Touch(999);
        store.Touch(a.Id, "claude-code", "2.1.0");
        var seen = store.Get(a.Id)!;
        Assert.NotNull(seen.LastSeenAt);
        Assert.Equal("claude-code", seen.ClientName);
        Assert.Equal("2.1.0", seen.ClientVersion);
        Assert.True(AgentPresence.IsConnected(seen, DateTime.UtcNow));
        Assert.False(AgentPresence.IsConnected(seen, DateTime.UtcNow.AddMinutes(3)));
        store.Touch(a.Id); // không có clientInfo thì giữ tên cũ
        Assert.Equal("claude-code", store.Get(a.Id)!.ClientName);
    }

    [Fact]
    public void AgentStore_che_do_la_thi_hoi_none_cua_v1_la_cam()
    {
        Assert.Equal(AgentMode.Ask, AgentStore.ParseMode("xoa-sach"));
        Assert.Equal(AgentMode.Ask, AgentStore.ParseMode(null));
        Assert.Equal(AgentMode.Deny, AgentStore.ParseMode("none"));
        Assert.Equal(AgentMode.Auto, AgentStore.ParseMode(" AUTO "));
    }

    [Fact]
    public void Go_agent_giu_de_xuat_va_nhat_ky_voi_ten()
    {
        using var db = new TestDb();
        var store = new AgentStore(db.Conn);
        var a = store.Add("tam", null);
        var p = new ProposalStore(db.Conn).Add(a, ProposalKind.Install, "io.github.x/y");
        new ActivityLog(db.Conn).Append(a, "propose_install", "io.github.x/y", "pending");
        Assert.True(store.Remove(a.Id));
        var kept = new ProposalStore(db.Conn).Get(p.Id)!;
        Assert.Null(kept.AgentId);
        Assert.Equal("tam", kept.AgentName);
        Assert.Equal("tam", new ActivityLog(db.Conn).Read().Single().AgentName);
    }

    // ---- ProposalStore (v1 ProposalStore_*) ----

    [Fact]
    public void ProposalStore_them_de_xuat_cho_duyet_va_gop_trung()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null);
        var store = new ProposalStore(db.Conn);
        var first = store.Add(a, ProposalKind.Install, "io.github.brave/brave-search-mcp-server", "{\"version\":\"2.2.0\"}", "cần tìm web");
        var again = store.Add(a, ProposalKind.Install, "io.github.brave/brave-search-mcp-server", "{\"version\":\"2.2.0\"}", "lý do khác");
        Assert.Equal(first.Id, again.Id);
        var pending = Assert.Single(store.Pending());
        Assert.Equal("{\"version\":\"2.2.0\"}", pending.PayloadJson);
        Assert.Equal("cần tìm web", pending.Reason);
        Assert.Equal("claude", pending.AgentName);
    }

    [Fact]
    public void ProposalStore_khac_noi_dung_thi_khong_gop()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null);
        var store = new ProposalStore(db.Conn);
        store.Add(a, ProposalKind.Install, "x", "{\"version\":\"1\"}");
        store.Add(a, ProposalKind.Install, "x", "{\"version\":\"2\"}");
        store.Add(a, ProposalKind.Install, "x", "{\"version\":\"2\"}", projectDir: "/repo");
        Assert.Equal(3, store.Pending().Count);
    }

    [Fact]
    public void ProposalStore_dich_trong_thi_nem_loi()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null);
        Assert.Throws<ArgumentException>(() => new ProposalStore(db.Conn).Add(a, ProposalKind.Install, " "));
    }

    [Fact]
    public void ProposalStore_decide_chi_doi_mot_lan()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null);
        var store = new ProposalStore(db.Conn);
        var p = store.Add(a, ProposalKind.Install, "x");
        var done = store.Decide(p.Id, approve: true);
        Assert.Equal(ProposalStatus.Approved, done.Status);
        Assert.NotNull(done.DecidedAt);
        Assert.Empty(store.Pending());
        Assert.Throws<InvalidOperationException>(() => store.Decide(p.Id, approve: false));
        Assert.Throws<KeyNotFoundException>(() => store.Decide(12345, approve: true));
    }

    // ---- ActivityLog (v1 ActivityLog_*) ----

    [Fact]
    public void ActivityLog_ghi_roi_doc_moi_nhat_truoc()
    {
        using var db = new TestDb();
        var log = new ActivityLog(db.Conn);
        Assert.Empty(log.Read());
        var a = new AgentStore(db.Conn).Add("claude", "/repo");
        log.Append(a, "run_task", "lint fix", "applied");
        log.Append(a, "propose_install", "npm", "pending");
        var entries = log.Read();
        Assert.Equal(2, entries.Count);
        Assert.Equal("npm", entries[0].Target);
        Assert.Equal("lint fix", entries[1].Target);
        Assert.Equal(Path.GetFullPath("/repo"), entries[0].ProjectPath);
        Assert.True(DateTime.UtcNow - entries[0].At < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void ActivityLog_gioi_han_so_dong_doc_va_giu_toi_da()
    {
        using var db = new TestDb();
        var log = new ActivityLog(db.Conn);
        for (var i = 0; i < 5; i++) log.Append(null, "run_task", "t" + i, "applied");
        var entries = log.Read(max: 3);
        Assert.Equal(3, entries.Count);
        Assert.Equal("t4", entries[0].Target);

        Db.Exec(db.Conn, $"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {ActivityLog.MaxRows}) "
            + "INSERT INTO activity (at, action) SELECT '2026-01-01T00:00:00Z', 'cu' FROM n;");
        log.Append(null, "run_task", "moi", "applied");
        Assert.Equal((long)ActivityLog.MaxRows, Db.Scalar(db.Conn, "SELECT COUNT(*) FROM activity;"));
        Assert.Equal("moi", log.Read(1).Single().Target);
    }

    // ---- RunApprovals (v1 RunApprovalsTests) ----

    [Fact]
    public void Hoi_chua_duyet_tao_de_xuat_khong_trung_duyet_roi_chay_dung_mot_lan()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        var first = RunApprovals.Check(db.Conn, a, "run_task", Args);
        var again = RunApprovals.Check(db.Conn, a, "run_task", Args);
        Assert.NotNull(first);
        Assert.NotNull(again);
        var pending = Assert.Single(new ProposalStore(db.Conn).Pending());
        Assert.Equal(ProposalKind.Run, pending.Kind);
        Assert.Contains(pending.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), first);

        RunApprovals.Decide(db.Conn, pending.Id, approve: true);
        Assert.Null(RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.Equal(ProposalStatus.Used, new ProposalStore(db.Conn).Get(pending.Id)!.Status);
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", Args)); // duyệt đã dùng: phải xin lại
    }

    [Fact]
    public void Tham_so_khac_nhau_khong_dung_chung_duyet()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        RunApprovals.Check(db.Conn, a, "run_task", Args);
        RunApprovals.Decide(db.Conn, new ProposalStore(db.Conn).Pending().Single().Id, approve: true);
        var other = RunApprovals.Check(db.Conn, a, "run_task", new Dictionary<string, string?> { ["project"] = "/repo", ["task"] = "test" });
        Assert.NotNull(other);
        Assert.Equal(2L, Db.Scalar(db.Conn, "SELECT COUNT(*) FROM proposal;"));
    }

    [Fact]
    public void Print_bo_thu_tu_tham_so()
    {
        var a = new Dictionary<string, string?> { ["task"] = "build", ["project"] = "/r" };
        var b = new Dictionary<string, string?> { ["project"] = "/r", ["task"] = "build" };
        Assert.Equal(RunApprovals.Print("run_task", a), RunApprovals.Print("run_task", b));
        Assert.Equal("run_task {\"project\":\"/r\",\"task\":\"build\"}", RunApprovals.Print("run_task", a));
        Assert.Equal("stop {}", RunApprovals.Print("stop", null));
    }

    // ---- RunApprovals (v1 RunApprovalsAskTests) ----

    [Fact]
    public void Luon_cho_lenh_nay_lan_sau_chay_ngay_khong_tao_de_xuat_va_lenh_khac_van_hoi()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", Args));
        RunApprovals.Decide(db.Conn, new ProposalStore(db.Conn).Pending().Single().Id, approve: true, always: true);
        Assert.Null(RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.Null(RunApprovals.Check(db.Conn, a, "run_task", Args)); // không bị tiêu thụ
        Assert.Empty(new ProposalStore(db.Conn).Pending());
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", new Dictionary<string, string?> { ["task"] = "deploy" }));
        Assert.Single(new ProposalStore(db.Conn).Pending());
    }

    [Fact]
    public void Quen_lenh_da_cho_agent_phai_xin_lai()
    {
        using var db = new TestDb();
        var agents = new AgentStore(db.Conn);
        var a = agents.Add("claude", null, AgentMode.Ask);
        agents.AllowAlways(a.Id, RunApprovals.Print("run_task", Args));
        Assert.Null(RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.Equal(1, agents.ForgetAllowed(a.Id));
        Assert.Equal(0, agents.ForgetAllowed(a.Id));
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", Args));
    }

    [Fact]
    public void Luon_cho_giu_toi_da_100_lenh_moi_agent()
    {
        using var db = new TestDb();
        var agents = new AgentStore(db.Conn);
        var a = agents.Add("claude", null, AgentMode.Ask);
        for (var i = 0; i < AgentStore.MaxAllowedRuns + 5; i++) agents.AllowAlways(a.Id, "run_task " + i);
        var allowed = agents.AllowedRuns(a.Id);
        Assert.Equal(AgentStore.MaxAllowedRuns, allowed.Count);
        Assert.DoesNotContain("run_task 0", allowed);
        Assert.Contains("run_task " + (AgentStore.MaxAllowedRuns + 4), allowed);
    }

    [Fact]
    public void Tu_choi_agent_nhan_ly_do_mot_lan_roi_lan_sau_la_xin_moi()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        RunApprovals.Check(db.Conn, a, "run_task", Args);
        RunApprovals.Decide(db.Conn, new ProposalStore(db.Conn).Pending().Single().Id, approve: false);
        Assert.Equal(RunApprovals.RejectedMessage, RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.Empty(new ProposalStore(db.Conn).Pending()); // chưa hỏi dồn người dùng
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.Single(new ProposalStore(db.Conn).Pending());
    }

    [Fact]
    public void Decide_ghi_nhat_ky_va_duyet_mot_lan_thi_khong_nho()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        RunApprovals.Check(db.Conn, a, "run_task", Args);
        RunApprovals.Decide(db.Conn, new ProposalStore(db.Conn).Pending().Single().Id, approve: true);
        var entry = new ActivityLog(db.Conn).Read().Single();
        Assert.Equal("approve", entry.Action);
        Assert.Equal("claude", entry.AgentName);
        Assert.Empty(new AgentStore(db.Conn).AllowedRuns(a.Id));
        Assert.Null(RunApprovals.Check(db.Conn, a, "run_task", Args));
        Assert.NotNull(RunApprovals.Check(db.Conn, a, "run_task", Args));
    }

    [Fact]
    public void PendingCount_chi_dem_de_xuat_chay_dang_cho()
    {
        using var db = new TestDb();
        var a = new AgentStore(db.Conn).Add("claude", null, AgentMode.Ask);
        RunApprovals.Check(db.Conn, a, "run_task", Args);
        new ProposalStore(db.Conn).Add(a, ProposalKind.Install, "x");
        Assert.Equal(1, RunApprovals.PendingCount(new ProposalStore(db.Conn).Pending()));
    }

    // ---- Chế độ và phạm vi (v1 McpServer.AgentError) ----

    [Fact]
    public void Tu_dong_chay_ngay_cam_thi_tu_choi_va_khac_pham_vi_thi_tu_choi()
    {
        using var db = new TestDb();
        var agents = new AgentStore(db.Conn);
        var auto = agents.Add("auto", "/repo", AgentMode.Auto);
        var deny = agents.Add("deny", null, AgentMode.Deny);
        Assert.Null(RunApprovals.Check(db.Conn, auto, "run_task", Args, "/repo"));
        Assert.Equal(RunApprovals.ScopeMessage, RunApprovals.Check(db.Conn, auto, "run_task", Args, "/repo-khac"));
        Assert.Equal(RunApprovals.DeniedMessage, RunApprovals.Check(db.Conn, deny, "run_task", Args, "/repo"));
        Assert.Empty(new ProposalStore(db.Conn).Pending());
    }

    [Fact]
    public void Migration_004_dung_lai_bang_agent_tu_ban_cu()
    {
        using var db = new TestDb();
        Assert.Equal(1L, Db.Scalar(db.Conn, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'agent_allow_run';"));
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() =>
            Db.Exec(db.Conn, "INSERT INTO proposal (agent_name, kind, target, created_at) VALUES ('a', 'update_tool', 'x', 't');"));
    }
}
