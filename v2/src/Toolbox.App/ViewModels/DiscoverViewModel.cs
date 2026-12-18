using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.Core.Catalog;

namespace Toolbox.App.ViewModels;

/// <summary>Một chip lọc (§5.2).</summary>
public sealed partial class FilterChip(string key, string text) : ObservableObject
{
    public string Key => key;
    public string Text => text;

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>
/// Lăng kính Khám phá (§5.2): kết quả catalog, chip lọc Loại / Chạy / Nguồn ngay dưới omnibar. Ô trống thì hiện "Mới cập nhật".
/// Danh mục trống thì đồng bộ registry ở nền (R-01) và hiện trạng thái trống có nút.
/// </summary>
public sealed partial class DiscoverViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private int _generation;

    internal DiscoverViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var (k, t) in new[] { ("", "Tất cả"), ("mcp", "MCP"), ("skill", "Skill"), ("plugin", "Plugin"), ("tool", "Tool") })
            Kinds.Add(new FilterChip(k, t) { IsChecked = k == "" });
        foreach (var (k, t) in new[] { ("", "Mọi cách chạy"), ("local", "Cục bộ"), ("remote", "Từ xa") })
            Runs.Add(new FilterChip(k, t) { IsChecked = k == "" });
    }

    public ObservableCollection<CardViewModel> Cards { get; } = [];
    public ObservableCollection<FilterChip> Kinds { get; } = [];
    public ObservableCollection<FilterChip> Runs { get; } = [];
    public ObservableCollection<FilterChip> Sources { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmptyCatalog), nameof(HasResults), nameof(NoMatch), nameof(CatalogCountText), nameof(SearchPlaceholder))]
    private long _catalogCount = -1;

    [ObservableProperty]
    private string _heading = "Mới cập nhật";

    [ObservableProperty]
    private bool _syncing;

    public bool IsEmptyCatalog => CatalogCount == 0;

    /// <summary>Chip nguồn chỉ hiện khi có từ hai nguồn trở lên (một nguồn thì lọc vô nghĩa).</summary>
    public bool HasManySources => Sources.Count > 2;
    public bool HasResults => Cards.Count > 0;
    public bool NoMatch => CatalogCount > 0 && Cards.Count == 0;
    public string NoMatchText => $"Không có kết quả cho \"{_main.Query.Trim()}\"";

    // ---------------- nơi cài: máy này hay dự án (§11, 2026-12-18 lần 3) ----------------

    /// <summary>
    /// "Cài cho" ở header: <c>false</c> = máy này, <c>true</c> = dự án đang mở. Mở dự án thì chọn sẵn dự án; đóng thì về máy này.
    /// Thẻ đang mở theo cùng giá trị (một trạng thái, hai chỗ hiện).
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScopeHint), nameof(ForMachine))]
    private bool _forProject;

    partial void OnForProjectChanged(bool value)
    {
        if (value && !HasProject) { ForProject = false; return; }
        if (OpenCard is { } open) open.ProjectScope = value;
    }

    public bool ForMachine => !ForProject;
    public bool HasProject => _main.Project.Path is not null;
    public string ProjectTargetText => HasProject ? _main.Project.Name : "Dự án…";
    public string ProjectTargetTip => HasProject
        ? $"Cài riêng cho dự án {_main.Project.Name}: ghi vào cấu hình trong thư mục dự án và .toolbox/project.toml"
        : "Cài riêng cho một dự án: chọn thư mục dự án trước";
    public string ScopeHint => ScopeHintFor(ForProject && HasProject, _main.Project.Name);

    internal static string ScopeHintFor(bool project, string name) => project
        ? $"Cài riêng cho dự án {name}: ghi vào cấu hình trong thư mục dự án và .toolbox/project.toml, máy khác mở dự án bấm \"Cài đủ\" là có."
        : "Cài cho máy này: ghi vào cấu hình chung của từng client, mọi dự án trên máy đều dùng được.";

    internal void ProjectChanged()
    {
        OpenCard?.ProjectTextsChanged();
        ForProject = HasProject;
        OnPropertyChanged(nameof(HasProject));
        OnPropertyChanged(nameof(ProjectTargetText));
        OnPropertyChanged(nameof(ProjectTargetTip));
        OnPropertyChanged(nameof(ScopeHint));
    }

    [RelayCommand]
    private void TargetMachine() => ForProject = false;

    /// <summary>Chọn "dự án"; chưa mở dự án thì mở hộp chọn thư mục trước.</summary>
    [RelayCommand]
    private async Task TargetProjectAsync()
    {
        if (!HasProject) await PickProjectAsync();
        if (HasProject) ForProject = true;
    }

    internal Task PickProjectAsync() => _main.Project.PickAsync();

    // ---------------- tìm ----------------

    /// <summary>Ô tìm ngay trong Khám phá: cùng chữ với omnibar (một trạng thái), không nhận tiền tố lệnh.</summary>
    public string SearchText
    {
        get => _main.Query is { Length: > 0 } q && q[0] is '>' or '@' or '#' ? "" : _main.Query;
        set => _main.Query = value ?? "";
    }

    public bool HasSearch => SearchText.Length > 0;

    internal void QueryChanged()
    {
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(HasSearch));
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    public string SearchPlaceholder => CatalogCount > 0
        ? $"Tìm trong {CatalogCountText} MCP server, skill, plugin: tên, mô tả, tag…"
        : "Tìm MCP server, skill, plugin: tên, mô tả, tag…";

    [RelayCommand]
    private Task SelectKindAsync(FilterChip chip) => Pick(Kinds, chip);

    [RelayCommand]
    private Task SelectRunAsync(FilterChip chip) => Pick(Runs, chip);

    [RelayCommand]
    private Task SelectSourceAsync(FilterChip chip) => Pick(Sources, chip);

    private Task Pick(ObservableCollection<FilterChip> group, FilterChip chip)
    {
        foreach (var c in group) c.IsChecked = c == chip;
        return RefreshAsync();
    }

    internal void CollapseOthers(CardViewModel open)
    {
        foreach (var c in Cards.Where(c => c != open && c.IsExpanded)) c.IsExpanded = false;
        Select(open);
    }

    internal void Select(CardViewModel? card)
    {
        foreach (var c in Cards) c.IsSelected = c == card;
    }

    /// <summary>Mở thẻ theo tên (từ omnibar).</summary>
    public void Expand(string name)
    {
        if (Cards.FirstOrDefault(c => c.Name == name) is { } card) card.IsExpanded = true;
    }

    public CardViewModel? SelectedCard => Cards.FirstOrDefault(c => c.IsSelected);

    /// <summary>Thẻ đang mở, hiện ở bảng chi tiết bên phải; null thì bảng phải là tóm tắt (§11, 2026-12-18).</summary>
    public CardViewModel? OpenCard => Cards.FirstOrDefault(c => c.IsExpanded);
    public bool HasOpenCard => OpenCard is not null;
    public int ShownCount => Cards.Count;
    public int InstalledShown => Cards.Count(c => c.IsInstalled);
    public string CatalogCountText => CatalogCount < 0 ? "…" : CatalogCount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));

    internal void NotifyOpen()
    {
        OnPropertyChanged(nameof(OpenCard));
        OnPropertyChanged(nameof(HasOpenCard));
    }

    /// <summary>↑↓ (§5.3).</summary>
    public void Move(int delta)
    {
        if (Cards.Count == 0) return;
        var i = SelectedCard is { } s ? Cards.IndexOf(s) : -1;
        Select(Cards[Math.Clamp(i + delta, 0, Cards.Count - 1)]);
    }

    /// <summary>Tìm lại theo ô omnibar và chip. Kết quả cũ hơn lần gọi mới nhất bị bỏ (gõ nhanh).</summary>
    public async Task RefreshAsync()
    {
        var gen = ++_generation;
        var query = _main.Query.StartsWith('>') || _main.Query.StartsWith('@') || _main.Query.StartsWith('#') ? "" : _main.Query;
        var kindKey = Kinds.First(c => c.IsChecked).Key;
        CatalogKind? kind = kindKey == "" ? null : CatalogStore.ParseKind(kindKey);
        var run = Runs.First(c => c.IsChecked).Key;
        var source = Sources.FirstOrDefault(c => c.IsChecked)?.Key ?? "";
        var (count, sources, rows) = await _main.Services.Db(conn =>
        {
            var store = new CatalogStore(conn);
            var hits = store.Search(query, kind, 60).Where(h => source == "" || h.SourceId == source).ToList();
            var payloads = hits.Select(h => (h, store.GetPayload(h.SourceId, h.Kind, h.Name))).ToList();
            return (store.Count(), store.Sources().Select(s => s.Id).ToList(), payloads);
        });
        if (gen != _generation) return;

        if (Sources.Count != sources.Count + 1 || !Sources.Skip(1).Select(s => s.Key).SequenceEqual(sources))
        {
            Sources.Clear();
            Sources.Add(new FilterChip("", "Mọi nguồn") { IsChecked = source == "" });
            foreach (var s in sources)
                Sources.Add(new FilterChip(s, s == RegistrySync.OfficialSourceId ? "Registry chính thức" : s) { IsChecked = s == source });
        }

        // Giữ nguyên thẻ cũ cùng tên (giữ chữ đang nhập, thẻ đang mở, chế độ nhập lại) khi kết quả làm mới.
        var old = Cards.GroupBy(c => (c.Hit.SourceId, c.Name)).ToDictionary(g => g.Key, g => g.First());
        var selected = SelectedCard?.Name;
        Cards.Clear();
        foreach (var (h, payload) in rows)
        {
            var card = old.TryGetValue((h.SourceId, h.Name), out var keep) && keep.Hit.Version == h.Version ? keep : new CardViewModel(_main, h, payload);
            if (run == "remote" && !card.IsRemote || run == "local" && (card.IsRemote || !card.IsMcp)) continue;
            _main.ApplyInstalled(card);
            Cards.Add(card);
        }
        if (Cards.FirstOrDefault(c => c.IsExpanded) is { } open) Select(open);
        else if (Cards.FirstOrDefault(c => c.Name == selected) is { } sel) Select(sel);
        else if (Cards.Count > 0) Select(Cards[0]);
        Heading = string.IsNullOrWhiteSpace(query) ? "Mới cập nhật" : $"Kết quả cho \"{query.Trim()}\"";
        CatalogCount = count;
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasManySources));
        OnPropertyChanged(nameof(NoMatch));
        OnPropertyChanged(nameof(NoMatchText));
        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(InstalledShown));
        NotifyOpen();
    }

    /// <summary>Đồng bộ registry MCP chính thức ở nền (R-01), có tiến độ theo số mục.</summary>
    [RelayCommand]
    public async Task SyncAsync()
    {
        if (Syncing) return;
        Syncing = true;
        var job = _main.Activity.Run("Đồng bộ registry MCP", async (job, ct) =>
        {
            var progress = new Progress<int>(n => job.Summary = $"Đã nhận {n} mục");
            var r = await _main.Services.DbAsync(async conn =>
            {
                using var http = _main.Services.Http is null ? RegistryClient.CreateHttpClient() : null;
                return await RegistrySync.RunAsync(new CatalogStore(conn), new RegistryClient(_main.Services.Http ?? http!), progress: progress, ct: ct);
            });
            job.Summary = $"Đồng bộ xong: {r.Upserted} mục, {r.Elapsed.TotalSeconds:0.0} s";
            job.Write(job.Summary);
        });
        await job.Completion;
        Syncing = false;
        await RefreshAsync();
    }
}
