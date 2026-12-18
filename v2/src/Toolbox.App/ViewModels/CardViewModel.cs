using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.App.Services;
using Toolbox.Core.Catalog;
using Toolbox.Core.Clients;
using Toolbox.Core.Health;
using Toolbox.Core.Install;

namespace Toolbox.App.ViewModels;

/// <summary>Một ô nhập sinh từ <c>environmentVariables</c>/biến của <c>server.json</c> (R-13).</summary>
public sealed partial class InputFieldViewModel(InputVariable v) : ObservableObject
{
    public string Id => v.Id;
    public string Label => v.Id + (v.IsRequired ? " *" : "");
    public string Description => v.Description;
    public bool IsSecret => v.Password;
    public char PasswordChar => v.Password ? '•' : '\0';
    public string Placeholder => v.Default ?? (v.Password ? "Bí mật, lưu bằng DPAPI" : "");
    public IReadOnlyList<string> Choices => v.Options ?? [];
    public bool HasChoices => Choices.Count > 0;
    public bool IsFreeText => !HasChoices;

    [ObservableProperty]
    private string _value = "";

    /// <summary>Lựa chọn trong danh sách <c>choices</c> (ô chọn thay ô gõ).</summary>
    public string? Choice
    {
        get => HasChoices && Value.Length > 0 ? Value : null;
        set { Value = value ?? ""; OnPropertyChanged(); }
    }
}

/// <summary>Chip client đích trên thẻ mở.</summary>
public sealed partial class ClientChoice(string id, string name, bool available, string? reason) : ObservableObject
{
    public string Id => id;
    public string Name => name;
    public bool IsAvailable => available;
    public string? Reason => reason;

    [ObservableProperty]
    private bool _isChecked;
}

/// <summary>Một cách cài (<c>packages[i]</c> hoặc <c>remotes[i]</c>).</summary>
public sealed record OptionChoice(InstallOption Option)
{
    public string Text => $"{Option.RegistryType} · {Option.Transport}" + (Option.Supported ? "" : " (chưa hỗ trợ)");
}

/// <summary>
/// Thẻ một mục catalog (§5.4). Đóng: tên, mô tả, huy hiệu, trạng thái, nút chính. Mở tại chỗ: chọn cách cài, client, phạm vi,
/// form biến, lệnh sẽ chạy (chỉ đọc, chép được), kết quả kiểm gần nhất, hành động phụ.
/// </summary>
public sealed partial class CardViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private SetupPlan? _plan;

    internal CardViewModel(MainViewModel main, CatalogHit hit, string? payload)
    {
        _main = main;
        Hit = hit;
        if (payload is not null)
        {
            using var doc = JsonDocument.Parse(payload);
            Server = doc.RootElement.Clone();
            if (hit.Kind == CatalogKind.Mcp)
            {
                Options = RunSpecBuilder.Options(Server.Value).Select(o => new OptionChoice(o)).ToList();
                IsRemote = Options.Count > 0 && Options.All(o => o.Option.IsRemote);
            }
            RepositoryUrl = SourceUrlOf(hit.Kind, Server.Value);
        }
    }

    /// <summary>
    /// Trang nguồn của mục: MCP lấy <c>repository.url</c> của <c>server.json</c>; skill lấy repo git đã quét (trên GitHub thì trỏ thẳng
    /// thư mục skill ở đúng commit); plugin lấy <c>homepage</c> của marketplace (research §5). Chỉ nhận http/https: dữ liệu registry là
    /// của người khác, không mở <c>file:</c> hay giao thức lạ.
    /// </summary>
    internal static string? SourceUrlOf(CatalogKind kind, JsonElement payload)
    {
        static string? Str(JsonElement e, string prop) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string? url = kind switch
        {
            CatalogKind.Mcp => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("repository", out var repo) ? Str(repo, "url") : null,
            CatalogKind.Skill => SkillUrl(Str(payload, "repo"), Str(payload, "commit"), Str(payload, "path")),
            CatalogKind.Plugin => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("plugin", out var pl) ? Str(pl, "homepage") : null,
            _ => null,
        };
        return url is not null && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            ? u.AbsoluteUri : null;
    }

    private static string? SkillUrl(string? repo, string? commit, string? path)
    {
        if (repo is null) return null;
        var baseUrl = repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? repo[..^4] : repo;
        return IsGitHubUrl(baseUrl) && commit is { Length: > 0 } && path is { Length: > 0 } && path != "."
            ? $"{baseUrl.TrimEnd('/')}/tree/{commit}/{path.Replace('\\', '/').Trim('/')}"
            : baseUrl;
    }

    internal static bool IsGitHubUrl(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host is "github.com" or "www.github.com";

    public CatalogHit Hit { get; }
    public JsonElement? Server { get; }
    public IReadOnlyList<OptionChoice> Options { get; } = [];
    public bool IsRemote { get; }
    public bool HasManyOptions => Options.Count > 1;
    public string? RepositoryUrl { get; }
    public string Name => Hit.Name;

    /// <summary>Tên hiển thị: <c>title</c> nếu có, nếu không là phần sau dấu "/" cuối.</summary>
    public string Title => Hit.Title is { Length: > 0 } t ? t : ShortName(Hit.Name);

    /// <summary>Phần sau "/" cuối, trừ khi nó chung chung ("mcp", "server"…) thì giữ cả tên.</summary>
    internal static string ShortName(string name)
    {
        var last = name[(name.LastIndexOf('/') + 1)..];
        return last is "mcp" or "server" or "mcp-server" or "api" || last.Length <= 3 ? name : last;
    }
    public string Description => Hit.Description ?? "";
    public string KindText => Hit.Kind switch { CatalogKind.Mcp => "MCP", CatalogKind.Skill => "Skill", CatalogKind.Plugin => "Plugin", _ => "Tool" };
    public string RunText => Hit.Kind != CatalogKind.Mcp ? "" : IsRemote ? "từ xa" : Options.FirstOrDefault(o => o.Option.Supported)?.Option.RegistryType ?? "cục bộ";
    public string SourceText => _main.Discover.SourceLabel(Hit.SourceId);

    /// <summary>Huy hiệu trên hàng: loại và cách chạy ("MCP · npm", "MCP · từ xa"), để biết trước nó tải từ đâu.</summary>
    public string BadgeText => RunText.Length > 0 ? $"{KindText} · {RunText}" : KindText;
    public string Meta => string.Join(" · ", new[] { KindText, RunText, Hit.Version is { } v ? "v" + v : null, SourceText }.Where(x => !string.IsNullOrEmpty(x)));
    public bool IsMcp => Hit.Kind == CatalogKind.Mcp;

    // ---------------- trạng thái ----------------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(RowStatus), nameof(PrimaryText), nameof(PrimaryIcon), nameof(CanInstall), nameof(ShowStatus), nameof(IsInstalled), nameof(HasHealthError), nameof(HealthText), nameof(StatusKind),
        nameof(HasUpdate), nameof(UpdateTitle), nameof(UpdateSub))]
    private InstalledItem? _installed;

    partial void OnInstalledChanged(InstalledItem? value)
    {
        if (IsExpanded && HasUpdate) _ = LoadUpdateAsync();
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(RowStatus), nameof(HasHealthError), nameof(HealthText), nameof(FixText), nameof(StatusKind), nameof(ToolNames), nameof(HasTools))]
    private HealthResult? _health;

    public bool IsInstalled => Installed is not null;
    public bool HasHealthError => Health is { Ok: false };

    /// <summary>ok / warn / bad / none: chọn màu trạng thái (§5.7a: màu trạng thái chỉ khi mang nghĩa).</summary>
    public string StatusKind => Installed is null ? "none" : Health is { Ok: false } ? "bad" : HasUpdate ? "warn"
        : Health is null ? "none" : Health.Code == HealthCode.Ok ? "ok" : "warn";

    public string StatusText => Installed is null ? (Hit.Deprecated ? "Ngừng phát triển" : "Chưa cài")
        : Health is { Ok: false } ? "Lỗi" : HasUpdate ? $"Có bản {Hit.Version}" : Health is null ? "Đã cài" : "Chạy được";

    // ---------------- bản mới (R-17, ADR-016 bước 1) ----------------

    /// <summary>Catalog (registry đồng bộ giữ bản <c>isLatest</c>) có bản mới hơn bản đang cài.</summary>
    public bool HasUpdate => Installed is { Version: { } cur } && VersionOrder.IsNewer(Hit.Version, cur);
    public string UpdateTitle => HasUpdate ? $"Có bản {Hit.Version}" : "";
    public string UpdateSub => Installed is not { } i ? "" : $"Đang dùng {i.Version}" + (InstalledWhere is { } w ? $" ở {w}" : "") +
        ". Cập nhật đổi mọi nơi đang nối (máy giữ một bản mỗi công cụ) và ghi bản mới vào lock của dự án để commit.";

    /// <summary>Khác biệt giữa bản đang dùng và bản mới (lệnh, tham số, biến mới), đọc khi mở thẻ.</summary>
    public ObservableCollection<string> UpdateChanges { get; } = [];

    [ObservableProperty]
    private string? _updateProblem;

    private async Task LoadUpdateAsync()
    {
        if (Installed is not { } item) return;
        var env = _main.Services.Env;
        var u = await _main.Services.Db(conn => Updates.Plan(conn, item, Server, env));
        UpdateChanges.Clear();
        foreach (var c in u.Changes.Where(c => !c.StartsWith("Phiên bản:", StringComparison.Ordinal))) UpdateChanges.Add(c);
        UpdateProblem = u.Error ?? (u.MissingValues.Count > 0 ? $"Bản mới cần {string.Join(", ", u.MissingValues)}: đặt biến môi trường cùng tên hoặc nhập lại giá trị sau khi cập nhật." : null);
    }

    /// <summary>Nút cập nhật (hàng và bảng chi tiết): lần đầu mở thẻ để xem khác biệt, lần sau áp.</summary>
    [RelayCommand]
    private async Task UpdateAsync()
    {
        if (Installed is not { } item || !HasUpdate) return;
        if (!IsExpanded) { IsExpanded = true; return; }
        Busy = true;
        try
        {
            if (await _main.UpdateAsync(item, Title) && _main.Services.CheckAfterInstall) await CheckAsync();
        }
        finally { Busy = false; }
    }

    /// <summary>Đã nối ở đâu ("máy này", "dự án này"…), do <see cref="MainViewModel.ApplyInstalled"/> đặt theo bảng kết nối.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RowStatus), nameof(UpdateSub))]
    private string? _installedWhere;

    /// <summary>Trạng thái trên hàng: kèm nơi đã nối, để phân biệt cài cho máy hay cho dự án.</summary>
    public string RowStatus => InstalledWhere is { } w && Installed is not null ? $"{StatusText} · {w}" : StatusText;

    public string HealthText => Health is null ? "" : Health.Ok
        ? $"Chạy được · {Health.ToolCount} tool · ~{Health.TokenEstimate} token · khởi động {Health.StartupMs} ms"
        : $"{HealthCodeText(Health.Code)}: {Health.Error}";

    public IReadOnlyList<string> ToolNames => Health?.ToolNames ?? [];
    public bool HasTools => ToolNames.Count > 0;

    /// <summary>Nút sửa của J3: một nút, nói làm gì.</summary>
    public string? FixText => Health is not { Ok: false } h ? null : h.Code switch
    {
        HealthCode.MissingEnv or HealthCode.Unauthorized => "Nhập lại giá trị",
        HealthCode.MissingRuntime or HealthCode.CommandNotFound => "Chép lệnh cài",
        _ => "Kiểm lại",
    };

    public string? FixHint => Health?.Fix;

    public string PrimaryText => !IsMcp ? (IsGitHub ? "Mở GitHub" : "Xem nguồn") : Installed is null ? "Cài & Nối" : "Nối";

    /// <summary>Biểu tượng đi cùng chữ của nút chính: tải về (cài), nối, hoặc mở nguồn.</summary>
    public string PrimaryIcon => !IsMcp ? SourceIcon : Installed is null ? "IcDownload" : "IcLink";

    /// <summary>Nút chính ở bảng chi tiết: ẩn khi đang nhập lại giá trị, và ở skill/plugin không có trang nguồn.</summary>
    public bool ShowPrimary => !ReenterMode && (IsMcp || HasSource);

    /// <summary>Chữ trạng thái trên hàng chỉ khi có nghĩa (đã cài, ngừng phát triển); chưa cài thì nút tải đã nói lên điều đó.</summary>
    public bool ShowStatus => IsInstalled || Hit.Deprecated;

    /// <summary>Nút tải trên hàng: MCP chưa cài. Bấm lần đầu mở bảng chi tiết (luôn xem lệnh trước khi cài, §4.3).</summary>
    public bool CanInstall => IsMcp && Installed is null;
    public string InstallTip => IsExpanded ? "Cài & Nối (Ctrl+Enter)" : "Cài & Nối: mở bảng để xem lệnh, chọn client và nơi cài";

    internal static string HealthCodeText(string code) => code switch
    {
        HealthCode.MissingRuntime => "Thiếu runtime",
        HealthCode.CommandNotFound => "Không tìm thấy lệnh",
        HealthCode.MissingEnv => "Thiếu biến môi trường",
        HealthCode.Unauthorized => "Sai hoặc hết hạn token",
        HealthCode.PortBusy => "Cổng đang bận",
        HealthCode.StdoutGarbage => "Server ghi rác ra stdout",
        HealthCode.Timeout => "Quá thời gian",
        HealthCode.Exited => "Server thoát ngay",
        _ => "Lỗi",
    };

    // ---------------- thẻ mở ----------------

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandText), nameof(InstallHow))]
    private OptionChoice? _option;

    /// <summary>
    /// Tải từ đâu, theo cách chạy đang chọn (máy chủ lấy từ <c>registryBaseUrl</c> của <c>server.json</c>; không ghi thì nói "mặc định của" công cụ) (câu hỏi "tải thế nào"): Toolbox không tải mã của server, client tải gói khi bật server bằng
    /// trình quản lý gói của <c>registryType</c> (npx/uvx/dnx/docker, giữ trong cache của chúng); chỉ <c>.mcpb</c> do Toolbox tải và kiểm SHA-256.
    /// </summary>
    public string InstallHow => Server is { } srv && Option is { } o ? InstallHowFor(srv, o.Option) : "";

    internal static string InstallHowFor(JsonElement server, InstallOption o)
    {
        static string? Str(JsonElement e, string p) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static string Host(string? url, string fallback) => url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : fallback;
        if (o.IsRemote)
        {
            var url = server.TryGetProperty("remotes", out var r) && r.GetArrayLength() > o.Index ? Str(r[o.Index], "url") : null;
            return $"Không tải gì về máy: client gọi thẳng {Host(url, "máy chủ của server")} qua mạng.";
        }
        if (!server.TryGetProperty("packages", out var ps) || ps.GetArrayLength() <= o.Index) return "";
        var pkg = ps[o.Index];
        var id = Str(pkg, "identifier") ?? "?";
        var ver = Str(pkg, "version");
        var at = ver is null ? id : $"{id}@{ver}";
        var baseUrl = Str(pkg, "registryBaseUrl");
        const string Later = " khi client bật server; giữ trong cache, bản đã ghim nên không tự lên bản.";
        return o.RegistryType switch
        {
            "npm" => $"npx tải gói npm {at} từ {Host(baseUrl, "registry mặc định của npm")}{Later}",
            "pypi" => $"uvx tải gói PyPI {at} từ {Host(baseUrl, "chỉ mục mặc định của uv")}{Later}",
            "nuget" => $"dnx tải gói NuGet {at} từ {Host(baseUrl, "nguồn mặc định của dotnet")}{Later}",
            "oci" => $"docker kéo image {(ver is null ? id : $"{id}:{ver}")} từ {(baseUrl is not null ? Host(baseUrl, baseUrl) : id.Split('/')[0].Contains('.') ? id.Split('/')[0] : "registry mặc định của docker")}{Later}",
            "mcpb" => $"Toolbox tải file .mcpb từ {Host(id, "nguồn của gói")}, so SHA-256 với server.json rồi giải nén.",
            _ => "",
        };
    }

    public ObservableCollection<ClientChoice> Clients { get; } = [];
    public ObservableCollection<InputFieldViewModel> Inputs { get; } = [];
    public ObservableCollection<string> Notices { get; } = [];

    /// <summary>
    /// Nơi cài (§11, 2026-12-18 lần 3): <c>false</c> = máy này (cấu hình chung của client, mọi dự án dùng được); <c>true</c> = dự án đang mở
    /// (cấu hình trong thư mục dự án, ghi thêm <c>.toolbox/project.toml</c> để máy khác "Cài đủ"). Cùng trạng thái với "Cài cho" ở header Khám phá.
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScopeHint))]
    private bool _projectScope;

    partial void OnProjectScopeChanged(bool value)
    {
        if (IsExpanded) _main.Discover.ForProject = value;
        RefreshClients();
    }

    public bool CanUseProject => _main.Project.Path is not null;
    public string ProjectScopeText => _main.Project.Path is not null ? "Dự án " + _main.Project.Name : "Một dự án";
    public string ProjectTileSub => CanUseProject ? "Chỉ dự án này; máy khác cài đủ theo repo" : "Chọn thư mục dự án…";
    public string ScopeHint => DiscoverViewModel.ScopeHintFor(ProjectScope && CanUseProject, _main.Project.Name);

    /// <summary>File sẽ được ghi khi bấm Cài &amp; Nối, theo client đang chọn và nơi cài: người dùng thấy trước Toolbox đụng vào đâu.</summary>
    public IReadOnlyList<string> WriteTargets
    {
        get
        {
            if (_plan is null) return [];
            var scope = Scope();
            var list = new List<string>();
            foreach (var c in Clients.Where(c => c.IsChecked && c.IsAvailable))
                if (_main.Services.Adapters.TryGetValue(c.Id, out var a) && a.ConfigPath(scope) is { } path)
                    list.Add($"{c.Name}: {ShowPath(path, scope)}");
            if (scope.Kind == ScopeKind.Project) list.Add("Toolbox: .toolbox/project.toml, .toolbox/lock.json");
            return list;
        }
    }

    public bool HasWriteTargets => WriteTargets.Count > 0;

    /// <summary>Đường dẫn ngắn: trong dự án thì tương đối, trong thư mục người dùng thì <c>~</c>. File chung nhưng phạm vi dự án (Claude Code ghi
    /// <c>projects[&lt;thư mục&gt;]</c> của <c>~/.claude.json</c>) thì ghi rõ "mục của dự án".</summary>
    internal static string ShowPath(string path, ClientScope scope)
    {
        var full = Path.GetFullPath(path);
        if (scope.ProjectDir is { } dir)
        {
            var rel = Path.GetRelativePath(Path.GetFullPath(dir), full);
            if (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel)) return rel.Replace('\\', '/');
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shown = home.Length > 0 && full.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? "~" + full[home.Length..].Replace('\\', '/') : full;
        return scope.Kind == ScopeKind.Project ? shown + " (mục của dự án)" : shown;
    }

    [ObservableProperty]
    private string _commandText = "";

    [ObservableProperty]
    private string? _runtimeMissing;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private bool _busy;

    [ObservableProperty]
    private bool _confirmRemove;

    public bool HasInputs => Inputs.Count > 0;
    public bool HasClients => Clients.Count > 0;
    public bool HasNotices => Notices.Count > 0;

    partial void OnOptionChanged(OptionChoice? value) => BuildPlan();

    /// <summary>Chính thẻ này khi đang mở, null khi đóng: phần chi tiết chỉ được dựng khi cần.</summary>
    public CardViewModel? Details => IsExpanded ? this : null;

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(Details));
        _main.Discover.NotifyOpen();
        OnPropertyChanged(nameof(InstallTip));
        if (!value) { ConfirmRemove = false; return; }
        _main.Discover.CollapseOthers(this);
        ProjectScope = _main.Discover.ForProject && CanUseProject;
        if (HasUpdate) _ = LoadUpdateAsync();
        ProjectTextsChanged();
        if (IsMcp && Option is null) Option = Options.FirstOrDefault(o => o.Option.Supported && o.Option.RegistryType != "mcpb") ?? Options.FirstOrDefault();
    }

    /// <summary>Dựng bản chuẩn bị cho cách cài đang chọn: lệnh hiển thị, form biến, client hợp lệ, runtime còn thiếu.</summary>
    private void BuildPlan()
    {
        _plan = null;
        Inputs.Clear();
        Notices.Clear();
        Clients.Clear();
        Error = null;
        RuntimeMissing = null;
        if (Server is null || Option is null) return;
        var (plan, err) = McpSetup.Prepare(Hit.Name, Server.Value, Option.Option.Index);
        if (plan is null)
        {
            CommandText = "";
            Error = err!.Error;
            OnPropertyChanged(nameof(HasInputs));
            return;
        }
        _plan = plan;
        CommandText = plan.Command;
        foreach (var i in plan.Plan.Inputs) Inputs.Add(new InputFieldViewModel(i));
        foreach (var n in plan.Plan.Notices) Notices.Add(n);
        if (plan.MissingRuntime is { } rt) RuntimeMissing = $"Chưa có {rt.Runtime} trên máy. Cài bằng: {rt.InstallHint}";
        RefreshClients();
        OnPropertyChanged(nameof(HasInputs));
        OnPropertyChanged(nameof(HasNotices));
    }

    /// <summary>Client nối được theo cách chạy và nơi cài (client không có cấu hình dự án thì tắt khi cài cho dự án); giữ lựa chọn cũ.</summary>
    private void RefreshClients()
    {
        var before = Clients.Where(c => c.IsAvailable).ToDictionary(c => c.Id, c => c.IsChecked);
        foreach (var c in Clients) c.PropertyChanged -= OnClientChanged;
        Clients.Clear();
        if (_plan is { } plan)
        {
            var type = plan.Plan.Spec.Type;
            var project = ProjectScope && CanUseProject;
            foreach (var a in _main.Services.Adapters.Values)
            {
                var reason = !a.Detect().Installed ? "chưa cài" : !a.Supports(type) ? $"không hỗ trợ {type}"
                    : project && !a.SupportsProject ? "không có cấu hình theo dự án" : null;
                var choice = new ClientChoice(a.Id, a.DisplayName, reason is null, reason)
                {
                    IsChecked = reason is null && before.GetValueOrDefault(a.Id, true),
                };
                choice.PropertyChanged += OnClientChanged;
                Clients.Add(choice);
            }
        }
        OnPropertyChanged(nameof(HasClients));
        OnWriteTargetsChanged();
    }

    private void OnClientChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClientChoice.IsChecked)) OnWriteTargetsChanged();
    }

    private void OnWriteTargetsChanged()
    {
        OnPropertyChanged(nameof(WriteTargets));
        OnPropertyChanged(nameof(HasWriteTargets));
    }

    [RelayCommand]
    private void UseMachine() => ProjectScope = false;

    /// <summary>Dự án đang mở đổi: chữ của ô "Dự án" và dòng giải thích.</summary>
    internal void ProjectTextsChanged()
    {
        OnPropertyChanged(nameof(CanUseProject));
        OnPropertyChanged(nameof(ProjectScopeText));
        OnPropertyChanged(nameof(ProjectTileSub));
        OnPropertyChanged(nameof(ScopeHint));
        OnWriteTargetsChanged();
    }

    /// <summary>Chọn "dự án": chưa mở dự án thì mở hộp chọn thư mục trước.</summary>
    [RelayCommand]
    private async Task UseProjectAsync()
    {
        if (!CanUseProject) await _main.Discover.PickProjectAsync();
        ProjectTextsChanged();
        if (CanUseProject) ProjectScope = true;
    }

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    /// <summary>Hành động chính (Ctrl+Enter): Cài &amp; Nối, Nối, hoặc mở nguồn.</summary>
    [RelayCommand]
    public async Task PrimaryAsync()
    {
        if (!IsMcp) { await OpenSourceAsync(); return; }
        if (!IsExpanded) { IsExpanded = true; return; }
        if (Installed is null) await InstallAsync();
        else await ConnectAsync();
    }

    private Dictionary<string, string> Values() =>
        Inputs.Where(i => i.Value.Length > 0).ToDictionary(i => i.Id, i => i.Value, StringComparer.Ordinal);

    private ClientScope Scope() =>
        ProjectScope && _main.Project.Path is { } p ? ClientScope.Project(p) : ClientScope.User;

    private async Task InstallAsync()
    {
        if (_plan is null) return;
        var plan = _plan;
        var values = Values();
        var clients = Clients.Where(c => c.IsChecked && c.IsAvailable).Select(c => c.Id).ToList();
        var scope = Scope();
        Busy = true;
        Error = null;
        var job = _main.Activity.Run($"Cài {Title}", async (job, ct) =>
        {
            job.Write($"Cách chạy: {plan.Command}");
            var r = await _main.Services.DbAsync(conn => _main.Services.Setup(conn)
                .InstallAsync(plan, values, clients, scope, _main.Services.CheckAfterInstall, ct));
            Report(job, r);
            if (r.Code is not null) { Error = r.Error + (r.Fix is null ? "" : " " + r.Fix); job.Fail($"{Title}: {r.Error}"); return; }
            Health = r.Health;
            await _main.RefreshInstalledAsync();
            var okClients = r.Clients.Count(c => c.Ok);
            job.Summary = $"{Title}: nối {okClients}/{r.Clients.Count} client" + (r.Health is { } h ? h.Ok ? $" · {h.ToolCount} tool" : " · lỗi khi kiểm" : "");
            if (!r.Ok) job.Fail(job.Summary);
            else IsExpanded = r.Health is { Ok: false };
        });
        await job.Completion;
        Busy = false;
    }

    private async Task ConnectAsync()
    {
        if (Installed is not { } item) return;
        var clients = Clients.Where(c => c.IsChecked && c.IsAvailable).Select(c => c.Id).ToList();
        var scope = Scope();
        Busy = true;
        var job = _main.Activity.Run($"Nối {Title}", async (job, ct) =>
        {
            var outcomes = await _main.Services.DbAsync(async conn =>
            {
                var setup = _main.Services.Setup(conn);
                var (spec, missing) = setup.ResolveInstalled(item, _main.Services.Env);
                if (spec is null) return [new ClientOutcome("*", false, null, null, $"Thiếu giá trị: {string.Join(", ", missing)}.", null)];
                var list = new List<ClientOutcome>();
                foreach (var c in clients) list.Add(await setup.ConnectOneAsync(new Connections(conn), item.Id, c, scope, spec, ct));
                return list;
            });
            foreach (var o in outcomes) job.Write(OutcomeLine(o));
            await _main.RefreshInstalledAsync();
            job.Summary = $"{Title}: nối {outcomes.Count(o => o.Ok)}/{outcomes.Count} client";
            if (outcomes.Any(o => !o.Ok)) job.Fail(job.Summary);
        });
        await job.Completion;
        Busy = false;
    }

    private static void Report(ActivityJob job, SetupResult r)
    {
        if (r.Code is not null) { job.Write($"Dừng [{r.Code}]: {r.Error}"); if (r.Fix is not null) job.Write("Cách sửa: " + r.Fix); return; }
        foreach (var c in r.Clients) job.Write(OutcomeLine(c));
        foreach (var n in r.Notes) job.Write("Lưu ý: " + n);
        if (r.Health is { } h)
            job.Write(h.Ok ? $"Kiểm: chạy được · {h.ToolCount} tool · {h.StartupMs} ms" : $"Kiểm: {HealthCodeText(h.Code)} — {h.Error}" + (h.Fix is null ? "" : $" (cách sửa: {h.Fix})"));
    }

    internal static string OutcomeLine(ClientOutcome c) => c.Ok
        ? $"Xong {c.Client}: đã ghi {c.Config}" + (c.Note is null ? "" : $" ({c.Note})") + " — đã sao lưu file cũ"
        : $"Lỗi {c.Client}: {c.Error}" + (c.ManualStep is null ? "" : $" Tự làm: {c.ManualStep}");

    [RelayCommand]
    private async Task CheckAsync()
    {
        if (Installed is not { } item) return;
        Busy = true;
        var job = _main.Activity.Run($"Kiểm {Title}", async (job, ct) =>
        {
            var h = await _main.Services.DbAsync(conn => _main.Services.Setup(conn).CheckInstalledAsync(item, _main.Services.Env, ct));
            Health = h;
            job.Write(HealthText);
            job.Summary = $"{Title}: {StatusText}";
            if (!h.Ok) job.Fail(job.Summary);
        });
        await job.Completion;
        Busy = false;
    }

    /// <summary>Nút sửa của J3.</summary>
    [RelayCommand]
    private async Task FixAsync()
    {
        if (Health is not { Ok: false } h) return;
        switch (h.Code)
        {
            case HealthCode.MissingRuntime or HealthCode.CommandNotFound:
                if (h.Fix is { } fix) await _main.Host.CopyAsync(fix);
                break;
            case HealthCode.MissingEnv or HealthCode.Unauthorized:
                IsExpanded = true;
                ReenterMode = true;
                break;
            default:
                await CheckAsync();
                break;
        }
    }

    /// <summary>Đang nhập lại giá trị (sau lỗi thiếu biến / 401): nút chính thành "Lưu và nối lại".</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPrimary))]
    private bool _reenterMode;

    [RelayCommand]
    private async Task SaveValuesAsync()
    {
        if (Installed is not { } item || _plan is null) return;
        var values = Values();
        var plan = _plan;
        Busy = true;
        var job = _main.Activity.Run($"Nối lại {Title}", async (job, ct) =>
        {
            var missing = await _main.Services.DbAsync(conn => _main.Services.Lifecycle(conn).ApplyMcpUpdateAsync(item.Id, plan.Plan, plan.Identifier, values, ct));
            if (missing.Count > 0) { Error = $"Thiếu giá trị: {string.Join(", ", missing)}."; job.Fail(Error); return; }
            job.Write("Đã ghi lại vào mọi client đã nối.");
            await _main.RefreshInstalledAsync();
        });
        await job.Completion;
        Busy = false;
        ReenterMode = false;
        if (job.State == JobState.Done && _main.Services.CheckAfterInstall) await CheckAsync();
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (Installed is not { } item) return;
        if (!ConfirmRemove) { ConfirmRemove = true; return; }
        ConfirmRemove = false;
        Busy = true;
        var job = _main.Activity.Run($"Gỡ {Title}", async (job, ct) =>
        {
            var notes = await _main.Services.DbAsync(conn => _main.Services.Lifecycle(conn).RemoveAsync(item.Id, ct));
            foreach (var n in notes) job.Write(n);
            job.Summary = $"Đã gỡ {Title}";
            Health = null;
            await _main.RefreshInstalledAsync();
        });
        await job.Completion;
        Busy = false;
    }

    [RelayCommand]
    private Task CopyCommandAsync() => _main.Host.CopyAsync(CommandText);

    [RelayCommand]
    private async Task OpenSourceAsync()
    {
        if (RepositoryUrl is { } u) await _main.Host.OpenAsync(u);
    }

    public bool HasSource => RepositoryUrl is not null;
    public bool IsGitHub => IsGitHubUrl(RepositoryUrl);

    /// <summary>Tên biểu tượng (khoá trong <c>Theme/Icons.axaml</c>) của nút mở nguồn.</summary>
    public string SourceIcon => IsGitHub ? "IcGithub" : "IcExternal";
    public string SourceTip => IsGitHub ? "Mở repo trên GitHub" : "Mở trang nguồn";
}
