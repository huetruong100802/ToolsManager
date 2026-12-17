using System.Text;
using System.Text.Json;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;
using Toolbox.Core.Secrets;
using Toolbox.Core.Data;
using Toolbox.Core.Flow;

// Cách dùng:
//   db-write <file.db> <số lần> <nhãn>   ghi N dòng, mỗi dòng một giao dịch
//   fts5 <file.db>                       tạo bảng FTS5, ghi, tìm; in "fts5 ok" nếu khớp
//   toml <mise.toml> <task> <lệnh>       đặt run của task và in file kết quả
//   catalog <file.db> <thư mục fixtures> P1 dưới AOT: migrate, đọc trang registry + marketplace, tìm skill, tìm FTS;
//                                        in "catalog ok <số mcp> <số plugin> <số skill>"
//   install <thư mục fixtures>           P2 dưới AOT: dựng lệnh từ server.json, MCPB, ghi/đọc Codex + JSON client, lệch,
//                                        hash skill khớp npx skills, lock; Windows thêm DPAPI. In "install ok"
//   catalog-count <file.db>              in số mục catalog (verify ghi kèm số đo RAM); không có file thì in 0
//   flow                                 P4 dưới AOT: đồ thị depends, sửa sơ đồ, flow.toml, chạy với tiến trình giả
//                                        (chờ dòng log, cổng, quy tắc). In "flow ok"
//   agent-add <file.db> <tên> [dự án]   thêm agent chế độ hỏi (thay cho Cài đặt › Agent trong script bằng chứng)
//   skill <file.db> <agent> <client>    T-504: cài skill toolbox cho agent đã đăng ký (như nút ở Cài đặt); in thư mục skill
//   shim <thư mục> <exe>                 T-503: ghi shim lệnh toolbox (như nút ở Cài đặt, không sửa PATH); in tên file shim chính
if (args.Length == 0) { Console.Error.WriteLine("thiếu lệnh"); return 2; }

switch (args[0])
{
    case "db-write":
    {
        using var conn = Db.Open(args[1]);
        Db.Exec(conn, "CREATE TABLE IF NOT EXISTS w(id INTEGER PRIMARY KEY, tag TEXT NOT NULL, n INTEGER NOT NULL);");
        var count = int.Parse(args[2]);
        for (var i = 0; i < count; i++)
        {
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO w(tag, n) VALUES ($t, $n);";
            cmd.Parameters.AddWithValue("$t", args[3]);
            cmd.Parameters.AddWithValue("$n", i);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        Console.WriteLine($"wrote {count}");
        return 0;
    }
    case "fts5":
    {
        using var conn = Db.Open(args[1]);
        if (!Db.HasFts5(conn)) { Console.WriteLine("fts5 missing"); return 1; }
        Db.Exec(conn, "CREATE VIRTUAL TABLE IF NOT EXISTS f USING fts5(name, description);");
        Db.Exec(conn, "INSERT INTO f(name, description) VALUES ('playwright', 'Điều khiển trình duyệt cho kiểm thử');");
        var hit = Db.Scalar(conn, "SELECT name FROM f WHERE f MATCH 'trình' LIMIT 1;") as string;
        Console.WriteLine(hit == "playwright" ? "fts5 ok" : "fts5 no match");
        return hit == "playwright" ? 0 : 1;
    }
    case "toml":
    {
        var mise = MiseFile.Parse(File.ReadAllText(args[1]), args[1]);
        mise.SetRun(args[2], args[3]);
        Console.Write(mise.ToString());
        return 0;
    }
    case "catalog-count":
    {
        if (!File.Exists(args[1])) { Console.Write(0); return 0; }
        using var conn = Schema.OpenAndMigrate(args[1]);
        Console.Write(new CatalogStore(conn).Count());
        return 0;
    }
    case "catalog":
    {
        using var conn = Schema.OpenAndMigrate(args[1]);
        var store = new CatalogStore(conn);
        var mcp = CustomCatalog.Parse(File.ReadAllText(Path.Combine(args[2], "registry", "page1.json")));
        store.SaveSource(new CatalogSource("custom:probe", SourceKind.Custom, "probe", DateTimeOffset.UtcNow, null));
        store.ReplaceAll("custom:probe", mcp);
        var (_, plugins) = MarketplaceCatalog.Parse(File.ReadAllText(Path.Combine(args[2], "marketplace", "claude-plugins-official.subset.json")));
        store.SaveSource(new CatalogSource("marketplace:probe", SourceKind.Marketplace, "probe", DateTimeOffset.UtcNow, null));
        store.ReplaceAll("marketplace:probe", plugins);

        var repo = Directory.CreateTempSubdirectory("tbx-probe-").FullName;
        Directory.CreateDirectory(Path.Combine(repo, "skills", "pdf"));
        File.WriteAllText(Path.Combine(repo, "skills", "pdf", "SKILL.md"), "---\nname: pdf\ndescription: \"Đọc PDF\"\n---\n");
        var skills = SkillDiscovery.Find(repo);
        Directory.Delete(repo, true);

        var ok = store.Search("xcode", CatalogKind.Plugin, 5).Any(h => h.Name == "xcode")
            && store.Search("compare", CatalogKind.Mcp, 5).Any(h => h.Name == "ac.compare/air-conditioners")
            && skills.Count == 1 && skills[0].Meta.Description == "Đọc PDF";
        Console.WriteLine($"catalog {(ok ? "ok" : "sai")} {mcp.Count} {plugins.Count} {skills.Count}");
        return ok ? 0 : 1;
    }
    case "install":
    {
        var fx = args[1];
        var tmp = Directory.CreateTempSubdirectory("tbx-probe-p2-").FullName;
        var fails = new List<string>();
        void Expect(bool ok, string what) { if (!ok) fails.Add(what); }

        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx, "serverjson", "npm-secret-env.json"))))
        {
            var r = RunSpecBuilder.Build(doc.RootElement, RunSpecBuilder.Options(doc.RootElement)[0], ClientNames.FromRegistry("io.github.brave/brave-search-mcp-server"));
            var (spec, _) = RunSpecBuilder.Resolve(r, new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k" });
            Expect(spec?.Command == "npx" && spec.Env["BRAVE_API_KEY"] == "k", "RunSpecBuilder");

            var meta = McpInstallMeta.From(r, "@brave/brave-search-mcp-server", new Dictionary<string, string> { ["BRAVE_API_KEY"] = "k" });
            Expect(McpInstallMeta.FromJson(meta.ToJson()).Template.Args.SequenceEqual(r.Spec.Args), "McpInstallMeta JSON");

            var codex = new CodexClient(Path.Combine(tmp, "bk"), () => Path.Combine(tmp, "codex", "config.toml"), () => null);
            var cursor = JsonFileClient.Cursor(Path.Combine(tmp, "bk"));
            var cursorTmp = new JsonFileClient("cursor", "Cursor", () => Path.Combine(tmp, "cursor.json"), ".cursor/mcp.json", "mcpServers",
                JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Path.Combine(tmp, "bk"));
            using var conn = Schema.OpenAndMigrate(Path.Combine(tmp, "p2.db"));
            var id = new InstalledStore(conn).Add("mcp", "io.github.brave/brave-search-mcp-server", r.Version, null, null, meta.ToJson());
            var conns = new Connections(conn);
            conns.ConnectAsync(id, codex, ClientScope.User, spec!).GetAwaiter().GetResult();
            conns.ConnectAsync(id, cursorTmp, ClientScope.User, spec!).GetAwaiter().GetResult();
            var adapters = new Dictionary<string, IClientAdapter> { ["codex"] = codex, ["cursor"] = cursorTmp };
            Expect(Connections.Check(conns.List(), adapters).All(d => d.State == DriftState.Khop), "ghi Codex/Cursor + khớp");
            Expect(cursor.Id == "cursor", "factory");

            if (SecretStore.IsSupported)
            {
                var secrets = new SecretStore(conn);
                secrets.Set(id, "BRAVE_API_KEY", "bí-mật");
                Expect(secrets.Reveal(id, "BRAVE_API_KEY") == "bí-mật", "DPAPI");
            }
        }

        using (var m = JsonDocument.Parse(File.ReadAllText(Path.Combine(fx, "mcpb", "file-system-node.manifest.json"))))
        {
            var cfg = new Dictionary<string, IReadOnlyList<string>> { ["allowed_directories"] = [tmp] };
            Expect(McpbInstaller.BuildSpec(m.RootElement, "fs", Path.Combine(tmp, "ext"), cfg)?.Command == "node", "MCPB");
        }

        var skill = Path.Combine(tmp, "src", "demo-skill");
        Directory.CreateDirectory(Path.Combine(skill, "scripts"));
        File.WriteAllBytes(Path.Combine(skill, "SKILL.md"), Encoding.UTF8.GetBytes("---\nname: demo-skill\ndescription: Kỹ năng thử để so hash.\n---\n\n# Demo\r\nDòng CRLF\r\n"));
        File.WriteAllBytes(Path.Combine(skill, "scripts", "run.py"), "print(\"hi\")\n"u8.ToArray());
        File.WriteAllBytes(Path.Combine(skill, "metadata.json"), "{\"x\":1}"u8.ToArray());
        File.WriteAllBytes(Path.Combine(skill, "scripts", "data.bin"), "bin\0\r\nx"u8.ToArray());
        File.WriteAllBytes(Path.Combine(skill, "scripts", "tệp.txt"), Encoding.UTF8.GetBytes("ă"));
        File.WriteAllBytes(Path.Combine(skill, "Zeta.md"), "Z"u8.ToArray());
        File.WriteAllBytes(Path.Combine(skill, "alpha.md"), "a"u8.ToArray());
        var proj = Path.Combine(tmp, "proj");
        Directory.CreateDirectory(proj);
        var installed = SkillInstaller.Install(skill, "demo-skill", ["codex"], ClientScope.Project(proj), Path.Combine(tmp, "src"), "local");
        Expect(installed.Hash == "02fe8547f497243a3ed257d2f5f1f22b36595a145dde6df4798e875089fa617e", "hash skill = npx skills 1.11.0");
        ProjectLock.Put(proj, new("mcp", "x", "npm", "x", "1.0.0", null, "t"));
        Expect(ProjectLock.Read(proj).Count == 1, "lock dự án");

        Directory.Delete(tmp, true);
        Console.WriteLine(fails.Count == 0 ? "install ok" : "install sai: " + string.Join(", ", fails));
        return fails.Count == 0 ? 0 : 1;
    }
    case "flow":
    {
        var fails = new List<string>();
        void Expect(bool ok, string what) { if (!ok) fails.Add(what); }
        var mise = MiseFile.Parse("""
            [tasks.api]
            run = "dotnet run"
            [tasks."build:web"]
            run = "npm run build"
            [tasks.smoke]
            run = "curl localhost:5000"
            depends = ["api", "build:*"]
            """);
        var graph = FlowGraph.Build(mise);
        Expect(graph["smoke"]!.Needs.SequenceEqual(["api", "build:web"]) && graph["smoke"]!.Cell.Column == 1, "đồ thị");
        Expect(FlowEditor.Link(mise, "api", "smoke") is { } cyc && cyc.Contains("vòng"), "từ chối vòng");
        var flow = FlowFile.Parse("[task.api]\nready_log = \"Now listening\"   # giữ\n[[task.smoke.rule]]\non = \"failed\"\ndo = \"note\"\n");
        flow.SetReadyLog("api", "Now listening on");
        Expect(flow.ToString().Contains("ready_log = \"Now listening on\"   # giữ"), "flow.toml giữ chú thích");
        FlowLauncher launcher = (dir, task, onLine) =>
        {
            var p = new ProbeProcess(onLine);
            _ = Task.Run(() => { if (task == "api") p.Emit("info: Now listening on: http://localhost:5000"); else if (task == "smoke") { p.Emit("500"); p.Exit(1); } else p.Exit(0); });
            return p;
        };
        var run = new FlowRunner(launcher) { Poll = TimeSpan.FromMilliseconds(20) }.Start(Path.GetTempPath(), mise, flow, null);
        Expect(run.Completion.Wait(10000), "lần chạy xong");
        Expect(run["api"]!.State == StepState.Ready && run["api"]!.Ports.SequenceEqual([5000]), "dịch vụ sẵn sàng + cổng");
        Expect(run.State == RunState.Failed && run["smoke"]!.ExitCode == 1, "task lỗi");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (run.Notes.Count == 0 && DateTime.UtcNow < until) Thread.Sleep(20);
        Expect(run.Notes.Count == 1 && run.Notes[0].Contains("Quy tắc failed → note · smoke"), "quy tắc");
        run.Stop();
        Console.WriteLine(fails.Count == 0 ? "flow ok" : "flow sai: " + string.Join(", ", fails));
        return fails.Count == 0 ? 0 : 1;
    }
    case "mcpcall":
    {
        // T-502: client MCP gọi exe đã publish (NativeAOT) với tham số chuỗi/số/long?: kiểm ràng buộc tham số không cần reflection.
        var fails = new List<string>();
        void Expect(bool ok, string what) { if (!ok) fails.Add(what); }
        var tmp = Directory.CreateTempSubdirectory("tbx-aot-mcp-").FullName;
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(tmp, "repo")).FullName;
            File.WriteAllText(Path.Combine(project, "mise.toml"), "[tasks.build]\nrun = \"echo b\"\n");
            using (var conn = Schema.OpenAndMigrate(Path.Combine(tmp, "toolbox.db")))
                new Toolbox.Core.Agents.AgentStore(conn).Add("aot", project, Toolbox.Core.Agents.AgentMode.Ask);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            await using var client = await ModelContextProtocol.Client.McpClient.CreateAsync(new ModelContextProtocol.Client.StdioClientTransport(
                new ModelContextProtocol.Client.StdioClientTransportOptions
                {
                    Name = "toolbox", Command = args[1], Arguments = ["mcp", "--agent", "aot"],
                    EnvironmentVariables = new Dictionary<string, string?> { ["TOOLBOX2_DATA"] = tmp },
                }));
            async Task<(bool Err, string Text)> Call(string tool, Dictionary<string, object?> a)
            {
                var r = await client.CallToolAsync(tool, a);
                return (r.IsError == true, string.Concat(r.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(t => t.Text)));
            }
            var info = await Call("project", new() { ["project"] = project });
            Expect(!info.Err && info.Text.Contains("\"name\":\"build\""), "project: " + info.Text);
            var search = await Call("search", new() { ["query"] = "khong-co", ["limit"] = 5 });
            Expect(!search.Err && search.Text == "[]", "search: " + search.Text);
            var run = await Call("run_task", new() { ["task"] = "build", ["project"] = project, ["wait_seconds"] = 5 });
            Expect(run.Err && run.Text.Contains("chưa được người dùng tin"), "run_task: " + run.Text);
            var logs = await Call("logs", new() { ["run_id"] = 42L, ["tail"] = 10 });
            Expect(logs.Err && logs.Text.Contains("42"), "logs: " + logs.Text);
        }
        catch (Exception ex) { fails.Add(ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmp, true); } catch (IOException) { }
        }
        Console.WriteLine(fails.Count == 0 ? "mcpcall ok" : "mcpcall sai: " + string.Join(" | ", fails));
        return fails.Count == 0 ? 0 : 1;
    }
    case "agents":
    {
        var fails = new List<string>();
        void Expect(bool ok, string what) { if (!ok) fails.Add(what); }
        var tmp = Directory.CreateTempSubdirectory("tbx-aot-agents-").FullName;
        try
        {
            using var conn = Schema.OpenAndMigrate(Path.Combine(tmp, "a.db"));
            var agents = new Toolbox.Core.Agents.AgentStore(conn);
            var a = agents.Add("claude-code", tmp, Toolbox.Core.Agents.AgentMode.Ask);
            Expect(agents.Find("CLAUDE-CODE")?.ProjectPath == Path.GetFullPath(tmp), "agent + phạm vi");
            var args1 = new Dictionary<string, string?> { ["task"] = "build" };
            Expect(Toolbox.Core.Agents.RunApprovals.Check(conn, a, "run_task", args1, tmp) is not null, "hỏi trước");
            var p = new Toolbox.Core.Agents.ProposalStore(conn).Pending().Single();
            Toolbox.Core.Agents.RunApprovals.Decide(conn, p.Id, approve: true);
            Expect(Toolbox.Core.Agents.RunApprovals.Check(conn, a, "run_task", args1, tmp) is null, "duyệt một lần");
            Expect(Toolbox.Core.Agents.RunApprovals.Check(conn, a, "run_task", args1, tmp) is not null, "duyệt đã dùng");
            Expect(new Toolbox.Core.Agents.ActivityLog(conn).Read().Any(e => e.Action == "approve"), "nhật ký");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmp, true); } catch (IOException) { }
        }
        Console.WriteLine(fails.Count == 0 ? "agents ok" : "agents sai: " + string.Join(", ", fails));
        return fails.Count == 0 ? 0 : 1;
    }
    case "agent-add":
    {
        using var conn = Schema.OpenAndMigrate(args[1]);
        new Toolbox.Core.Agents.AgentStore(conn).Add(args[2], args.Length > 3 ? args[3] : null, Toolbox.Core.Agents.AgentMode.Ask);
        return 0;
    }
    case "skill":
    {
        using var conn = Schema.OpenAndMigrate(args[1]);
        var agent = new Toolbox.Core.Agents.AgentStore(conn).Find(args[2]);
        if (agent is null) { Console.Error.WriteLine("không có agent " + args[2]); return 1; }
        var (err, notes) = Toolbox.Core.Agents.ToolboxSkill.Install(agent, args[3]);
        if (err is not null) { Console.Error.WriteLine(err); return 1; }
        var st = Toolbox.Core.Agents.ToolboxSkill.Status(agent, args[3]);
        if (!st.Installed) { Console.Error.WriteLine("skill sai trạng thái"); return 1; }
        foreach (var d in st.Dirs) Console.WriteLine(d);
        foreach (var n in notes) Console.Error.WriteLine(n);
        return 0;
    }
    case "shim":
    {
        var shim = new Toolbox.Core.Shim.CommandShim(args[1], args[2], OperatingSystem.IsWindows());
        if (shim.Install() is { } err) { Console.Error.WriteLine(err); return 1; }
        var st = shim.Status();
        if (!st.Installed || st.Target != shim.Target) { Console.Error.WriteLine("shim sai trạng thái"); return 1; }
        Console.WriteLine(st.Files[0]);
        return 0;
    }
    case "import-v1":
    {
        // args: <db> <thư mục v1> <thư mục dữ liệu v2>
        using var conn = Schema.OpenAndMigrate(args[1]);
        var r = Toolbox.Core.Migration.V1Import.Run(conn, args[2], args[3]);
        foreach (var i in r.Items) Console.WriteLine($"{(i.Imported ? "+" : "-")} {i.Kind} | {i.Name} | {i.Detail}");
        Console.WriteLine(r.ReportPath);
        return 0;
    }
    default:
        Console.Error.WriteLine("lệnh lạ: " + args[0]);
        return 2;
}

/// <summary>Tiến trình giả cho lệnh <c>flow</c>.</summary>
sealed class ProbeProcess(Action<string> onLine) : IFlowProcess
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<int> Exited => _exit.Task;
    public void Emit(string line) => onLine(line);
    public void Exit(int code) => _exit.TrySetResult(code);
    public void Kill() => _exit.TrySetResult(137);
}
