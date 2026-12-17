using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

/// <summary>
/// Claude Code (T-207). Chuyển từ v1 <c>ClaudeCodeClient.cs</c>/<c>ClaudeCode.cs</c>: đọc <c>~/.claude.json</c> (hoặc
/// <c>$CLAUDE_CONFIG_DIR/.claude.json</c>), ghi qua CLI vì Claude Code tự quản file đó. v2 dùng <c>claude mcp add-json --scope … &lt;tên&gt; -</c>
/// với JSON qua stdin để bí mật không nằm trên dòng lệnh. Đã chạy thật với Claude Code 2.1.351 (research §6):
/// tên chỉ gồm chữ, số, <c>-</c>, <c>_</c>; thêm trùng tên bị từ chối nên gỡ trước; trong một phiên Claude Code, đọc stdin bị từ chối.
/// Phạm vi dự án ghi <c>--scope local</c> (như v1: riêng máy, lưu ở <c>projects[&lt;thư mục&gt;]</c>, không vào file commit được).
/// </summary>
public sealed partial class ClaudeCodeClient(string? configPath = null, Func<string?>? findCli = null) : IClientAdapter
{
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(60);

    public string Id => "claude-code";
    public string DisplayName => "Claude Code";
    public bool SupportsProject => true;
    public bool Supports(SpecType type) => true;

    public static string DefaultConfigPath()
    {
        var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return string.IsNullOrEmpty(dir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json")
            : Path.Combine(dir, ".claude.json");
    }

    private string Config => configPath ?? DefaultConfigPath();
    private string? Cli() => findCli is not null ? findCli() : RuntimeProbe.Probe(Runtime.Claude, readVersion: false).Path;

    public ClientPresence Detect() => new(Cli() is not null || File.Exists(Config), Config);
    public string? ConfigPath(ClientScope scope) => Config;

    /// <summary>Tên hợp lệ cho Claude Code (CLI báo "Names can only contain letters, numbers, hyphens, and underscores").</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex ValidName();

    public IReadOnlyList<ClientEntry> Read(ClientScope scope)
    {
        if (!File.Exists(Config)) return [];
        JsonObject? root;
        try { root = JsonNode.Parse(File.ReadAllText(Config)) as JsonObject; }
        catch (JsonException e) { throw new InvalidDataException($"Không đọc được cấu hình Claude Code {Config}: {e.Message}", e); }
        if (root is null) return [];
        var list = new List<ClientEntry>();
        if (scope.Kind == ScopeKind.User) Collect(root["mcpServers"], list);
        else foreach (var key in ProjectKeys(root, scope.ProjectDir!)) Collect(root["projects"]![key]?["mcpServers"], list);
        return list;
    }

    private static void Collect(JsonNode? servers, List<ClientEntry> into)
    {
        if (servers is not JsonObject o) return;
        foreach (var (name, node) in o)
            if (node is JsonObject e && EntryJson.ToSpec(name, e) is { } spec && into.All(x => x.Name != name)) into.Add(new ClientEntry(name, spec));
    }

    /// <summary>Các khoá trong <c>projects</c> trỏ tới cùng thư mục (Claude Code lưu theo thư mục lúc chạy: <c>C:/a</c> và <c>c:\a</c> là hai khoá).</summary>
    private static List<string> ProjectKeys(JsonObject root, string dir)
    {
        if (root["projects"] is not JsonObject projects) return [];
        var want = Normalize(dir);
        return projects.Select(p => p.Key).Where(k => Normalize(k) == want).ToList();
    }

    private static string Normalize(string path)
    {
        var p = path.Replace('\\', '/').TrimEnd('/');
        return OperatingSystem.IsWindows() ? p.ToLowerInvariant() : p;
    }

    public async Task<string?> WriteAsync(ClientScope scope, ServerRunSpec spec, CancellationToken ct = default)
    {
        if (!IsValidName(spec.Name)) throw new ArgumentException($"Tên '{spec.Name}' không hợp lệ cho Claude Code (chỉ chữ, số, -, _).");
        var json = Json(spec);
        var cli = Cli() ?? throw new ClientUnavailableException("Không tìm thấy lệnh claude (Claude Code CLI). Cài Claude Code rồi thử lại.",
            ManualStep(scope, spec.Name));
        if (Read(scope).Any(e => e.Name == spec.Name)) await RemoveWith(cli, scope, spec.Name, ct);
        try { await Run(cli, ["mcp", "add-json", "--scope", ScopeArg(scope), spec.Name, "-"], json, Cwd(scope), ct); }
        catch (InvalidOperationException e) when (e.Message.Contains("inside a Claude Code session", StringComparison.OrdinalIgnoreCase))
        {
            // Claude Code không cho đọc JSON từ stdin trong một phiên của nó (lời nhắc quyền sẽ không hiện server). Toolbox không lách.
            throw new ClientUnavailableException("Claude Code từ chối ghi khi Toolbox được chạy bên trong một phiên Claude Code.",
                "Chạy lại lệnh toolbox (hoặc bấm Nối trong giao diện) từ terminal thường, ngoài phiên Claude Code.");
        }
        return null;
    }

    public async Task RemoveAsync(ClientScope scope, string name, CancellationToken ct = default)
    {
        if (Read(scope).All(e => e.Name != name)) return;
        var cli = Cli() ?? throw new ClientUnavailableException("Không tìm thấy lệnh claude.", $"claude mcp remove --scope {ScopeArg(scope)} {name}");
        await RemoveWith(cli, scope, name, ct);
    }

    private async Task RemoveWith(string cli, ClientScope scope, string name, CancellationToken ct)
    {
        if (scope.Kind == ScopeKind.User)
        {
            await Run(cli, ["mcp", "remove", "--scope", "user", name], null, Cwd(scope), ct);
            return;
        }
        // v1: gỡ ở mọi cách viết của thư mục đang có server này.
        var root = JsonNode.Parse(File.ReadAllText(Config)) as JsonObject;
        foreach (var key in root is null ? [] : ProjectKeys(root, scope.ProjectDir!))
            if (root!["projects"]![key]?["mcpServers"]?[name] is not null)
                await Run(cli, ["mcp", "remove", "--scope", "local", name], null, key, ct);
    }

    private static string ScopeArg(ClientScope s) => s.Kind == ScopeKind.User ? "user" : "local";
    private static string Cwd(ClientScope s) => s.ProjectDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string ManualStep(ClientScope scope, string name) =>
        (scope.ProjectDir is null ? "" : $"cd \"{scope.ProjectDir}\"\n") + $"claude mcp add-json --scope {ScopeArg(scope)} {name} '<json>'";

    internal static string Json(ServerRunSpec spec)
    {
        var o = EntryJson.FromSpec(spec, JsonDialect.Standard);
        if (spec.Type == SpecType.Stdio) o.Insert(0, "type", "stdio"); // dạng Claude Code tự lưu (đã kiểm)
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) o.WriteTo(w);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async Task Run(string cli, string[] args, string? stdin, string cwd, CancellationToken ct)
    {
        var r = await ClaudeCli.RunAsync(cli, args, stdin, cwd, CliTimeout, ct);
        if (r.ExitCode != 0)
            throw new InvalidOperationException($"claude {string.Join(' ', args.Take(2))}: {(r.Stderr + "\n" + r.Stdout).Trim()}");
    }
}
