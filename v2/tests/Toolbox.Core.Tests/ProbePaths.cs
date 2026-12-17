namespace Toolbox.Core.Tests;

/// <summary>Đường dẫn tới AotProbe đã build cùng cấu hình (bản JIT; bản AOT được kiểm riêng trong verify/CI).</summary>
internal static class ProbePaths
{
    public static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

    public static string AotProbeDll
    {
        get
        {
            // tests/Toolbox.Core.Tests/bin/<cfg>/net10.0 → tests/Toolbox.AotProbe/bin/<cfg>/net10.0
            var here = new DirectoryInfo(AppContext.BaseDirectory);
            var tfm = here.Name;
            var cfg = here.Parent!.Name;
            var testsDir = here.Parent!.Parent!.Parent!.Parent!.FullName;
            return Path.Combine(testsDir, "Toolbox.AotProbe", "bin", cfg, tfm, "Toolbox.AotProbe.dll");
        }
    }
}
