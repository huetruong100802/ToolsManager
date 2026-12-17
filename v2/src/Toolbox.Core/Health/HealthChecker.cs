using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using Toolbox.Core.Install;

namespace Toolbox.Core.Health;

/// <summary>Lệnh chạy một MCP server qua stdio.</summary>
public sealed record StdioServerSpec(string Name, string Command, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string?>? Environment = null, string? WorkingDirectory = null);

/// <summary>Mã lỗi kiểm sức khoẻ (R-26). Giá trị là chuỗi cố định để CLI <c>--json</c> và UI dùng chung.</summary>
public static class HealthCode
{
    public const string Ok = "ok";
    public const string MissingRuntime = "missing-runtime";
    public const string CommandNotFound = "command-not-found";
    public const string MissingEnv = "missing-env";
    public const string Unauthorized = "unauthorized";
    public const string PortBusy = "port-busy";
    public const string StdoutGarbage = "stdout-garbage";
    public const string Timeout = "timeout";
    public const string Exited = "exited";
    public const string Error = "error";
}

/// <summary>
/// Kết quả kiểm sức khoẻ (R-25). <see cref="TokenEstimate"/> ước lượng thô: ~4 ký tự JSON định nghĩa tool một token.
/// <see cref="Code"/> theo <see cref="HealthCode"/>; <see cref="Fix"/> là bước sửa gợi ý (lệnh cài, biến cần đặt…), không bao giờ chứa giá trị bí mật.
/// Chạy được nhưng có rác trên stdout thì <see cref="Ok"/> vẫn true, <see cref="Code"/> là <see cref="HealthCode.StdoutGarbage"/>.
/// </summary>
public sealed record HealthResult(bool Ok, int ToolCount, IReadOnlyList<string> ToolNames, long StartupMs, int TokenEstimate, string? Error,
    string Code = HealthCode.Ok, string? Fix = null);

/// <summary>
/// Kiểm một MCP server thật sự chạy: khởi động theo đúng cấu hình đã ghi, gọi <c>tools/list</c> bằng SDK MCP C# chính thức (T-004),
/// rồi phân loại lỗi (T-211, R-26). Kiểm trước khi chạy: lệnh có trên PATH không (thiếu <c>npx/uvx/dnx/docker</c> là thiếu runtime),
/// biến môi trường bắt buộc có giá trị chưa. Khi chạy: gom stderr (<c>StandardErrorLines</c>) và sự kiện log
/// <c>TransportMessageParseFailed</c> của SDK (dòng stdout không phải JSON-RPC).
/// </summary>
public static partial class HealthChecker
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Kiểm theo cách chạy đã ghi vào client. <paramref name="requiredEnv"/>: tên biến bắt buộc (từ <see cref="InputVariable"/>).</summary>
    public static Task<HealthResult> CheckAsync(ServerRunSpec spec, IEnumerable<string>? requiredEnv = null, TimeSpan? timeout = null,
        string? workingDirectory = null, HttpClient? http = null, CancellationToken ct = default)
    {
        if (spec.Type != SpecType.Stdio) return CheckRemoteAsync(spec, timeout, http, ct);
        var missing = (requiredEnv ?? []).Where(n => !spec.Env.TryGetValue(n, out var v) || string.IsNullOrEmpty(v)).ToList();
        if (missing.Count > 0)
            return Task.FromResult(Fail(0, HealthCode.MissingEnv, $"Thiếu biến môi trường bắt buộc: {string.Join(", ", missing)}.",
                $"Đặt giá trị cho {string.Join(", ", missing)} rồi kiểm lại."));
        return CheckAsync(new StdioServerSpec(spec.Name, spec.Command!, spec.Args,
            spec.Env.ToDictionary(kv => kv.Key, kv => (string?)kv.Value), workingDirectory), timeout, ct);
    }

    /// <summary>
    /// SDK tự đặt hạn bắt tay 60 giây (<c>McpClientOptions.InitializationTimeout</c>), cắt ngang trước hạn người gọi đặt
    /// (server npx lần đầu trên Windows có khi chậm hơn). Đặt dài hơn hạn của lần kiểm một khoảng, để hạn của Toolbox (huỷ token)
    /// luôn đến trước và lỗi được xếp là <see cref="HealthCode.Timeout"/>; đặt bằng đúng hạn thì hai bên tranh nhau, có lần SDK ném
    /// lỗi bắt tay trước và bị xếp thành <c>error</c>.
    /// </summary>
    private static McpClientOptions ClientOptions(TimeSpan limit) => new() { InitializationTimeout = limit + TimeSpan.FromSeconds(30) };

    public static async Task<HealthResult> CheckAsync(StdioServerSpec spec, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var limit = timeout ?? DefaultTimeout;
        if (Resolve(spec.Command) is not { } resolved) return NotFound(spec.Command);

        var (command, arguments) = WrapForWindows(resolved, spec.Arguments);
        var stderr = new List<string>();
        var logs = new CaptureLoggerFactory();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(limit);
        var sw = Stopwatch.StartNew();
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = spec.Name,
                Command = command,
                Arguments = [.. arguments],
                EnvironmentVariables = spec.Environment?.ToDictionary(),
                WorkingDirectory = spec.WorkingDirectory,
                StandardErrorLines = line => { lock (stderr) stderr.Add(line); },
            }, logs);
            await using var client = await McpClient.CreateAsync(transport, ClientOptions(limit), loggerFactory: logs, cancellationToken: cts.Token);
            var tools = await client.ListToolsAsync(cancellationToken: cts.Token);
            sw.Stop();
            var chars = tools.Sum(t => t.Name.Length + (t.Description?.Length ?? 0) + t.ProtocolTool.InputSchema.GetRawText().Length);
            var garbage = logs.ParseFailures > 0;
            return new HealthResult(true, tools.Count, tools.Select(t => t.Name).ToList(), sw.ElapsedMilliseconds, (chars + 3) / 4,
                garbage ? GarbageMessage : null, garbage ? HealthCode.StdoutGarbage : HealthCode.Ok, garbage ? GarbageFix : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Classify(sw.ElapsedMilliseconds, Snapshot(stderr), logs.ParseFailures, null, limit);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Classify(sw.ElapsedMilliseconds, Snapshot(stderr), logs.ParseFailures, ex, limit);
        }
    }

    private static async Task<HealthResult> CheckRemoteAsync(ServerRunSpec spec, TimeSpan? timeout, HttpClient? http, CancellationToken ct)
    {
        var limit = timeout ?? DefaultTimeout;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(limit);
        var sw = Stopwatch.StartNew();
        try
        {
            var options = new HttpClientTransportOptions
            {
                Name = spec.Name,
                Endpoint = new Uri(spec.Url!),
                TransportMode = spec.Type == SpecType.Sse ? HttpTransportMode.Sse : HttpTransportMode.StreamableHttp,
                AdditionalHeaders = spec.Headers.ToDictionary(),
            };
            var transport = http is null ? new HttpClientTransport(options) : new HttpClientTransport(options, http, null, false);
            await using var client = await McpClient.CreateAsync(transport, ClientOptions(limit), cancellationToken: cts.Token);
            var tools = await client.ListToolsAsync(cancellationToken: cts.Token);
            sw.Stop();
            var chars = tools.Sum(t => t.Name.Length + (t.Description?.Length ?? 0) + t.ProtocolTool.InputSchema.GetRawText().Length);
            return new HealthResult(true, tools.Count, tools.Select(t => t.Name).ToList(), sw.ElapsedMilliseconds, (chars + 3) / 4, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Classify(sw.ElapsedMilliseconds, [], 0, null, limit);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Classify(sw.ElapsedMilliseconds, [], 0, ex, limit);
        }
    }

    private const string GarbageMessage = "Server ghi chữ không phải JSON-RPC ra stdout (stdout chỉ được dùng cho giao thức MCP).";
    private const string GarbageFix = "Báo tác giả server chuyển log sang stderr; nếu server có tuỳ chọn tắt log/banner thì bật nó.";

    /// <summary>Phân loại lỗi từ stderr, số dòng stdout hỏng, ngoại lệ (R-26). Thứ tự: rác stdout, cổng bận, 401, thiếu biến, quá hạn, thoát.</summary>
    internal static HealthResult Classify(long ms, IReadOnlyList<string> stderr, int parseFailures, Exception? ex, TimeSpan limit)
    {
        var tail = string.Join("\n", stderr.TakeLast(5));
        var all = string.Join("\n", stderr) + "\n" + Flatten(ex);
        if (parseFailures > 0) return Fail(ms, HealthCode.StdoutGarbage, GarbageMessage, GarbageFix);
        if (PortBusyPattern().IsMatch(all))
            return Fail(ms, HealthCode.PortBusy, "Cổng mạng server cần đang bị chương trình khác dùng." + Tail(tail),
                "Tắt chương trình đang giữ cổng hoặc đổi cổng trong tham số/biến môi trường của server.");
        if (StatusOf(ex) is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || UnauthorizedPattern().IsMatch(all))
            return Fail(ms, HealthCode.Unauthorized, "Server từ chối xác thực (401/403): token hoặc khoá API sai hay hết hạn." + Tail(tail),
                "Kiểm lại token/khoá API trong bí mật của server rồi kiểm lại.");
        if (MissingEnvPattern().IsMatch(all))
            return Fail(ms, HealthCode.MissingEnv, "Server báo thiếu biến môi trường." + Tail(tail),
                "Đặt biến môi trường server yêu cầu (xem thông báo ở trên) rồi kiểm lại.");
        if (ex is null)
            return Fail(ms, HealthCode.Timeout, $"Quá hạn {limit.TotalSeconds:0} giây khi chờ server trả lời." + Tail(tail),
                "Server có thể đang tải gói lần đầu: thử kiểm lại; nếu vẫn quá hạn, chạy lệnh trong terminal để xem nó dừng ở đâu.");
        if (ExitedPattern().IsMatch(Flatten(ex)))
            return Fail(ms, HealthCode.Exited, "Server thoát ngay sau khi khởi động." + Tail(tail),
                "Chạy lệnh trong terminal để xem lỗi đầy đủ.");
        return Fail(ms, HealthCode.Error, ex.Message + Tail(tail), null);
    }

    private static string Tail(string tail) => tail.Length == 0 ? "" : "\nstderr:\n" + tail;

    private static HealthResult Fail(long ms, string code, string message, string? fix) => new(false, 0, [], ms, 0, message, code, fix);

    internal static HealthResult NotFound(string command)
    {
        var file = command[(command.LastIndexOfAny(['/', '\\']) + 1)..];
        var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
        var runtime = Enum.GetValues<Runtime>().Cast<Runtime?>().FirstOrDefault(r => RuntimeProbe.CommandOf(r!.Value) == name);
        return runtime is { } r
            ? Fail(0, HealthCode.MissingRuntime, $"Chưa có lệnh {name} ({r}) trên máy.", RuntimeProbe.InstallHint(r, OperatingSystem.IsWindows()))
            : Fail(0, HealthCode.CommandNotFound, $"Không tìm thấy lệnh '{command}'.", "Kiểm đường dẫn lệnh hoặc cài lại server.");
    }

    /// <summary>Đường dẫn tuyệt đối có thật, hoặc tìm trên PATH (PATHEXT trên Windows) như RuntimeProbe.</summary>
    private static string? Resolve(string command)
    {
        if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;
        if (command.Contains('/') || command.Contains('\\'))
            return File.Exists(Path.GetFullPath(command)) ? Path.GetFullPath(command) : null;
        return RuntimeProbe.FindExecutable(command, Environment.GetEnvironmentVariable("PATH") ?? "",
            Environment.GetEnvironmentVariable("PATHEXT"), OperatingSystem.IsWindows());
    }

    /// <summary>Windows: <c>npx.cmd</c> và các shim .cmd/.bat phải chạy qua <c>cmd.exe /c</c> (như v1 và test T-004).</summary>
    private static (string, IReadOnlyList<string>) WrapForWindows(string resolved, IReadOnlyList<string> args) =>
        OperatingSystem.IsWindows() && (resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            ? ("cmd.exe", ["/d", "/c", resolved, .. args])
            : (resolved, args);

    private static List<string> Snapshot(List<string> lines) { lock (lines) return [.. lines]; }

    private static string Flatten(Exception? ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException) parts.Add(e.Message);
        return string.Join("\n", parts);
    }

    private static HttpStatusCode? StatusOf(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is HttpRequestException { StatusCode: { } code }) return code;
        return null;
    }

    // Mẫu thông báo thường gặp: Node "EADDRINUSE", Python/Go "address already in use", Windows WSAEADDRINUSE (10048).
    [GeneratedRegex(@"EADDRINUSE|address already in use|Only one usage of each socket address|\b10048\b", RegexOptions.IgnoreCase)]
    private static partial Regex PortBusyPattern();

    [GeneratedRegex(@"\b401\b|\b403\b|unauthori[sz]ed|invalid[ _-]?(api[ _-]?)?(key|token)|authentication failed", RegexOptions.IgnoreCase)]
    private static partial Regex UnauthorizedPattern();

    [GeneratedRegex(@"(environment variable|env var)s?\b.*\b(not set|missing|required|undefined|not defined)\b|\b(missing|required|not set)\b.*\b(environment variable|env var)|\b[A-Z][A-Z0-9_]*_(KEY|TOKEN|SECRET)\b.*\b(not set|missing|required)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MissingEnvPattern();

    // SDK 2.4.1: "MCP server process exited unexpectedly (exit code: N)" hoặc "The transport was closed." khi tiến trình thoát trước initialize.
    [GeneratedRegex(@"exited unexpectedly|transport was closed", RegexOptions.IgnoreCase)]
    private static partial Regex ExitedPattern();

    /// <summary>Bắt sự kiện log của SDK; chỉ đếm, không lưu nội dung (dòng hỏng có thể chứa bí mật).</summary>
    private sealed class CaptureLoggerFactory : ILoggerFactory, ILogger
    {
        private int _parseFailures;
        public int ParseFailures => Volatile.Read(ref _parseFailures);
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name is { } n && n.Contains("MessageParseFailed", StringComparison.Ordinal)) Interlocked.Increment(ref _parseFailures);
        }
    }
}
