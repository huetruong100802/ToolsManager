using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToolBox.ControlPlane.Security;

public enum PrincipalKind { Human, Agent }

public sealed record Principal(string Name, PrincipalKind Kind)
{
    public bool IsHuman => Kind == PrincipalKind.Human;
    public bool IsAgent => Kind == PrincipalKind.Agent;
}

/// <summary>
/// Principal client dùng API key cục bộ (plan §5.3). Lần đầu tạo principals.json (chỉ lưu hash)
/// và dev-keys.txt (plaintext, chỉ trong DataDir) cho local-user (Human) và local-agent (Agent).
/// </summary>
public sealed class PrincipalStore
{
    private sealed record Entry(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("kind")] PrincipalKind Kind,
        [property: JsonPropertyName("key_hash")] string KeyHash);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly List<Entry> _entries;

    public string PrincipalsPath { get; }
    public string DevKeysPath { get; }

    public PrincipalStore(ControlPlaneOptions options)
    {
        Directory.CreateDirectory(options.DataDir);
        PrincipalsPath = Path.Combine(options.DataDir, "principals.json");
        DevKeysPath = Path.Combine(options.DataDir, "dev-keys.txt");

        if (File.Exists(PrincipalsPath))
        {
            _entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(PrincipalsPath), Json)
                       ?? throw new InvalidOperationException("principals.json is empty or invalid.");
        }
        else
        {
            _entries = new List<Entry>();
            var lines = new List<string>();
            foreach (var (name, kind) in new[] { ("local-user", PrincipalKind.Human), ("local-agent", PrincipalKind.Agent) })
            {
                var key = Hashing.NewSecret();
                _entries.Add(new Entry(name, kind, Hashing.Sha256Hex(key)));
                lines.Add($"{name}={key}");
            }
            File.WriteAllText(DevKeysPath, string.Join(Environment.NewLine, lines) + Environment.NewLine);
            File.WriteAllText(PrincipalsPath, JsonSerializer.Serialize(_entries, Json));
        }
    }

    public IReadOnlyList<Principal> All => _entries.Select(e => new Principal(e.Name, e.Kind)).ToList();

    /// <summary>Trả principal khớp key; null khi thiếu hoặc sai key. Duyệt toàn bộ để thời gian không phụ thuộc vị trí khớp.</summary>
    public Principal? Authenticate(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey)) return null;
        var hash = Hashing.Sha256Hex(apiKey);
        Principal? found = null;
        foreach (var e in _entries)
            if (Hashing.HashEquals(e.KeyHash, hash)) found = new Principal(e.Name, e.Kind);
        return found;
    }
}
