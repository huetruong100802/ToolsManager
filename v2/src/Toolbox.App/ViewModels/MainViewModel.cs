using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.App.Services;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.App.ViewModels;

/// <summary>Ba lăng kính (§5.2) và Cài đặt, lăng kính thứ tư ẩn mở qua ⚙ (§5.8).</summary>
public enum Lens { Discover, Mine, Project, Settings }

/// <summary>
/// Cửa sổ chính (§5.1): thanh tiêu đề (dự án, ⚙), omnibar, ba lăng kính, nội dung, dải hoạt động. Không sidebar.
/// Giữ bản đồ "đã cài" để thẻ Khám phá biết trạng thái mà không hỏi lại cơ sở dữ liệu.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private CancellationTokenSource? _debounce;
    private Dictionary<string, List<InstalledItem>> _installed = new(StringComparer.Ordinal);
    private IReadOnlyList<ConnectionRow> _connections = [];
    private IReadOnlyDictionary<long, HealthResult> _health = new Dictionary<long, HealthResult>();
    private Dictionary<long, IReadOnlyList<ClientScope>> _scopes = [];

    public MainViewModel() : this(AppServices.Default(), new NullUiHost()) { }

    public MainViewModel(AppServices services, IUiHost host)
    {
        Services = services;
        Host = host;
        Activity = new ActivityViewModel();
        Project = new ProjectViewModel(this);
        Discover = new DiscoverViewModel(this);
        Mine = new MineViewModel(this);
        Settings = new SettingsViewModel(this);
        Palette = new PaletteViewModel(this);
    }

    public AppServices Services { get; }

    /// <summary>Lần chạy workflow gần nhất của mỗi dự án (T-405); chạy nền, còn khi đổi lăng kính hay đóng sơ đồ.</summary>
    public Dictionary<string, Toolbox.Core.Flow.FlowRun> Runs { get; } = new(StringComparer.Ordinal);

    /// <summary>Đóng ứng dụng: dừng mọi tác vụ đã bật, kể cả dịch vụ còn chạy (R-42 "dừng tác vụ đã bật").</summary>
    public void StopAllRuns()
    {
        foreach (var run in Runs.Values) run.Stop();
    }
    public IUiHost Host { get; set; }
    public ActivityViewModel Activity { get; }
    public DiscoverViewModel Discover { get; }
    public MineViewModel Mine { get; }
    public ProjectViewModel Project { get; }
    public SettingsViewModel Settings { get; }
    public PaletteViewModel Palette { get; }

    /// <summary>Cửa sổ đặt con trỏ vào omnibar khi được yêu cầu (bấm tên dự án, lệnh).</summary>
    public event Action? FocusOmnibarRequested;

    /// <summary>Thẻ vừa mở bằng bàn phím: cửa sổ đặt con trỏ vào ô nhập đầu tiên của thẻ (J1 chỉ bằng bàn phím).</summary>
    public event Action<CardViewModel>? FocusCardRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscover), nameof(IsMine), nameof(IsProject), nameof(IsSettings))]
    private Lens _lens = Lens.Discover;

    [ObservableProperty]
    private string _query = "";

    public bool IsDiscover { get => Lens == Lens.Discover; set { if (value) Lens = Lens.Discover; } }
    public bool IsMine { get => Lens == Lens.Mine; set { if (value) Lens = Lens.Mine; } }
    public bool IsProject { get => Lens == Lens.Project; set { if (value) Lens = Lens.Project; } }
    public bool IsSettings { get => Lens == Lens.Settings; set { if (value) Lens = Lens.Settings; } }

    public IEnumerable<string> InstalledNames => _installed.Keys;

    /// <summary>Nạp lần đầu: trạng thái đã cài, kết quả Khám phá; danh mục trống thì đồng bộ ở nền (R-01, không chặn giao diện).</summary>
    public async Task InitializeAsync()
    {
        // Lần chạy dở từ phiên trước (ứng dụng tắt giữa chừng): ghi là bị ngắt, không tự chạy lại.
        await Services.Db(conn => new Toolbox.Core.Flow.RunStore(conn).MarkInterrupted());
        _lastProposal = await Services.Db(conn => Convert.ToInt64(Toolbox.Core.Data.Db.Scalar(conn, "SELECT COALESCE(MAX(id), 0) FROM proposal;"), System.Globalization.CultureInfo.InvariantCulture));
        _proposalTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(3), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => _ = CheckProposalsAsync());
        _proposalTimer.Start();
        await RefreshInstalledAsync();
        await Discover.RefreshAsync();
        if (Discover.IsEmptyCatalog || AutoSync && await RegistryIsStaleAsync()) _ = Discover.SyncAsync();
    }

    /// <summary>Đồng bộ registry ở nền khi lần trước đã quá một ngày, để biết bản mới (R-17). Test tắt.</summary>
    public bool AutoSync { get; set; } = true;

    private Task<bool> RegistryIsStaleAsync() => Services.Db(conn =>
        new Toolbox.Core.Catalog.CatalogStore(conn).GetSource(Toolbox.Core.Catalog.RegistrySync.OfficialSourceId) is { LastSync: { } t }
        && DateTimeOffset.UtcNow - t > TimeSpan.FromHours(24));

    /// <summary>
    /// Cập nhật một MCP server lên bản trong catalog (R-17, ADR-016 bước 1), dùng chung cho Khám phá và Của tôi. Mọi nơi đang dùng
    /// chung dòng này (máy này và các dự án) được ghi lại, nơi đã có bản riêng thì không đụng (ADR-016 D2); dự án có <c>.toolbox/lock.json</c> được ghi bản mới để commit.
    /// Biến mới bắt buộc chưa có giá trị thì dừng và nói mở thẻ để nhập.
    /// </summary>
    public async Task<bool> UpdateAsync(InstalledItem item, string title)
    {
        var env = Services.Env;
        var job = Activity.Run($"Cập nhật {title}", async (job, ct) =>
        {
            var (u, applied) = await Services.DbAsync(async conn =>
            {
                var u = Updates.Plan(conn, item, null, env);
                if (u.Error is not null || u.MissingValues.Count > 0) return (u, (UpdateApplied?)null);
                var values = u.Plan!.Plan.Inputs.Where(i => env(i.Id) is { Length: > 0 })
                    .ToDictionary(i => i.Id, i => env(i.Id)!, StringComparer.Ordinal);
                return (u, await Updates.ApplyAsync(conn, Services.Lifecycle(conn), u, values, ct));
            });
            if (u.Error is not null) { job.Fail($"{title}: {u.Error}"); return; }
            if (u.MissingValues.Count > 0) { job.Fail($"{title} {u.To} cần nhập {string.Join(", ", u.MissingValues)}: mở thẻ, bấm Nhập lại giá trị."); return; }
            foreach (var c in u.Changes) job.Write(c);
            if (applied!.Missing.Count > 0) { job.Fail($"{title}: thiếu giá trị {string.Join(", ", applied.Missing)}."); return; }
            foreach (var p in applied.ProjectsTouched)
                job.Write($"Ghi bản {u.To} vào .toolbox/lock.json của {p}: commit để máy khác Cài đủ đúng bản này.");
            job.Summary = $"{title}: {u.From} → {u.To}" + (applied.ProjectsTouched.Count > 0 ? $" · ghi lock {applied.ProjectsTouched.Count} dự án" : "");
        });
        await job.Completion;
        await RefreshInstalledAsync();
        return job.State == JobState.Done;
    }

    /// <summary>Cập nhật riêng một nơi lên bản mới nhất trong catalog (ADR-016 D6); nơi khác dùng chung dòng cũ giữ bản cũ.</summary>
    public async Task<bool> UpdatePlaceAsync(InstalledItem item, ClientScope scope, string title)
    {
        var env = Services.Env;
        var place = Places.Text(scope);
        var job = Activity.Run($"Cập nhật {title} cho {place}", async (job, ct) =>
        {
            var (u, applied) = await Services.DbAsync(async conn =>
            {
                var u = Updates.Plan(conn, item, null, env);
                if (u.Error is not null || u.MissingValues.Count > 0) return (u, (UpdateApplied?)null);
                var values = u.Plan!.Plan.Inputs.Where(i => env(i.Id) is { Length: > 0 })
                    .ToDictionary(i => i.Id, i => env(i.Id)!, StringComparer.Ordinal);
                return (u, await Updates.MovePlaceAsync(Services.Lifecycle(conn), u, scope, values, ct));
            });
            if (u.Error is not null) { job.Fail($"{title}: {u.Error}"); return; }
            if (u.MissingValues.Count > 0) { job.Fail($"{title} {u.To} cần nhập {string.Join(", ", u.MissingValues)}: mở thẻ, bấm Nhập lại giá trị."); return; }
            foreach (var c in u.Changes) job.Write(c);
            if (applied!.Missing.Count > 0) { job.Fail($"{title}: thiếu giá trị {string.Join(", ", applied.Missing)}."); return; }
            foreach (var p in applied.ProjectsTouched)
                job.Write($"Ghi bản {u.To} vào .toolbox/lock.json của {p}: commit để máy khác Cài đủ đúng bản này.");
            job.Summary = $"{title} ở {place}: {u.From} → {u.To}";
        });
        await job.Completion;
        await RefreshInstalledAsync();
        return job.State == JobState.Done;
    }

    /// <summary>Cập nhật mọi bản cũ của <paramref name="name"/> ở mọi nơi (ADR-016 D6 "mọi nơi").</summary>
    public async Task<bool> UpdateEverywhereAsync(string name, string title)
    {
        var env = Services.Env;
        var job = Activity.Run($"Cập nhật {title} mọi nơi", async (job, ct) =>
        {
            var (problems, projects, updated) = await Services.DbAsync(conn => VersionAdmin.UpdateEverywhereAsync(conn, Services.Lifecycle(conn), name, null, env, ct));
            foreach (var p in projects.Distinct()) job.Write($"Ghi bản mới vào .toolbox/lock.json của {p}: commit để máy khác Cài đủ đúng bản này.");
            if (problems.Count > 0) { job.Fail($"{title}: cập nhật {updated} bản, chưa được: " + string.Join("; ", problems)); return; }
            job.Summary = $"{title}: cập nhật {updated} bản";
        });
        await job.Completion;
        await RefreshInstalledAsync();
        return job.State == JobState.Done;
    }

    private long _lastProposal;
    private Avalonia.Threading.DispatcherTimer? _proposalTimer;
    private bool _checkingProposals;

    /// <summary>
    /// Agent (MCP/CLI, tiến trình khác) gửi đề xuất mới: báo bằng chip ở dải hoạt động (§5.6) và làm mới Của tôi nếu đang mở.
    /// Gọi định kỳ 3 giây (T-502, §11 P5).
    /// </summary>
    public async Task CheckProposalsAsync()
    {
        if (_checkingProposals) return;
        _checkingProposals = true;
        try
        {
            var last = _lastProposal;
            var fresh = await Services.Db(conn => new Toolbox.Core.Agents.ProposalStore(conn).Pending().Where(p => p.Id > last).ToList());
            if (fresh.Count == 0) return;
            _lastProposal = fresh.Max(p => p.Id);
            foreach (var p in fresh)
                Activity.Notify("Chờ duyệt", p.Kind == Toolbox.Core.Agents.ProposalKind.Run
                        ? $"{p.AgentName} xin chạy {RunTaskName(p.Target)}" : $"{p.AgentName} đề xuất cài {p.Target}",
                    p.Target, "Duyệt hoặc từ chối ở Của tôi › Cần chú ý.");
            if (Lens == Lens.Mine) await Mine.RefreshAsync();
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { /* cơ sở dữ liệu đang bận: lần sau xem lại */ }
        finally { _checkingProposals = false; }
    }

    /// <summary>Tên task trong lệnh chuẩn hoá <c>run_task {"project":…,"task":"build"}</c>; không đọc được thì cả chuỗi.</summary>
    private static string RunTaskName(string print)
    {
        var i = print.IndexOf('{');
        if (i < 0) return print;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(print[i..]);
            return doc.RootElement.TryGetProperty("task", out var t) && t.GetString() is { } task ? task : print;
        }
        catch (System.Text.Json.JsonException) { return print; }
    }

    partial void OnLensChanged(Lens value)
    {
        Palette.Close();
        _ = value switch
        {
            Lens.Mine => Mine.RefreshAsync(),
            Lens.Project => Project.RefreshAsync(),
            Lens.Settings => Settings.RefreshAsync(),
            _ => Task.CompletedTask,
        };
    }

    partial void OnQueryChanged(string value)
    {
        Discover.QueryChanged();
        _ = Palette.UpdateAsync(value);
        if (value.Length > 0 && value[0] is '>' or '@' or '#') return;
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = DebouncedSearch(cts.Token);
    }

    private async Task DebouncedSearch(CancellationToken ct)
    {
        try { await Task.Delay(120, ct); }
        catch (OperationCanceledException) { return; }
        await Discover.RefreshAsync();
    }

    /// <summary>Đọc lại lock + lần kiểm gần nhất, áp vào thẻ Khám phá, làm mới Của tôi và Dự án.</summary>
    public async Task RefreshInstalledAsync()
    {
        var (items, health, connections) = await Services.Db(conn => (new InstalledStore(conn).List(), new HealthStore(conn).Latest(), new Connections(conn).List()));
        _installed = items.Where(i => i.Kind == "mcp").GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        _connections = connections;
        _health = health;
        _scopes = connections.GroupBy(c => c.InstalledId).ToDictionary(g => g.Key, g => (IReadOnlyList<ClientScope>)g.Select(c => c.Scope).Distinct().ToList());
        ApplyInstalledToCards();
        if (Mine.Loaded || Lens == Lens.Mine) await Mine.RefreshAsync();
        if (Lens == Lens.Project) await Project.RefreshAsync();
    }

    /// <summary>Nút sửa J3 từ Của tôi: mở thẻ của mục ở Khám phá, ở chế độ nhập lại giá trị.</summary>
    public Task ReenterAsync(string name) => OpenCardAsync(name, reenter: true);

    /// <summary>Mở thẻ một mục ở Khám phá (từ Của tôi hoặc Dự án); <paramref name="projectScope"/> chọn sẵn phạm vi dự án đang mở.</summary>
    public async Task OpenCardAsync(string name, bool reenter, bool projectScope = false, string? version = null)
    {
        Lens = Lens.Discover;
        Query = "";
        await Discover.RefreshAsync();
        var card = Discover.Cards.FirstOrDefault(c => c.Name == name);
        if (card is null)
        {
            // Không nằm trong "Mới cập nhật": tìm đúng tên.
            Query = name;
            await Discover.RefreshAsync();
            card = Discover.Cards.FirstOrDefault(c => c.Name == name);
        }
        if (card is null) return;
        card.PreferredVersion = version;
        card.IsExpanded = true;
        card.ReenterMode = reenter;
        if (projectScope && Project.HasProject) card.ProjectScope = true;
        FocusCardRequested?.Invoke(card);
    }

    internal void ApplyInstalledToCards()
    {
        foreach (var c in Discover.Cards) ApplyInstalled(c);
    }

    /// <summary>Nơi đang xem ở Khám phá: dự án đang mở khi "Cài cho" chọn dự án, nếu không là máy này.</summary>
    internal ClientScope PlaceScope => Discover.ForProject && Project.Path is { } p ? ClientScope.Project(p) : ClientScope.User;

    /// <summary>
    /// Mỗi nơi một bản (ADR-016 D1, D2): thẻ nhận mọi nơi đang dùng tên này, và "đã cài" là dòng mà nơi đang xem nối tới. Dòng chưa nối
    /// ở đâu (client bị gỡ tay) vẫn tính là đã cài để bấm Nối lại.
    /// </summary>
    internal void ApplyInstalled(CardViewModel card)
    {
        var rows = card.IsMcp ? _installed.GetValueOrDefault(card.Name) : null;
        var places = rows is null ? [] : Toolbox.Core.Install.Places.From(rows, _connections);
        var here = PlaceScope;
        var item = places.FirstOrDefault(p => Toolbox.Core.Install.Places.Same(p.Scope, here))?.Item
            ?? rows?.FirstOrDefault(r => places.All(p => p.Item.Id != r.Id));
        card.InstalledPlaces = places;
        card.Installed = item;
        card.Health = item is null ? null : _health.GetValueOrDefault(item.Id) ?? card.Health;
        card.InstalledWhere = WhereText(places, Project.Path);
    }

    /// <summary>
    /// Đã có ở đâu, theo dự án đang mở: "máy này", "dự án này", "dự án web"; các nơi khác bản thì kèm bản ("máy này 1.0.0, dự án này 1.1.0").
    /// </summary>
    internal static string? WhereText(IReadOnlyList<Place> places, string? project)
    {
        if (places.Count == 0) return null;
        var current = project is null ? null : ClientScope.Project(project);
        string Label(Place p) => p.Scope.Kind == ScopeKind.User ? "máy này"
            : current is not null && Toolbox.Core.Install.Places.Same(p.Scope, current) ? "dự án này" : p.Text;
        int Rank(Place p) => p.Scope.Kind == ScopeKind.User ? 0 : Label(p) == "dự án này" ? 1 : 2;
        var versions = places.Select(p => p.Item.Version).Distinct(StringComparer.Ordinal).Count() > 1;
        var parts = places.OrderBy(Rank).Select(p => versions ? $"{Label(p)} {p.Item.Version}" : Label(p)).ToList();
        if (parts.Count > 3) parts = [.. parts.Take(2), $"{parts.Count - 2} nơi khác"];
        return string.Join(", ", parts);
    }

    internal void OnProjectChanged()
    {
        ApplyInstalledToCards();
        OnPropertyChanged(nameof(ProjectButtonText));
        Discover.ProjectChanged();
        if (Mine.Loaded) _ = Mine.RefreshAsync();
    }

    public string ProjectButtonText => Project.Path is null ? "Chưa mở dự án" : Project.Name;

    [RelayCommand]
    private void PickProject()
    {
        Query = "#";
        FocusOmnibarRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenSettings() => Lens = Lens == Lens.Settings ? Lens.Discover : Lens.Settings;

    [RelayCommand]
    private void SetLens(string index) => Lens = index switch { "1" => Lens.Discover, "2" => Lens.Mine, "3" => Lens.Project, _ => Lens };

    // ---------------- bàn phím (§5.3) ----------------

    /// <summary>Esc: đóng menu, rồi đóng thẻ đang mở, rồi xoá ô omnibar.</summary>
    public bool Escape()
    {
        if (Palette.IsOpen) { Palette.Close(); Query = ""; return true; }
        if (Activity.IsPanelOpen) { Activity.ClosePanelCommand.Execute(null); return true; }
        if (Lens == Lens.Discover && Discover.Cards.FirstOrDefault(c => c.IsExpanded) is { } open) { open.IsExpanded = false; return true; }
        if (Lens == Lens.Mine && Mine.Attention.Concat(Mine.InUse).FirstOrDefault(c => c.IsExpanded) is { } m) { m.IsExpanded = false; return true; }
        if (Lens == Lens.Project && Project.IsWorkflowOpen)
        {
            // Esc ở sơ đồ: đóng bảng sửa trước, lần nữa thì quay lại dự án (§5.5).
            if (Project.Workflow.HasSelection) Project.Workflow.CloseEditorCommand.Execute(null);
            else Project.CloseWorkflow();
            return true;
        }
        if (Query.Length > 0) { Query = ""; return true; }
        return false;
    }

    /// <summary>↑↓: trong menu thì chọn dòng, ngoài menu thì chọn thẻ.</summary>
    public bool Move(int delta)
    {
        if (Palette.IsOpen) { Palette.Move(delta); return true; }
        if (Lens == Lens.Discover) { Discover.Move(delta); return true; }
        return false;
    }

    /// <summary>Enter trong omnibar: chạy mục menu, hoặc mở thẻ đầu (§5.3 "Enter mở mục đầu").</summary>
    public async Task<bool> EnterAsync()
    {
        if (await Palette.RunSelectedAsync()) return true;
        if (Lens == Lens.Discover && (Discover.SelectedCard ?? Discover.Cards.FirstOrDefault()) is { } card)
        {
            card.IsExpanded = true;
            FocusCardRequested?.Invoke(card);
            return true;
        }
        return false;
    }

    /// <summary>Space: mở/đóng thẻ đang chọn.</summary>
    public bool ToggleSelected()
    {
        if (Lens != Lens.Discover || Discover.SelectedCard is not { } card) return false;
        card.IsExpanded = !card.IsExpanded;
        return true;
    }

    /// <summary>Ctrl+Enter: hành động chính của thẻ đang chọn.</summary>
    public async Task<bool> PrimaryAsync()
    {
        if (Lens != Lens.Discover || Discover.SelectedCard is not { } card) return false;
        if (card.ReenterMode) await card.SaveValuesCommand.ExecuteAsync(null);
        else await card.PrimaryAsync();
        return true;
    }
}
