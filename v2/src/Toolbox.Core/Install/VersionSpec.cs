using System.Globalization;

namespace Toolbox.Core.Install;

/// <summary>
/// Bản khai trong <c>[[mcp]] version</c> của <c>project.toml</c> (ADR-016 D3): bản chính xác (<c>"2.1.5"</c>, mặc định), khoảng
/// <c>"^2.1.5"</c>, <c>"~2.1"</c>, <c>"latest"</c>, hoặc <c>"bundle:&lt;tên bộ&gt;"</c> (D8, bản do bộ trên máy ghim). Nghĩa của <c>^</c> và
/// <c>~</c> theo node-semver (research §11): <c>^1.2.3</c> := <c>&gt;=1.2.3 &lt;2.0.0-0</c>, <c>^0.2.3</c> := <c>&gt;=0.2.3 &lt;0.3.0-0</c>,
/// <c>^0.0.3</c> := <c>&gt;=0.0.3 &lt;0.0.4-0</c>; <c>~1.2.3</c> := <c>&gt;=1.2.3 &lt;1.3.0-0</c>, <c>~1</c> := <c>&gt;=1.0.0 &lt;2.0.0-0</c>.
/// Bản thử (<c>-rc</c>) chỉ hợp khi gốc của khoảng cũng là bản thử cùng <c>[major, minor, patch]</c>; <c>latest</c> không nhận bản thử.
/// </summary>
public sealed record VersionSpec(VersionSpecKind Kind, string Text, string? Base = null)
{
    public static VersionSpec? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t.Equals("latest", StringComparison.OrdinalIgnoreCase)) return new(VersionSpecKind.Latest, "latest");
        if (t.StartsWith("bundle:", StringComparison.Ordinal) && t.Length > 7) return new(VersionSpecKind.Bundle, t, t[7..].Trim());
        if (t[0] is '^' or '~' && t.Length > 1) return new(t[0] == '^' ? VersionSpecKind.Caret : VersionSpecKind.Tilde, t, t[1..].Trim().TrimStart('v', 'V'));
        return new(VersionSpecKind.Exact, t, t);
    }

    public bool IsExact => Kind == VersionSpecKind.Exact;
    public bool IsRange => Kind is VersionSpecKind.Caret or VersionSpecKind.Tilde or VersionSpecKind.Latest;
    public string? BundleName => Kind == VersionSpecKind.Bundle ? Base : null;

    /// <summary>Bản <paramref name="version"/> hợp khai báo này. Khai theo bộ thì không tự biết (giải ở <c>ProjectSync</c>).</summary>
    public bool Satisfies(string? version)
    {
        if (version is null) return false;
        switch (Kind)
        {
            case VersionSpecKind.Exact: return VersionOrder.Compare(version, Text) == 0;
            case VersionSpecKind.Latest: return Parts(version) is { Pre: null };
            case VersionSpecKind.Caret or VersionSpecKind.Tilde:
                if (Parts(Base!) is not { } b || Parts(version) is not { } v) return false;
                // Gốc ghi thiếu phần (~1.2, ^1) thì phần thiếu là 0.
                if (v.Pre is not null && (b.Pre is null || (v.Major, v.Minor, v.Patch) != (b.Major, b.Minor, b.Patch))) return false;
                if (VersionOrder.Compare(version, Base) < 0) return false;
                var upper = Upper(b);
                return VersionOrder.Compare($"{v.Major}.{v.Minor}.{v.Patch}", upper) < 0;
            default: return false;
        }
    }

    /// <summary>Bản cao nhất hợp khai báo trong <paramref name="candidates"/>; null nếu không có.</summary>
    public string? Best(IEnumerable<string> candidates) =>
        candidates.Where(Satisfies).OrderByDescending(v => v, Comparer<string>.Create(VersionOrder.Compare)).FirstOrDefault();

    /// <summary>
    /// Khai báo sau khi dự án chuyển sang <paramref name="version"/> (như <c>pnpm up</c> giữ toán tử <c>^</c>, research §9): còn hợp thì giữ
    /// nguyên; khoảng không còn hợp thì giữ toán tử với gốc mới; bản chính xác thành bản mới. <c>latest</c> và <c>bundle:</c> giữ nguyên
    /// (bộ cập nhật thì dự án theo bộ); đổi riêng một dự án khỏi bản của bộ thì người gọi ghi bản chính xác (<see cref="Updates.MovePlaceAsync"/>).
    /// </summary>
    public string Rewrite(string version) => Kind is VersionSpecKind.Bundle or VersionSpecKind.Latest || Satisfies(version) ? Text
        : Kind is VersionSpecKind.Caret ? "^" + version
        : Kind is VersionSpecKind.Tilde ? "~" + version
        : version;

    private string Upper((long Major, long Minor, long Patch, string? Pre, int Given) b) => Kind == VersionSpecKind.Tilde
        ? b.Given >= 2 ? $"{b.Major}.{b.Minor + 1}.0" : $"{b.Major + 1}.0.0"
        : b.Major > 0 || b.Given == 1 ? $"{b.Major + 1}.0.0"
        : b.Minor > 0 || b.Given == 2 ? $"0.{b.Minor + 1}.0"
        : $"0.0.{b.Patch + 1}";

    /// <summary>Tách <c>major.minor.patch-pre</c>; <c>Given</c> = số phần đã ghi (<c>~1.2</c> là 2). Không phải số thì null.</summary>
    internal static (long Major, long Minor, long Patch, string? Pre, int Given)? Parts(string v)
    {
        v = v.Trim().TrimStart('v', 'V');
        var plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        string? pre = null;
        var dash = v.IndexOf('-');
        if (dash >= 0) { pre = v[(dash + 1)..]; v = v[..dash]; }
        var xs = v.Split('.');
        if (xs.Length is < 1 or > 3) return null;
        var n = new long[3];
        for (var i = 0; i < xs.Length; i++)
            if (!long.TryParse(xs[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return null;
        return (n[0], n[1], n[2], pre, xs.Length);
    }
}

public enum VersionSpecKind { Exact, Caret, Tilde, Latest, Bundle }
