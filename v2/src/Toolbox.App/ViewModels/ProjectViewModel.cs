using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.Core;
using Toolbox.Core.Projects;

namespace Toolbox.App.ViewModels;

/// <summary>Một dự án gần đây.</summary>
public sealed partial class RecentProject(ProjectViewModel owner, string path) : ObservableObject
{
    public string Path => path;
    public string Name => System.IO.Path.GetFileName(path.TrimEnd('/', '\\')) is { Length: > 0 } n ? n : path;

    [RelayCommand]
    private Task OpenAsync() => owner.OpenAsync(path);
}

/// <summary>Một mục cần có của dự án (R-32): trạng thái so với máy này và một hành động khi không tự cài được.</summary>
public sealed partial class ProjectNeedViewModel(ProjectViewModel owner, ProjectNeed need) : ObservableObject
{
    public ProjectNeed Need => need;
    public string Name => need.Name;
    public string KindText => need.Kind == "skill" ? "Skill" : "MCP";
    public string Meta => KindText + (need.Version is null ? "" : " · " + need.Version) + " · " + need.Detail;

    public string StateText => need.State switch
    {
        NeedState.Ok => "Đủ",
        NeedState.Install => "Cần cài",
        NeedState.Connect => "Cần nối",
        NeedState.NeedsValues => "Cần nhập giá trị",
        NeedState.NeedsRuntime => "Thiếu runtime",
        NeedState.Modified => "Đã sửa tay",
        NeedState.Version => "Khác bản",
        _ => "Không tự cài được",
    };

    /// <summary>ok / warn / bad cho lớp màu chữ trạng thái.</summary>
    public string StatusKind => need.State switch
    {
        NeedState.Ok => "ok",
        NeedState.Install or NeedState.Connect or NeedState.Version => "warn",
        _ => "bad",
    };

    /// <summary>Hành động riêng của mục (ngoài "Cài đủ"): mở thẻ để nhập, hoặc chép cách làm gợi ý.</summary>
    public string? ActionText => need.State switch
    {
        NeedState.NeedsValues when need.Kind == "mcp" => "Mở thẻ để nhập",
        not NeedState.Ok when need.Fix is not null => "Chép cách làm",
        _ => null,
    };

    public bool HasAction => ActionText is not null;

    [RelayCommand]
    private Task ActAsync() => need.State == NeedState.NeedsValues && need.Kind == "mcp"
        ? owner.Main.OpenCardAsync(need.Name, reenter: false, projectScope: true)
        : need.Fix is { } fix ? owner.Main.Host.CopyAsync(fix) : Task.CompletedTask;
}

/// <summary>Một skill sau "Kiểm cập nhật skill" (ADR-016 D10, như <c>npx skills check</c>): khớp nguồn, có bản mới, đã sửa tay, không kiểm được.</summary>
public sealed partial class SkillUpdateViewModel(ProjectViewModel owner, SkillUpdate u) : ObservableObject
{
    public string Name => u.DirName;
    public string Detail => u.Detail;
    public string StateText => u.State switch
    {
        SkillUpdateState.UpToDate => "Mới nhất",
        SkillUpdateState.HasUpdate => "Có bản mới",
        SkillUpdateState.Modified => "Đã sửa tay",
        _ => "Không kiểm được",
    };
    public string StatusKind => u.State switch { SkillUpdateState.UpToDate => "ok", SkillUpdateState.HasUpdate => "warn", _ => "bad" };
    public bool CanUpdate => u.State == SkillUpdateState.HasUpdate;

    [RelayCommand]
    private Task UpdateAsync() => owner.UpdateSkillAsync(u.DirName);
}

/// <summary>Một stack phát hiện trong dự án (T-402), có nút tìm công cụ agent hợp với stack.</summary>
public sealed partial class StackChip(ProjectViewModel owner, StackDetection d, string query) : ObservableObject
{
    public string Text => StackDetector.DisplayName(d.Stack) + (d.Dir.Length > 0 ? $" · {d.Dir}/" : "");
    public string Reason => d.Reason;
    public string FindText => "Tìm công cụ cho " + StackDetector.DisplayName(d.Stack);

    [RelayCommand]
    private void Find()
    {
        owner.Main.Lens = Lens.Discover;
        owner.Main.Query = query;
    }
}

/// <summary>Một lần chạy workflow đã ghi (khối "Lần chạy" của lăng kính Dự án, §5.2).</summary>
public sealed partial class RunItem(ProjectViewModel owner, Toolbox.Core.Flow.RunRow row)
{
    public string Title => row.Task;
    public string StatusText => row.Status switch
    {
        "succeeded" => "xong",
        "failed" => "lỗi",
        "cancelled" => "đã dừng",
        "interrupted" => "bị ngắt (ứng dụng tắt)",
        "running" => "đang chạy",
        _ => row.Status,
    };
    public string StatusKind => row.Status switch { "succeeded" => "ok", "failed" => "bad", "interrupted" => "warn", _ => "none" };
    public string When => DateTime.TryParse(row.StartedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
        ? t.ToLocalTime().ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture) : row.StartedAt;
    public bool HasLog => row.LogPath is { } l && File.Exists(l);

    [RelayCommand]
    private Task OpenLogAsync() => row.LogPath is { } l ? owner.Main.Host.OpenAsync(l) : Task.CompletedTask;
}

/// <summary>
/// Lăng kính Dự án (§5.2, T-401): công cụ dự án khai trong <c>.toolbox/project.toml</c> + lock, so với máy này (R-32), tin dự án (R-33),
/// một nút "Cài đủ cho dự án này" (J4). Workflow và lần chạy là T-404, T-405.
/// </summary>
public sealed partial class ProjectViewModel : ObservableObject
{
    internal ProjectViewModel(MainViewModel main) => Main = main;

    internal MainViewModel Main { get; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasProject), nameof(Name), nameof(TitleText), nameof(HeaderTitle), nameof(HeaderSub), nameof(PickText))]
    private string? _path;

    public bool HasProject => Path is not null;
    public string Name => Path is { } p ? System.IO.Path.GetFileName(p.TrimEnd('/', '\\')) : "";
    public string TitleText => Path is null ? "Chưa mở dự án" : "Dự án: " + Name;
    public string PickText => Path is null ? "Mở thư mục…" : "Mở thư mục khác…";
    public string HeaderTitle => Path is null ? "Dự án" : Name;
    public string HeaderSub => Path ?? "Công cụ và workflow riêng cho một repo: khai trong repo, máy khác cài đủ bằng một nút.";

    public ObservableCollection<RecentProject> Recent { get; } = [];
    public ObservableCollection<ProjectNeedViewModel> Needs { get; } = [];
    public ObservableCollection<string> Notes { get; } = [];

    /// <summary>Lần chạy workflow gần nhất của dự án (T-405).</summary>
    public ObservableCollection<RunItem> Runs { get; } = [];
    public bool HasRuns => Runs.Count > 0;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTrustBanner), nameof(CanInstallAll))]
    private bool _trusted;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanInstallAll))]
    private bool _busy;

    [ObservableProperty]
    private string _summary = "";

    [ObservableProperty]
    private string _clientsText = "";

    /// <summary>Stack phát hiện (R-44).</summary>
    public ObservableCollection<StackChip> Stacks { get; } = [];
    public bool HasStacks => Stacks.Count > 0;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCreateMise))]
    private bool _hasMise;

    public bool CanCreateMise => HasStacks && !HasMise;

    /// <summary>T-406: có mise.toml, nằm trong repo git và chưa có .github/workflows/ci.yml.</summary>
    [ObservableProperty]
    private bool _canCreateCi;

    [ObservableProperty]
    private string _workflowText = "";

    public bool HasNeeds => Needs.Count > 0;

    /// <summary>Dự án có skill trong <c>skills-lock.json</c>: cho kiểm cập nhật theo nguồn (ADR-016 D10).</summary>
    public bool HasSkills => Needs.Any(n => n.Need.Kind == "skill");
    public ObservableCollection<SkillUpdateViewModel> SkillUpdates { get; } = [];
    public bool HasSkillUpdates => SkillUpdates.Count > 0;

    /// <summary>"Kiểm cập nhật skill": lấy nguồn (clone nông GitHub hoặc thư mục cục bộ) rồi so hash với lock; không sửa gì.</summary>
    [RelayCommand]
    private async Task CheckSkillsAsync()
    {
        if (Path is not { } p) return;
        var services = Main.Services;
        IReadOnlyList<SkillUpdate> found = [];
        var job = Main.Activity.Run($"Kiểm cập nhật skill của {Name}", async (job, ct) =>
        {
            found = await services.DbAsync(conn => services.ProjectSync(conn).CheckSkillsAsync(p, ct));
            foreach (var f in found) job.Write($"{f.DirName}: {f.Detail}");
            var updates = found.Count(f => f.State == SkillUpdateState.HasUpdate);
            job.Summary = updates == 0 ? $"{found.Count} skill: không có bản mới" : $"{updates}/{found.Count} skill có bản mới";
        });
        await job.Completion;
        if (Path != p) return;
        SkillUpdates.Clear();
        foreach (var f in found.OrderBy(f => f.State != SkillUpdateState.HasUpdate).ThenBy(f => f.DirName, StringComparer.Ordinal))
            SkillUpdates.Add(new SkillUpdateViewModel(this, f));
        OnPropertyChanged(nameof(HasSkillUpdates));
    }

    /// <summary>Cập nhật một skill theo nguồn (như <c>npx skills update</c>): ghi thư mục skill và <c>skills-lock.json</c> của repo; cần tin dự án.</summary>
    internal async Task UpdateSkillAsync(string dirName)
    {
        if (Path is not { } p) return;
        if (!Trusted) { Main.Activity.Run($"Cập nhật skill {dirName}", (job, _) => { job.Fail("Dự án chưa được tin: bấm \"Tin dự án này\" trước khi cập nhật."); return Task.CompletedTask; }); return; }
        var services = Main.Services;
        var job = Main.Activity.Run($"Cập nhật skill {dirName}", async (job, ct) =>
        {
            var r = await services.DbAsync(conn => services.ProjectSync(conn).UpdateSkillAsync(p, dirName, ct));
            job.Summary = $"{dirName}: {r.Message}";
            if (!r.Ok) job.Fail(job.Summary);
        });
        await job.Completion;
        SkillUpdates.Clear();
        OnPropertyChanged(nameof(HasSkillUpdates));
        await RefreshAsync();
    }
    public bool HasNotes => Notes.Count > 0;
    public bool HasRecent => Recent.Count > 0;
    private bool AnyInstallable => Needs.Any(n => n.Need.AutoInstallable);

    /// <summary>Dự án lạ có thứ để cài: hỏi tin trước (R-33).</summary>
    public bool ShowTrustBanner => HasProject && !Trusted && Needs.Any(n => n.Need.State != NeedState.Ok);

    public bool CanInstallAll => Trusted && !Busy && AnyInstallable;

    public async Task RefreshAsync()
    {
        var path = Path;
        var services = Main.Services;
        var (recent, status, runs) = await services.Db(conn =>
        {
            var rec = new ProjectStore(conn).Recent().Select(p => p.Path).ToList();
            var st = path is null ? null : services.ProjectSync(conn).Inspect(path);
            var runs = path is null ? [] : new Toolbox.Core.Flow.RunStore(conn).Recent(path, 5);
            return (rec, st, runs);
        });
        var scan = path is null ? null : await Task.Run(() => StackDetector.Detect(path));
        if (path != Path) return;
        // Mốc "số mục thiếu" của watcher: làm mới chỉ được hạ (sau khi cài); tăng thì chỉ watcher ghi, kèm chip "Repo đổi". Nếu làm mới
        // cũng nâng mốc thì khi nó đọc file mới trước watcher (máy chậm), watcher thấy không tăng và không báo.
        _lastMissing = Math.Min(_lastMissing, status?.MissingCount ?? 0);
        Recent.Clear();
        foreach (var r in recent.Where(r => r != path)) Recent.Add(new RecentProject(this, r));
        Needs.Clear();
        Notes.Clear();
        if (status is not null)
        {
            foreach (var n in status.Needs.OrderBy(n => n.State == NeedState.Ok).ThenBy(n => n.Name, StringComparer.Ordinal))
                Needs.Add(new ProjectNeedViewModel(this, n));
            foreach (var n in status.Notes) Notes.Add(n);
            Trusted = status.Trusted;
            Summary = status.Needs.Count == 0 ? ""
                : status.Complete ? $"Đủ {status.Needs.Count} công cụ trên máy này."
                : $"Thiếu {status.MissingCount}/{status.Needs.Count} công cụ trên máy này.";
            ClientsText = status.Clients.Count == 0 ? "Không có client nào trên máy này nhận cấu hình theo dự án."
                : "Client của dự án: " + string.Join(", ", status.Clients.Select(c => services.Adapters.TryGetValue(c, out var a) ? a.DisplayName : c));
        }
        Runs.Clear();
        foreach (var r in runs) Runs.Add(new RunItem(this, r));
        OnPropertyChanged(nameof(HasRuns));
        Stacks.Clear();
        if (path is not null && scan is not null)
        {
            foreach (var d in scan.Detections) Stacks.Add(new StackChip(this, d, StackTemplates.For(path, d).SuggestQuery));
            HasMise = File.Exists(System.IO.Path.Combine(path, StackTemplates.FileName));
            CanCreateCi = HasMise && Toolbox.Core.Flow.CiWorkflow.PathFor(path) is { } ci && !File.Exists(ci);
            WorkflowText = HasMise ? "Dự án đã có mise.toml: chạy được bằng mise run build | test | ci ở máy và ở CI."
                : scan.Detections.Count > 0 ? "Chưa có mise.toml. Toolbox sinh mẫu tasks build, test, smoke, ci theo stack; bạn xem và sửa trước khi commit."
                : "Không nhận ra stack nào (.NET, Angular, Spring Boot, Android, Go, Rust)" + (scan.Truncated ? " trong thời gian quét; repo quá lớn." : ".");
        }
        OnPropertyChanged(nameof(HasStacks));
        OnPropertyChanged(nameof(CanCreateMise));
        OnPropertyChanged(nameof(HasNeeds));
        OnPropertyChanged(nameof(HasSkills));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(ShowTrustBanner));
        OnPropertyChanged(nameof(CanInstallAll));
    }

    [RelayCommand]
    public async Task PickAsync()
    {
        if (await Main.Host.PickFolderAsync("Chọn thư mục dự án") is { } dir) await OpenAsync(dir);
    }

    public async Task OpenAsync(string dir)
    {
        var full = System.IO.Path.GetFullPath(dir);
        if (!Directory.Exists(full)) { Main.Activity.Run("Mở dự án", (job, _) => { job.Fail($"Không thấy thư mục {full}"); return Task.CompletedTask; }); return; }
        await Main.Services.Db(conn => new ProjectStore(conn).Touch(full));
        IsWorkflowOpen = false;
        Path = full;
        _lastMissing = int.MaxValue; // lần làm mới đầu đặt mốc cho dự án vừa mở, không báo những gì đã thiếu sẵn
        Watch(full);
        Main.OnProjectChanged();
        await RefreshAsync();
    }

    /// <summary>R-33: người dùng xem project.toml/lock rồi mới tin. Chỉ giao diện gọi được (agent không tin hộ).</summary>
    [RelayCommand]
    public async Task TrustAsync()
    {
        if (Path is not { } p) return;
        await Main.Services.Db(conn => { new ProjectStore(conn).SetTrusted(p, true); return 0; });
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task UntrustAsync()
    {
        if (Path is not { } p) return;
        await Main.Services.Db(conn => { new ProjectStore(conn).SetTrusted(p, false); return 0; });
        await RefreshAsync();
    }

    [RelayCommand]
    private Task OpenProjectFileAsync() =>
        Path is { } p ? Main.Host.OpenAsync(File.Exists(ProjectFile.PathOf(p)) ? ProjectFile.PathOf(p) : System.IO.Path.Combine(p, ".toolbox")) : Task.CompletedTask;

    /// <summary>"Cài đủ cho dự án này" (R-32, J4): cài và nối mọi mục còn thiếu cài tự động được, chạy nền ở dải hoạt động.</summary>
    [RelayCommand]
    public async Task InstallAllAsync()
    {
        if (Path is not { } p || !CanInstallAll) return;
        Busy = true;
        var services = Main.Services;
        var job = Main.Activity.Run($"Cài đủ cho {Name}", async (job, ct) =>
        {
            var results = await services.DbAsync(conn =>
                services.ProjectSync(conn).InstallAllAsync(p, services.CheckAfterInstall, null, ct));
            foreach (var r in results) job.Write((r.Ok ? "Xong " : "Chưa xong ") + $"{r.Need.Name}: {r.Message}");
            job.Summary = $"{Name}: {results.Count(r => r.Ok)}/{results.Count} mục";
            if (results.Any(r => !r.Ok)) job.Fail(job.Summary);
        });
        try { await job.Completion; }
        finally { Busy = false; }
        await Main.RefreshInstalledAsync();
        await RefreshAsync();
    }

    // ---------------- theo dõi repo (§11, 2026-12-18 lần 4) ----------------

    private FileSystemWatcher? _rootWatcher;
    private FileSystemWatcher? _toolboxWatcher;
    private CancellationTokenSource? _watchDebounce;
    private int _lastMissing = int.MaxValue;

    /// <summary>
    /// Theo dõi file khai công cụ của dự án đang mở (<c>.toolbox/project.toml</c>, <c>.toolbox/lock.json</c>, <c>skills-lock.json</c>): sau
    /// <c>git pull</c> hay khi agent sửa repo, danh sách "cần có" tự làm mới; thiếu thêm mục thì báo ở dải hoạt động. Không tự cài (R-33).
    /// </summary>
    private void Watch(string? dir)
    {
        _rootWatcher?.Dispose();
        _toolboxWatcher?.Dispose();
        _rootWatcher = _toolboxWatcher = null;
        if (dir is null || !Directory.Exists(dir)) return;
        try
        {
            _rootWatcher = NewWatcher(dir);
            var tb = System.IO.Path.Combine(dir, ".toolbox");
            if (Directory.Exists(tb)) _toolboxWatcher = NewWatcher(tb);
        }
        catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException) { /* không theo dõi được: vẫn làm mới khi mở lăng kính */ }
    }

    private FileSystemWatcher NewWatcher(string dir)
    {
        var w = new FileSystemWatcher(dir) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
        FileSystemEventHandler on = (_, e) => { if (IsWatched(e.Name)) Changed(); };
        w.Changed += on;
        w.Created += on;
        w.Deleted += on;
        w.Renamed += (_, e) => { if (IsWatched(e.Name) || IsWatched(e.OldName)) Changed(); };
        w.EnableRaisingEvents = true;
        return w;
    }

    private static bool IsWatched(string? name) =>
        name is ".toolbox" or "skills-lock.json" or "project.toml" or "lock.json";

    private void Changed()
    {
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _watchDebounce, cts)?.Cancel();
        _ = Task.Delay(400, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = OnRepoChangedAsync());
        }, TaskScheduler.Default);
    }

    /// <summary>File khai công cụ đổi: dựng lại watcher (<c>.toolbox</c> có thể vừa được tạo), so số mục thiếu, báo nếu tăng.</summary>
    internal async Task OnRepoChangedAsync()
    {
        if (Path is not { } p) return;
        if (_toolboxWatcher is null && Directory.Exists(System.IO.Path.Combine(p, ".toolbox"))) Watch(p);
        var before = _lastMissing;
        var services = Main.Services;
        var status = await services.Db(conn => services.ProjectSync(conn).Inspect(p));
        if (p != Path) return;
        _lastMissing = status.MissingCount;
        if (status.MissingCount > before)
        {
            var missing = status.Needs.Where(n => n.State != NeedState.Ok).Select(n => n.Name).ToList();
            Main.Activity.Notify("Repo đổi", $"{Name}: {status.MissingCount} mục cần cài",
                $"File khai công cụ của {Name} vừa đổi (git pull, agent hay người khác sửa): {string.Join(", ", missing)}.",
                status.Trusted ? "Mở lăng kính Dự án, bấm \"Cài đủ cho dự án này\"." : "Dự án chưa được tin: xem project.toml rồi bấm \"Tin dự án này\" trước khi cài.");
        }
        if (Main.Lens == Lens.Project) await RefreshAsync();
    }

    /// <summary>T-402: ghi mise.toml mẫu theo stack (không ghi đè file có sẵn), rồi mở file cho người dùng xem.</summary>
    [RelayCommand]
    public async Task CreateMiseAsync()
    {
        if (Path is not { } p || !CanCreateMise) return;
        var job = Main.Activity.Run("Tạo mise.toml", (job, _) =>
        {
            var d = StackDetector.Detect(p).Detections;
            if (!StackTemplates.WriteIfMissing(p, d)) { job.Fail("Đã có mise.toml, không ghi đè."); return Task.CompletedTask; }
            job.Summary = $"Đã tạo mise.toml cho {string.Join(", ", d.Select(x => StackDetector.DisplayName(x.Stack)))}";
            return Task.CompletedTask;
        });
        await job.Completion;
        await RefreshAsync();
        if (HasMise) await Main.Host.OpenAsync(System.IO.Path.Combine(p, StackTemplates.FileName));
    }

    /// <summary>T-406: ghi .github/workflows/ci.yml gọi mise run ci (không ghi đè), rồi mở file cho người dùng xem.</summary>
    [RelayCommand]
    public async Task CreateCiAsync()
    {
        if (Path is not { } p || !CanCreateCi) return;
        string? written = null;
        var job = Main.Activity.Run("Tạo CI GitHub Actions", (job, _) =>
        {
            var r = Toolbox.Core.Flow.CiWorkflow.WriteIfMissing(p);
            if (!r.Written) { job.Fail(r.Message); return Task.CompletedTask; }
            written = r.Path;
            job.Summary = r.Message;
            return Task.CompletedTask;
        });
        await job.Completion;
        await RefreshAsync();
        if (written is not null) await Main.Host.OpenAsync(written);
    }

    [RelayCommand]
    private void GoMine() => Main.Lens = Lens.Mine;

    /// <summary>Sơ đồ workflow (T-404, §5.5): mở toàn vùng nội dung của lăng kính, nút quay lại ở góc.</summary>
    public WorkflowViewModel Workflow => _workflow ??= new WorkflowViewModel(this);
    private WorkflowViewModel? _workflow;

    [ObservableProperty]
    private bool _isWorkflowOpen;

    [RelayCommand]
    public void OpenWorkflow()
    {
        if (Path is not { } p || !HasMise) return;
        Workflow.Open(p);
        IsWorkflowOpen = true;
    }

    internal void CloseWorkflow()
    {
        IsWorkflowOpen = false;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private async Task CloseAsync()
    {
        IsWorkflowOpen = false;
        Path = null;
        Main.OnProjectChanged();
        await RefreshAsync();
    }
}
