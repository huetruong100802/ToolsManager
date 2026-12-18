using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Core.Install;

/// <summary>Một mục <c>user_config</c> của MCPB (để dựng form, R-13).</summary>
public sealed record McpbConfigOption(string Key, string Type, string Title, string? Description, bool Required, bool Sensitive,
    bool Multiple, IReadOnlyList<string>? Default, double? Min, double? Max);

/// <summary>
/// Cài gói MCPB (T-205): tải file <c>.mcpb</c>, đối chiếu <c>fileSha256</c>, giải nén, đọc <c>manifest.json</c>, dựng cách chạy.
/// Dựng cách chạy chép theo SDK chính thức <c>modelcontextprotocol/mcpb</c> <c>src/shared/config.ts</c>
/// (<c>getMcpConfigForManifest</c>, <c>replaceVariables</c>, <c>hasRequiredConfigMissing</c>; MIT/Apache-2.0, commit <c>d66d7328</c>).
/// Định dạng theo <c>MANIFEST.md</c> cùng repo.
/// </summary>
public static partial class McpbInstaller
{
    /// <summary>Tải, kiểm sha256 (bắt buộc với mcpb theo schema <c>server.json</c>), giải nén vào <paramref name="destDir"/> (xoá cũ trước).</summary>
    public static async Task<string> DownloadAndExtractAsync(string url, string? fileSha256, string destDir, HttpClient http, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(fileSha256)) throw new InvalidDataException("Gói mcpb thiếu fileSha256, không cài.");
        var bytes = await http.GetByteArrayAsync(url, ct);
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, fileSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 của file tải về ({actual}) khác fileSha256 trong server.json ({fileSha256}).");
        Extract(bytes, destDir);
        return destDir;
    }

    /// <summary>Giải nén; <see cref="ZipFile.ExtractToDirectory(Stream, string)"/> chặn mục trỏ ra ngoài thư mục đích.</summary>
    public static void Extract(byte[] mcpb, string destDir)
    {
        if (Directory.Exists(destDir)) Directory.Delete(destDir, true);
        Directory.CreateDirectory(destDir);
        using var ms = new MemoryStream(mcpb);
        ZipFile.ExtractToDirectory(ms, destDir);
        if (!File.Exists(Path.Combine(destDir, "manifest.json"))) throw new InvalidDataException("Gói mcpb không có manifest.json.");
    }

    public static JsonElement ReadManifest(string extensionDir)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(extensionDir, "manifest.json")));
        return doc.RootElement.Clone();
    }

    public static IReadOnlyList<McpbConfigOption> ConfigOptions(JsonElement manifest)
    {
        var list = new List<McpbConfigOption>();
        if (!manifest.TryGetProperty("user_config", out var uc) || uc.ValueKind != JsonValueKind.Object) return list;
        foreach (var p in uc.EnumerateObject())
        {
            var o = p.Value;
            list.Add(new McpbConfigOption(p.Name, Str(o, "type") ?? "string", Str(o, "title") ?? p.Name, Str(o, "description"),
                Bool(o, "required"), Bool(o, "sensitive"), Bool(o, "multiple"),
                o.TryGetProperty("default", out var d) ? ToStrings(d) : null, Num(o, "min"), Num(o, "max")));
        }
        return list;
    }

    /// <summary>Ô nhập tương ứng (cùng kiểu với ô nhập từ <c>server.json</c>), để CLI/giao diện dùng chung một form.</summary>
    public static IReadOnlyList<InputVariable> Inputs(JsonElement manifest) =>
        ConfigOptions(manifest).Select(o => new InputVariable(o.Key, o.Description ?? o.Title, o.Sensitive, o.Required,
            o.Default is { Count: > 0 } d && !o.Multiple ? d[0] : null, null)).ToList();

    /// <summary>
    /// <c>getMcpConfigForManifest</c>: áp <c>platform_overrides</c>, trả <c>null</c> nếu thiếu cấu hình bắt buộc hoặc không có
    /// <c>mcp_config</c>; thay <c>${__dirname}</c>, <c>${HOME}</c>…, <c>${user_config.KEY}</c> (mảng thì trải thành nhiều tham số).
    /// Thêm so với SDK: lệnh tương đối của <c>server.type = "binary"</c> nối vào thư mục gói, và thêm <c>.exe</c> trên Windows
    /// (MANIFEST.md: "apps will automatically append .exe on Windows").
    /// </summary>
    public static ServerRunSpec? BuildSpec(JsonElement manifest, string name, string extensionPath,
        IReadOnlyDictionary<string, IReadOnlyList<string>> userConfig, string? platform = null,
        IReadOnlyDictionary<string, string>? systemDirs = null, string? pathSeparator = null)
    {
        if (!manifest.TryGetProperty("server", out var server) || !server.TryGetProperty("mcp_config", out var baseConfig)
            || baseConfig.ValueKind != JsonValueKind.Object) return null;
        platform ??= CurrentPlatform();
        pathSeparator ??= Path.DirectorySeparatorChar.ToString();
        systemDirs ??= SystemDirs();

        var command = Str(baseConfig, "command");
        var args = baseConfig.TryGetProperty("args", out var a) ? ToStrings(a) ?? [] : [];
        var env = Env(baseConfig);
        if (baseConfig.TryGetProperty("platform_overrides", out var po) && po.ValueKind == JsonValueKind.Object
            && po.TryGetProperty(platform, out var pc) && pc.ValueKind == JsonValueKind.Object)
        {
            command = Str(pc, "command") ?? command;
            if (pc.TryGetProperty("args", out var pa) && ToStrings(pa) is { } pArgs) args = pArgs;
            if (pc.TryGetProperty("env", out _)) foreach (var (k, v) in Env(pc)) env[k] = v;
        }

        if (HasRequiredConfigMissing(manifest, userConfig)) return null;
        if (command is null) return null;

        var variables = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["__dirname"] = extensionPath, ["pathSeparator"] = pathSeparator, ["/"] = pathSeparator,
        };
        foreach (var (k, v) in systemDirs) variables[k] = v;

        var merged = new Dictionary<string, (IReadOnlyList<string> Values, bool IsArray)>(StringComparer.Ordinal);
        if (manifest.TryGetProperty("user_config", out var uc) && uc.ValueKind == JsonValueKind.Object)
            foreach (var p in uc.EnumerateObject())
                if (p.Value.TryGetProperty("default", out var d) && ToStrings(d) is { } dv)
                    merged[p.Name] = (dv, d.ValueKind == JsonValueKind.Array);
        var multiple = ConfigOptions(manifest).Where(o => o.Multiple).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (k, v) in userConfig) merged[k] = (v, multiple.Contains(k) || v.Count > 1);
        foreach (var (k, (vals, isArray)) in merged)
            variables["user_config." + k] = isArray ? vals.ToList() : (vals.Count > 0 ? vals[0] : "");

        command = ReplaceInString(command, variables);
        var outArgs = ReplaceInArray(args, variables);
        var outEnv = env.ToDictionary(kv => kv.Key, kv => ReplaceInString(kv.Value, variables), StringComparer.Ordinal);

        if (Str(server, "type") == "binary" && !Path.IsPathRooted(command))
        {
            command = Path.GetFullPath(Path.Combine(extensionPath, command));
            if (OperatingSystem.IsWindows() && Path.GetExtension(command).Length == 0) command += ".exe";
        }
        return ServerRunSpec.Stdio(name, command, outArgs, outEnv);
    }

    /// <summary><c>hasRequiredConfigMissing</c>: chỉ xét giá trị người dùng nhập (không tính mặc định), như SDK.</summary>
    public static bool HasRequiredConfigMissing(JsonElement manifest, IReadOnlyDictionary<string, IReadOnlyList<string>> userConfig) =>
        ConfigOptions(manifest).Any(o => o.Required
            && (!userConfig.TryGetValue(o.Key, out var v) || v.Count == 0 || v.Any(string.IsNullOrEmpty)));

    // ---- replaceVariables ----

    private static string ReplaceInString(string value, Dictionary<string, object> variables)
    {
        var result = value;
        foreach (var (key, replacement) in variables)
        {
            var pattern = "${" + key + "}";
            if (!result.Contains(pattern, StringComparison.Ordinal)) continue;
            if (replacement is string s) result = result.Replace(pattern, s, StringComparison.Ordinal);
            // mảng trong ngữ cảnh chuỗi: SDK chỉ cảnh báo và giữ nguyên
        }
        return result;
    }

    private static List<string> ReplaceInArray(IReadOnlyList<string> items, Dictionary<string, object> variables)
    {
        var result = new List<string>();
        foreach (var item in items)
        {
            var m = WholeUserConfigRef().Match(item);
            if (m.Success)
            {
                var varName = m.Groups[1].Value;
                if (variables.TryGetValue(varName, out var rep) && rep is not "")
                {
                    if (rep is List<string> arr) result.AddRange(arr);
                    else result.Add((string)rep);
                }
                else result.Add(item); // không có biến: giữ nguyên như SDK
            }
            else result.Add(ReplaceInString(item, variables));
        }
        return result;
    }

    [GeneratedRegex(@"^\$\{(user_config\.[^}]+)\}$")]
    private static partial Regex WholeUserConfigRef();

    public static string CurrentPlatform() =>
        OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : "linux"; // giá trị process.platform của Node

    public static Dictionary<string, string> SystemDirs()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = home,
            ["DESKTOP"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) is { Length: > 0 } d ? d : Path.Combine(home, "Desktop"),
            ["DOCUMENTS"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } doc ? doc : Path.Combine(home, "Documents"),
            ["DOWNLOADS"] = Path.Combine(home, "Downloads"),
        };
    }

    private static Dictionary<string, string> Env(JsonElement config)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (config.TryGetProperty("env", out var e) && e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) env[p.Name] = p.Value.GetString()!;
        return env;
    }

    /// <summary>Giá trị JSON thành chuỗi như <c>String(value)</c> của JS (bool thành "true"/"false"); mảng thành nhiều chuỗi.</summary>
    private static List<string>? ToStrings(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Array => e.EnumerateArray().Select(One).Where(x => x is not null).Select(x => x!).ToList(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => One(e) is { } s ? [s] : null,
    };

    private static string? One(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => e.GetRawText(),
        _ => null,
    };

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string prop) => e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    private static double? Num(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
