using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;
using Toolbox.Core.Secrets;

namespace Toolbox.App.ViewModels;

/// <summary>Một dòng "đã nối vào client X, phạm vi Y" trên thẻ đã cài; lệch/mất có hai lựa chọn (R-22).</summary>
public sealed partial class ConnectionLineViewModel(MineViewModel mine, InstalledCardViewModel card, DriftReport d, string clientName) : ObservableObject
{
    public DriftReport Report => d;
    public string Client => d.Connection.Client;
    public string Text => $"{clientName} · {(d.Connection.Scope.ProjectDir is { } p ? "dự án " + Path.GetFileName(p) : "toàn máy")}";
    public string StateText => d.State switch { DriftState.Khop => "khớp", DriftState.Mat => "mất: bị xoá khỏi cấu hình", _ => "lệch: bị sửa tay" };
    public string StateKind => d.State == DriftState.Khop ? "ok" : "warn";
    public bool IsDrifted => d.State == DriftState.Lech;
    public bool IsMissing => d.State == DriftState.Mat;
    public bool NeedsChoice => d.State != DriftState.Khop;

    /// <summary>Giữ bản trong client: Toolbox nhận cấu hình hiện tại là đúng.</summary>
    [RelayCommand]
    private Task KeepClientAsync() => mine.ResolveDriftAsync(card, d, keepClient: true);

    /// <summary>Ghi lại bản Toolbox vào client.</summary>
    [RelayCommand]
    private Task RewriteAsync() => mine.ResolveDriftAsync(card, d, keepClient: false);

    /// <summary>Mất: thôi theo dõi kết nối này.</summary>
    [RelayCommand]
    private Task ForgetAsync() => mine.ForgetAsync(card, d);
}

/// <summary>Thẻ một mục đã cài trong "Của tôi".</summary>
public sealed partial class InstalledCardViewModel(MineViewModel mine, InstalledItem item, string? catalogTitle = null, string? latest = null) : ObservableObject
{
    /// <summary>Bản mới hơn trong catalog (R-17), null nếu đang là bản mới nhất.</summary>
    public string? Latest => latest;
    public bool HasUpdate => latest is not null;
    public string UpdateText => latest is null ? "" : $"Cập nhật lên {latest}";
    public string UpdateTip => latest is null ? "" :
        $"Đang dùng {item.Version}. Cập nhật ghi lại mọi nơi đang dùng bản này và .toolbox/lock.json của các dự án đó; đổi riêng một nơi thì mở ở Khám phá và chọn bản.";
    public InstalledItem Item => item;
    public string Name => item.Name;
    public string Title => catalogTitle is { Length: > 0 } t ? t : CardViewModel.ShortName(item.Name);
    public string Meta => string.Join(" · ", new[] { item.Kind.ToUpperInvariant() == "MCP" ? "MCP" : item.Kind, item.Version is { } v ? "v" + v : null,
        item.Managed ? null : "nhận quản lý" }.Where(x => x is not null));
    public ObservableCollection<ConnectionLineViewModel> Connections { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusKind), nameof(HealthText), nameof(FixText), nameof(HasError))]
    private HealthResult? _health;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Details))]
    private bool _isExpanded;

    /// <summary>Chính thẻ này khi đang mở, null khi đóng (dựng phần chi tiết khi cần).</summary>
    public InstalledCardViewModel? Details => IsExpanded ? this : null;

    [ObservableProperty]
    private bool _confirmRemove;

    [ObservableProperty]
    private bool _busy;

    public bool NeedsAttention => Health is { Ok: false } || Connections.Any(c => c.NeedsChoice) || HasUpdate;
    public bool HasError => Health is { Ok: false };
    public string StatusKind => Health is { Ok: false } ? "bad" : Connections.Any(c => c.NeedsChoice) || HasUpdate ? "warn" : Health is { Ok: true } ? "ok" : "none";
    public string StatusText => Health is { Ok: false } ? "Lỗi" : Connections.Any(c => c.IsDrifted) ? "Lệch" : Connections.Any(c => c.IsMissing) ? "Mất"
        : HasUpdate ? $"Có bản {latest}" : Health is { Ok: true } ? "Chạy được" : "Chưa kiểm";
    public string HealthText => Health is null ? "Chưa kiểm lần nào." : Health.Ok
        ? $"Chạy được · {Health.ToolCount} tool · khởi động {Health.StartupMs} ms"
        : $"{CardViewModel.HealthCodeText(Health.Code)}: {Health.Error}";
    public string? FixText => Health is not { Ok: false } h ? null : h.Code switch
    {
        HealthCode.MissingRuntime or HealthCode.CommandNotFound => "Chép lệnh cài",
        HealthCode.MissingEnv or HealthCode.Unauthorized => "Nhập lại giá trị",
        _ => "Kiểm lại",
    };
    public string ClientsText => Connections.Count == 0 ? "Chưa nối client nào" : string.Join(", ", Connections.Select(c => c.Text).Distinct());

    internal void Refresh()
    {
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(ClientsText));
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private Task CheckAsync() => mine.CheckAsync(this);

    [RelayCommand]
    private async Task UpdateAsync()
    {
        if (!HasUpdate) return;
        Busy = true;
        try { await mine.Main.UpdateAsync(item, Title); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task FixAsync()
    {
        if (Health is { Ok: false, Code: HealthCode.MissingRuntime or HealthCode.CommandNotFound, Fix: { } fix }) await mine.Main.Host.CopyAsync(fix);
        else if (Health is { Ok: false, Code: HealthCode.MissingEnv or HealthCode.Unauthorized } && item.Kind == "mcp") await mine.Main.ReenterAsync(item.Name);
        else await mine.CheckAsync(this);
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (!ConfirmRemove) { ConfirmRemove = true; return; }
        ConfirmRemove = false;
        await mine.RemoveAsync(this);
    }

    public IReadOnlyList<BundleTarget> BundleTargets => mine.Bundles.Select(b => new BundleTarget(b.Name, () => mine.AddToBundleAsync(b, this))).ToList();
    public bool HasBundles => mine.Bundles.Count > 0;
}

/// <summary>Một mục của menu "Thêm vào bộ".</summary>
public sealed partial class BundleTarget(string name, Func<Task> add) : ObservableObject
{
    public string Name => name;

    [RelayCommand]
    private Task AddAsync() => add();
}

/// <summary>Server có trong client mà Toolbox chưa quản lý (R-06).</summary>
public sealed partial class UnmanagedViewModel(MineViewModel mine, UnmanagedEntry u) : ObservableObject
{
    public UnmanagedEntry Entry => u;
    public string Title => u.Entry.Name;
    public string Meta => $"{u.ClientName} · {(u.Scope.ProjectDir is { } p ? "dự án " + Path.GetFileName(p) : "toàn máy")}";
    public string CommandText => McpSetup.Display(u.Entry.Spec with { Env = u.Entry.Spec.Env.ToDictionary(k => k.Key, _ => ""), Headers = u.Entry.Spec.Headers.ToDictionary(k => k.Key, _ => "") });

    [RelayCommand]
    private Task AdoptAsync() => mine.AdoptAsync(this);
}

/// <summary>Một bộ công cụ (R-30) trên hàng thẻ ngang.</summary>
public sealed partial class BundleViewModel(MineViewModel mine, Bundle b, IReadOnlyList<string> itemNames) : ObservableObject
{
    public Bundle Bundle => b;
    public string Name => b.Name;
    public string CountText => b.Items.Count == 0 ? "Trống — thêm mục từ thẻ đã cài" : $"{b.Items.Count} mục: {string.Join(", ", itemNames.Take(3))}{(itemNames.Count > 3 ? "…" : "")}";
    public ObservableCollection<ClientChoice> Clients { get; } = [];

    [ObservableProperty]
    private bool _isApplying;

    [ObservableProperty]
    private bool _projectScope;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _newName = b.Name;

    [ObservableProperty]
    private bool _confirmDelete;

    public bool CanUseProject => mine.Main.Project.Path is not null;
    public string ProjectScopeText => mine.Main.Project.Path is { } p ? "Dự án: " + Path.GetFileName(p) : "Dự án (chưa mở)";

    [RelayCommand]
    private void StartApply()
    {
        Clients.Clear();
        foreach (var a in mine.Main.Services.Adapters.Values)
        {
            var installed = a.Detect().Installed;
            Clients.Add(new ClientChoice(a.Id, a.DisplayName, installed, installed ? null : "chưa cài") { IsChecked = installed });
        }
        ProjectScope = CanUseProject;
        IsApplying = !IsApplying;
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        IsApplying = false;
        await mine.ApplyAsync(this, Clients.Where(c => c.IsChecked && c.IsAvailable).Select(c => c.Id).ToList(),
            ProjectScope && mine.Main.Project.Path is { } p ? ClientScope.Project(p) : ClientScope.User);
    }

    [RelayCommand]
    private void StartRename() { NewName = Name; IsRenaming = true; }

    [RelayCommand]
    private Task RenameAsync() { IsRenaming = false; return mine.RenameAsync(this, NewName); }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!ConfirmDelete) { ConfirmDelete = true; return; }
        await mine.DeleteBundleAsync(this);
    }
}

/// <summary>
/// Một đề xuất agent đang chờ (T-501, R-52), hiện ở nhóm Cần chú ý. Duyệt đề xuất cài không cài ngay: mở thẻ ở Khám phá để
/// người dùng xem lệnh, biến, client rồi bấm Cài &amp; Nối (§4.3: InstallPlan luôn hiện trước khi áp). Duyệt đề xuất chạy thì agent
/// gọi lại đúng lệnh đó để chạy (một lần, hoặc luôn).
/// </summary>
public sealed partial class ProposalItemViewModel(MineViewModel owner, Toolbox.Core.Agents.Proposal proposal) : ObservableObject
{
    public Toolbox.Core.Agents.Proposal Proposal { get; } = proposal;
    public bool IsRun => Proposal.Kind == Toolbox.Core.Agents.ProposalKind.Run;
    public string Title => IsRun ? $"{Proposal.AgentName} xin chạy lệnh" : $"{Proposal.AgentName} đề xuất cài {Proposal.Target}";
    public string Detail => IsRun ? Proposal.Target : Proposal.Reason ?? "";
    /// <summary>Lý do agent tự ghi (đề xuất cài); chữ thường, không mono (font mono thiếu dấu tiếng Việt).</summary>
    public string Reason => IsRun ? "" : Proposal.Reason ?? "";
    public bool HasReason => Reason.Length > 0;
    public string Meta => (Proposal.ProjectPath is { } p ? "Dự án " + p + " · " : "") + Proposal.CreatedAt.ToLocalTime().ToString("dd/MM HH:mm");
    public string ApproveText => IsRun ? "Cho chạy một lần" : "Xem để cài";

    [RelayCommand]
    private Task ApproveAsync() => owner.DecideAsync(this, approve: true, always: false);

    [RelayCommand]
    private Task AlwaysAsync() => owner.DecideAsync(this, approve: true, always: true);

    [RelayCommand]
    private Task RejectAsync() => owner.DecideAsync(this, approve: false, always: false);
}

/// <summary>
/// Lăng kính Của tôi (§5.2): mọi thứ đã cài và đã phát hiện, nhóm Cần chú ý → Đang dùng → Chưa quản lý; chip client để lọc;
/// hàng bộ công cụ ngang (R-30).
/// </summary>
public sealed partial class MineViewModel : ObservableObject
{
    internal MineViewModel(MainViewModel main) => Main = main;

    internal MainViewModel Main { get; }

    public ObservableCollection<InstalledCardViewModel> Attention { get; } = [];
    public ObservableCollection<ProposalItemViewModel> Proposals { get; } = [];
    public bool HasProposals => Proposals.Count > 0;
    public ObservableCollection<InstalledCardViewModel> InUse { get; } = [];
    public ObservableCollection<UnmanagedViewModel> Unmanaged { get; } = [];
    public ObservableCollection<BundleViewModel> Bundles { get; } = [];
    public ObservableCollection<FilterChip> ClientChips { get; } = [];

    private List<InstalledCardViewModel> _all = [];
    private List<UnmanagedViewModel> _allUnmanaged = [];

    [ObservableProperty]
    private bool _loaded;

    [ObservableProperty]
    private bool _creatingBundle;

    [ObservableProperty]
    private string _bundleName = "";

    [ObservableProperty]
    private string? _error;

    public bool IsEmpty => Loaded && _all.Count == 0 && _allUnmanaged.Count == 0 && Proposals.Count == 0;
    public bool HasAttention => Attention.Count > 0 || Proposals.Count > 0;
    public bool HasInUse => InUse.Count > 0;
    public bool HasUnmanaged => Unmanaged.Count > 0;
    public int AttentionCount => Attention.Count + Proposals.Count;
    public int InUseCount => InUse.Count;
    public int UnmanagedCount => Unmanaged.Count;
    public int ManagedCount => Attention.Count + InUse.Count;
    public string FilterClient => ClientChips.FirstOrDefault(c => c.IsChecked)?.Key ?? "";

    /// <summary>Đọc lại lock, kết nối, lệch, lần kiểm gần nhất, bộ, mục chưa quản lý (tất cả ở nền).</summary>
    public async Task RefreshAsync()
    {
        var services = Main.Services;
        var projectDir = Main.Project.Path;
        var data = await services.Db(conn =>
        {
            var items = new InstalledStore(conn).List();
            var rows = new Connections(conn).List();
            var drift = Connections.Check(rows, services.Adapters);
            var health = new HealthStore(conn).Latest();
            var bundles = new BundleStore(conn).List();
            var unmanaged = Discovery.FindUnmanaged(services.Adapters, rows, projectDir);
            var titles = items.ToDictionary(i => i.Id, i => CatalogTitle(conn, i.Name));
            var latest = items.ToDictionary(i => i.Id, i => Updates.LatestFor(conn, i));
            var clients = services.Adapters.Values.Where(a => a.Detect().Installed).Select(a => (a.Id, a.DisplayName)).ToList();
            var proposals = new Toolbox.Core.Agents.ProposalStore(conn).Pending();
            return (items, drift, health, bundles, unmanaged, clients, titles, proposals, latest);
        });

        Proposals.Clear();
        foreach (var p in data.proposals) Proposals.Add(new ProposalItemViewModel(this, p));
        OnPropertyChanged(nameof(HasProposals));

        Bundles.Clear();
        foreach (var b in data.bundles)
            Bundles.Add(new BundleViewModel(this, b, b.Items.Select(id => data.items.FirstOrDefault(i => i.Id == id)?.Name ?? "?").ToList()));

        var names = services.Adapters.ToDictionary(a => a.Key, a => a.Value.DisplayName);
        _all = data.items.Select(i =>
        {
            var card = new InstalledCardViewModel(this, i, data.titles.GetValueOrDefault(i.Id), data.latest.GetValueOrDefault(i.Id)) { Health = data.health.GetValueOrDefault(i.Id) };
            foreach (var d in data.drift.Where(d => d.Connection.InstalledId == i.Id))
                card.Connections.Add(new ConnectionLineViewModel(this, card, d, names.GetValueOrDefault(d.Connection.Client, d.Connection.Client)));
            card.Refresh();
            return card;
        }).ToList();
        _allUnmanaged = data.unmanaged.Select(u => new UnmanagedViewModel(this, u)).ToList();

        var current = FilterClient;
        ClientChips.Clear();
        ClientChips.Add(new FilterChip("", "Mọi client") { IsChecked = current == "" });
        foreach (var (id, name) in data.clients) ClientChips.Add(new FilterChip(id, name) { IsChecked = id == current });
        if (!ClientChips.Any(c => c.IsChecked)) ClientChips[0].IsChecked = true;
        Loaded = true;
        Regroup();
    }

    /// <summary><c>title</c> trong <c>server.json</c> của catalog, nếu có.</summary>
    private static string? CatalogTitle(Microsoft.Data.Sqlite.SqliteConnection conn, string name)
    {
        if (McpSetup.FindServer(conn, name) is not { } server) return null;
        return server.TryGetProperty("title", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() : null;
    }

    private void Regroup()
    {
        var client = FilterClient;
        bool Match(InstalledCardViewModel c) => client == "" || c.Connections.Any(x => x.Client == client);
        Attention.Clear();
        InUse.Clear();
        Unmanaged.Clear();
        foreach (var c in _all.Where(Match).OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase))
            (c.NeedsAttention ? Attention : InUse).Add(c);
        foreach (var u in _allUnmanaged.Where(u => client == "" || u.Entry.Client == client)) Unmanaged.Add(u);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasAttention));
        OnPropertyChanged(nameof(HasInUse));
        OnPropertyChanged(nameof(HasUnmanaged));
        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(InUseCount));
        OnPropertyChanged(nameof(UnmanagedCount));
        OnPropertyChanged(nameof(ManagedCount));
    }

    /// <summary>Người dùng quyết định đề xuất (chỉ giao diện; agent không duyệt được). Duyệt đề xuất cài thì mở Khám phá để cài.</summary>
    internal async Task DecideAsync(ProposalItemViewModel item, bool approve, bool always)
    {
        try { await Main.Services.Db(conn => Toolbox.Core.Agents.RunApprovals.Decide(conn, item.Proposal.Id, approve, always)); }
        catch (InvalidOperationException) { /* đã được xử lý ở nơi khác: chỉ làm mới */ }
        await RefreshAsync();
        if (approve && !item.IsRun)
        {
            // Agent đề xuất cho một dự án (vd. sau khi clone): mở đúng dự án đó và chọn sẵn "Cài cho dự án", để cài xong
            // .toolbox/project.toml + lock của repo có mục này (commit lên, máy khác "Cài đủ").
            if (item.Proposal.ProjectPath is { } dir && Directory.Exists(dir) && !string.Equals(Main.Project.Path, Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                await Main.Project.OpenAsync(dir);
            await Main.OpenCardAsync(item.Proposal.Target, reenter: false, projectScope: item.Proposal.ProjectPath is not null);
            if (Main.Discover.OpenCard is null) { Main.Lens = Lens.Discover; Main.Query = item.Proposal.Target; }
        }
    }

    [RelayCommand]
    private void SelectClient(FilterChip chip)
    {
        foreach (var c in ClientChips) c.IsChecked = c == chip;
        Regroup();
    }

    /// <summary>Lọc theo client (từ omnibar <c>@</c>).</summary>
    public void FilterBy(string clientId)
    {
        if (ClientChips.FirstOrDefault(c => c.Key == clientId) is { } chip) SelectClient(chip);
    }

    /// <summary>Mở thẻ một mục (từ omnibar), bỏ lọc client nếu đang che nó.</summary>
    public void Reveal(string name)
    {
        if (_all.FirstOrDefault(c => c.Name == name) is not { } card) return;
        if (!Attention.Contains(card) && !InUse.Contains(card)) SelectClient(ClientChips[0]);
        foreach (var c in _all) c.IsExpanded = c == card;
    }

    internal async Task CheckAsync(InstalledCardViewModel card)
    {
        card.Busy = true;
        var job = Main.Activity.Run($"Kiểm {card.Title}", async (job, ct) =>
        {
            var h = await Main.Services.DbAsync(conn => Main.Services.Setup(conn).CheckInstalledAsync(card.Item, Main.Services.Env, ct));
            card.Health = h;
            job.Write(card.HealthText);
            if (h is { Ok: false, Fix: { } fix }) job.Write("Cách sửa: " + fix);
            job.Summary = $"{card.Title}: {card.StatusText}";
            if (!h.Ok) job.Fail(job.Summary);
        });
        await job.Completion;
        card.Busy = false;
        card.Refresh();
        Regroup();
        Main.ApplyInstalledToCards();
    }

    /// <summary>Kiểm tất cả (lệnh omnibar, nút ở header).</summary>
    [RelayCommand]
    public async Task CheckAllAsync()
    {
        foreach (var c in _all.Where(c => c.Item.Kind == "mcp").ToList()) await CheckAsync(c);
    }

    internal async Task RemoveAsync(InstalledCardViewModel card)
    {
        var job = Main.Activity.Run($"Gỡ {card.Title}", async (job, ct) =>
        {
            var notes = await Main.Services.DbAsync(conn => Main.Services.Lifecycle(conn).RemoveAsync(card.Item.Id, ct));
            foreach (var n in notes) job.Write(n);
            job.Summary = $"Đã gỡ {card.Title}";
        });
        await job.Completion;
        await Main.RefreshInstalledAsync();
    }

    internal async Task ResolveDriftAsync(InstalledCardViewModel card, DriftReport d, bool keepClient)
    {
        var job = Main.Activity.Run(keepClient ? $"Giữ bản trong {d.Connection.Client}" : $"Ghi lại {card.Title} vào {d.Connection.Client}", async (job, ct) =>
        {
            var outcome = await Main.Services.DbAsync(async conn =>
            {
                var connections = new Connections(conn);
                if (keepClient)
                {
                    connections.Accept(d.Connection, d.Current!);
                    return new ClientOutcome(d.Connection.Client, true, null, "Toolbox nhận bản trong client là đúng.", null, null);
                }
                var setup = Main.Services.Setup(conn);
                var (spec, missing) = setup.ResolveInstalled(card.Item, Main.Services.Env);
                return spec is null
                    ? new ClientOutcome(d.Connection.Client, false, null, null, $"Thiếu giá trị: {string.Join(", ", missing)}.", null)
                    : await setup.ConnectOneAsync(connections, card.Item.Id, d.Connection.Client, d.Connection.Scope, spec with { Name = d.Connection.Name }, ct);
            });
            job.Write(CardViewModel.OutcomeLine(outcome));
            if (!outcome.Ok) job.Fail($"{card.Title}: {outcome.Error}");
        });
        await job.Completion;
        await RefreshAsync();
    }

    internal async Task ForgetAsync(InstalledCardViewModel card, DriftReport d)
    {
        await Main.Services.Db(conn => { new Connections(conn).Forget(card.Item.Id, d.Connection.Client, d.Connection.Scope); return 0; });
        await RefreshAsync();
    }

    internal async Task AdoptAsync(UnmanagedViewModel u)
    {
        await Main.Services.Db(conn => Discovery.Adopt(conn, u.Entry, SecretStore.IsSupported ? new SecretStore(conn) : null));
        await Main.RefreshInstalledAsync();
    }

    [RelayCommand]
    private void StartBundle() { BundleName = ""; CreatingBundle = !CreatingBundle; }

    [RelayCommand]
    public async Task CreateBundleAsync()
    {
        var name = BundleName;
        Error = null;
        try { await Main.Services.Db(conn => new BundleStore(conn).Create(name)); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Error = e.Message; return; }
        CreatingBundle = false;
        await RefreshAsync();
    }

    internal async Task RenameAsync(BundleViewModel b, string name)
    {
        Error = null;
        try { await Main.Services.Db(conn => { new BundleStore(conn).Rename(b.Bundle.Id, name); return 0; }); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Error = e.Message; }
        await RefreshAsync();
    }

    internal async Task DeleteBundleAsync(BundleViewModel b)
    {
        await Main.Services.Db(conn => { new BundleStore(conn).Delete(b.Bundle.Id); return 0; });
        await RefreshAsync();
    }

    internal async Task AddToBundleAsync(BundleViewModel b, InstalledCardViewModel card)
    {
        await Main.Services.Db(conn => { new BundleStore(conn).Add(b.Bundle.Id, card.Item.Id); return 0; });
        await RefreshAsync();
    }

    internal async Task ApplyAsync(BundleViewModel b, IReadOnlyList<string> clients, ClientScope scope)
    {
        var job = Main.Activity.Run($"Áp bộ {b.Name}", async (job, ct) =>
        {
            var results = await Main.Services.DbAsync(conn =>
            {
                var items = new InstalledStore(conn).List().Where(i => b.Bundle.Items.Contains(i.Id)).ToList();
                return Main.Services.Setup(conn).ApplyAsync(items, clients, scope, Main.Services.Env, ct, bundle: b.Name);
            });
            foreach (var (item, o) in results) job.Write($"{item}: {CardViewModel.OutcomeLine(o)}");
            job.Summary = $"Bộ {b.Name}: {results.Count(r => r.Outcome.Ok)}/{results.Count} kết nối";
            if (results.Any(r => !r.Outcome.Ok)) job.Fail(job.Summary);
        });
        await job.Completion;
        await RefreshAsync();
    }
}
