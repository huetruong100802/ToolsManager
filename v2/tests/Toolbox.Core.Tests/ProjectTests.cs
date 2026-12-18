using System.Text.Json;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Install;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Tests;

/// <summary>T-401: <c>project.toml</c> (R-31), tin dự án (R-33), "Cài đủ" (R-32, J4) trên hai thư mục dữ liệu như hai máy.</summary>
public sealed class ProjectTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tbx-proj-").FullName;
    private string Project => Path.Combine(_dir, "repo");

    public ProjectTests() => Directory.CreateDirectory(Project);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---------------- project.toml ----------------

    private const string Sample = """
        # Công cụ agent của dự án — sửa tay được
        schema = 1
        bundles = ["web"]   # bộ dùng chung
        clients = ["codex"]

        [[mcp]]
        name = "io.github.a/one"   # giữ chú thích
        version = "1.0.0"
        env = ["A_HOST"]

        [[skill]]
        source = "github:vercel-labs/agent-skills"
        name = "web-design-guidelines"

        """;

    [Fact]
    public void Doc_project_toml_va_khong_sua_thi_ghi_y_nguyen()
    {
        var f = ProjectFile.Parse(Sample);
        Assert.Equal(Sample, f.ToString());
        Assert.Equal(1, f.Schema);
        Assert.Equal(["web"], f.Bundles);
        Assert.Equal(["codex"], f.Clients);
        Assert.Equal("io.github.a/one", f.Mcp.Single().Name);
        Assert.Equal("1.0.0", f.Mcp.Single().Version);
        Assert.Equal(["A_HOST"], f.Mcp.Single().Env);
        Assert.Equal(new ProjectSkill("github:vercel-labs/agent-skills", "web-design-guidelines"), f.Skills.Single());
    }

    [Fact]
    public void Sua_project_toml_giu_chu_thich()
    {
        var f = ProjectFile.Parse(Sample);
        f.AddBundle("web");
        f.AddBundle("api");
        f.AddClients(["codex", "cursor"]);
        f.PutMcp(new ProjectMcp("io.github.a/one", "1.1.0", ["A_HOST"]));
        f.PutMcp(new ProjectMcp("io.github.b/two", null, []));
        var text = f.ToString();

        Assert.Contains("# Công cụ agent của dự án — sửa tay được", text);
        Assert.Contains("# bộ dùng chung", text);
        Assert.Contains("name = \"io.github.a/one\"   # giữ chú thích", text);
        var back = ProjectFile.Parse(text);
        Assert.Equal(["web", "api"], back.Bundles);
        Assert.Equal(["codex", "cursor"], back.Clients);
        Assert.Equal("1.1.0", back.Mcp[0].Version);
        Assert.Equal("io.github.b/two", back.Mcp[1].Name);
        Assert.Single(back.Skills);

        Assert.True(back.RemoveMcp("io.github.a/one"));
        Assert.False(back.RemoveMcp("khong-co"));
        Assert.Equal(["io.github.b/two"], ProjectFile.Parse(back.ToString()).Mcp.Select(m => m.Name));
    }

    [Fact]
    public void Project_toml_tu_choi_gia_tri_bi_mat_va_schema_moi_hon()
    {
        var f = ProjectFile.Parse("schema = 1\n");
        Assert.Throws<ArgumentException>(() => f.PutMcp(new ProjectMcp("x", null, ["TOKEN=abc"])));
        Assert.Throws<InvalidDataException>(() => ProjectFile.Parse("schema = 2\n"));
        Assert.Throws<InvalidDataException>(() => ProjectFile.Parse("schema = [\n"));
    }

    // ---------------- bản mới, đúng bản lock (R-17, ADR-016 bước 1–2) ----------------

    [Theory]
    [InlineData("1.2.10", "1.2.9", 1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("v2.0", "1.9.9", 1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.0+build", "1.0.0", 0)]
    public void So_ban_kieu_semver(string a, string b, int expected)
    {
        Assert.Equal(expected, VersionOrder.Compare(a, b));
        Assert.Equal(-expected, VersionOrder.Compare(b, a));
    }

    [Fact]
    public async Task Cap_nhat_ghi_lai_client_va_lock_roi_may_khac_cai_dung_ban_lock()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a"));
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.autorfp.ai" });
        Assert.Equal("1.0.0", ProjectLock.Read(Project).Single().Version);

        // Registry có bản 1.1.0: máy A thấy, xem khác biệt, cập nhật.
        a.Publish(Autorfp110);
        using (var conn = a.Open())
        {
            var item = new InstalledStore(conn).Find("mcp", Autorfp)!;
            Assert.Equal("1.1.0", Updates.LatestFor(conn, item));
            var u = Updates.Plan(conn, item);
            Assert.Null(u.Error);
            Assert.Empty(u.MissingValues); // api_host đã lưu
            Assert.Contains(u.Changes, c => c.StartsWith("URL:", StringComparison.Ordinal));
            var applied = await Updates.ApplyAsync(conn, a.Lifecycle(conn), u, ct: ct);
            Assert.Equal([Project], applied.ProjectsTouched);
            Assert.Equal("1.1.0", new InstalledStore(conn).Find("mcp", Autorfp)!.Version);
            Assert.Null(Updates.LatestFor(conn, new InstalledStore(conn).Find("mcp", Autorfp)!));
        }
        Assert.Contains("https://api.autorfp.ai/mcp/v2", File.ReadAllText(Path.Combine(Project, ".cursor", "mcp.json")));
        Assert.Equal("1.1.0", ProjectLock.Read(Project).Single().Version);
        Assert.Equal("1.1.0", ProjectFile.Load(Project)!.Mcp.Single().Version);

        // Máy B: catalog còn bản 1.0.0; repo ghi 1.1.0 → Cài đủ lấy đúng 1.1.0 từ registry, không đổi file của repo.
        var b = new Machine(Path.Combine(_dir, "b")) { Registry = new() { [(Autorfp, "1.1.0")] = Autorfp110 } };
        b.Env["api_host"] = "api.us.autorfp.ai";
        var lockText = File.ReadAllText(ProjectLock.PathOf(Project));
        using (var conn = b.Open())
        {
            var sync = b.Sync(conn);
            var need = sync.Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Install, need.State);
            Assert.Contains("tải đúng bản 1.1.0", need.Detail);
            new ProjectStore(conn).SetTrusted(Project, true);
            var r = await sync.InstallAllAsync(Project, check: false, ct: ct);
            Assert.True(r.Single().Ok, r.Single().Message);
            Assert.Equal("1.1.0", new InstalledStore(conn).Find("mcp", Autorfp)!.Version);
            Assert.True(sync.Inspect(Project).Complete);
        }
        Assert.Contains("https://api.us.autorfp.ai/mcp/v2", File.ReadAllText(Path.Combine(Project, ".cursor", "mcp.json")));
        Assert.Equal(lockText, File.ReadAllText(ProjectLock.PathOf(Project)));

        // Registry không có bản repo ghi: báo rõ, không cài bản khác.
        var c = new Machine(Path.Combine(_dir, "c")) { Registry = [] };
        c.Env["api_host"] = "api.autorfp.ai";
        using (var conn = c.Open())
        {
            new ProjectStore(conn).SetTrusted(Project, true);
            var r = await c.Sync(conn).InstallAllAsync(Project, check: false, ct: ct);
            Assert.False(r.Single().Ok);
            Assert.Contains("Registry không có bản 1.1.0", r.Single().Message);
            Assert.Null(new InstalledStore(conn).Find("mcp", Autorfp));
        }
    }

    [Fact]
    public async Task Repo_doi_ban_sau_git_pull_thi_cai_du_chuyen_rieng_du_an()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a")) { Registry = new() { [(Autorfp, "1.1.0")] = Autorfp110 } };
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.autorfp.ai" });
        // git pull: người khác đã lên 1.1.0 và commit lock.
        void Pull() => ProjectLock.Put(Project, ProjectLock.Read(Project).Single() with { Version = "1.1.0" });
        Pull();
        using (var conn = a.Open())
        {
            new ProjectStore(conn).SetTrusted(Project, true);
            var sync = a.Sync(conn);
            var need = sync.Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Version, need.State);
            Assert.False(need.Shared);
            Assert.True(need.AutoInstallable);
            var r = await sync.InstallAllAsync(Project, check: false, ct: ct);
            Assert.True(r.Single().Ok, r.Single().Message);
            Assert.Equal("1.1.0", new InstalledStore(conn).Find("mcp", Autorfp)!.Version);
            Assert.True(sync.Inspect(Project).Complete);

            // Cùng dòng cũng nối cho cả máy (Codex, phạm vi người dùng). Repo lùi về 1.0.0: Cài đủ tách riêng dự án sang 1.0.0,
            // máy này giữ 1.1.0 (ADR-016 D2), hai dòng cùng tên.
            var item = new InstalledStore(conn).Find("mcp", Autorfp)!;
            var setup = new McpSetup(conn, a.Adapters);
            var (spec, _) = setup.ResolveInstalled(item, k => null);
            Assert.True((await setup.ConnectOneAsync(new Connections(conn), item.Id, "codex", ClientScope.User, spec!, ct)).Ok);
            a.Registry[(Autorfp, "1.0.0")] = FakeHttp.Fixture("serverjson", "remote-url-variables.json");
            ProjectLock.Put(Project, ProjectLock.Read(Project).Single() with { Version = "1.0.0" });
            need = sync.Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Version, need.State);
            Assert.Equal(["máy này"], need.SharedWith);
            Assert.True(need.AutoInstallable);
            Assert.Contains("máy này vẫn giữ 1.1.0", need.Detail);
            var moved = await sync.InstallAllAsync(Project, check: false, ct: ct);
            Assert.True(moved.Single().Ok, moved.Single().Message);
            Assert.Contains("máy này vẫn dùng 1.1.0", moved.Single().Message);
            Assert.Equal("1.0.0", Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!.Version);
            Assert.Equal("1.1.0", Places.At(conn, "mcp", Autorfp, ClientScope.User)!.Version);
            Assert.Equal(2, new InstalledStore(conn).FindAll("mcp", Autorfp).Count);
            Assert.Contains("/mcp/v2", File.ReadAllText(Path.Combine(_dir, "a", "codex", "config.toml")));
            Assert.DoesNotContain("/mcp/v2", File.ReadAllText(Path.Combine(Project, ".cursor", "mcp.json")));
            Assert.True(sync.Inspect(Project).Complete);
            Assert.Equal("1.0.0", ProjectLock.Read(Project).Single().Version); // Cài đủ không ghi file của repo
            Assert.Contains("Claude Code mở dự án thì dùng bản của dự án", Places.PrecedenceNote(Places.Of(conn, "mcp", Autorfp)));
        }
    }

    [Fact]
    public async Task Hai_du_an_hai_ban_trung_ban_thi_dung_chung_va_cai_cho_may_dung_lai_gia_tri()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a")) { Registry = new() { [(Autorfp, "1.1.0")] = Autorfp110 } };
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.eu.autorfp.ai" });
        var web = Directory.CreateDirectory(Path.Combine(_dir, "web")).FullName;
        using var conn = a.Open();
        var store = new ProjectStore(conn);

        // Dự án thứ hai ghi cùng bản 1.0.0: nối dùng chung dòng đã có, không thêm dòng.
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectFile.PathOf(web))!);
        File.Copy(ProjectFile.PathOf(Project), ProjectFile.PathOf(web));
        File.Copy(ProjectLock.PathOf(Project), ProjectLock.PathOf(web));
        store.SetTrusted(web, true);
        var sync = a.Sync(conn);
        var need = sync.Inspect(web).Needs.Single();
        Assert.Equal(NeedState.Connect, need.State);
        Assert.Contains("dùng chung", need.Detail);
        Assert.True((await sync.InstallAllAsync(web, check: false, ct: ct)).Single().Ok);
        Assert.Single(new InstalledStore(conn).FindAll("mcp", Autorfp));
        Assert.Equal(2, Places.Of(conn, "mcp", Autorfp).Count);

        // Rồi repo web lên 1.1.0: chỉ web đổi, dự án kia giữ 1.0.0.
        ProjectLock.Put(web, ProjectLock.Read(web).Single() with { Version = "1.1.0" });
        Assert.True((await sync.InstallAllAsync(web, check: false, ct: ct)).Single().Ok);
        Assert.Equal("1.1.0", Places.At(conn, "mcp", Autorfp, ClientScope.Project(web))!.Version);
        Assert.Equal("1.0.0", Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!.Version);
        Assert.Contains("api.eu.autorfp.ai/mcp/v2", File.ReadAllText(Path.Combine(web, ".cursor", "mcp.json"))); // giá trị đi theo khi tách

        // Cài thêm cho cả máy: không cần nhập lại api_host (lấy từ nơi khác); cài lại cho cùng nơi thì bị chặn.
        var setup = new McpSetup(conn, a.Adapters);
        var (plan, _) = McpSetup.Prepare(Autorfp, McpSetup.FindServer(conn, Autorfp)!.Value);
        var r = await setup.InstallAsync(plan!, new Dictionary<string, string>(), ["codex"], ClientScope.User, check: false, ct: ct);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(3, new InstalledStore(conn).FindAll("mcp", Autorfp).Count);
        var again = await setup.InstallAsync(plan!, new Dictionary<string, string>(), ["codex"], ClientScope.User, check: false, ct: ct);
        Assert.Equal("already-installed", again.Code);
        Assert.Contains("máy này", again.Error);

        // Máy này đổi sang 1.1.0 mà web đã có 1.1.0 cùng cách cài, cùng giá trị: gộp vào dòng của web (như kho chung của pnpm), xoá dòng cũ.
        var user = Places.At(conn, "mcp", Autorfp, ClientScope.User)!;
        var webRow = Places.At(conn, "mcp", Autorfp, ClientScope.Project(web))!;
        var u = Updates.Plan(conn, user, JsonDocument.Parse(Autorfp110).RootElement.Clone());
        await Updates.MovePlaceAsync(a.Lifecycle(conn), u, ClientScope.User, ct: ct);
        Assert.Equal(webRow.Id, Places.At(conn, "mcp", Autorfp, ClientScope.User)!.Id);
        Assert.Null(new InstalledStore(conn).Get(user.Id));
        Assert.Equal(2, new InstalledStore(conn).FindAll("mcp", Autorfp).Count);
        Assert.Contains("api.eu.autorfp.ai/mcp/v2", File.ReadAllText(Path.Combine(_dir, "a", "codex", "config.toml")));

        // Gỡ khỏi máy này: web vẫn giữ dòng đó.
        var notes = await a.Lifecycle(conn).RemovePlaceAsync(webRow.Id, ClientScope.User, ct);
        Assert.Contains("web vẫn dùng bản 1.1.0", notes.Single());
        Assert.Null(Places.At(conn, "mcp", Autorfp, ClientScope.User));
        Assert.Equal(webRow.Id, Places.At(conn, "mcp", Autorfp, ClientScope.Project(web))!.Id);
        Assert.DoesNotContain("autorfp", File.ReadAllText(Path.Combine(_dir, "a", "codex", "config.toml")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Danh_sach_ban_tu_registry_moi_nhat_truoc()
    {
        using var http = new HttpClient(new FakeHttp(_ => FakeHttp.Fixture("registry", "versions-brave.json"))) { BaseAddress = new Uri("https://registry.test/") };
        var list = await new RegistryClient(http).ListVersionsAsync(Brave, TestContext.Current.CancellationToken);
        Assert.Equal(["2.2.0", "2.1.5", "2.1.3"], list.Select(v => v.Version));
        Assert.True(list[0].IsLatest);
        Assert.False(list[1].IsLatest);
        Assert.Equal("active", list[1].Status);
        Assert.Equal("2.1.5", list[1].Server.GetProperty("version").GetString());
    }

    private static string AutorfpAt(string version, string path) => FakeHttp.Fixture("serverjson", "remote-url-variables.json")
        .Replace("\"version\": \"1.0.0\"", $"\"version\": \"{version}\"").Replace("{api_host}/mcp", "{api_host}/mcp/" + path);

    private static void Declare(string dir, string name, string version)
    {
        var file = ProjectFile.Load(dir)!;
        file.PutMcp(file.Mcp.Single(m => m.Name == name) with { Version = version });
        file.Save(dir);
    }

    [Fact]
    public async Task Khoang_ban_trong_project_toml_giai_theo_registry_va_giu_toan_tu()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a"));
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.eu.autorfp.ai" });
        Declare(Project, Autorfp, "^1.0.0");

        // Lock 1.0.0 còn hợp ^1.0.0: đủ, như --frozen-lockfile.
        using (var conn = a.Open())
        {
            var need = a.Sync(conn).Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Ok, need.State);
            Assert.Equal("1.0.0", need.Version);
        }

        // Máy B không có lock cho mục này: giải ^1.0.0 theo danh sách bản của registry → 1.4.0 (không lấy 2.0.0, không lấy bản thử).
        ProjectLock.Remove(Project, "mcp", Autorfp);
        var b = new Machine(Path.Combine(_dir, "b"))
        {
            Registry = new()
            {
                [(Autorfp, "1.0.0")] = AutorfpAt("1.0.0", "v1"), [(Autorfp, "1.4.0")] = AutorfpAt("1.4.0", "v14"),
                [(Autorfp, "1.5.0-rc.1")] = AutorfpAt("1.5.0-rc.1", "rc"), [(Autorfp, "2.0.0")] = AutorfpAt("2.0.0", "v2"),
            },
        };
        b.Env["api_host"] = "api.us.autorfp.ai";
        using (var conn = b.Open())
        {
            new ProjectStore(conn).SetTrusted(Project, true);
            var sync = b.Sync(conn);
            var need = sync.Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Install, need.State);
            Assert.Equal("^1.0.0", need.Wanted);
            var r = await sync.InstallAllAsync(Project, check: false, ct: ct);
            Assert.True(r.Single().Ok, r.Single().Message);
            Assert.Equal("1.4.0", Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!.Version);
            Assert.Contains("/mcp/v14", File.ReadAllText(Path.Combine(Project, ".cursor", "mcp.json")));
            Assert.Equal("^1.0.0", ProjectFile.Load(Project)!.Mcp.Single().Version); // Cài đủ không sửa file của repo

            // Lên 2.0.0 cho riêng dự án (như pnpm up --latest): project.toml giữ toán tử, đổi gốc.
            var item = Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!;
            var (server, reason) = await VersionAdmin.TargetAsync(conn, item, ClientScope.Project(Project), latest: false, (n, _) => Task.FromResult(b.ListVersions(n)), ct);
            Assert.Null(reason);
            Assert.Equal("1.4.0", server!.Value.GetProperty("version").GetString()); // đã là bản cao nhất trong khoảng
            var u = Updates.Plan(conn, item, JsonDocument.Parse(b.Registry[(Autorfp, "2.0.0")]).RootElement.Clone());
            await Updates.MovePlaceAsync(b.Lifecycle(conn), u, ClientScope.Project(Project), ct: ct);
            Assert.Equal("^2.0.0", ProjectFile.Load(Project)!.Mcp.Single().Version);
            Assert.Equal("2.0.0", ProjectLock.Read(Project).Single(e => e.Name == Autorfp).Version);
        }
    }

    [Fact]
    public async Task Outdated_cap_nhat_moi_noi_ban_ghim_theo_bo_va_don_kho()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a"));
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.eu.autorfp.ai" });
        var web = Directory.CreateDirectory(Path.Combine(_dir, "web")).FullName;
        using var conn = a.Open();
        var setup = new McpSetup(conn, a.Adapters);
        var (plan, _) = McpSetup.Prepare(Autorfp, McpSetup.FindServer(conn, Autorfp)!.Value);
        Assert.True((await setup.InstallAsync(plan!, new Dictionary<string, string>(), ["codex"], ClientScope.User, check: false, ct: ct)).Ok);

        // Bộ "team" ghim dòng của dự án; web khai bundle:team thì lấy đúng bản bộ ghim.
        var bundles = new BundleStore(conn);
        var team = bundles.Create("team");
        bundles.Add(team, Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectFile.PathOf(web))!);
        File.Copy(ProjectFile.PathOf(Project), ProjectFile.PathOf(web));
        Declare(web, Autorfp, "bundle:team");
        var need = a.Sync(conn).Inspect(web).Needs.Single();
        Assert.Equal("1.0.0", need.Version);
        Assert.Contains("Theo bộ \"team\"", need.Detail);

        // Catalog có 1.1.0: outdated liệt kê từng nơi.
        a.Publish(Autorfp110);
        var rows = VersionAdmin.Outdated(conn);
        Assert.Equal(2, rows.Count(r => r.IsOutdated));
        Assert.All(rows, r => Assert.Equal("1.1.0", r.Latest));
        Assert.Contains(rows, r => r.Place == "máy này");

        // Dự án ghim đúng bản: không tự vượt, trừ khi chọn bản mới nhất.
        var projectRow = Places.At(conn, "mcp", Autorfp, ClientScope.Project(Project))!;
        var (none, why) = await VersionAdmin.TargetAsync(conn, projectRow, ClientScope.Project(Project), false, null, ct);
        Assert.Null(none);
        Assert.Contains("ghim đúng bản 1.0.0", why);
        Assert.NotNull((await VersionAdmin.TargetAsync(conn, projectRow, ClientScope.Project(Project), true, null, ct)).Server);

        // Mọi nơi: cả hai dòng lên 1.1.0, mỗi dòng giữ giá trị biến của mình; dự án ghi lock.
        var (problems, projects, updated) = await VersionAdmin.UpdateEverywhereAsync(conn, a.Lifecycle(conn), Autorfp, ct: ct);
        Assert.Empty(problems);
        Assert.Equal(2, updated);
        Assert.Contains(Project, projects);
        Assert.DoesNotContain(VersionAdmin.Outdated(conn), r => r.IsOutdated);
        Assert.Equal("1.1.0", ProjectLock.Read(Project).Single().Version);
        // Bộ cập nhật thì dự án khai bundle:team vẫn theo bộ (không thành bản chính xác).
        Updates.RecordVersion(web, Updates.Plan(conn, projectRow, McpSetup.FindServer(conn, Autorfp)).Plan!);
        Assert.Equal("bundle:team", ProjectFile.Load(web)!.Mcp.Single().Version);
        Assert.Equal("1.1.0", a.Sync(conn).Inspect(web).Needs.Single().Version);

        // Dọn kho: dòng không nối ở đâu, không trong bộ, không trong lock nào → gỡ; dòng trong bộ hay đang nối thì giữ.
        var installed = new InstalledStore(conn);
        var orphan = installed.Add("mcp", Autorfp, "0.9.0", null, null, null);
        var lockedOrphan = installed.Add("mcp", Autorfp, "1.1.0", null, null, null); // trùng bản trong lock của dự án đã biết
        new ProjectStore(conn).Touch(Project);
        Assert.Equal([orphan], VersionAdmin.Unused(conn).Select(i => i.Id));
        var dry = await VersionAdmin.PruneAsync(conn, a.Lifecycle(conn), dryRun: true, ct);
        Assert.Single(dry.Removed);
        Assert.NotNull(installed.Get(orphan));
        await VersionAdmin.PruneAsync(conn, a.Lifecycle(conn), ct: ct);
        Assert.Null(installed.Get(orphan));
        Assert.NotNull(installed.Get(lockedOrphan));
        Assert.Equal(2, Places.Of(conn, "mcp", Autorfp).Count);
    }

    [Fact]
    public async Task Kiem_va_cap_nhat_skill_theo_nguon_nhu_npx_skills()
    {
        var ct = TestContext.Current.CancellationToken;
        var a = new Machine(Path.Combine(_dir, "a"));
        var src = Directory.CreateDirectory(Path.Combine(_dir, "src", "demo-skill")).FullName;
        File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: demo-skill\ndescription: Thử.\n---\n\n# Bản 1\n");
        SkillInstaller.Install(src, "demo-skill", ["codex"], ClientScope.Project(Project), Path.Combine(_dir, "src"), "local");
        var installed = Path.Combine(Project, ".agents", "skills", "demo-skill", "SKILL.md");
        using var conn = a.Open();
        var sync = a.Sync(conn);
        Assert.Equal(SkillUpdateState.UpToDate, (await sync.CheckSkillsAsync(Project, ct)).Single().State);

        // Nguồn đổi: có bản mới; kiểm không sửa gì trên đĩa.
        File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: demo-skill\ndescription: Thử.\n---\n\n# Bản 2\n");
        var check = (await sync.CheckSkillsAsync(Project, ct)).Single();
        Assert.Equal(SkillUpdateState.HasUpdate, check.State);
        Assert.Contains("Bản 1", File.ReadAllText(installed));
        var lockBefore = File.ReadAllText(Path.Combine(Project, "skills-lock.json"));

        var r = await sync.UpdateSkillAsync(Project, "demo-skill", ct);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("Bản 2", File.ReadAllText(installed));
        Assert.NotEqual(lockBefore, File.ReadAllText(Path.Combine(Project, "skills-lock.json")));
        Assert.Equal(SkillUpdateState.UpToDate, (await sync.CheckSkillsAsync(Project, ct)).Single().State);

        // Sửa tay bản trong dự án: báo, không ghi đè (như npx skills update bỏ qua skill đã sửa).
        File.AppendAllText(installed, "ghi chú riêng\n");
        File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: demo-skill\ndescription: Thử.\n---\n\n# Bản 3\n");
        Assert.Equal(SkillUpdateState.Modified, (await sync.CheckSkillsAsync(Project, ct)).Single().State);
        Assert.False((await sync.UpdateSkillAsync(Project, "demo-skill", ct)).Ok);
        Assert.Contains("ghi chú riêng", File.ReadAllText(installed));
    }

    // ---------------- J4: hai máy ----------------

    /// <summary>Một "máy": thư mục dữ liệu, catalog fixture, Codex + Cursor ghi vào thư mục riêng của máy đó.</summary>
    private sealed class Machine
    {
        public readonly ToolboxPaths Paths;
        public readonly Dictionary<string, IClientAdapter> Adapters;
        public readonly Dictionary<string, string> Env = [];

        public Machine(string root)
        {
            Paths = new ToolboxPaths(Path.Combine(root, "data"));
            Directory.CreateDirectory(Paths.DataDir);
            Directory.CreateDirectory(Path.Combine(root, "codex"));
            Adapters = new()
            {
                ["codex"] = new CodexClient(Paths.Backups, () => Path.Combine(root, "codex", "config.toml"), () => null),
                ["cursor"] = new JsonFileClient("cursor", "Cursor", () => Path.Combine(root, "cursor", "mcp.json"), ".cursor/mcp.json", "mcpServers",
                    JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Paths.Backups),
            };
            using var conn = Open();
            var store = new CatalogStore(conn);
            store.SaveSource(new CatalogSource(RegistrySync.OfficialSourceId, SourceKind.Registry, RegistryClient.OfficialBaseUrl, DateTimeOffset.UtcNow, null));
            foreach (var f in new[] { "remote-url-variables", "npm-secret-env" })
            {
                var json = FakeHttp.Fixture("serverjson", f + ".json");
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                store.Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, r.GetProperty("name").GetString()!,
                    r.GetProperty("version").GetString(), null, r.GetProperty("description").GetString(), json, DateTimeOffset.UtcNow));
            }
        }

        public Microsoft.Data.Sqlite.SqliteConnection Open() => Schema.OpenAndMigrate(Paths.Database);

        /// <summary>Registry giả cho "đúng bản lock": (tên, bản) → server.json. Null thì không tải được bản khác catalog.</summary>
        public Dictionary<(string, string), string>? Registry;

        public ProjectSync Sync(Microsoft.Data.Sqlite.SqliteConnection conn) => new(conn, Adapters, k => Env.GetValueOrDefault(k),
            Registry is null ? null : (n, v, _) => Task.FromResult<JsonElement?>(Registry.TryGetValue((n, v), out var j) ? JsonDocument.Parse(j).RootElement.Clone() : null),
            Paths, Registry is null ? null : (n, _) => Task.FromResult(ListVersions(n)));

        /// <summary>Danh sách bản giả từ <see cref="Registry"/> (như <c>/versions</c>), bản cao nhất là <c>isLatest</c>.</summary>
        public IReadOnlyList<ServerVersion> ListVersions(string name)
        {
            var all = Registry!.Where(kv => kv.Key.Item1 == name).OrderByDescending(kv => kv.Key.Item2, Comparer<string>.Create(VersionOrder.Compare)).ToList();
            return all.Select((kv, i) => new ServerVersion(kv.Key.Item2, JsonDocument.Parse(kv.Value).RootElement.Clone(), i == 0, "active", null)).ToList();
        }

        public Lifecycle Lifecycle(Microsoft.Data.Sqlite.SqliteConnection conn) =>
            new(new InstalledStore(conn), new Connections(conn), null, Adapters, Paths);

        /// <summary>Catalog nhận bản mới của <paramref name="name"/> (như đồng bộ registry).</summary>
        public void Publish(string json)
        {
            using var conn = Open();
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            new CatalogStore(conn).Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, r.GetProperty("name").GetString()!,
                r.GetProperty("version").GetString(), null, r.GetProperty("description").GetString(), json, DateTimeOffset.UtcNow));
        }
    }

    /// <summary>AutoRFP bản 1.1.0 giả: đổi đường dẫn URL để thấy khác biệt khi cập nhật.</summary>
    private static string Autorfp110 => FakeHttp.Fixture("serverjson", "remote-url-variables.json")
        .Replace("\"version\": \"1.0.0\"", "\"version\": \"1.1.0\"").Replace("{api_host}/mcp", "{api_host}/mcp/v2");

    private const string Autorfp = "ai.autorfp/mcp";
    private const string Brave = "io.github.brave/brave-search-mcp-server";

    private static async Task InstallOnA(Machine a, string project, string name, Dictionary<string, string> values)
    {
        using var conn = a.Open();
        var setup = new McpSetup(conn, a.Adapters);
        var (plan, err) = McpSetup.Prepare(name, McpSetup.FindServer(conn, name)!.Value);
        Assert.True(plan is not null, err?.Error);
        var r = await setup.InstallAsync(plan, values, ["codex", "cursor"], ClientScope.Project(project), check: false, ct: TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error + string.Join(";", r.Clients.Select(c => c.Error)));
    }

    [Fact]
    public async Task J4_may_thu_hai_tin_du_an_roi_cai_du_khong_doi_file_cua_repo()
    {
        var a = new Machine(Path.Combine(_dir, "a"));
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.eu.autorfp.ai" });
        if (RuntimeProbe.Probe(Runtime.Node, readVersion: false).Found)
            await InstallOnA(a, Project, Brave, new() { ["BRAVE_API_KEY"] = "bi-mat-may-a" });

        // Máy A ghi project.toml và lock; không bí mật nào vào file của repo.
        var toml = File.ReadAllText(ProjectFile.PathOf(Project));
        var lockText = File.ReadAllText(ProjectLock.PathOf(Project));
        var file = ProjectFile.Parse(toml);
        Assert.Contains(Autorfp, file.Mcp.Select(m => m.Name));
        Assert.Equal(["api_host"], file.Mcp.First(m => m.Name == Autorfp).Env);
        Assert.Equal(["codex", "cursor"], file.Clients);
        Assert.DoesNotContain("bi-mat-may-a", toml + lockText);
        Assert.DoesNotContain("api.eu.autorfp.ai", toml + lockText);

        // Máy B: thư mục dữ liệu mới, cùng repo.
        var b = new Machine(Path.Combine(_dir, "b"));
        using var conn = b.Open();
        var sync = b.Sync(conn);
        var status = sync.Inspect(Project);
        Assert.False(status.Trusted);
        Assert.Equal(["codex", "cursor"], status.Clients);
        var need = status.Needs.Single(n => n.Name == Autorfp);
        Assert.Equal(NeedState.NeedsValues, need.State);
        Assert.Equal(["api_host"], need.MissingValues);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.InstallAllAsync(Project, check: false, ct: TestContext.Current.CancellationToken));

        // Có giá trị (biến môi trường cùng tên) và tin dự án → Cài đủ.
        b.Env["api_host"] = "api.us.autorfp.ai";
        b.Env["BRAVE_API_KEY"] = "bi-mat-may-b";
        Assert.All(sync.Inspect(Project).Needs, n => Assert.Equal(NeedState.Install, n.State));
        new ProjectStore(conn).SetTrusted(Project, true);
        var results = await sync.InstallAllAsync(Project, check: false, ct: TestContext.Current.CancellationToken);
        Assert.All(results, r => Assert.True(r.Ok, r.Message));
        Assert.Equal(file.Mcp.Count, results.Count);

        var after = sync.Inspect(Project);
        Assert.True(after.Complete, string.Join("; ", after.Needs.Select(n => $"{n.Name}: {n.Detail}")));
        Assert.Contains("https://api.us.autorfp.ai/mcp", File.ReadAllText(Path.Combine(Project, ".cursor", "mcp.json")));
        Assert.Equal(toml, File.ReadAllText(ProjectFile.PathOf(Project)));
        Assert.Equal(lockText, File.ReadAllText(ProjectLock.PathOf(Project)));
    }

    [Fact]
    public async Task Da_cai_nhung_chua_noi_vao_client_du_an_thi_chi_noi()
    {
        var a = new Machine(Path.Combine(_dir, "a"));
        await InstallOnA(a, Project, Autorfp, new() { ["api_host"] = "api.autorfp.ai" });
        using (var conn = a.Open())
        {
            // Máy A khai thêm client Codex cho dự án khác → giả lập: bỏ kết nối Cursor rồi kiểm.
            var id = new InstalledStore(conn).Find("mcp", Autorfp)!.Id;
            new Connections(conn).Forget(id, "cursor", ClientScope.Project(Project));
            new ProjectStore(conn).SetTrusted(Project, true);
            var sync = a.Sync(conn);
            var need = sync.Inspect(Project).Needs.Single();
            Assert.Equal(NeedState.Connect, need.State);
            Assert.Equal(["cursor"], need.MissingClients);
            var r = await sync.InstallAllAsync(Project, check: false, ct: TestContext.Current.CancellationToken);
            Assert.True(r.Single().Ok, r.Single().Message);
            Assert.True(sync.Inspect(Project).Complete);
        }
    }

    [Fact]
    public void Bo_khong_co_tren_may_va_client_chua_cai_thi_ghi_chu()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Project, ".toolbox")).FullName, "project.toml"),
            "schema = 1\nbundles = [\"web\"]\nclients = [\"codex\", \"khong-co\"]\n");
        var m = new Machine(Path.Combine(_dir, "m"));
        using var conn = m.Open();
        var s = m.Sync(conn).Inspect(Project);
        Assert.Equal(["codex"], s.Clients);
        Assert.Contains(s.Notes, n => n.Contains("\"web\""));
        Assert.Contains(s.Notes, n => n.Contains("khong-co"));
        Assert.True(s.Complete);
    }

    [Fact]
    public void Muc_khong_co_trong_catalog_bao_ro_cach_lam()
    {
        var f = ProjectFile.LoadOrNew(Project);
        f.PutMcp(new ProjectMcp("io.github.khong/co", "1.0.0", []));
        f.Save(Project);
        var m = new Machine(Path.Combine(_dir, "m"));
        using var conn = m.Open();
        var need = m.Sync(conn).Inspect(Project).Needs.Single();
        Assert.Equal(NeedState.Unavailable, need.State);
        Assert.NotNull(need.Fix);
    }

    // ---------------- skill ----------------

    [Fact]
    public async Task Skill_thieu_trong_repo_thi_khoi_phuc_tu_nguon_local_bi_sua_thi_khong_ghi_de()
    {
        var src = Directory.CreateDirectory(Path.Combine(Project, "skills-src", "my-skill")).FullName;
        File.WriteAllText(Path.Combine(src, "SKILL.md"), "---\nname: my-skill\ndescription: Thử khôi phục\n---\n\nNội dung.\n");
        var installed = SkillInstaller.Install(src, "my-skill", ["codex"], ClientScope.Project(Project), "./skills-src/my-skill", "local");
        var canonical = Path.Combine(Project, ".agents", "skills", "my-skill");
        Directory.Delete(canonical, true);

        var m = new Machine(Path.Combine(_dir, "m"));
        using var conn = m.Open();
        var sync = m.Sync(conn);
        Assert.Equal(NeedState.Install, sync.Inspect(Project).Needs.Single().State);
        new ProjectStore(conn).SetTrusted(Project, true);
        var r = (await sync.InstallAllAsync(Project, check: false, ct: TestContext.Current.CancellationToken)).Single();
        Assert.True(r.Ok, r.Message);
        Assert.Contains("hash khớp", r.Message);
        Assert.Equal(installed.Hash, SkillInstaller.ComputeHash(canonical));

        File.AppendAllText(Path.Combine(canonical, "SKILL.md"), "Sửa tay.\n");
        var need = sync.Inspect(Project).Needs.Single();
        Assert.Equal(NeedState.Modified, need.State);
        Assert.False((await sync.InstallAllAsync(Project, check: false, ct: TestContext.Current.CancellationToken)).Single().Ok);
        Assert.Contains("Sửa tay.", File.ReadAllText(Path.Combine(canonical, "SKILL.md")));
    }

    // ---------------- tin dự án ----------------

    [Fact]
    public void Tin_du_an_theo_thu_muc()
    {
        var m = new Machine(Path.Combine(_dir, "m"));
        using var conn = m.Open();
        var p = new ProjectStore(conn);
        Assert.False(p.IsTrusted(Project));
        p.SetTrusted(Project, true);
        Assert.True(p.IsTrusted(Project + Path.DirectorySeparatorChar + "."));
        p.SetTrusted(Project, false);
        Assert.False(p.IsTrusted(Project));
    }
}
