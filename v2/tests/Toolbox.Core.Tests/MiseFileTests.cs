using Toolbox.Core.Flow;

namespace Toolbox.Core.Tests;

public sealed class MiseFileTests
{
    private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "mise.sample.toml"));

    [Fact]
    public void Parse_khong_sua_thi_ghi_ra_y_nguyen()
    {
        Assert.Equal(Sample, MiseFile.Parse(Sample).ToString());
    }

    [Fact]
    public void Doc_ten_task_va_lenh_run()
    {
        var m = MiseFile.Parse(Sample);
        Assert.Equal(["build", "restore", "smoke"], m.TaskNames);
        Assert.Equal("dotnet build", m.GetRun("build"));
        Assert.Equal("npx playwright test --grep @smoke", m.GetRun("smoke"));
        Assert.Null(m.GetRun("khong-co"));
    }

    [Fact]
    public void Sua_run_chi_doi_dung_gia_tri_giu_chu_thich()
    {
        var m = MiseFile.Parse(Sample);
        m.SetRun("build", "dotnet build -c Release");
        var expected = Sample.Replace("run = \"dotnet build\"   # giữ", "run = \"dotnet build -c Release\"   # giữ");
        Assert.Equal(expected, m.ToString());
    }

    [Fact]
    public void Them_task_moi_o_cuoi_va_doc_lai_duoc()
    {
        var m = MiseFile.Parse(Sample);
        m.SetRun("test", "dotnet test");
        var text = m.ToString();
        Assert.StartsWith(Sample, text);
        var again = MiseFile.Parse(text);
        Assert.Equal("dotnet test", again.GetRun("test"));
        Assert.Contains("test", again.TaskNames);
    }

    [Fact]
    public void File_loi_cu_phap_thi_bao_loi()
    {
        Assert.Throws<FormatException>(() => MiseFile.Parse("[tasks.build\nrun = 1"));
    }
}
