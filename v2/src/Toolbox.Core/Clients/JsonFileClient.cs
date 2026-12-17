using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

/// <summary>Cách một client viết mục server trong JSON.</summary>
public enum JsonDialect
{
    /// <summary>stdio <c>{command,args,env}</c>; từ xa <c>{type,url,headers}</c> (Claude Code, Claude Desktop).</summary>
    Standard,
    /// <summary>stdio thêm <c>"type": "stdio"</c> (v1: VS Code bắt buộc); từ xa <c>{type,url,headers}</c>.</summary>
    VsCode,
    /// <summary>stdio như Standard; từ xa <c>{url,headers}</c> không có type (add-mcp <c>transformCursorConfig</c>).</summary>
    Cursor,
}

/// <summary>
/// Client lưu server trong file JSON (Cursor, VS Code, Claude Desktop). Chuyển từ v1 <c>JsonFileClient.cs</c>; định dạng mục và
/// đường dẫn đối chiếu với <c>neondatabase/add-mcp</c> <c>src/agents.ts</c> (Apache-2.0, commit <c>36b2c27e</c>).
/// Chỉ thay mục của server được ghi; các khoá Toolbox không quản (<c>disabled</c>…) của mục cũ được giữ; sao lưu trước khi ghi (giữ 20 bản);
/// file có chú thích thì không ghi (như v1) để khỏi mất chú thích của người dùng.
/// </summary>
public sealed class JsonFileClient(string id, string displayName, Func<string> userPath, string? projectFile, string serversKey,
    JsonDialect dialect, SpecType[] supported, Func<bool> detect, string backupDir) : IClientAdapter
{
    private static readonly string[] OwnedKeys = ["type", "command", "args", "env", "url", "headers"];

    public string Id => id;
    public string DisplayName => displayName;
    public bool SupportsProject => projectFile is not null;
    public bool Supports(SpecType type) => supported.Contains(type);
    public ClientPresence Detect() => new(detect(), userPath());

    public string? ConfigPath(ClientScope scope) => scope.Kind == ScopeKind.User
        ? userPath()
        : projectFile is null ? null : Path.Combine(scope.ProjectDir!, projectFile);

    public IReadOnlyList<ClientEntry> Read(ClientScope scope)
    {
        var path = ConfigPath(scope);
        if (path is null || !File.Exists(path)) return [];
        var root = Load(path, out _);
        if (root?[serversKey] is not JsonObject servers) return [];
        var list = new List<ClientEntry>();
        foreach (var (name, node) in servers)
            if (node is JsonObject o && EntryJson.ToSpec(name, o) is { } spec) list.Add(new ClientEntry(name, spec));
        return list;
    }

    public Task<string?> WriteAsync(ClientScope scope, ServerRunSpec spec, CancellationToken ct = default)
    {
        if (!Supports(spec.Type)) throw new NotSupportedException($"{displayName} không nhận server kiểu {spec.Type}.");
        var path = ConfigPath(scope) ?? throw new NotSupportedException($"{displayName} không có cấu hình theo dự án.");
        var existed = File.Exists(path);
        var root = LoadForWrite(path);
        if (root[serversKey] is not JsonObject servers) root[serversKey] = servers = new JsonObject();

        var entry = EntryJson.FromSpec(spec, dialect);
        if (servers[spec.Name] is JsonObject old)
            foreach (var (k, v) in old.ToList())
                if (!OwnedKeys.Contains(k) && !entry.ContainsKey(k)) entry[k] = v?.DeepClone();
        servers[spec.Name] = entry;
        Save(path, root);
        return Task.FromResult(scope.Kind == ScopeKind.Project && !existed ? GitExclude.Add(scope.ProjectDir!, projectFile!) : null);
    }

    public Task RemoveAsync(ClientScope scope, string name, CancellationToken ct = default)
    {
        var path = ConfigPath(scope);
        if (path is null || !File.Exists(path)) return Task.CompletedTask;
        var root = LoadForWrite(path);
        if (root[serversKey] is JsonObject servers && servers.Remove(name)) Save(path, root);
        return Task.CompletedTask;
    }

    private static JsonObject? Load(string path, out bool hadComments)
    {
        var bytes = File.ReadAllBytes(path);
        hadComments = HasComments(bytes);
        if (bytes.Length == 0 || Encoding.UTF8.GetString(bytes).Trim().Length == 0) return new JsonObject();
        try
        {
            return JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                as JsonObject ?? throw new InvalidDataException($"{path} không phải object JSON.");
        }
        catch (JsonException e) { throw new InvalidDataException($"Không đọc được {path}: {e.Message}", e); }
    }

    private static JsonObject LoadForWrite(string path)
    {
        if (!File.Exists(path)) return new JsonObject();
        var root = Load(path, out var hadComments)!;
        if (hadComments)
            throw new InvalidDataException($"{path} có chú thích (//). Toolbox không ghi đè để khỏi mất chú thích của bạn; hãy tự thêm mục server.");
        return root;
    }

    private static bool HasComments(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        try
        {
            while (reader.Read()) if (reader.TokenType == JsonTokenType.Comment) return true;
        }
        catch (JsonException) { }
        return false;
    }

    private void Save(string path, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (File.Exists(path)) ConfigBackup.Save(backupDir, id, path);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            root.WriteTo(w);
        ms.WriteByte((byte)'\n');
        ConfigBackup.WriteAtomic(path, ms.ToArray());
    }

    // ---------- Các client (đường dẫn: v1 + add-mcp getPlatformPaths) ----------

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>add-mcp: Windows <c>%APPDATA%</c>, macOS <c>~/Library/Application Support</c>, Linux <c>$XDG_CONFIG_HOME</c> hoặc <c>~/.config</c>.</summary>
    internal static string AppSupport()
    {
        if (OperatingSystem.IsWindows()) return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (OperatingSystem.IsMacOS()) return Path.Combine(Home, "Library", "Application Support");
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return string.IsNullOrEmpty(xdg) ? Path.Combine(Home, ".config") : xdg;
    }

    public static JsonFileClient Cursor(string backupDir) => new("cursor", "Cursor",
        () => Path.Combine(Home, ".cursor", "mcp.json"), Path.Combine(".cursor", "mcp.json"), "mcpServers", JsonDialect.Cursor,
        [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => Directory.Exists(Path.Combine(Home, ".cursor")), backupDir);

    public static JsonFileClient VsCode(string backupDir) => new("vscode", "VS Code",
        () => Path.Combine(AppSupport(), "Code", "User", "mcp.json"), Path.Combine(".vscode", "mcp.json"), "servers", JsonDialect.VsCode,
        [SpecType.Stdio, SpecType.Http, SpecType.Sse], () => Directory.Exists(Path.Combine(AppSupport(), "Code", "User")), backupDir);

    /// <summary>Chỉ stdio: add-mcp ghi "Claude Desktop only supports local (stdio) servers via its config file".</summary>
    public static JsonFileClient ClaudeDesktop(string backupDir) => new("claude-desktop", "Claude Desktop",
        ClaudeDesktopConfig, null, "mcpServers", JsonDialect.Standard,
        [SpecType.Stdio], () => Directory.Exists(Path.GetDirectoryName(ClaudeDesktopConfig())), backupDir);

    /// <summary>v1: bản MSIX đọc cấu hình trong thư mục ảo hoá của gói (<c>%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude</c>).</summary>
    private static string ClaudeDesktopConfig()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                var pkg = Directory.Exists(packages) ? Directory.GetDirectories(packages, "Claude_*").FirstOrDefault() : null;
                var roaming = pkg is null ? null : Path.Combine(pkg, "LocalCache", "Roaming", "Claude");
                if (roaming is not null && Directory.Exists(roaming)) return Path.Combine(roaming, "claude_desktop_config.json");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return Path.Combine(AppSupport(), "Claude", "claude_desktop_config.json");
    }
}

/// <summary>Chuyển giữa <see cref="ServerRunSpec"/> và mục JSON của client.</summary>
internal static class EntryJson
{
    public static JsonObject FromSpec(ServerRunSpec s, JsonDialect dialect)
    {
        var o = new JsonObject();
        if (s.Type == SpecType.Stdio)
        {
            if (dialect == JsonDialect.VsCode) o["type"] = "stdio";
            o["command"] = s.Command;
            o["args"] = new JsonArray(s.Args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray());
            if (s.Env.Count > 0) o["env"] = Map(s.Env);
        }
        else
        {
            if (dialect != JsonDialect.Cursor) o["type"] = s.Type == SpecType.Sse ? "sse" : "http";
            o["url"] = s.Url;
            if (s.Headers.Count > 0) o["headers"] = Map(s.Headers);
        }
        return o;
    }

    /// <summary>Đọc mục; có <c>url</c> là server từ xa (<c>type: "sse"</c> thì SSE), có <c>command</c> là stdio; còn lại bỏ qua.</summary>
    public static ServerRunSpec? ToSpec(string name, JsonObject o)
    {
        var type = Str(o["type"]);
        if (Str(o["url"]) is { } url)
            return new ServerRunSpec(name, type == "sse" ? SpecType.Sse : SpecType.Http, null, [], new Dictionary<string, string>(), url, Dict(o["headers"]));
        if (Str(o["command"]) is { } cmd)
            return new ServerRunSpec(name, SpecType.Stdio, cmd,
                o["args"] is JsonArray arr ? arr.Select(Str).Where(x => x is not null).Select(x => x!).ToList() : [],
                Dict(o["env"]), null, new Dictionary<string, string>());
        return null;
    }

    private static JsonObject Map(IReadOnlyDictionary<string, string> map)
    {
        var o = new JsonObject();
        foreach (var (k, v) in map) o[k] = v;
        return o;
    }

    private static Dictionary<string, string> Dict(JsonNode? n)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (n is JsonObject o) foreach (var (k, v) in o) if (Str(v) is { } s) d[k] = s;
        return d;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>Sao lưu file cấu hình trước khi ghi (R-20, giữ 20 bản mới nhất mỗi client) và ghi nguyên tử.</summary>
public static class ConfigBackup
{
    public const int Keep = 20;

    public static string Save(string backupRoot, string clientId, string file)
    {
        var dir = Path.Combine(backupRoot, clientId);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Path.GetFileName(file)}");
        File.Copy(file, dest, overwrite: true);
        foreach (var old in new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(Keep))
            old.Delete();
        return dest;
    }

    public static void WriteAtomic(string path, byte[] content)
    {
        var temp = path + ".toolbox.tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>v1 <c>GitExclude</c>: file cấu hình dự án do Toolbox tạo có thể chứa bí mật, thêm vào <c>.git/info/exclude</c> để không bị commit.</summary>
internal static class GitExclude
{
    public static string? Add(string workspace, string relativeFile, string comment = "cấu hình MCP riêng của máy này")
    {
        try
        {
            var gitDir = Path.Combine(workspace, ".git");
            if (!Directory.Exists(gitDir))
                return File.Exists(gitDir) ? $"Đã tạo {relativeFile}. Đây là worktree: đừng commit file này (có thể chứa bí mật)." : null;
            var exclude = Path.Combine(gitDir, "info", "exclude");
            var pattern = "/" + relativeFile.Replace('\\', '/');
            var lines = File.Exists(exclude) ? File.ReadAllLines(exclude) : [];
            if (lines.Any(l => l.Trim() == pattern)) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
            var prefix = File.Exists(exclude) && new FileInfo(exclude).Length > 0 && !File.ReadAllText(exclude).EndsWith('\n') ? "\n" : "";
            File.AppendAllText(exclude, prefix + "# Toolbox: " + comment + "\n" + pattern + "\n", new UTF8Encoding(false));
            return $"Đã thêm {pattern} vào .git/info/exclude để file không bị commit.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Không ghi được .git/info/exclude ({e.Message}); đừng commit {relativeFile}.";
        }
    }
}
