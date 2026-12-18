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
            if (Server.Value.TryGetProperty("repository", out var repo) && repo.ValueKind == JsonValueKind.Object &&
                repo.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                RepositoryUrl = url.GetString();
        }
    }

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
    public string SourceText => Hit.SourceId == RegistrySync.OfficialSourceId ? "registry chính thức" : Hit.SourceId;
    public string Meta => string.Join(" · ", new[] { KindText, RunText, Hit.Version is { } v ? "v" + v : null, SourceText }.Where(x => !string.IsNullOrEmpty(x)));
    public bool IsMcp => Hit.Kind == CatalogKind.Mcp;

    // ---------------- trạng thái ----------------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(PrimaryText), nameof(IsInstalled), nameof(HasHealthError), nameof(HealthText), nameof(StatusKind))]
    private InstalledItem? _installed;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText), nameof(HasHealthError), nameof(HealthText), nameof(FixText), nameof(StatusKind), nameof(ToolNames), nameof(HasTools))]
    private HealthResult? _health;

    public bool IsInstalled => Installed is not null;
    public bool HasHealthError => Health is { Ok: false };

    /// <summary>ok / warn / bad / none: chọn màu trạng thái (§5.7a: màu trạng thái chỉ khi mang nghĩa).</summary>
    public string StatusKind => Installed is null ? "none" : Health is null ? "none" : Health.Ok ? (Health.Code == HealthCode.Ok ? "ok" : "warn") : "bad";

    public string StatusText => Installed is null ? (Hit.Deprecated ? "Ngừng phát triển" : "Chưa cài")
        : Health is null ? "Đã cài" : Health.Ok ? "Chạy được" : "Lỗi";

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

    public string PrimaryText => !IsMcp ? "Xem nguồn" : Installed is null ? "Cài & Nối" : "Nối";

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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandText))]
    private OptionChoice? _option;

    public ObservableCollection<ClientChoice> Clients { get; } = [];
    public ObservableCollection<InputFieldViewModel> Inputs { get; } = [];
    public ObservableCollection<string> Notices { get; } = [];

    [ObservableProperty]
    private bool _projectScope;

    public bool CanUseProject => _main.Project.Path is not null;
    public string ProjectScopeText => _main.Project.Path is { } p ? "Dự án: " + Path.GetFileName(p) : "Dự án (chưa mở)";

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
        if (!value) { ConfirmRemove = false; return; }
        _main.Discover.CollapseOthers(this);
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
        foreach (var a in _main.Services.Adapters.Values)
        {
            var installed = a.Detect().Installed;
            var supports = a.Supports(plan.Plan.Spec.Type);
            var reason = !installed ? "chưa cài" : !supports ? $"không hỗ trợ {plan.Plan.Spec.Type}" : null;
            Clients.Add(new ClientChoice(a.Id, a.DisplayName, reason is null, reason) { IsChecked = reason is null });
        }
        OnPropertyChanged(nameof(HasInputs));
        OnPropertyChanged(nameof(HasNotices));
        OnPropertyChanged(nameof(HasClients));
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

    private Toolbox.Core.Clients.ClientScope Scope() =>
        ProjectScope && _main.Project.Path is { } p ? Toolbox.Core.Clients.ClientScope.Project(p) : Toolbox.Core.Clients.ClientScope.User;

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
    [ObservableProperty]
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
}
