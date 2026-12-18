using System.Diagnostics;
using Toolbox.Core.Flow;
using Toolbox.Core.Projects;

namespace Toolbox.Core.Tests;

/// <summary>
/// T-402: phát hiện stack trên repo mẫu <c>v2/tests/stacks/*</c> và mẫu <c>mise.toml</c> so với bản vàng trong từng thư mục.
/// Đặt <c>TOOLBOX_UPDATE_GOLDEN=1</c> để ghi lại bản vàng (rồi xem diff trước khi commit).
/// <c>TOOLBOX_LIVE_MISE=&lt;đường dẫn mise&gt;</c>: chạy <c>mise run build</c> thật trên bản sao repo mẫu (CI chạy ở job <c>stacks</c>).
/// </summary>
public sealed class StackDetectorTests
{
    /// <summary>tests/Toolbox.Core.Tests/bin/&lt;cfg&gt;/net10.0 → tests/stacks.</summary>
    private static string Stacks => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "stacks"));

    [Theory]
    [InlineData("dotnet", "dotnet", "Hello.csproj")]
    [InlineData("maui", "maui", "App.csproj")]
    [InlineData("angular", "angular", "angular.json")]
    [InlineData("spring-maven", "spring-maven", "pom.xml")]
    [InlineData("spring-gradle", "spring-gradle", "build.gradle.kts")]
    [InlineData("android", "android", "build.gradle.kts")]
    [InlineData("go", "go", "go.mod")]
    [InlineData("rust", "rust", "Cargo.toml")]
    public void Phat_hien_dung_mot_stack(string folder, string stack, string marker)
    {
        var scan = StackDetector.Detect(Path.Combine(Stacks, folder), TimeSpan.FromSeconds(5));
        Assert.False(scan.Truncated);
        var d = Assert.Single(scan.Detections);
        Assert.Equal(stack, d.Stack);
        Assert.Equal("", d.Dir);
        Assert.Equal(marker, d.Marker);
    }

    [Fact]
    public void Monorepo_moi_stack_mot_thu_muc_bo_thu_muc_rac()
    {
        var root = Path.Combine(Stacks, "monorepo");
        var scan = StackDetector.Detect(root, TimeSpan.FromSeconds(5));
        Assert.Equal([("dotnet", "api"), ("go", "worker")], scan.Detections.Select(d => (d.Stack, d.Dir)));

        // node_modules/obj/thư mục ẩn không được quét.
        var tmp = Directory.CreateTempSubdirectory("tbx-stack-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "node_modules", "x"));
            File.WriteAllText(Path.Combine(tmp, "node_modules", "x", "go.mod"), "module x\n");
            Directory.CreateDirectory(Path.Combine(tmp, ".hidden"));
            File.WriteAllText(Path.Combine(tmp, ".hidden", "Cargo.toml"), "");
            Assert.Empty(StackDetector.Detect(tmp).Detections);
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Fact]
    public void Doc_phien_ban_ghim_san_trong_du_an()
    {
        var t = StackTemplates.For(Path.Combine(Stacks, "spring-maven"), StackDetector.Detect(Path.Combine(Stacks, "spring-maven")).Detections[0]);
        Assert.Equal("21", t.Tools["java"]);
        Assert.False(t.Tools.ContainsKey("maven")); // có mvnw thì không cần maven
        Assert.Equal("17", StackTemplates.For(Path.Combine(Stacks, "spring-gradle"), StackDetector.Detect(Path.Combine(Stacks, "spring-gradle")).Detections[0]).Tools["java"]);
        Assert.Equal("1.24", StackTemplates.For(Path.Combine(Stacks, "go"), StackDetector.Detect(Path.Combine(Stacks, "go")).Detections[0]).Tools["go"]);
    }

    public static TheoryData<string> Folders => ["dotnet", "maui", "angular", "spring-maven", "spring-gradle", "android", "go", "rust", "monorepo"];

    [Theory]
    [MemberData(nameof(Folders))]
    public void Mau_mise_toml_khop_ban_vang_va_doc_lai_duoc(string folder)
    {
        var root = Path.Combine(Stacks, folder);
        var text = StackTemplates.Render(root, StackDetector.Detect(root, TimeSpan.FromSeconds(5)).Detections);
        var golden = Path.Combine(root, StackTemplates.FileName);
        if (Environment.GetEnvironmentVariable("TOOLBOX_UPDATE_GOLDEN") == "1") File.WriteAllText(golden, text);
        Assert.Equal(File.ReadAllText(golden).ReplaceLineEndings("\n"), text);

        var mise = MiseFile.Parse(text);
        foreach (var t in new[] { "build", "test", "smoke", "ci" }) Assert.Contains(t, mise.TaskNames);
    }

    [Fact]
    public void Khong_ghi_de_mise_toml_co_san()
    {
        var tmp = Directory.CreateTempSubdirectory("tbx-stack-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(tmp, "go.mod"), "module x\n\ngo 1.24\n");
            var d = StackDetector.Detect(tmp).Detections;
            Assert.True(StackTemplates.WriteIfMissing(tmp, d));
            File.WriteAllText(Path.Combine(tmp, "mise.toml"), "# của tôi\n");
            Assert.False(StackTemplates.WriteIfMissing(tmp, d));
            Assert.Equal("# của tôi\n", File.ReadAllText(Path.Combine(tmp, "mise.toml")));
        }
        finally { Directory.Delete(tmp, true); }
    }

    [Theory]
    [InlineData("dotnet")]
    [InlineData("go")]
    [InlineData("rust")]
    [InlineData("angular")]
    [InlineData("monorepo")]
    public void Mise_run_build_that(string folder)
    {
        var mise = Environment.GetEnvironmentVariable("TOOLBOX_LIVE_MISE");
        Assert.SkipWhen(string.IsNullOrEmpty(mise), "Đặt TOOLBOX_LIVE_MISE=<đường dẫn mise> để chạy mise run build thật.");
        var tmp = Directory.CreateTempSubdirectory("tbx-mise-").FullName;
        try
        {
            Copy(Path.Combine(Stacks, folder), tmp);
            File.Copy(Path.Combine(Stacks, "Directory.Build.props"), Path.Combine(tmp, "Directory.Build.props"), true);
            File.Copy(Path.Combine(Stacks, "Directory.Packages.props"), Path.Combine(tmp, "Directory.Packages.props"), true);
            Run(mise!, tmp, "trust", "--yes", Path.Combine(tmp, "mise.toml"));
            var (code, output) = Run(mise!, tmp, "run", "build");
            Assert.True(code == 0, output);
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private static (int, string) Run(string exe, string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var e = p.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!p.WaitForExit(TimeSpan.FromMinutes(10))) { p.Kill(true); return (-1, "hết giờ"); }
        return (p.ExitCode, o.Result + e.Result);
    }

    private static void Copy(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
            if (Path.GetFileName(d) is not ("node_modules" or "bin" or "obj" or "target" or "dist" or ".angular")) Copy(d, Path.Combine(dest, Path.GetFileName(d)));
    }
}
