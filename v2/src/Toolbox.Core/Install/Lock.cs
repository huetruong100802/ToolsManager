using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Toolbox.Core.Clients;

namespace Toolbox.Core.Install;

/// <summary>Một mục trong lock toàn máy (bảng <c>installed</c>, R-16).</summary>
public sealed record InstalledItem(long Id, string Kind, string Name, string? Version, string? Hash, string? InstallPath,
    string? MetaJson, bool Managed, string InstalledAt);

/// <summary>
/// Cách cài một MCP server, lưu trong <c>installed.run_spec_json</c>: bản mẫu (còn <c>${input:ID}</c>), các biến, giá trị KHÔNG bí mật.
/// Giá trị bí mật nằm trong <see cref="Secrets.SecretStore"/> theo id biến; nên lock không bao giờ chứa bí mật.
/// </summary>
public sealed record McpInstallMeta(string RegistryType, string? Identifier, ServerRunSpec Template, IReadOnlyList<InputVariable> Inputs,
    IReadOnlyDictionary<string, string> Values)
{
    public static McpInstallMeta From(RunSpecResult r, string? identifier, IReadOnlyDictionary<string, string> values) =>
        new(r.Option.RegistryType, identifier, r.Spec, r.Inputs,
            values.Where(kv => r.Inputs.Any(i => i.Id == kv.Key && !i.Password)).ToDictionary(kv => kv.Key, kv => kv.Value));

    /// <summary>Tên biến bí mật có giá trị cần lưu vào SecretStore.</summary>
    public static IEnumerable<KeyValuePair<string, string>> SecretValues(RunSpecResult r, IReadOnlyDictionary<string, string> values) =>
        values.Where(kv => r.Inputs.Any(i => i.Id == kv.Key && i.Password));

    public RunSpecResult AsResult(string? version) =>
        new(Template, Inputs, [], new InstallOption(0, RegistryType, Template.Type.ToString(), true, null), version);

    public string ToJson()
    {
        var o = new JsonObject
        {
            ["registryType"] = RegistryType,
            ["identifier"] = Identifier,
            ["spec"] = SpecJson.To(Template),
            ["inputs"] = new JsonArray(Inputs.Select(i => (JsonNode)new JsonObject
            {
                ["id"] = i.Id, ["description"] = i.Description, ["password"] = i.Password, ["required"] = i.IsRequired, ["default"] = i.Default,
                ["options"] = i.Options is null ? null : new JsonArray(i.Options.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            }).ToArray()),
            ["values"] = SpecJson.Map(Values),
        };
        return SpecJson.Write(o);
    }

    public static McpInstallMeta FromJson(string json)
    {
        var o = JsonNode.Parse(json)!.AsObject();
        var inputs = o["inputs"]!.AsArray().Select(n => n!.AsObject()).Select(i => new InputVariable(
            (string)i["id"]!, (string?)i["description"] ?? "", (bool?)i["password"] ?? false, (bool?)i["required"] ?? false, (string?)i["default"],
            i["options"] is JsonArray a ? a.Select(x => (string)x!).ToList() : null)).ToList();
        return new McpInstallMeta((string)o["registryType"]!, (string?)o["identifier"], SpecJson.From(o["spec"]!.AsObject()), inputs,
            SpecJson.Dict(o["values"]));
    }
}

/// <summary>Chuyển <see cref="ServerRunSpec"/> sang/từ JSON không qua reflection (NativeAOT).</summary>
internal static class SpecJson
{
    public static JsonObject To(ServerRunSpec s) => new()
    {
        ["name"] = s.Name, ["type"] = s.Type.ToString(), ["command"] = s.Command,
        ["args"] = new JsonArray(s.Args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
        ["env"] = Map(s.Env), ["url"] = s.Url, ["headers"] = Map(s.Headers),
    };

    public static ServerRunSpec From(JsonObject o) => new((string)o["name"]!, Enum.Parse<SpecType>((string)o["type"]!), (string?)o["command"],
        o["args"] is JsonArray a ? a.Select(x => (string)x!).ToList() : [], Dict(o["env"]), (string?)o["url"], Dict(o["headers"]));

    public static JsonObject Map(IReadOnlyDictionary<string, string> m)
    {
        var o = new JsonObject();
        foreach (var (k, v) in m.OrderBy(kv => kv.Key, StringComparer.Ordinal)) o[k] = v;
        return o;
    }

    public static Dictionary<string, string> Dict(JsonNode? n) =>
        n is JsonObject o ? o.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => (string)kv.Value!) : [];

    public static string Write(JsonNode node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            WriteSorted(w, node);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Khoá sắp xếp đệ quy (như <c>stringifyLock</c> của skills) để diff ổn định.</summary>
    public static void WriteSorted(Utf8JsonWriter w, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                w.WriteStartObject();
                foreach (var (k, v) in o.OrderBy(kv => kv.Key, StringComparer.Ordinal)) { w.WritePropertyName(k); WriteSorted(w, v); }
                w.WriteEndObject();
                break;
            case JsonArray a:
                w.WriteStartArray();
                foreach (var v in a) WriteSorted(w, v);
                w.WriteEndArray();
                break;
            case null: w.WriteNullValue(); break;
            default: node.WriteTo(w); break;
        }
    }
}

/// <summary>Lock toàn máy trên SQLite (R-16).</summary>
public sealed class InstalledStore(SqliteConnection conn)
{
    public long Add(string kind, string name, string? version, string? hash, string? installPath, string? metaJson, bool managed = true)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO installed (kind, name, version, hash, install_path, run_spec_json, managed, installed_at)
            VALUES ($k, $n, $v, $h, $p, $m, $g, $t) RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$v", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$h", (object?)hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$p", (object?)installPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", (object?)metaJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$g", managed ? 1 : 0);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        return (long)cmd.ExecuteScalar()!;
    }

    public void Update(long id, string? version, string? hash, string? metaJson)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE installed SET version = $v, hash = $h, run_spec_json = $m, installed_at = $t WHERE id = $id;";
        cmd.Parameters.AddWithValue("$v", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$h", (object?)hash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$m", (object?)metaJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM installed WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public InstalledItem? Get(long id) => Query("WHERE id = $a", id).FirstOrDefault();
    /// <summary>Dòng đầu tiên cùng tên. Một tên có thể có nhiều dòng (mỗi nơi dùng một bản, ADR-016 D2): cần đúng nơi thì dùng <see cref="Places.At"/>.</summary>
    public InstalledItem? Find(string kind, string name) => Query("WHERE kind = $a AND name = $b", kind, name).FirstOrDefault();

    /// <summary>Mọi dòng cùng tên (mỗi dòng một bản đã cài kèm giá trị biến, dùng ở một hay nhiều nơi).</summary>
    public IReadOnlyList<InstalledItem> FindAll(string kind, string name) => Query("WHERE kind = $a AND name = $b", kind, name);
    public IReadOnlyList<InstalledItem> List() => Query("");

    private List<InstalledItem> Query(string where, object? a = null, object? b = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT id, kind, name, version, hash, install_path, run_spec_json, managed, installed_at FROM installed {where} ORDER BY id;";
        if (a is not null) cmd.Parameters.AddWithValue("$a", a);
        if (b is not null) cmd.Parameters.AddWithValue("$b", b);
        using var r = cmd.ExecuteReader();
        var list = new List<InstalledItem>();
        while (r.Read())
            list.Add(new InstalledItem(r.GetInt64(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.GetInt64(7) != 0, r.GetString(8)));
        return list;
    }
}

/// <summary>Một dòng của lock dự án.</summary>
public sealed record ProjectLockEntry(string Kind, string Name, string? Source, string? Identifier, string? Version, string? Hash, string InstalledAt);

/// <summary>
/// Lock dự án <c>.toolbox/lock.json</c> (R-16, R-31): commit được, không chứa bí mật. Khoá sắp xếp, thụt 2, kết thúc bằng xuống dòng
/// (cách <c>skills-lock.json</c> làm để diff/merge ổn định). Phần "Cài đủ" từ lock là T-401.
/// </summary>
public static class ProjectLock
{
    public const int Version = 1;
    public static string PathOf(string projectDir) => Path.Combine(projectDir, ".toolbox", "lock.json");

    public static IReadOnlyList<ProjectLockEntry> Read(string projectDir)
    {
        var path = PathOf(projectDir);
        if (!File.Exists(path)) return [];
        var o = Load(path);
        return o["items"]!.AsObject().Select(kv => kv.Value!.AsObject()).Select(e => new ProjectLockEntry(
            (string)e["kind"]!, (string)e["name"]!, (string?)e["source"], (string?)e["identifier"], (string?)e["version"], (string?)e["hash"],
            (string?)e["installedAt"] ?? "")).ToList();
    }

    public static void Put(string projectDir, ProjectLockEntry e) => Change(projectDir, items => items[Key(e.Kind, e.Name)] = new JsonObject
    {
        ["kind"] = e.Kind, ["name"] = e.Name, ["source"] = e.Source, ["identifier"] = e.Identifier, ["version"] = e.Version,
        ["hash"] = e.Hash, ["installedAt"] = e.InstalledAt,
    });

    public static void Remove(string projectDir, string kind, string name)
    {
        if (File.Exists(PathOf(projectDir))) Change(projectDir, items => items.Remove(Key(kind, name)));
    }

    private static string Key(string kind, string name) => kind + ":" + name;

    private static JsonObject Load(string path)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(File.ReadAllText(path)); }
        catch (JsonException e) { throw new InvalidDataException($"{path} không phải JSON hợp lệ: {e.Message}", e); }
        if (node is not JsonObject o || o["items"] is not JsonObject || (int?)o["version"] != Version)
            throw new InvalidDataException($"{path} không đúng định dạng lock Toolbox bản {Version}.");
        return o;
    }

    private static void Change(string projectDir, Action<JsonObject> change)
    {
        var path = PathOf(projectDir);
        var root = File.Exists(path) ? Load(path) : new JsonObject { ["items"] = new JsonObject(), ["version"] = Version };
        change(root["items"]!.AsObject());
        foreach (var item in root["items"]!.AsObject().Select(kv => kv.Value!.AsObject()))
            foreach (var k in item.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList()) item.Remove(k);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ConfigBackup.WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(SpecJson.Write(root) + "\n"));
    }
}

/// <summary>Khác biệt khi cập nhật (R-17): phiên bản, lệnh, tham số, biến (chỉ tên). Không áp dụng gì; người dùng bấm mới cập nhật.</summary>
public static class UpdateDiff
{
    public static IReadOnlyList<string> Compare(RunSpecResult current, RunSpecResult next)
    {
        var changes = new List<string>();
        if (current.Version != next.Version) changes.Add($"Phiên bản: {current.Version ?? "?"} → {next.Version ?? "?"}");
        var (a, b) = (current.Spec, next.Spec);
        if (a.Type != b.Type) changes.Add($"Kiểu chạy: {a.Type} → {b.Type}");
        if (a.Command != b.Command) changes.Add($"Lệnh: {a.Command} → {b.Command}");
        if (!a.Args.SequenceEqual(b.Args)) changes.Add($"Tham số: {string.Join(' ', a.Args)} → {string.Join(' ', b.Args)}");
        if (a.Url != b.Url) changes.Add($"URL: {a.Url} → {b.Url}");
        var oldInputs = current.Inputs.Select(i => i.Id).ToHashSet();
        var newInputs = next.Inputs.Select(i => i.Id).ToHashSet();
        foreach (var i in next.Inputs.Where(i => !oldInputs.Contains(i.Id)))
            changes.Add($"Biến mới: {i.Id}{(i.IsRequired ? " (bắt buộc)" : "")}{(i.Password ? " (bí mật)" : "")}");
        foreach (var id in oldInputs.Where(id => !newInputs.Contains(id))) changes.Add($"Bỏ biến: {id}");
        foreach (var k in b.Env.Keys.Except(a.Env.Keys)) changes.Add($"Biến môi trường mới: {k}");
        foreach (var k in a.Env.Keys.Except(b.Env.Keys)) changes.Add($"Bỏ biến môi trường: {k}");
        return changes;
    }
}
