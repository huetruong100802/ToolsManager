using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

/// <summary>Kết quả một lệnh <c>claude plugin … --json</c>.</summary>
/// <param name="Outcome"><c>ok</c>, <c>failed</c>, hoặc <c>needs-confirmation</c> khi marketplace khai báo một lệnh phải người xác nhận.</param>
/// <param name="ShownCommand">JSON nguyên văn của <c>shownCommand</c> để hiện cho người dùng (chỉ khi cần xác nhận).</param>
public sealed record PluginResult(string Outcome, string PluginId, string Message, string? FailureCode = null,
    string? ShownCommand = null, string? ShownCommandSha256 = null, string? OldVersion = null, string? NewVersion = null)
{
    public bool Ok => Outcome == "ok";
}

public sealed record InstalledPlugin(string Id, string? Version, string Scope, bool Enabled, string? InstallPath);

/// <summary>
/// Plugin Claude Code qua CLI (T-213, R-15). Toolbox không tự sửa file plugin của Claude Code. Định dạng <c>--json</c> lấy từ chạy thật
/// Claude Code 2.1.351 (research §6): <c>{command, outcome, plugin, pluginId, scope, message, failureCode?, …}</c>, mã thoát 1 khi thất bại.
/// Lệnh do marketplace khai báo (cài bằng lệnh, headersHelper) KHÔNG bao giờ được tự chấp nhận bằng <c>-y</c>: kết quả trả
/// <c>needs-confirmation</c> kèm lệnh; chỉ khi người dùng xác nhận mới chạy lại với <c>--accept-command &lt;sha256&gt;</c>
/// (cơ chế CLI mô tả trong <c>claude plugin install --help</c>; nhánh này chưa chạy thật vì chưa có marketplace mẫu khai báo lệnh).
/// </summary>
public sealed class ClaudePluginClient(Func<string?>? findCli = null)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    private string Cli() => (findCli is not null ? findCli() : RuntimeProbe.Probe(Runtime.Claude, readVersion: false).Path)
        ?? throw new ClientUnavailableException("Không tìm thấy lệnh claude (Claude Code CLI).", "Cài Claude Code rồi chạy: claude plugin install <plugin>@<marketplace>");

    private static string ScopeArg(ClientScope s) => s.Kind == ScopeKind.User ? "user" : "project";
    private static string Cwd(ClientScope s) => s.ProjectDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Cài <paramref name="plugin"/> (<c>tên@marketplace</c>, hoặc tên trần kèm <paramref name="marketplaceSource"/>).</summary>
    public Task<PluginResult> InstallAsync(string plugin, ClientScope scope, string? marketplaceSource = null, string? acceptCommandSha256 = null,
        CancellationToken ct = default)
    {
        var args = new List<string> { "plugin", "install", plugin, "--scope", ScopeArg(scope), "--json" };
        if (marketplaceSource is not null) args.AddRange(["--marketplace", marketplaceSource]);
        if (acceptCommandSha256 is not null) args.AddRange(["--accept-command", acceptCommandSha256]);
        return RunAsync(args, plugin, scope, ct);
    }

    public Task<PluginResult> UpdateAsync(string plugin, ClientScope scope, string? acceptCommandSha256 = null, CancellationToken ct = default)
    {
        var args = new List<string> { "plugin", "update", plugin, "--scope", ScopeArg(scope), "--json" };
        if (acceptCommandSha256 is not null) args.AddRange(["--accept-command", acceptCommandSha256]);
        return RunAsync(args, plugin, scope, ct);
    }

    public Task<PluginResult> UninstallAsync(string plugin, ClientScope scope, CancellationToken ct = default) =>
        RunAsync(["plugin", "uninstall", plugin, "--scope", ScopeArg(scope), "--json"], plugin, scope, ct);

    public async Task<IReadOnlyList<InstalledPlugin>> ListAsync(ClientScope scope, CancellationToken ct = default)
    {
        var r = await ClaudeCli.RunAsync(Cli(), ["plugin", "list", "--json"], null, Cwd(scope), Timeout, ct);
        if (r.ExitCode != 0) throw new InvalidOperationException("claude plugin list: " + (r.Stderr + "\n" + r.Stdout).Trim());
        if (JsonNode.Parse(r.Stdout) is not JsonArray arr) return [];
        return arr.OfType<JsonObject>()
            .Where(o => Str(o["id"]) is { } id && !id.EndsWith("@builtin", StringComparison.Ordinal))
            .Select(o => new InstalledPlugin(Str(o["id"])!, Str(o["version"]), Str(o["scope"]) ?? "user",
                o["enabled"] is JsonValue e && e.TryGetValue<bool>(out var b) && b, Str(o["installPath"])))
            .ToList();
    }

    private async Task<PluginResult> RunAsync(List<string> args, string plugin, ClientScope scope, CancellationToken ct)
    {
        var r = await ClaudeCli.RunAsync(Cli(), args, null, Cwd(scope), Timeout, ct);
        var line = r.Stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        JsonObject? o = null;
        if (line is not null)
            try { o = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { }
        if (o is null)
            return new PluginResult("failed", plugin, ((r.Stderr + "\n" + r.Stdout).Trim() is { Length: > 0 } m ? m : $"claude thoát với mã {r.ExitCode}."));

        var outcome = Str(o["outcome"]) ?? (r.ExitCode == 0 ? "ok" : "failed");
        string? shown = null, sha = null;
        if (o["shownCommand"] is JsonObject sc)
        {
            shown = sc.ToJsonString();
            sha = Str(sc["sha256"]);
            if (outcome != "ok") outcome = "needs-confirmation";
        }
        return new PluginResult(outcome, Str(o["pluginId"]) ?? Str(o["plugin"]) ?? plugin, Str(o["message"]) ?? "",
            Str(o["failureCode"]), shown, sha, Str(o["oldVersion"]) ?? Str(o["installedVersion"]), Str(o["newVersion"]) ?? Str(o["availableVersion"]));
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
