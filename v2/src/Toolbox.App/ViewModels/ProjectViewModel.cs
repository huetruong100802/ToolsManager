using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.Core;
using Toolbox.Core.Clients;
using Toolbox.Core.Install;

namespace Toolbox.App.ViewModels;

/// <summary>Một dự án gần đây.</summary>
public sealed partial class RecentProject(ProjectViewModel owner, string path) : ObservableObject
{
    public string Path => path;
    public string Name => System.IO.Path.GetFileName(path.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : path;

    [RelayCommand]
    private Task OpenAsync() => owner.OpenAsync(path);
}

/// <summary>
/// Lăng kính Dự án (§5.2). P3 chỉ có: chọn dự án (dùng cho phạm vi "dự án" khi nối và áp bộ, J2) và các mục đã nối/khoá cho dự án.
/// Công cụ từ <c>project.toml</c>, "Cài đủ", workflow, lần chạy là P4 (T-401…T-405).
/// </summary>
public sealed partial class ProjectViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    internal ProjectViewModel(MainViewModel main) => _main = main;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProject), nameof(Name), nameof(TitleText))]
    private string? _path;

    public bool HasProject => Path is not null;
    public string Name => Path is { } p ? System.IO.Path.GetFileName(p.TrimEnd('/', '\\')) : "";
    public string TitleText => Path is null ? "Chưa mở dự án" : "Dự án: " + Name;

    public ObservableCollection<RecentProject> Recent { get; } = [];

    /// <summary>Dòng "tên · client" của mục đã nối vào dự án này, và mục có trong <c>.toolbox/lock.json</c>.</summary>
    public ObservableCollection<string> Tools { get; } = [];

    public bool HasTools => Tools.Count > 0;
    public bool HasRecent => Recent.Count > 0;

    public async Task RefreshAsync()
    {
        var path = Path;
        var adapters = _main.Services.Adapters;
        var (recent, tools) = await _main.Services.Db(conn =>
        {
            var rec = new ProjectStore(conn).Recent().Select(p => p.Path).ToList();
            var lines = new List<string>();
            if (path is not null)
            {
                var items = new InstalledStore(conn).List().ToDictionary(i => i.Id);
                foreach (var g in new Connections(conn).List().Where(c => c.Scope.ProjectDir == path).GroupBy(c => c.InstalledId))
                    lines.Add($"{(items.TryGetValue(g.Key, out var i) ? i.Name : "?")} · {string.Join(", ", g.Select(c => adapters.TryGetValue(c.Client, out var a) ? a.DisplayName : c.Client))}");
                foreach (var e in ProjectLock.Read(path).Where(e => !lines.Any(l => l.StartsWith(e.Name + " ·", StringComparison.Ordinal))))
                    lines.Add($"{e.Name} · trong lock dự án, máy này chưa nối");
            }
            return (rec, lines);
        });
        Recent.Clear();
        foreach (var r in recent.Where(r => r != path)) Recent.Add(new RecentProject(this, r));
        Tools.Clear();
        foreach (var t in tools) Tools.Add(t);
        OnPropertyChanged(nameof(HasTools));
        OnPropertyChanged(nameof(HasRecent));
    }

    [RelayCommand]
    public async Task PickAsync()
    {
        if (await _main.Host.PickFolderAsync("Chọn thư mục dự án") is { } dir) await OpenAsync(dir);
    }

    public async Task OpenAsync(string dir)
    {
        var full = System.IO.Path.GetFullPath(dir);
        if (!Directory.Exists(full)) { _main.Activity.Run("Mở dự án", (job, _) => { job.Fail($"Không thấy thư mục {full}"); return Task.CompletedTask; }); return; }
        await _main.Services.Db(conn => new ProjectStore(conn).Touch(full));
        Path = full;
        _main.OnProjectChanged();
        await RefreshAsync();
    }

    [RelayCommand]
    private void GoMine() => _main.Lens = Lens.Mine;

    [RelayCommand]
    private async Task CloseAsync()
    {
        Path = null;
        _main.OnProjectChanged();
        await RefreshAsync();
    }
}
