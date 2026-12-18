using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Core.Install;

/// <summary>
/// Dựng <see cref="ServerRunSpec"/> từ <c>server.json</c> (R-10, R-11). Chép theo <c>McpServerManifestParser</c> của VS Code
/// (<c>microsoft/vscode</c> <c>src/vs/platform/mcp/common/mcpManagementService.ts</c> và <c>replaceMcpServerVariableReferences</c>
/// trong <c>mcpManagement.ts</c>, MIT, commit <c>964c2976</c>):
/// <list type="bullet">
/// <item>lệnh theo <c>registryType</c>: npm → <c>npx</c>, pypi → <c>uvx</c>, nuget → <c>dnx</c>, oci → <c>docker run -i --rm</c>;</item>
/// <item>thứ tự tham số: tham số docker, <c>runtimeArguments</c>, <c>-e TÊN</c> (oci), gói (<c>id@version</c>, <c>--registry</c>/<c>--index-url</c>/
/// <c>--yes --source … --</c>), rồi <c>packageArguments</c>;</item>
/// <item>tham số named thành hai phần tử <c>--tên giá-trị</c>; thiếu giá trị nhưng có mô tả/mặc định thì thành ô nhập;</item>
/// <item><c>{biến}</c> thay bằng <c>variables[biến].value</c> hoặc ô nhập <c>${input:biến}</c>.</item>
/// </list>
/// Khác VS Code (ghi ở plan §11): chọn gói theo chỉ số; ô nhập trùng id gộp lại (giữ cái đầu); có <c>IsRequired</c>;
/// <c>runtimeHint</c> khác lệnh thì thêm ghi chú; gói chạy HTTP cục bộ và <c>cargo</c> đánh dấu chưa hỗ trợ;
/// không bỏ header <c>Authorization</c> của GitHub Copilot (VS Code bỏ vì tự đăng nhập GitHub).
/// </summary>
public static partial class RunSpecBuilder
{
    public const string Remote = "remote";

    private static readonly Dictionary<string, string> Commands = new(StringComparer.Ordinal)
    {
        ["npm"] = "npx", ["pypi"] = "uvx", ["nuget"] = "dnx", ["oci"] = "docker",
    };

    /// <summary>Lệnh chạy của một loại gói, hoặc <c>null</c> nếu không chạy bằng lệnh cố định (mcpb, remote, loại lạ).</summary>
    public static string? CommandFor(string registryType) => Commands.GetValueOrDefault(registryType);

    /// <summary>Runtime cần cho một loại gói (để kiểm R-12).</summary>
    public static Runtime? RuntimeFor(string registryType) => registryType switch
    {
        "npm" => Runtime.Node, "pypi" => Runtime.Uv, "nuget" => Runtime.Dotnet, "oci" => Runtime.Docker, _ => null,
    };

    /// <summary>Các cách cài có trong <c>server.json</c>: gói trước, rồi remote; kèm lý do nếu chưa hỗ trợ.</summary>
    public static IReadOnlyList<InstallOption> Options(JsonElement server)
    {
        var list = new List<InstallOption>();
        var i = 0;
        foreach (var p in Array(server, "packages"))
        {
            var type = Str(p, "registryType") ?? "?";
            var transport = p.TryGetProperty("transport", out var t) ? Str(t, "type") ?? "stdio" : "stdio";
            string? reason = null;
            if (type is "cargo") reason = "Gói cargo chưa hỗ trợ cài.";
            else if (type is not ("npm" or "pypi" or "nuget" or "oci" or "mcpb")) reason = $"Loại gói '{type}' chưa hỗ trợ.";
            else if (transport != "stdio") reason = $"Gói chạy server {transport} cục bộ chưa hỗ trợ; dùng bản từ xa nếu có.";
            list.Add(new InstallOption(i++, type, transport, reason is null, reason));
        }
        i = 0;
        foreach (var r in Array(server, "remotes"))
        {
            var transport = Str(r, "type") ?? "?";
            var reason = transport is "streamable-http" or "sse" ? null : $"Kiểu kết nối '{transport}' chưa hỗ trợ.";
            list.Add(new InstallOption(i++, Remote, transport, reason is null, reason));
        }
        return list;
    }

    /// <summary>Dựng cách chạy cho một lựa chọn (gói npm/pypi/nuget/oci hoặc remote). mcpb dựng bằng <see cref="McpbInstaller"/>.</summary>
    public static RunSpecResult Build(JsonElement server, InstallOption option, string? name = null)
    {
        if (!option.Supported) throw new NotSupportedException(option.Reason);
        name ??= Str(server, "name") ?? throw new FormatException("server.json thiếu 'name'.");
        var version = Str(server, "version");

        if (option.IsRemote)
        {
            var remote = Array(server, "remotes").ElementAt(option.Index);
            var urlVars = remote.TryGetProperty("variables", out var uv) ? GetVariables(uv) : [];
            var url = ReplaceVariableReferences(Str(remote, "url") ?? throw new FormatException("remote thiếu 'url'."), VarMap(remote));
            var headers = ProcessKeyValueInputs(Array(remote, "headers"));
            var inputs = new List<InputVariable>(urlVars);
            AppendVariables(inputs, headers.Variables);
            var type = option.Transport == "sse" ? SpecType.Sse : SpecType.Http;
            var spec = new ServerRunSpec(name, type, null, [], new Dictionary<string, string>(), url, headers.Inputs);
            return new RunSpecResult(spec, inputs, headers.Notices, option, version);
        }

        var pkg = Array(server, "packages").ElementAt(option.Index);
        var registryType = Str(pkg, "registryType")!;
        var command = CommandFor(registryType) ?? throw new NotSupportedException($"Loại gói '{registryType}' không chạy bằng lệnh cố định.");
        var identifier = Str(pkg, "identifier") ?? throw new FormatException("gói thiếu 'identifier'.");
        var pkgVersion = Str(pkg, "version");
        var baseUrl = Str(pkg, "registryBaseUrl");
        var args = new List<string>();
        var vars = new List<InputVariable>();
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        var notices = new List<string>();

        if (Str(pkg, "runtimeHint") is { } hint && hint != command)
            notices.Add($"Gói ghi runtimeHint '{hint}' nhưng sẽ chạy bằng '{command}' (theo registryType, như VS Code); tham số có thể không khớp.");

        if (registryType == "oci") args.AddRange(["run", "-i", "--rm"]);

        var rt = ProcessArguments(Array(pkg, "runtimeArguments"));
        args.AddRange(rt.Args); AddUnique(vars, rt.Variables); notices.AddRange(rt.Notices);

        var envs = ProcessKeyValueInputs(Array(pkg, "environmentVariables"));
        AddUnique(vars, envs.Variables); notices.AddRange(envs.Notices);
        foreach (var (k, v) in envs.Inputs)
        {
            env[k] = v;
            if (registryType == "oci") args.AddRange(["-e", k]);
        }

        var hasPkgArgs = Array(pkg, "packageArguments").Any();
        switch (registryType)
        {
            case "npm":
                if (baseUrl is not null) args.AddRange(["--registry", baseUrl]);
                args.Add(pkgVersion is not null ? $"{identifier}@{pkgVersion}" : identifier);
                break;
            case "pypi":
                if (baseUrl is not null) args.AddRange(["--index-url", baseUrl]);
                args.Add(pkgVersion is not null ? $"{identifier}@{pkgVersion}" : identifier);
                break;
            case "oci":
                var image = baseUrl is not null ? $"{baseUrl}/{identifier}" : identifier;
                args.Add(pkgVersion is not null ? $"{image}:{pkgVersion}" : image);
                break;
            case "nuget":
                args.Add(pkgVersion is not null ? $"{identifier}@{pkgVersion}" : identifier);
                args.Add("--yes"); // VS Code: người dùng đã xác nhận cài trên giao diện
                if (baseUrl is not null) args.AddRange(["--source", baseUrl]);
                if (hasPkgArgs) args.Add("--");
                break;
        }

        var pa = ProcessArguments(Array(pkg, "packageArguments"));
        args.AddRange(pa.Args); AddUnique(vars, pa.Variables); notices.AddRange(pa.Notices);

        var stdio = new ServerRunSpec(name, SpecType.Stdio, command, args, env, null, new Dictionary<string, string>());
        return new RunSpecResult(stdio, vars, notices, option, pkgVersion ?? version);
    }

    /// <summary>
    /// Thay mọi <c>${input:ID}</c> bằng giá trị đã nhập, hoặc giá trị mặc định. Ô bắt buộc không có giá trị thì nằm trong
    /// <c>Missing</c> và spec trả về <c>null</c>; ô không bắt buộc thì thành chuỗi rỗng.
    /// </summary>
    public static (ServerRunSpec? Spec, IReadOnlyList<string> Missing) Resolve(RunSpecResult r, IReadOnlyDictionary<string, string> values)
    {
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var v in r.Inputs)
        {
            if (values.TryGetValue(v.Id, out var given) && given.Length > 0) resolved[v.Id] = given;
            else if (v.Default is { } d) resolved[v.Id] = d;
            else if (v.IsRequired) missing.Add(v.Id);
            else resolved[v.Id] = "";
        }
        if (missing.Count > 0) return (null, missing);

        string Sub(string s) => InputRef().Replace(s, m => resolved.TryGetValue(m.Groups[1].Value, out var x) ? x : m.Value);
        var s0 = r.Spec;
        var spec = s0 with
        {
            Args = s0.Args.Select(Sub).ToList(),
            Env = s0.Env.ToDictionary(kv => kv.Key, kv => Sub(kv.Value), StringComparer.Ordinal),
            Url = s0.Url is null ? null : Sub(s0.Url),
            Headers = s0.Headers.ToDictionary(kv => kv.Key, kv => Sub(kv.Value), StringComparer.Ordinal),
        };
        return (spec, []);
    }

    [GeneratedRegex(@"\$\{input:([^}]+)\}")]
    private static partial Regex InputRef();

    // ---- chép từ McpServerManifestParser (VS Code) ----

    private static List<InputVariable> GetVariables(JsonElement variableInputs)
    {
        var list = new List<InputVariable>();
        if (variableInputs.ValueKind != JsonValueKind.Object) return list;
        foreach (var p in variableInputs.EnumerateObject())
        {
            var v = p.Value;
            if (v.TryGetProperty("value", out _)) continue;
            list.Add(new InputVariable(p.Name, Str(v, "description") ?? "", Bool(v, "isSecret"), Bool(v, "isRequired"), Str(v, "default"), Choices(v)));
        }
        return list;
    }

    private static void AppendVariables(List<InputVariable> variables, IEnumerable<InputVariable> candidates)
    {
        foreach (var c in candidates)
        {
            var existing = variables.FirstOrDefault(v => v.Id == c.Id);
            if (existing is null) variables.Add(c);
            else if (!SameVariable(existing, c)) throw new FormatException($"Biến '{c.Id}' có hai định nghĩa khác nhau.");
        }
    }

    private static bool SameVariable(InputVariable a, InputVariable b) =>
        a with { Options = null } == b with { Options = null } && (a.Options ?? []).SequenceEqual(b.Options ?? []);

    /// <summary>Gộp theo id, giữ cái đầu (VS Code đẩy cả hai; một ô nhập cho một id là đủ vì cùng thay một chỗ <c>${input:id}</c>).</summary>
    private static void AddUnique(List<InputVariable> into, IEnumerable<InputVariable> items)
    {
        foreach (var v in items) if (into.All(x => x.Id != v.Id)) into.Add(v);
    }

    private sealed record KeyValueResult(Dictionary<string, string> Inputs, List<InputVariable> Variables, List<string> Notices);

    private static KeyValueResult ProcessKeyValueInputs(IEnumerable<JsonElement> keyValueInputs)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        var variables = new List<InputVariable>();
        var notices = new List<string>();
        foreach (var input in keyValueInputs)
        {
            var name = Str(input, "name");
            if (name is null) { notices.Add("Bỏ một mục thiếu 'name'."); continue; }
            var value = Str(input, "value") ?? "";
            if (input.TryGetProperty("variables", out var vars) && vars.ValueKind == JsonValueKind.Object && vars.EnumerateObject().Any())
            {
                value = ReplaceVariableReferences(value, vars);
                variables.AddRange(GetVariables(vars));
            }
            else if (value.Length == 0 && (Bool(input, "isRequired") || Bool(input, "isSecret") || Str(input, "description") is not null
                     || input.TryGetProperty("choices", out _) || Str(input, "default") is not null))
            {
                variables.Add(new InputVariable(name, Str(input, "description") ?? "", Bool(input, "isSecret"), Bool(input, "isRequired"),
                    Str(input, "default"), Choices(input)));
                value = $"${{input:{name}}}";
            }
            inputs[name] = value;
        }
        return new KeyValueResult(inputs, variables, notices);
    }

    private sealed record ArgResult(List<string> Args, List<InputVariable> Variables, List<string> Notices);

    private static ArgResult ProcessArguments(IEnumerable<JsonElement> argumentsList)
    {
        var args = new List<string>();
        var variables = new List<InputVariable>();
        var notices = new List<string>();
        foreach (var arg in argumentsList)
        {
            var argVariables = arg.TryGetProperty("variables", out var av) ? GetVariables(av) : [];
            var type = Str(arg, "type");
            var value = Str(arg, "value") is { Length: > 0 } nonEmpty ? nonEmpty : null; // VS Code: `if (arg.value)`
            if (type == "positional")
            {
                if (value is not null)
                {
                    args.Add(ReplaceVariableReferences(value, VarMap(arg)));
                    variables.AddRange(argVariables);
                }
                else if (Str(arg, "valueHint") is { } hint && (Str(arg, "description") is not null || Str(arg, "default") is not null))
                {
                    variables.Add(new InputVariable(hint, Str(arg, "description") ?? "", false, Bool(arg, "isRequired"), Str(arg, "default"), null));
                    args.Add($"${{input:{hint}}}");
                }
                else
                {
                    args.Add(Str(arg, "valueHint") ?? "");
                }
            }
            else if (type == "named")
            {
                var name = Str(arg, "name");
                if (name is null) { notices.Add("Bỏ một tham số named thiếu 'name'."); continue; }
                args.Add(name);
                if (value is not null)
                {
                    args.Add(ReplaceVariableReferences(value, VarMap(arg)));
                    variables.AddRange(argVariables);
                }
                else if (Str(arg, "description") is not null || Str(arg, "default") is not null)
                {
                    var id = LeadingDashes().Replace(name, "");
                    variables.Add(new InputVariable(id, Str(arg, "description") ?? "", false, Bool(arg, "isRequired"), Str(arg, "default"), null));
                    args.Add($"${{input:{id}}}");
                }
            }
        }
        return new ArgResult(args, variables, notices);
    }

    [GeneratedRegex("^--?")]
    private static partial Regex LeadingDashes();

    /// <summary><c>replaceMcpServerVariableReferences</c>: <c>{id}</c> có trong <c>variables</c> thay bằng <c>value</c> của nó hoặc <c>${input:id}</c>.</summary>
    internal static string ReplaceVariableReferences(string value, JsonElement? variables)
    {
        if (variables is not { ValueKind: JsonValueKind.Object } vars) return value;
        var ids = vars.EnumerateObject().Select(p => p.Name).ToList();
        if (ids.Count == 0) return value;
        var re = new Regex(string.Join('|', ids.Select(id => Regex.Escape("{" + id + "}"))));
        return re.Replace(value, m =>
        {
            var id = m.Value[1..^1];
            return Str(vars.GetProperty(id), "value") ?? $"${{input:{id}}}";
        });
    }

    private static JsonElement? VarMap(JsonElement e) => e.TryGetProperty("variables", out var v) ? v : null;

    internal static IEnumerable<JsonElement> Array(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    internal static string? Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    private static List<string>? Choices(JsonElement e) =>
        e.TryGetProperty("choices", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : null;
}
