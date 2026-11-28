using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ToolBox.Contracts.Worker.V1;
using ToolBox.ControlPlane.Security;

namespace ToolBox.ControlPlane.Catalog;

public sealed record ParamDef(string Name, string Kind, bool Required);

public sealed record CatalogAction(
    string ActionId, int Version, RiskClass Risk, bool RequiresApproval, IReadOnlyList<ParamDef> Params)
{
    public string Key => $"{ActionId}@{Version}";
}

/// <summary>Action catalog: bên Control Plane là nguồn quyết định quyền (plan §5.4).</summary>
public sealed class ActionCatalog
{
    private sealed class FileModel { public List<ActionModel> Actions { get; set; } = new(); }
    private sealed class ActionModel
    {
        public string ActionId { get; set; } = "";
        public int Version { get; set; }
        public RiskClass Risk { get; set; }
        public bool RequiresApproval { get; set; }
        public List<ParamDef> Params { get; set; } = new();
    }

    private readonly Dictionary<string, CatalogAction> _byKey;

    public IReadOnlyList<CatalogAction> All { get; }

    public ActionCatalog() : this(Path.Combine(AppContext.BaseDirectory, "Catalog", "actions.json")) { }

    public ActionCatalog(string path) : this(File.ReadAllText(path), fromJson: true) { }

    private ActionCatalog(string json, bool fromJson)
    {
        _ = fromJson;
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() },
        };
        var model = JsonSerializer.Deserialize<FileModel>(json, opts)
                    ?? throw new InvalidOperationException("actions.json is empty.");
        var list = model.Actions.Select(a =>
        {
            if (a.Risk == RiskClass.Unspecified)
                throw new InvalidOperationException($"Action {a.ActionId}@{a.Version} has no valid risk.");
            return new CatalogAction(a.ActionId, a.Version, a.Risk, a.RequiresApproval, a.Params);
        }).ToList();
        _byKey = list.ToDictionary(a => a.Key, StringComparer.Ordinal);
        All = list;
    }

    public static ActionCatalog FromJson(string json) => new(json, fromJson: true);

    public CatalogAction? Find(string actionId, int version) =>
        _byKey.GetValueOrDefault($"{actionId}@{version}");
}

public sealed record ParamValidation(bool Ok, string? Error)
{
    public static readonly ParamValidation Valid = new(true, null);
    public static ParamValidation Fail(string e) => new(false, e);
}

public static class ParamValidator
{
    /// <summary>Plan §5.5 bước 1: params sai kiểu, thiếu hoặc thừa thì 400.</summary>
    public static ParamValidation Validate(CatalogAction action, IReadOnlyDictionary<string, string> values)
    {
        foreach (var key in values.Keys)
            if (!action.Params.Any(p => p.Name == key))
                return ParamValidation.Fail($"unexpected param '{key}'");

        foreach (var def in action.Params)
        {
            if (!values.TryGetValue(def.Name, out var v))
            {
                if (def.Required) return ParamValidation.Fail($"missing required param '{def.Name}'");
                continue;
            }
            var one = ValidateValue(def.Name, def.Kind, v);
            if (!one.Ok) return one;
        }
        return ParamValidation.Valid;
    }

    /// <summary>Kiểm một giá trị theo kind (int, bool, path, string). Dùng chung cho request lẻ và workflow input.</summary>
    public static ParamValidation ValidateValue(string name, string kind, string v)
    {
        switch (kind)
        {
            case "int":
                if (!long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    return ParamValidation.Fail($"param '{name}' must be int");
                break;
            case "bool":
                if (v != "true" && v != "false")
                    return ParamValidation.Fail($"param '{name}' must be bool (true|false)");
                break;
            case "path":
                if (string.IsNullOrWhiteSpace(v) || v.Contains('\0'))
                    return ParamValidation.Fail($"param '{name}' must be a non-empty path");
                break;
            case "string":
                if (v.Contains('\0')) return ParamValidation.Fail($"param '{name}' contains NUL");
                break;
            default:
                return ParamValidation.Fail($"param '{name}' has unknown kind '{kind}'");
        }
        return ParamValidation.Valid;
    }

    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "int", "bool", "path", "string" };

    /// <summary>JSON chuẩn hoá (khoá sắp xếp) để lưu và tính fingerprint tất định.</summary>
    public static string CanonicalJson(IReadOnlyDictionary<string, string> values) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(values.ToDictionary(k => k.Key, k => k.Value), StringComparer.Ordinal));

    public static string Fingerprint(string actionId, int version, IReadOnlyDictionary<string, string> values) =>
        Hashing.Sha256Hex($"{actionId}@{version}|{CanonicalJson(values)}");
}
