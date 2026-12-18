using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Toolbox.Core.Install;

namespace Toolbox.Core.Clients;

public enum ScopeKind { User, Project }

/// <summary>Phạm vi ghi (R-21): toàn máy, hoặc một thư mục dự án.</summary>
public sealed record ClientScope(ScopeKind Kind, string? ProjectDir)
{
    public static readonly ClientScope User = new(ScopeKind.User, null);
    public static ClientScope Project(string dir) => new(ScopeKind.Project, Path.GetFullPath(dir));
    public string Text => Kind == ScopeKind.User ? "user" : "project";
}

/// <summary>Client có trên máy không, và file cấu hình (nếu biết).</summary>
public sealed record ClientPresence(bool Installed, string? ConfigPath);

/// <summary>Một server đọc được từ cấu hình của client.</summary>
public sealed record ClientEntry(string Name, ServerRunSpec Spec);

/// <summary>
/// Adapter của một client agent (ADR-014 D5, plan §4.3). Ghi chỉ đụng mục của server được chỉ định, giữ nguyên phần còn lại.
/// </summary>
public interface IClientAdapter
{
    string Id { get; }
    string DisplayName { get; }
    bool SupportsProject { get; }
    bool Supports(SpecType type);
    ClientPresence Detect();
    string? ConfigPath(ClientScope scope);
    IReadOnlyList<ClientEntry> Read(ClientScope scope);
    /// <summary>Ghi (thay nếu đã có). Trả ghi chú cho người dùng hoặc <c>null</c>.</summary>
    Task<string?> WriteAsync(ClientScope scope, ServerRunSpec spec, CancellationToken ct = default);
    Task RemoveAsync(ClientScope scope, string name, CancellationToken ct = default);
}

/// <summary>Client không ghi được lúc này (thiếu CLI…): kèm bước người dùng tự làm.</summary>
public sealed class ClientUnavailableException(string message, string manualStep) : InvalidOperationException(message)
{
    public string ManualStep { get; } = manualStep;
}

/// <summary>Dấu vân tay của một cách chạy để phát hiện lệch (R-22): SHA-256 của dạng chuẩn (khoá sắp xếp, không phụ thuộc client).</summary>
public static class SpecFingerprint
{
    public static string Of(ServerRunSpec s)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", s.Type.ToString());
            if (s.Command is not null) w.WriteString("command", s.Command);
            w.WriteStartArray("args");
            foreach (var a in s.Args) w.WriteStringValue(a);
            w.WriteEndArray();
            Map(w, "env", s.Env);
            if (s.Url is not null) w.WriteString("url", s.Url);
            Map(w, "headers", s.Headers);
            w.WriteEndObject();
        }
        return Convert.ToHexStringLower(SHA256.HashData(ms.ToArray()));
    }

    private static void Map(Utf8JsonWriter w, string name, IReadOnlyDictionary<string, string> map)
    {
        w.WriteStartObject(name);
        foreach (var (k, v) in map.OrderBy(kv => kv.Key, StringComparer.Ordinal)) w.WriteString(k, v);
        w.WriteEndObject();
    }
}

/// <summary>
/// Tên server ghi vào client, suy từ tên registry (<c>io.github.user/weather</c> → <c>weather</c>). Theo quy tắc chặt nhất đã kiểm:
/// Claude Code chỉ nhận chữ, số, <c>-</c>, <c>_</c> (research §6). Ký tự khác thành <c>-</c>; rỗng thì dùng <c>server</c>.
/// </summary>
public static partial class ClientNames
{
    public static string FromRegistry(string registryName)
    {
        var last = registryName.TrimEnd('/');
        last = last[(last.LastIndexOf('/') + 1)..];
        var name = Invalid().Replace(last, "-").Trim('-');
        return name.Length == 0 ? "server" : name;
    }

    [System.Text.RegularExpressions.GeneratedRegex("[^A-Za-z0-9_-]+")]
    private static partial System.Text.RegularExpressions.Regex Invalid();
}
