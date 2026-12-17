using Toolbox.Core.Flow;

namespace Toolbox.Core.Tests;

/// <summary>T-404 (R-41): đồ thị depends của mise.toml, bố cục (chuyển từ v1) và phép sửa.</summary>
public sealed class FlowGraphTests
{
    private const string Mono = """
        # monorepo
        [tasks."build:api"]
        run = "dotnet build api"

        [tasks."build:web"]
        run = "npm run build"
        depends = ["install:web"]

        [tasks."install:web"]
        run = "npm ci"

        [tasks.build]
        depends = ["build:*"]
        run = "echo xong"

        [tasks.test]
        run = "dotnet test"
        depends = ["build --release", "khong-co"]

        [tasks.ci]
        depends = ["build", "test"]
        run = "echo ci"   # cuối
        """;

    [Fact]
    public void Do_thi_giai_mau_tham_so_va_xep_cot()
    {
        var g = FlowGraph.Build(MiseFile.Parse(Mono));
        Assert.Empty(g.Cycle);
        Assert.Equal(["build:api", "install:web", "build:web", "build", "test", "ci"], g.Nodes.Select(n => n.Name));
        Assert.Equal(["build:api", "build:web"], g["build"]!.Needs);
        Assert.Equal(["build"], g["test"]!.Needs);
        Assert.Equal(["khong-co"], g["test"]!.Unknown);
        Assert.Equal(0, g["build:api"]!.Cell.Column);
        Assert.Equal(0, g["install:web"]!.Cell.Column);
        Assert.Equal(1, g["build:web"]!.Cell.Column);
        Assert.Equal(2, g["build"]!.Cell.Column);
        Assert.Equal(4, g["ci"]!.Cell.Column);
        // Hai task cột 0 khác làn; nhánh web đi thẳng một làn.
        Assert.NotEqual(g["build:api"]!.Cell.Lane, g["install:web"]!.Cell.Lane);
        Assert.Equal(g["install:web"]!.Cell.Lane, g["build:web"]!.Cell.Lane);
        Assert.Equal(5, g.Columns);
        Assert.Contains(("build", "ci"), g.Edges);
        Assert.True(g.DependsOn("ci", "install:web"));
        Assert.False(g.DependsOn("build:api", "ci"));
    }

    [Fact]
    public void Bo_cuc_giong_v1()
    {
        // Ca của test v1 StackPartialRunTests (Layout kim cương): a → (b, c) → d.
        var cells = FlowGraph.Layout([[], [0], [0], [1, 2]]);
        Assert.Equal([new(0, 0), new(1, 0), new(1, 1), new(2, 0)], cells);
    }

    [Fact]
    public void Vong_phu_thuoc_duoc_bao()
    {
        var g = FlowGraph.Build(MiseFile.Parse("""
            [tasks.a]
            run = "x"
            depends = ["b"]
            [tasks.b]
            run = "y"
            depends = ["a"]
            [tasks.c]
            run = "z"
            """));
        Assert.Equal(["a", "b"], g.Cycle);
        Assert.Equal("c", g.Nodes[0].Name);
    }

    [Fact]
    public void Noi_bo_noi_tu_choi_vong()
    {
        var m = MiseFile.Parse(Mono);
        Assert.Null(FlowEditor.Link(m, "build:api", "install:web"));
        Assert.Equal(["install:web"], m.Get("build:api")!.Depends);
        Assert.Null(FlowEditor.Link(m, "build:api", "install:web")); // đã nối: không lặp
        Assert.Single(m.Get("build:api")!.Depends);
        Assert.Contains("vòng", FlowEditor.Link(m, "install:web", "ci"));
        Assert.Equal("Task không chờ chính nó được.", FlowEditor.Link(m, "ci", "ci"));
        Assert.Contains("mẫu", FlowEditor.Unlink(m, "build", "build:api"));
        Assert.Null(FlowEditor.Unlink(m, "test", "build")); // bỏ "build --release"
        Assert.Equal(["khong-co"], m.Get("test")!.Depends);
        Assert.Contains("run = \"echo ci\"   # cuối", m.ToString());
    }

    [Fact]
    public void Dat_danh_sach_cho_giu_chu_va_tu_choi_vong()
    {
        var m = MiseFile.Parse(Mono);
        Assert.Null(FlowEditor.SetNeeds(m, "ci", ["build --release", "test"]));
        Assert.Equal(["build --release", "test"], m.Get("ci")!.Depends);
        Assert.Contains("Không có task nào khớp", FlowEditor.SetNeeds(m, "ci", ["lint:*"]));
        Assert.Equal("Danh sách chờ này tạo vòng phụ thuộc.", FlowEditor.SetNeeds(m, "install:web", ["ci"]));
        Assert.Empty(m.Get("install:web")!.Depends);
    }

    [Fact]
    public void Them_luu_xoa_task()
    {
        var m = MiseFile.Parse(Mono);
        Assert.Contains("Tên task", FlowEditor.Add(m, "lint web", "x"));
        Assert.Contains("Đã có", FlowEditor.Add(m, "ci", "x"));
        Assert.Null(FlowEditor.Add(m, "lint:web", "npx ng lint"));
        Assert.Null(FlowEditor.Save(m, "lint:web", new TaskEdit("npm ci\nnpx ng lint\n", "Lint", "src/**/*.ts\nangular.json", "", "2m")));
        var t = m.Get("lint:web")!;
        Assert.Equal(["npm ci", "npx ng lint"], t.Run);
        Assert.Equal("Lint", t.Description);
        Assert.Equal(["src/**/*.ts", "angular.json"], t.Sources);
        Assert.Equal("2m", t.Timeout);
        Assert.Contains("Timeout", FlowEditor.Save(m, "lint:web", new TaskEdit("x", null, null, null, "lâu")));
        Assert.Contains("ít nhất một lệnh", FlowEditor.Save(m, "lint:web", new TaskEdit(" ", null, null, null, null)));
        Assert.Null(FlowEditor.Save(m, "lint:web", new TaskEdit("npx ng lint", null, null, null, null)));
        t = m.Get("lint:web")!;
        Assert.Equal(["npx ng lint"], t.Run);
        Assert.Null(t.Timeout);
        Assert.Empty(t.Sources);
        Assert.Null(FlowEditor.Link(m, "ci", "lint:web"));
        Assert.Null(FlowEditor.Remove(m, "lint:web"));
        Assert.Equal(["build", "test"], m.Get("ci")!.Depends);
        Assert.NotNull(FlowEditor.Remove(m, "lint:web"));
        Assert.StartsWith("# monorepo\n[tasks.\"build:api\"]", m.ToString().Replace("\r", ""));
    }

    [Fact]
    public void Task_co_buoc_goi_task_khong_sua_lenh_tu_toolbox()
    {
        var m = MiseFile.Parse("""
            [tasks.a]
            run = "x"
            [tasks.b]
            run = [{ task = "a" }, "y"]
            """);
        var b = m.Get("b")!;
        Assert.Contains("{ task", FlowEditor.Save(m, "b", new TaskEdit("z", null, null, null, null)));
        Assert.Null(FlowEditor.Save(m, "b", new TaskEdit(string.Join("\n", b.Run), "Mô tả", null, null, "30s")));
        Assert.Equal("30s", m.Get("b")!.Timeout);
    }
}
