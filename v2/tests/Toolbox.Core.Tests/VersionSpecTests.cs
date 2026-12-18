using Toolbox.Core.Install;

namespace Toolbox.Core.Tests;

/// <summary>
/// Khoảng bản trong <c>project.toml</c> (ADR-016 D3) theo quy tắc của node-semver (research §11): <c>^</c> không đổi số khác 0 đầu tiên,
/// <c>~</c> cho đổi patch (hoặc minor khi chỉ ghi major), bản thử chỉ khớp khi khai báo cũng là bản thử cùng [major, minor, patch].
/// </summary>
public sealed class VersionSpecTests
{
    [Theory]
    [InlineData("^1.2.3", "1.2.3", true)]
    [InlineData("^1.2.3", "1.9.0", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData("^1.2", "1.9.9", true)]
    [InlineData("^0.0", "0.0.9", true)]
    [InlineData("^0.0", "0.1.0", false)]
    [InlineData("~1.2.3", "1.2.9", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("~1.2", "1.2.0", true)]
    [InlineData("~1", "1.9.0", true)]
    [InlineData("~1", "2.0.0", false)]
    [InlineData("^1.2.3", "1.3.0-beta.1", false)]
    [InlineData("^1.2.3-beta.2", "1.2.3-beta.4", true)]
    [InlineData("^1.2.3-beta.2", "1.2.4-beta.1", false)]
    [InlineData("^1.2.3-beta.2", "1.2.5", true)]
    [InlineData("latest", "3.0.0", true)]
    [InlineData("latest", "3.0.0-rc.1", false)]
    [InlineData("1.2.3", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.4", false)]
    public void Khop_khoang_nhu_node_semver(string spec, string version, bool expected) =>
        Assert.Equal(expected, VersionSpec.Parse(spec)!.Satisfies(version));

    [Fact]
    public void Phan_loai_va_chon_ban_cao_nhat()
    {
        Assert.Null(VersionSpec.Parse(null));
        Assert.Null(VersionSpec.Parse("  "));
        Assert.Equal(VersionSpecKind.Caret, VersionSpec.Parse("^1.0.0")!.Kind);
        Assert.Equal(VersionSpecKind.Tilde, VersionSpec.Parse("~1.0.0")!.Kind);
        Assert.Equal(VersionSpecKind.Latest, VersionSpec.Parse("latest")!.Kind);
        Assert.Equal("team", VersionSpec.Parse("bundle:team")!.BundleName);
        Assert.True(VersionSpec.Parse("1.0.0")!.IsExact);
        Assert.True(VersionSpec.Parse("^1.0.0")!.IsRange);
        Assert.False(VersionSpec.Parse("bundle:team")!.IsRange);
        Assert.Equal("1.4.0", VersionSpec.Parse("^1.0.0")!.Best(["0.9.0", "1.0.0", "1.4.0", "2.0.0", "1.5.0-rc.1"]));
        Assert.Null(VersionSpec.Parse("^3.0.0")!.Best(["1.0.0", "2.0.0"]));
    }

    [Theory]
    [InlineData("^1.0.0", "1.4.0", "^1.0.0")]
    [InlineData("^1.0.0", "2.0.0", "^2.0.0")]
    [InlineData("~1.2.0", "1.3.1", "~1.3.1")]
    [InlineData("1.0.0", "1.1.0", "1.1.0")]
    [InlineData("latest", "9.0.0", "latest")]
    [InlineData("bundle:team", "2.0.0", "bundle:team")]
    public void Ghi_lai_khai_bao_giu_toan_tu_nhu_pnpm_up(string spec, string next, string expected) =>
        Assert.Equal(expected, VersionSpec.Parse(spec)!.Rewrite(next));
}
