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

/// <summary>Một nguồn mà ô tìm tìm trong (bảng tóm tắt của Khám phá): tên dễ đọc, loại file mô tả cách cài, số mục.</summary>
public sealed record SourceInfo(string Id, string Title, string What, long Count, string Url)
{
    public string CountText => Count.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
    public string Icon => Url.Contains("github", StringComparison.OrdinalIgnoreCase) ? "IcGithub" : Id == RegistrySync.OfficialSourceId ? "IcCloud" : "IcFile";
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

    /// <summary>Các nguồn đang tìm trong, cho câu hỏi "tìm dựa trên cái gì" (bảng tóm tắt).</summary>
    public ObservableCollection<SourceInfo> SourceInfos { get; } = [];
    private Dictionary<string, string> _sourceLabels = new(StringComparer.Ordinal);

    /// <summary>Tên dễ đọc của nguồn (id là băm của link): <c>owner/repo</c> với GitHub, tên file với đường dẫn, máy chủ với link khác.</summary>
    public string SourceLabel(string id) => _sourceLabels.GetValueOrDefault(id) ?? (id == RegistrySync.OfficialSourceId ? "Registry MCP chính thức" : id);

    internal static string LabelFor(CatalogSource s)
    {
        if (s.Id == RegistrySync.OfficialSourceId) return "Registry MCP chính thức";
        if (Uri.TryCreate(s.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            var parts = u.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (u.Host is "github.com" or "www.github.com" or "raw.githubusercontent.com" && parts.Length >= 2)
                return $"{parts[0]}/{(parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1])}";
            return parts.Length > 0 ? $"{u.Host}/{parts[^1]}" : u.Host;
        }
        var name = Path.GetFileName(s.Url.TrimEnd('/', '\\'));
        return name.Length > 0 ? name : s.Url;
    }

    internal static string WhatFor(SourceKind k) => k switch
    {
        SourceKind.Registry => "MCP server · server.json trên registry",
        SourceKind.Custom => "MCP server · server.json",
        SourceKind.GitSkill => "Skill · thư mục có SKILL.md",
        _ => "Plugin · .claude-plugin/marketplace.json",
    };

    // ---------------- thêm từ link (§11, 2026-12-18 lần 4) ----------------

    /// <summary>Link GitHub (hoặc link/đường dẫn file) người dùng dán để thêm nguồn; Toolbox xem repo có file mô tả cách cài nào.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAddLink))]
    private string _linkText = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAddLink))]
    private bool _addingLink;

    [ObservableProperty]
    private string? _linkResult;

    [ObservableProperty]
    private bool _linkFailed;

    public bool CanAddLink => !AddingLink && LinkText.Trim().Length > 0;

    [RelayCommand]
    public async Task AddLinkAsync()
    {
        var location = LinkText.Trim();
        if (location.Length == 0 || AddingLink) return;
        AddingLink = true;
        LinkResult = null;
        LinkFailed = false;
        var cache = _main.Services.Paths.Cache;
        var http = _main.Services.Http;
        IReadOnlyList<AddedSource>? added = null;
        string? error = null;
        var job = _main.Activity.Run($"Thêm nguồn {location}", async (job, ct) =>
        {
            try { added = await _main.Services.DbAsync(conn => SourceAdder.AddAsync(new CatalogStore(conn), location, cache, http, ct)); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or HttpRequestException or InvalidDataException
                                          or System.Text.Json.JsonException or IOException)
            {
                error = e.Message;
                job.Write(e.Message);
                job.Fail($"Không thêm được {location}");
                return;
            }
            foreach (var a in added) job.Write($"{WhatFor(a.Kind)}: {a.Count} mục từ {a.Location}");
            job.Summary = $"Đã thêm {added.Sum(a => a.Count)} mục từ {location}";
        });
        await job.Completion;
        AddingLink = false;
        if (job.State == JobState.Done && added is not null)
        {
            LinkResult = "Đã thêm " + string.Join(", ", added.Select(a => $"{a.Count} {KindWord(a.Kind)}")) + ". Gõ tên vào ô tìm để thấy.";
            LinkText = "";
        }
        else
        {
            LinkFailed = true;
            LinkResult = error ?? "Không thêm được: xem dải hoạt động.";
        }
        await RefreshAsync();
    }

    private static string KindWord(SourceKind k) => k switch
    {
        SourceKind.GitSkill => "skill",
        SourceKind.Marketplace => "plugin",
        _ => "MCP server",
    };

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
        _main.ApplyInstalledToCards(); // đổi nơi đang xem: thẻ hiện bản của nơi đó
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
    public string CatalogSub => $"mục · đang hiện {ShownCount} · đã cài {InstalledShown} · tìm được cả khi không có mạng";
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
        var (count, infos, rows) = await _main.Services.Db(conn =>
        {
            var store = new CatalogStore(conn);
            var hits = store.Search(query, kind, 60).Where(h => source == "" || h.SourceId == source).ToList();
            var payloads = hits.Select(h => (h, store.GetPayload(h.SourceId, h.Kind, h.Name))).ToList();
            var infos = store.Sources().Select(s => new SourceInfo(s.Id, LabelFor(s), WhatFor(s.Kind), store.Count(s.Id), s.Url)).ToList();
            return (store.Count(), infos, payloads);
        });
        if (gen != _generation) return;

        _sourceLabels = infos.ToDictionary(i => i.Id, i => i.Title, StringComparer.Ordinal);
        if (!SourceInfos.SequenceEqual(infos))
        {
            SourceInfos.Clear();
            foreach (var i in infos) SourceInfos.Add(i);
        }
        var sources = infos.Select(i => i.Id).ToList();
        if (Sources.Count != sources.Count + 1 || !Sources.Skip(1).Select(s => s.Key).SequenceEqual(sources))
        {
            Sources.Clear();
            Sources.Add(new FilterChip("", "Mọi nguồn") { IsChecked = source == "" });
            foreach (var i in infos) Sources.Add(new FilterChip(i.Id, i.Title) { IsChecked = i.Id == source });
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
        OnPropertyChanged(nameof(CatalogSub));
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
