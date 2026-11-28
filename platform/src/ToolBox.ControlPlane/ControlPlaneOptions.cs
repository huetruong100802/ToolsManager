namespace ToolBox.ControlPlane;

/// <summary>Cấu hình Control Plane (section "ControlPlane"). Plan §5.1.</summary>
public sealed class ControlPlaneOptions
{
    public const string SectionName = "ControlPlane";

    public string DataDir { get; set; } = DefaultDataDir();
    public string HttpUrl { get; set; } = "http://127.0.0.1:7820";
    public string GrpcUrl { get; set; } = "http://127.0.0.1:7821";
    public int HeartbeatTimeoutSeconds { get; set; } = 15;
    public int AcceptTimeoutSeconds { get; set; } = 10;
    public int DefaultExpirySeconds { get; set; } = 300;
    public int MaxExpirySeconds { get; set; } = 3600;
    public int DefaultTimeoutSeconds { get; set; } = 60;
    public int MaxTimeoutSeconds { get; set; } = 600;
    public long DefaultMaxOutputBytes { get; set; } = 1048576;
    public bool DevTools { get; set; } = false;

    public static string DefaultDataDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ToolBox", "platform", "control-plane");

    /// <summary>Kiểm tra cấu hình; throw khi sai. Guard loopback theo ADR-006 (chưa có TLS).</summary>
    public void Validate()
    {
        LoopbackGuard.EnsureLoopback(nameof(HttpUrl), HttpUrl);
        LoopbackGuard.EnsureLoopback(nameof(GrpcUrl), GrpcUrl);
        if (string.IsNullOrWhiteSpace(DataDir))
            throw new InvalidOperationException("ControlPlane:DataDir must not be empty.");
        Positive(nameof(HeartbeatTimeoutSeconds), HeartbeatTimeoutSeconds);
        Positive(nameof(AcceptTimeoutSeconds), AcceptTimeoutSeconds);
        Positive(nameof(DefaultExpirySeconds), DefaultExpirySeconds);
        Positive(nameof(MaxExpirySeconds), MaxExpirySeconds);
        Positive(nameof(DefaultTimeoutSeconds), DefaultTimeoutSeconds);
        Positive(nameof(MaxTimeoutSeconds), MaxTimeoutSeconds);
        Positive(nameof(DefaultMaxOutputBytes), DefaultMaxOutputBytes);
        if (DefaultExpirySeconds > MaxExpirySeconds)
            throw new InvalidOperationException("ControlPlane:DefaultExpirySeconds must be <= MaxExpirySeconds.");
        if (DefaultTimeoutSeconds > MaxTimeoutSeconds)
            throw new InvalidOperationException("ControlPlane:DefaultTimeoutSeconds must be <= MaxTimeoutSeconds.");
    }

    private static void Positive(string name, long value)
    {
        if (value <= 0) throw new InvalidOperationException($"ControlPlane:{name} must be > 0.");
    }
}

/// <summary>ADR-006: Control Plane từ chối khởi động nếu bind địa chỉ không phải loopback.</summary>
public static class LoopbackGuard
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "127.0.0.1", "localhost", "::1", "[::1]",
    };

    public static void EnsureLoopback(string name, string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new InvalidOperationException(
                $"ControlPlane:{name} '{url}' is not a valid absolute URL (wildcard hosts are not allowed).");
        if (!Allowed.Contains(uri.Host))
            throw new InvalidOperationException(
                $"ControlPlane:{name} host '{uri.Host}' is not loopback. G1 has no TLS: only 127.0.0.1, localhost or ::1 may be bound (ADR-006).");
    }
}
