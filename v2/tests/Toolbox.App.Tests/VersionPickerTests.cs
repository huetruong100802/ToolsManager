using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Toolbox.App.ViewModels;
using Toolbox.Core.Install;
using Xunit;

namespace Toolbox.App.Tests;

/// <summary>
/// Mỗi nơi một bản (ADR-016 D1, D2) và ô "Phiên bản" kiểu IDE ("Install Another Version" của VS Code, research §10):
/// chọn bản cho nơi đang xem; nơi khác giữ bản của mình; bản đã cài ở nơi khác thì nối dùng chung.
/// </summary>
public sealed class VersionPickerTests
{
    private const string Autorfp = "ai.autorfp/mcp";

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "serverjson", name + ".json"));

    [AvaloniaFact]
    public void Chon_ban_cho_may_roi_du_an_dung_chung_roi_doi_rieng_du_an()
    {
        using var h = new Harness();
        h.Versions[(Autorfp, "1.0.0")] = Fixture("remote-url-variables");
        h.Versions[(Autorfp, "1.1.0")] = UpdateSourceTests.Autorfp110;
        h.Init();
        UpdateSourceTests.Publish(h, UpdateSourceTests.Autorfp110);
        Harness.Wait(h.Vm.Discover.RefreshAsync());
        var d = h.Vm.Discover;
        var card = d.Cards.First(c => c.Name == Autorfp);

        // 1. Máy này: mở thẻ, danh sách bản tải từ registry (mới nhất trước), mặc định bản mới nhất; chọn bản cũ hơn rồi cài.
        card.IsExpanded = true;
        Harness.Until(() => card.HasVersions);
        Assert.Equal(["1.1.0", "1.0.0"], card.Versions.Select(v => v.Version));
        Assert.Equal("1.1.0 · mới nhất", card.Versions[0].Text);
        Assert.Equal("1.1.0", card.SelectedVersion!.Version);
        Assert.Contains("/mcp/v2", card.CommandText);
        card.Inputs.Single().Value = "api.autorfp.ai";
        card.SelectedVersion = card.Versions.Single(v => v.Version == "1.0.0");
        Assert.DoesNotContain("/mcp/v2", card.CommandText);
        Assert.Equal("api.autorfp.ai", card.Inputs.Single().Value); // giá trị đã gõ giữ khi đổi bản
        Assert.Equal("Cài & Nối", card.PrimaryText);
        Assert.Contains(h.Window.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "VersionPicker" && c.IsEffectivelyVisible);
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.IsInstalled && !card.Busy);
        Assert.Equal("1.0.0", card.Installed!.Version);
        Assert.True(card.HasUpdate); // catalog có 1.1.0
        Assert.Contains("1.0.0 · đang dùng ở máy này", card.Versions.Single(v => v.Version == "1.0.0").Text);
        Assert.Contains("https://api.autorfp.ai/mcp\"", File.ReadAllText(h.CursorConfig));

        // 2. Mở dự án web: thẻ xem nơi "dự án web", chưa có ở đó; bản mặc định 1.1.0 thì phải cài riêng.
        var web = Directory.CreateDirectory(Path.Combine(h.Dir, "web")).FullName;
        h.Host.NextFolder = web;
        Harness.Wait(d.TargetProjectCommand.ExecuteAsync(null));
        Assert.False(card.IsInstalled); // thẻ đã đóng sau khi cài, hàng vẫn theo nơi đang xem
        Assert.Equal("Có ở máy này", card.RowStatus);
        card.IsExpanded = true;
        Harness.Until(() => card.ProjectScope);
        Assert.Equal("Chưa cài cho dự án web", card.StatusText);
        Assert.Equal("1.1.0", card.SelectedVersion!.Version);
        Assert.Equal("Cài & Nối", card.PrimaryText);
        Assert.Contains("Cài bản 1.1.0 riêng cho dự án web", card.VersionHint);

        // Chọn 1.0.0 (máy đã có): nối dùng chung dòng của máy, không cài lại, không nhập lại giá trị.
        card.SelectedVersion = card.Versions.Single(v => v.Version == "1.0.0");
        Assert.Equal("Nối", card.PrimaryText);
        Assert.Contains("dùng chung", card.VersionHint);
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.IsInstalled && !card.Busy);
        var rows = Harness.Wait(h.Vm.Services.Db(conn => new InstalledStore(conn).FindAll("mcp", Autorfp)));
        Assert.Single(rows);
        Assert.Equal("1.0.0", ProjectLock.Read(web).Single().Version);
        Assert.Equal("máy này, dự án này", card.InstalledWhere);

        // 3. Đổi riêng dự án sang 1.1.0: dự án tách dòng mới, máy này vẫn 1.0.0; lock của dự án ghi 1.1.0.
        card.SelectedVersion = card.Versions.Single(v => v.Version == "1.1.0");
        Assert.True(card.IsSwitch);
        Assert.Equal("Đổi sang 1.1.0", card.PrimaryText);
        Assert.Contains("máy này vẫn dùng 1.0.0", card.VersionHint);
        Harness.Wait(card.PrimaryCommand.ExecuteAsync(null));
        Harness.Until(() => card.Installed?.Version == "1.1.0" && !card.Busy);
        Assert.Contains(h.Vm.Activity.Jobs, j => j.ChipText.Contains("ở dự án web: 1.0.0 → 1.1.0 · máy này vẫn dùng 1.0.0", StringComparison.Ordinal));
        Assert.Equal("1.1.0", ProjectLock.Read(web).Single().Version);
        Assert.Contains("/mcp/v2", File.ReadAllText(Path.Combine(web, ".cursor", "mcp.json")));
        Assert.DoesNotContain("/mcp/v2", File.ReadAllText(h.CursorConfig));
        Assert.Equal("máy này 1.0.0, dự án này 1.1.0", card.InstalledWhere);
        Assert.Equal(2, card.PlaceLines.Count);
        Assert.Contains("máy này · 1.0.0 · ", card.PlaceLines[0]);
        Assert.Contains("dự án này · 1.1.0 · ", card.PlaceLines[1]);
        Assert.Contains("Claude Code mở dự án thì dùng bản của dự án", card.PrecedenceNote);
        Assert.False(card.HasUpdate); // dự án đã ở bản mới nhất

        // 4. Quay về máy này: thẻ hiện bản của máy (1.0.0, có bản mới); Cập nhật chỉ đổi nơi dùng dòng đó.
        card.UseMachineCommand.Execute(null);
        Harness.Until(() => card.Installed?.Version == "1.0.0");
        Assert.Equal("1.0.0", card.SelectedVersion!.Version);
        Assert.Equal("Nối", card.PrimaryText);
        Assert.True(card.HasUpdate);
        Assert.Contains("Đang dùng 1.0.0 ở máy này.", card.UpdateSub);
    }

    [AvaloniaFact]
    public void Khong_tai_duoc_danh_sach_ban_thi_van_cai_ban_catalog()
    {
        using var h = new Harness();
        h.Vm.Services.ListVersions = (_, _) => throw new HttpRequestException("mất mạng");
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == Autorfp);
        card.IsExpanded = true;
        Harness.Until(() => card.VersionProblem is not null);
        Assert.False(card.HasVersions);
        Assert.Contains("vẫn cài được bản 1.0.0", card.VersionProblem);
        Assert.Equal("Cài & Nối", card.PrimaryText);
        Assert.NotEmpty(card.CommandText);
    }

    [AvaloniaFact]
    public void Registry_khong_co_ban_nao_khac_thi_an_o_chon()
    {
        using var h = new Harness();
        var asked = 0;
        h.Vm.Services.ListVersions = (_, _) => { asked++; return Task.FromResult<IReadOnlyList<Toolbox.Core.Catalog.ServerVersion>>([]); };
        h.Init();
        var card = h.Vm.Discover.Cards.First(c => c.Name == Autorfp);
        card.IsExpanded = true;
        Harness.Until(() => asked == 1);
        Assert.False(card.HasVersions); // một bản thì không hiện ô chọn
        Assert.Null(card.VersionHint);
    }
}
