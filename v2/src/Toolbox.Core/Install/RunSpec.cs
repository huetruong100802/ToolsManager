namespace Toolbox.Core.Install;

/// <summary>Kiểu chạy của server: tiến trình stdio hoặc server từ xa (<c>streamable-http</c>, <c>sse</c>).</summary>
public enum SpecType { Stdio, Http, Sse }

/// <summary>
/// Cách chạy một server MCP, đủ để ghi vào client và để kiểm sức khoẻ. Giá trị người dùng nhập ở dạng
/// <c>${input:ID}</c> cho tới khi <see cref="RunSpecBuilder.Resolve"/> thay bằng giá trị thật.
/// </summary>
public sealed record ServerRunSpec(
    string Name,
    SpecType Type,
    string? Command,
    IReadOnlyList<string> Args,
    IReadOnlyDictionary<string, string> Env,
    string? Url,
    IReadOnlyDictionary<string, string> Headers)
{
    public static ServerRunSpec Stdio(string name, string command, IReadOnlyList<string>? args = null, IReadOnlyDictionary<string, string>? env = null) =>
        new(name, SpecType.Stdio, command, args ?? [], env ?? new Dictionary<string, string>(), null, new Dictionary<string, string>());
}

/// <summary>Một giá trị cần người dùng nhập (tương ứng <c>IMcpServerVariable</c> của VS Code, thêm <see cref="IsRequired"/>).</summary>
public sealed record InputVariable(string Id, string Description, bool Password, bool IsRequired, string? Default, IReadOnlyList<string>? Options);

/// <summary>Một cách cài lấy từ <c>server.json</c>: một mục <c>packages[i]</c> hoặc <c>remotes[i]</c>.</summary>
public sealed record InstallOption(int Index, string RegistryType, string Transport, bool Supported, string? Reason)
{
    public bool IsRemote => RegistryType == RunSpecBuilder.Remote;
}

/// <summary>Kết quả dựng: cách chạy còn chỗ trống, danh sách giá trị cần nhập, ghi chú cho người dùng.</summary>
public sealed record RunSpecResult(ServerRunSpec Spec, IReadOnlyList<InputVariable> Inputs, IReadOnlyList<string> Notices, InstallOption Option, string? Version);
