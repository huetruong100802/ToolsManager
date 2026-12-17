using CommunityToolkit.Mvvm.ComponentModel;

namespace Toolbox.App.ViewModels;

/// <summary>Ba lăng kính của giao diện (plan §5.2).</summary>
public enum Lens { Discover, Mine, Project }

/// <summary>
/// Khung cửa sổ chính (plan §5.1). Ở P0 chỉ là khung tĩnh để đo hiệu năng; nội dung từng lăng kính làm ở P3.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiscover), nameof(IsMine), nameof(IsProject), nameof(LensHint))]
    private Lens _lens = Lens.Discover;

    [ObservableProperty]
    private string _query = "";

    public string ProjectName { get; } = "Chưa mở dự án";

    public bool IsDiscover { get => Lens == Lens.Discover; set { if (value) Lens = Lens.Discover; } }
    public bool IsMine { get => Lens == Lens.Mine; set { if (value) Lens = Lens.Mine; } }
    public bool IsProject { get => Lens == Lens.Project; set { if (value) Lens = Lens.Project; } }

    public string LensHint => Lens switch
    {
        Lens.Discover => "Khám phá: tìm MCP server, skill, plugin, công cụ. Chưa nối catalog (P1).",
        Lens.Mine => "Của tôi: những gì đã cài và đã phát hiện trên máy. Chưa làm (P3).",
        _ => "Dự án: bộ công cụ và workflow của dự án đang mở. Chưa làm (P4).",
    };

    public string ActivityText { get; } = "Không có việc nào đang chạy";
}
