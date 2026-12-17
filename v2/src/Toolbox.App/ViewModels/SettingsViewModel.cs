using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.Core.Catalog;
using Toolbox.Core.Install;

namespace Toolbox.App.ViewModels;

/// <summary>Một nguồn catalog trong Cài đặt.</summary>
public sealed record SourceRow(string Id, string Kind, string Url, string LastSync, long Count)
{
    public string Title => Id == RegistrySync.OfficialSourceId ? "Registry MCP chính thức" : Id;
    public string Meta => $"{Kind} · {Count} mục · đồng bộ {LastSync}";
}

/// <summary>Một client trong Cài đặt: có trên máy chưa, file cấu hình toàn máy ở đâu.</summary>
public sealed record ClientRow(string Name, bool Installed, string? Config)
{
    public string Meta => Installed ? (Config ?? "ghi qua CLI") : "chưa thấy trên máy";
    public string StateKind => Installed ? "ok" : "none";
    public string StateText => Installed ? "có" : "không";
}

/// <summary>Một runtime (R-12).</summary>
public sealed record RuntimeRow(string Name, bool Found, string Meta)
{
    public string StateKind => Found ? "ok" : "warn";
    public string StateText => Found ? "có" : "thiếu";
}

/// <summary>
/// Cài đặt (T-306): lăng kính thứ tư ẩn, mở qua ⚙ (§5.8). Nguồn catalog (đồng bộ, thêm catalog riêng R-03, repo skill R-04,
/// marketplace R-05), client đã phát hiện, runtime, thư mục dữ liệu.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    internal SettingsViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<SourceRow> Sources { get; } = [];
    public ObservableCollection<ClientRow> Clients { get; } = [];
    public ObservableCollection<RuntimeRow> Runtimes { get; } = [];
    public string DataDir => _main.Services.Paths.DataDir;

    /// <summary>Ô thêm nguồn: URL hoặc đường dẫn file <c>server.json</c>/danh sách, URL repo git skill, hoặc marketplace.</summary>
    [ObservableProperty]
    private string _newSource = "";

    [ObservableProperty]
    private string _newSourceKind = "catalog";

    public IReadOnlyList<string> SourceKinds { get; } = ["catalog", "skill", "marketplace"];

    public async Task RefreshAsync()
    {
        var adapters = _main.Services.Adapters;
        var (sources, clients, runtimes) = await _main.Services.Db(conn =>
        {
            var store = new CatalogStore(conn);
            var s = store.Sources().Select(x => new SourceRow(x.Id, x.Kind.ToString(), x.Url,
                x.LastSync?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "chưa", store.Count(x.Id))).ToList();
            var c = adapters.Values.Select(a => { var d = a.Detect(); return new ClientRow(a.DisplayName, d.Installed, d.ConfigPath); }).ToList();
            var r = RuntimeProbe.ProbeAll().Select(x => new RuntimeRow(x.Runtime.ToString(), x.Found,
                x.Found ? x.Version ?? x.Path ?? "" : x.InstallHint ?? "")).ToList();
            return (s, c, r);
        });
        Sources.Clear();
        foreach (var s in sources) Sources.Add(s);
        Clients.Clear();
        foreach (var c in clients) Clients.Add(c);
        Runtimes.Clear();
        foreach (var r in runtimes) Runtimes.Add(r);
    }

    [RelayCommand]
    private async Task SyncAsync()
    {
        await _main.Discover.SyncAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task AddSourceAsync()
    {
        var location = NewSource.Trim();
        if (location.Length == 0) return;
        var kind = NewSourceKind;
        var cache = _main.Services.Paths.Cache;
        var job = _main.Activity.Run($"Thêm nguồn {location}", async (job, ct) =>
        {
            var n = await _main.Services.DbAsync(async conn =>
            {
                var store = new CatalogStore(conn);
                return kind switch
                {
                    "skill" => await GitSkillSource.SyncAsync(store, location, cache, ct),
                    "marketplace" => (await MarketplaceCatalog.LoadAsync(store, location, cache, ct: ct)).Count,
                    _ => await CustomCatalog.LoadAsync(store, location, ct: ct),
                };
            });
            job.Summary = $"Đã thêm {n} mục từ {location}";
            job.Write(job.Summary);
        });
        await job.Completion;
        if (job.State == JobState.Done) NewSource = "";
        await RefreshAsync();
        await _main.Discover.RefreshAsync();
    }

    [RelayCommand]
    private Task OpenDataDirAsync() => _main.Host.OpenAsync(DataDir);
}
