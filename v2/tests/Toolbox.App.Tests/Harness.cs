using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Toolbox.App.Services;
using Toolbox.App.ViewModels;
using Toolbox.App.Views;
using Toolbox.Core;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Install;

namespace Toolbox.App.Tests;

/// <summary>
/// Giao diện thật trên thư mục dữ liệu tạm: catalog gieo từ fixture <c>server.json</c>, client Codex và Cursor ghi vào file tạm
/// (không đụng cấu hình thật), không mạng, không chạy server (tắt kiểm sau khi cài).
/// </summary>
public sealed class Harness : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("tbx-gui-").FullName;
    public ToolboxPaths Paths { get; }
    public Dictionary<string, IClientAdapter> Adapters { get; }
    public NullUiHost Host { get; } = new();

    /// <summary>Biến môi trường giả của "máy" này (giá trị biến của server lấy từ biến cùng tên, R-50/R-32).</summary>
    public Dictionary<string, string> Env { get; } = [];
    public MainViewModel Vm { get; }

    /// <summary><c>server.json</c> từng bản mà registry giả trả (tên, bản) → JSON.</summary>
    public Dictionary<(string, string), string> Versions { get; } = [];
    public MainWindow Window { get; }

    public string CursorConfig => Path.Combine(Dir, "cursor", "mcp.json");
    public string CodexConfig => Path.Combine(Dir, "codex", "config.toml");

    public Harness(bool seed = true, IEnumerable<string>? fixtures = null)
    {
        Paths = new ToolboxPaths(Path.Combine(Dir, "data"));
        Adapters = new()
        {
            ["codex"] = new CodexClient(Paths.Backups, () => CodexConfig, () => null),
            ["cursor"] = new JsonFileClient("cursor", "Cursor", () => CursorConfig, ".cursor/mcp.json", "mcpServers",
                JsonDialect.Cursor, [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => true, Paths.Backups),
        };
        Directory.CreateDirectory(Paths.DataDir);
        Directory.CreateDirectory(Path.GetDirectoryName(CodexConfig)!); // Codex "có trên máy" = có thư mục cấu hình
        if (seed)
        {
            using var conn = Schema.OpenAndMigrate(Paths.Database);
            var store = new CatalogStore(conn);
            store.SaveSource(new CatalogSource(RegistrySync.OfficialSourceId, SourceKind.Registry, RegistryClient.OfficialBaseUrl, DateTimeOffset.UtcNow, null));
            var t = DateTimeOffset.UtcNow;
            foreach (var f in fixtures ?? ["remote-url-variables", "npm-secret-env", "cargo", "pypi-hint-python", "nuget-env-variables"])
            {
                var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "serverjson", f + ".json"));
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                t = t.AddMinutes(-1);
                store.Upsert(RegistrySync.OfficialSourceId, new CatalogRecord(CatalogKind.Mcp, r.GetProperty("name").GetString()!,
                    r.GetProperty("version").GetString(), r.TryGetProperty("title", out var title) ? title.GetString() : null,
                    r.GetProperty("description").GetString(), json, t));
            }
        }
        var services = new AppServices(Paths, Adapters, k => Env.GetValueOrDefault(k))
        {
            CheckAfterInstall = false,
            // Shim ghi vào thư mục tạm, không đụng ~/.local/bin hay PATH thật.
            Shim = () => new Toolbox.Core.Shim.CommandShim(Path.Combine(Dir, "bin"), Path.Combine(Dir, "app", "Toolbox"), windows: false),
            SetUserPath = (d, add) => PathCalls.Add((d, add)),
            // Registry giả cho "đúng bản lock": chỉ trả các bản test gieo vào Versions.
            FetchVersion = (name, version, _) => Task.FromResult<JsonElement?>(Versions.TryGetValue((name, version), out var j)
                ? JsonDocument.Parse(j).RootElement.Clone() : null),
            // Danh sách bản giả (ô "Phiên bản"): các bản gieo vào Versions, mới nhất trước, bản cao nhất là "mới nhất".
            ListVersions = (name, _) =>
            {
                var list = Versions.Where(v => v.Key.Item1 == name)
                    .OrderByDescending(v => v.Key.Item2, Comparer<string>.Create(Toolbox.Core.Install.VersionOrder.Compare)).ToList();
                return Task.FromResult<IReadOnlyList<ServerVersion>>(list.Select((v, i) =>
                    new ServerVersion(v.Key.Item2, JsonDocument.Parse(v.Value).RootElement.Clone(), i == 0, "active", null)).ToList());
            },
        };
        Vm = new MainViewModel(services, Host) { AutoSync = false };
        Window = new MainWindow { DataContext = Vm, Width = 1100, Height = 720 };
        Vm.Host = Host; // test thay clipboard/chọn thư mục bằng bản giả
        Window.Show();
    }

    /// <summary>Chạy hàng đợi giao diện cho tới khi điều kiện đúng (việc nền dùng Task.Run nên cần chờ thật).</summary>
    /// <summary>Các lần Toolbox thêm/bỏ thư mục shim khỏi PATH người dùng.</summary>
    public List<(string Dir, bool Add)> PathCalls { get; } = [];

    public static void Until(Func<bool> cond, int ms = 10000, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException($"Hết giờ chờ điều kiện giao diện ({Path.GetFileName(file)}:{line}).");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Chờ một Task chạy trên luồng giao diện xong mà vẫn bơm hàng đợi.</summary>
    public static void Wait(Task t, int ms = 15000, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        Until(() => t.IsCompleted, ms, line, file);
        t.GetAwaiter().GetResult();
    }

    /// <summary>Như <see cref="Wait(Task, int, int, string)"/>, trả kết quả.</summary>
    public static T Wait<T>(Task<T> t, int ms = 15000, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "")
    {
        Until(() => t.IsCompleted, ms, line, file);
        return t.GetAwaiter().GetResult();
    }

    public void Init() => Wait(Vm.InitializeAsync());

    public void Dispose()
    {
        Window.Close();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
