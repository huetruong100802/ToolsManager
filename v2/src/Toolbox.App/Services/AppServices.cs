using Microsoft.Data.Sqlite;
using Toolbox.Core;
using Toolbox.Core.Clients;
using Toolbox.Core.Data;
using Toolbox.Core.Flow;
using Toolbox.Core.Install;
using Toolbox.Core.Secrets;

namespace Toolbox.App.Services;

/// <summary>
/// Các dịch vụ Core mà giao diện dùng: thư mục dữ liệu, adapter client, biến môi trường. Mỗi thao tác mở kết nối SQLite riêng
/// (WAL, T-006) và chạy ngoài luồng giao diện (R-71). Test thay adapter, thư mục dữ liệu và bộ kiểm sức khoẻ.
/// </summary>
public sealed class AppServices(ToolboxPaths paths, IReadOnlyDictionary<string, IClientAdapter>? adapters = null,
    Func<string, string?>? env = null)
{
    public ToolboxPaths Paths { get; } = paths;
    public IReadOnlyDictionary<string, IClientAdapter> Adapters { get; } = adapters ?? ClientRegistry.All(paths);
    public Func<string, string?> Env { get; } = env ?? Environment.GetEnvironmentVariable;

    /// <summary>Kiểm sức khoẻ ngay sau khi cài (R-27). Test tắt để không chạy npx thật.</summary>
    public bool CheckAfterInstall { get; init; } = true;

    /// <summary>HttpClient cho đồng bộ registry; null thì tạo theo <see cref="Toolbox.Core.Catalog.RegistryClient.CreateHttpClient"/>.</summary>
    public HttpClient? Http { get; init; }

    /// <summary>Shim lệnh <c>toolbox</c> (T-503); test thay bằng thư mục tạm và exe giả.</summary>
    public Func<Toolbox.Core.Shim.CommandShim> Shim { get; init; } = Toolbox.Core.Shim.CommandShim.ForCurrentProcess;

    /// <summary>Thêm/bỏ thư mục shim khỏi PATH người dùng (chỉ Windows); test thay bằng hàm giả.</summary>
    public Action<string, bool>? SetUserPath { get; init; } = OperatingSystem.IsWindows() ? Toolbox.Core.Shim.CommandShim.SetUserPath : null;

    public static AppServices Default() => new(ToolboxPaths.Default());

    /// <summary>Bộ bật task (T-405). Null: <c>mise run</c> thật, mise tìm trên PATH. Test thay bằng bản giả.</summary>
    public FlowLauncher? Launcher { get; set; }

    /// <summary>Nhờ agent đọc log (quy tắc <c>do = "agent"</c>). Null: <c>claude -p</c> nếu có trên PATH.</summary>
    public Func<string, string, CancellationToken, Task<string>>? Analyze { get; set; }

    /// <summary>Bộ chạy workflow; null kèm lý do khi máy chưa có mise.</summary>
    public FlowRunner? CreateRunner(out string? problem)
    {
        problem = null;
        var launcher = Launcher;
        if (launcher is null)
        {
            var mise = RuntimeProbe.Probe(Runtime.Mise, readVersion: false);
            if (mise is not { Found: true, Path: { } path })
            {
                problem = "Cần mise để chạy task" + (mise.InstallHint is { } h ? $": {h}" : " (xem mise.jdx.dev).");
                return null;
            }
            launcher = MiseLauncher.Create(path, Env);
        }
        var analyze = Analyze;
        if (analyze is null && RuntimeProbe.Probe(Runtime.Claude, readVersion: false) is { Found: true, Path: { } claude })
            analyze = LogAnalysis.Claude(claude);
        return new FlowRunner(launcher, analyze);
    }

    public SqliteConnection Open()
    {
        Directory.CreateDirectory(Paths.DataDir);
        return Schema.OpenAndMigrate(Paths.Database);
    }

    public McpSetup Setup(SqliteConnection conn) => new(conn, Adapters);

    /// <summary>
    /// Lấy <c>server.json</c> của đúng một bản từ registry (<c>/v0.1/servers/{name}/versions/{v}</c>, research §9): "Cài đủ" cài đúng bản lock
    /// của repo. Null: gọi registry thật qua <see cref="Http"/>. Test thay bằng hàm giả.
    /// </summary>
    public Func<string, string, CancellationToken, Task<System.Text.Json.JsonElement?>>? FetchVersion { get; set; }

    private async Task<System.Text.Json.JsonElement?> FetchFromRegistryAsync(string name, string version, CancellationToken ct)
    {
        using var own = Http is null ? Toolbox.Core.Catalog.RegistryClient.CreateHttpClient() : null;
        return await new Toolbox.Core.Catalog.RegistryClient(Http ?? own!).GetVersionAsync(name, version, ct);
    }

    /// <summary>
    /// Mọi bản của một server trên registry (<c>/v0.1/servers/{name}/versions</c>, research §9), mới nhất trước: ô "Phiên bản" của thẻ, như
    /// "Install Another Version" của VS Code (research §10). Null: gọi registry thật qua <see cref="Http"/>. Test thay bằng hàm giả.
    /// </summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<Toolbox.Core.Catalog.ServerVersion>>>? ListVersions { get; set; }

    internal async Task<IReadOnlyList<Toolbox.Core.Catalog.ServerVersion>> VersionsAsync(string name, CancellationToken ct)
    {
        if (ListVersions is { } fake) return await fake(name, ct);
        using var own = Http is null ? Toolbox.Core.Catalog.RegistryClient.CreateHttpClient() : null;
        return await new Toolbox.Core.Catalog.RegistryClient(Http ?? own!).ListVersionsAsync(name, ct);
    }

    /// <summary>Bộ đồng bộ dự án (R-32) có tải đúng bản lock.</summary>
    public Toolbox.Core.Projects.ProjectSync ProjectSync(SqliteConnection conn) =>
        new(conn, Adapters, Env, FetchVersion ?? FetchFromRegistryAsync, Paths, VersionsAsync);

    public Lifecycle Lifecycle(SqliteConnection conn) =>
        new(new InstalledStore(conn), new Connections(conn), SecretStore.IsSupported ? new SecretStore(conn) : null, Adapters, Paths, new ClaudePluginClient());

    /// <summary>Chạy <paramref name="work"/> trên luồng nền với một kết nối riêng.</summary>
    public Task<T> Db<T>(Func<SqliteConnection, T> work) => Task.Run(() =>
    {
        using var conn = Open();
        return work(conn);
    });

    public Task<T> DbAsync<T>(Func<SqliteConnection, Task<T>> work) => Task.Run(async () =>
    {
        using var conn = Open();
        return await work(conn);
    });
}

/// <summary>Những thứ chỉ cửa sổ làm được (clipboard, chọn thư mục, mở liên kết). Test thay bằng bản giả.</summary>
public interface IUiHost
{
    Task CopyAsync(string text);
    Task<string?> PickFolderAsync(string title);
    Task OpenAsync(string uriOrPath);
}

/// <summary>Bản không làm gì (designer, test không cần).</summary>
public sealed class NullUiHost : IUiHost
{
    public string? Copied { get; private set; }
    public string? NextFolder { get; set; }
    public List<string> Opened { get; } = [];
    public Task CopyAsync(string text) { Copied = text; return Task.CompletedTask; }
    public Task<string?> PickFolderAsync(string title) => Task.FromResult(NextFolder);
    public Task OpenAsync(string uriOrPath) { Opened.Add(uriOrPath); return Task.CompletedTask; }
}
