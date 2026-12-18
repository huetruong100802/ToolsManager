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
        RefreshShim();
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
        await RefreshAgentsAsync();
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

    // ---- T-601: nhập dữ liệu v1 ----

    [ObservableProperty]
    private string _v1Dir = Toolbox.Core.Migration.V1Import.DefaultDir();

    [ObservableProperty]
    private string? _importV1Text;

    [ObservableProperty]
    private string? _importV1Error;

    public string? ImportV1Report { get; private set; }

    [RelayCommand]
    public async Task ImportV1Async()
    {
        ImportV1Error = null;
        var dir = V1Dir.Trim();
        if (!Toolbox.Core.Migration.V1Import.LooksLikeV1(dir))
        {
            ImportV1Error = $"Không thấy tools.json, workspaces.json hay agents.json trong {dir}.";
            return;
        }
        try
        {
            var data = _main.Services.Paths.DataDir;
            var report = await _main.Services.Db(conn => Toolbox.Core.Migration.V1Import.Run(conn, dir, data));
            ImportV1Report = report.ReportPath;
            ImportV1Text = $"Đã chuyển {report.Imported} mục, bỏ qua {report.Skipped}. Dự án nhập vào chưa được tin.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or FormatException or InvalidOperationException)
        {
            ImportV1Error = ex.Message;
            return;
        }
        await RefreshAsync();
        await _main.Discover.RefreshAsync();
    }

    [RelayCommand]
    private Task OpenImportReportAsync() => ImportV1Report is null ? Task.CompletedTask : _main.Host.OpenAsync(ImportV1Report);
}

/// <summary>
/// Một agent trong Cài đặt (T-501, R-52): phạm vi, chế độ chạy, lần cuối kết nối, lệnh đã "luôn cho". Chỉ giao diện đổi được
/// các thứ này; agent không tự cấp quyền.
/// </summary>
public sealed partial class AgentRowViewModel : ObservableObject
{
    private readonly SettingsViewModel _owner;
    private bool _loading = true;

    internal AgentRowViewModel(SettingsViewModel owner, Toolbox.Core.Agents.AgentRecord agent, int allowed)
    {
        _owner = owner;
        Agent = agent;
        Allowed = allowed;
        Mode = SettingsViewModel.ModeNames[(int)agent.Mode];
        // Client mặc định đoán theo tên client lúc bắt tay MCP hoặc tên agent (codex → Codex…); không đoán được thì Claude Code.
        var hint = (agent.ClientName + " " + agent.Name).ToLowerInvariant();
        _skillClient = SkillClientNames.FirstOrDefault(kv => hint.Contains(kv.Value, StringComparison.Ordinal)).Key ?? SkillClients[0];
        _loading = false;
        RefreshSkill();
    }

    // ---------------- skill toolbox (T-504) ----------------

    private static readonly Dictionary<string, string> SkillClientNames = new()
    {
        ["Claude Code"] = "claude-code", ["Codex"] = "codex", ["Cursor"] = "cursor", ["VS Code"] = "vscode",
    };

    /// <summary>Client có thư mục skill (Claude Desktop không có).</summary>
    public IReadOnlyList<string> SkillClients { get; } = ["Claude Code", "Codex", "Cursor", "VS Code"];

    [ObservableProperty]
    private string _skillClient;

    [ObservableProperty]
    private string _skillText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SkillButtonText))]
    private bool _skillInstalled;

    [ObservableProperty]
    private string? _skillError;

    public string SkillButtonText => SkillInstalled ? "Cài lại skill" : "Cài skill toolbox";

    partial void OnSkillClientChanged(string value)
    {
        if (!_loading && value is not null) RefreshSkill();
    }

    private string ClientId => SkillClientNames.GetValueOrDefault(SkillClient ?? "", "claude-code");

    public void RefreshSkill()
    {
        try
        {
            var st = Toolbox.Core.Agents.ToolboxSkill.Status(Agent, ClientId);
            SkillInstalled = st.Installed || st.OtherAgent;
            SkillText = st.Installed ? $"Skill toolbox đã cài cho {SkillClient}: {string.Join(", ", st.Dirs)}"
                : st.OtherAgent ? $"Skill toolbox ở {SkillClient} đang ghi tên agent khác hoặc bản cũ; bấm Cài lại."
                : st.Foreign ? $"{SkillClient} đã có skill toolbox không do Toolbox tạo."
                : $"Chưa cài skill toolbox cho {SkillClient}. Skill dạy agent dùng lệnh toolbox (cần cài lệnh toolbox bên dưới).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            SkillError = ex.Message;
        }
    }

    [RelayCommand]
    public void InstallSkill()
    {
        SkillError = null;
        try
        {
            var (err, _) = Toolbox.Core.Agents.ToolboxSkill.Install(Agent, ClientId);
            SkillError = err;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            SkillError = ex.Message;
        }
        RefreshSkill();
    }

    [RelayCommand]
    public void RemoveSkill()
    {
        SkillError = null;
        try { Toolbox.Core.Agents.ToolboxSkill.Remove(Agent, ClientId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SkillError = ex.Message; }
        RefreshSkill();
    }

    public Toolbox.Core.Agents.AgentRecord Agent { get; }
    public IReadOnlyList<string> Modes => SettingsViewModel.ModeNames;
    public string Name => Agent.Name;

    /// <summary>Lệnh MCP để cấu hình trong client của agent này (T-502), chỉ đọc, chép được.</summary>
    public string McpCommand => $"{Quote(Environment.ProcessPath ?? "toolbox")} mcp --agent {Quote(Agent.Name)}";

    private static string Quote(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;
    public int Allowed { get; }
    public bool HasAllowed => Allowed > 0;
    public string ForgetText => $"Quên {Allowed} lệnh đã cho luôn";

    public string Meta
    {
        get
        {
            var scope = Agent.IsGlobal ? "Toàn máy" : "Dự án " + Agent.ProjectPath;
            var seen = Agent.LastSeenAt is { } t
                ? (Toolbox.Core.Agents.AgentPresence.IsConnected(Agent, DateTime.UtcNow) ? "đang kết nối" : "lần cuối " + t.ToLocalTime().ToString("dd/MM HH:mm"))
                : "chưa kết nối";
            var client = Agent.ClientName is { } c ? $" · {c} {Agent.ClientVersion}".TrimEnd() : "";
            return $"{scope} · {seen}{client}";
        }
    }

    [ObservableProperty]
    private string _mode;

    partial void OnModeChanged(string value)
    {
        // ComboBox đặt null khi dựng lại danh sách: bỏ qua giá trị lạ, không coi là "tự chạy".
        var i = Array.IndexOf(SettingsViewModel.ModeNames, value);
        if (_loading || i < 0 || i == (int)Agent.Mode) return;
        var mode = (Toolbox.Core.Agents.AgentMode)i;
        _ = _owner.ChangeAsync(conn => new Toolbox.Core.Agents.AgentStore(conn).SetMode(Agent.Id, mode));
    }

    [RelayCommand]
    private Task ForgetAsync() => _owner.ChangeAsync(conn => new Toolbox.Core.Agents.AgentStore(conn).ForgetAllowed(Agent.Id) > 0);

    [RelayCommand]
    private Task RemoveAsync() => _owner.ChangeAsync(conn => new Toolbox.Core.Agents.AgentStore(conn).Remove(Agent.Id));
}

public sealed partial class SettingsViewModel
{
    /// <summary>Tên chế độ theo thứ tự <see cref="Toolbox.Core.Agents.AgentMode"/>.</summary>
    internal static readonly string[] ModeNames = ["Tự chạy task", "Hỏi trước mỗi lần chạy", "Không cho chạy"];
    public IReadOnlyList<string> AgentModes => ModeNames;

    public ObservableCollection<AgentRowViewModel> Agents { get; } = [];
    public bool HasAgents => Agents.Count > 0;

    [ObservableProperty]
    private string _newAgentName = "";

    [ObservableProperty]
    private string _newAgentMode = ModeNames[(int)Toolbox.Core.Agents.AgentMode.Ask];

    /// <summary>Agent mới chỉ thấy dự án đang mở (mặc định khi có dự án) hay toàn máy.</summary>
    [ObservableProperty]
    private bool _newAgentProjectScope;

    [ObservableProperty]
    private string? _agentError;

    public bool CanScopeProject => _main.Project.Path is not null;
    public string ProjectScopeText => _main.Project.Path is { } p ? "Chỉ dự án " + System.IO.Path.GetFileName(p) : "Chỉ dự án (chưa mở dự án)";

    internal async Task RefreshAgentsAsync()
    {
        var rows = await _main.Services.Db(conn =>
        {
            var store = new Toolbox.Core.Agents.AgentStore(conn);
            return store.All().Select(a => (a, store.AllowedRuns(a.Id).Count)).ToList();
        });
        Agents.Clear();
        foreach (var (a, n) in rows) Agents.Add(new AgentRowViewModel(this, a, n));
        OnPropertyChanged(nameof(HasAgents));
        OnPropertyChanged(nameof(CanScopeProject));
        OnPropertyChanged(nameof(ProjectScopeText));
        // Mặc định: agent mới chỉ thấy dự án đang mở (an toàn hơn toàn máy); không đè lựa chọn khi đang gõ dở.
        if (NewAgentName.Length == 0 || !CanScopeProject) NewAgentProjectScope = CanScopeProject;
    }

    internal async Task ChangeAsync(Func<Microsoft.Data.Sqlite.SqliteConnection, bool> change)
    {
        await _main.Services.Db(change);
        await RefreshAgentsAsync();
    }

    [RelayCommand]
    public async Task AddAgentAsync()
    {
        AgentError = null;
        var name = NewAgentName.Trim();
        if (name.Length == 0) { AgentError = "Đặt tên cho agent, ví dụ claude-code."; return; }
        var project = NewAgentProjectScope ? _main.Project.Path : null;
        var i = Array.IndexOf(ModeNames, NewAgentMode);
        var mode = i < 0 ? Toolbox.Core.Agents.AgentMode.Ask : (Toolbox.Core.Agents.AgentMode)i;
        try { await _main.Services.Db(conn => new Toolbox.Core.Agents.AgentStore(conn).Add(name, project, mode)); }
        catch (InvalidOperationException ex) { AgentError = ex.Message; return; }
        NewAgentName = "";
        await RefreshAgentsAsync();
    }
}

/// <summary>T-503: lệnh <c>toolbox</c> trên PATH để agent và người dùng gọi từ terminal. Chỉ cài/gỡ từ đây (§11 P5).</summary>
public sealed partial class SettingsViewModel
{
    [ObservableProperty]
    private string _shimText = "";

    [ObservableProperty]
    private string? _shimHint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShimButtonText))]
    private bool _shimInstalled;

    public string ShimButtonText => ShimInstalled ? "Cài lại" : "Cài lệnh toolbox";

    [ObservableProperty]
    private string? _shimError;

    public void RefreshShim()
    {
        try
        {
            var shim = _main.Services.Shim();
            var st = shim.Status();
            ShimInstalled = st.Installed;
            ShimText = st.Installed ? $"Đã cài ở {st.Dir}" : st.Foreign ? $"{st.Dir} đã có file toolbox không do Toolbox tạo" : $"Chưa cài · sẽ ghi vào {st.Dir}";
            ShimHint = st.Installed && !st.DirOnPath
                ? (OperatingSystem.IsWindows() ? "Mở lại terminal để thấy lệnh toolbox (PATH mới chỉ có ở cửa sổ mở sau)." : $"{st.Dir} chưa có trong PATH: thêm vào file cấu hình shell, ví dụ export PATH=\"{st.Dir}:$PATH\".")
                : st.Installed && st.Target != shim.Target ? "Shim đang trỏ tới exe khác; bấm Cài lại." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShimText = "Không đọc được trạng thái shim";
            ShimError = ex.Message;
        }
    }

    [RelayCommand]
    public void InstallShim()
    {
        ShimError = null;
        try
        {
            var shim = _main.Services.Shim();
            if (shim.Install() is { } err) { ShimError = err; return; }
            _main.Services.SetUserPath?.Invoke(shim.Dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShimError = ex.Message;
        }
        RefreshShim();
    }

    [RelayCommand]
    public void RemoveShim()
    {
        ShimError = null;
        try
        {
            var shim = _main.Services.Shim();
            shim.Remove();
            _main.Services.SetUserPath?.Invoke(shim.Dir, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShimError = ex.Message;
        }
        RefreshShim();
    }
}
