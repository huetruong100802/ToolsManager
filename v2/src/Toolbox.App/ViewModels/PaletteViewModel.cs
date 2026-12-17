using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Toolbox.App.ViewModels;

/// <summary>Một dòng trong menu omnibar.</summary>
public sealed partial class PaletteItem(string group, string text, string? hint, Func<Task> run) : ObservableObject
{
    public string Group => group;
    public string Text => text;
    public string? Hint => hint;
    public bool HasHint => hint is not null;
    public Func<Task> Run => run;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Dòng đầu của mỗi nhóm hiện tên nhóm.</summary>
    [ObservableProperty]
    private bool _showGroup;

    [RelayCommand]
    private Task ExecuteAsync() => run();
}

/// <summary>
/// Menu omnibar (§5.3): <c>&gt;</c> lệnh (tìm mờ), <c>@</c> chọn client, <c>#</c> chọn dự án; chữ thường ngoài lăng kính Khám phá
/// thì tìm trên Của tôi + Khám phá + dự án, nhóm theo lăng kính. Enter chạy mục đang chọn.
/// </summary>
public sealed partial class PaletteViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private int _generation;

    internal PaletteViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<PaletteItem> Items { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _emptyText = "";

    public bool HasItems => Items.Count > 0;

    /// <summary>Các lệnh <c>&gt;</c>. Chỉ lệnh đã có chức năng thật; "Chạy task…", "Nhập dữ liệu v1" thêm ở T-405/P6.</summary>
    internal IReadOnlyList<(string Text, string Hint, Func<Task> Run)> Commands() =>
    [
        ("Đồng bộ catalog", "Tải mục mới từ registry MCP chính thức", () => _main.Discover.SyncAsync()),
        ("Kiểm tất cả", "Chạy thử mọi MCP server đã cài", () => { _main.Lens = Lens.Mine; return _main.Mine.CheckAllAsync(); }),
        ("Mở thư mục dự án…", "Chọn dự án để nối công cụ theo dự án", () => _main.Project.PickAsync()),
        ("Cài đủ cho dự án này", "Cài và nối mọi công cụ dự án khai mà máy này còn thiếu", () => { _main.Lens = Lens.Project; return _main.Project.InstallAllAsync(); }),
        ("Mở sơ đồ workflow", "Task trong mise.toml của dự án và phụ thuộc giữa chúng", () => { _main.Lens = Lens.Project; _main.Project.OpenWorkflow(); return Task.CompletedTask; }),
        ("Tạo bộ mới", "Gom công cụ thành bộ để áp cho dự án/client khác", () => { _main.Lens = Lens.Mine; _main.Mine.CreatingBundle = true; return Task.CompletedTask; }),
        ("Mở nhật ký hoạt động", "Ctrl+J", () => { _main.Activity.TogglePanelCommand.Execute(null); return Task.CompletedTask; }),
        ("Mở cài đặt", "Nguồn catalog, client, runtime, thư mục dữ liệu", () => { _main.Lens = Lens.Settings; return Task.CompletedTask; }),
        ("Khám phá", "Ctrl+1", () => { _main.Lens = Lens.Discover; return Task.CompletedTask; }),
        ("Của tôi", "Ctrl+2", () => { _main.Lens = Lens.Mine; return Task.CompletedTask; }),
        ("Dự án", "Ctrl+3", () => { _main.Lens = Lens.Project; return Task.CompletedTask; }),
    ];

    /// <summary>Dựng lại menu theo ô omnibar.</summary>
    public async Task UpdateAsync(string query)
    {
        var gen = ++_generation;
        var items = new List<PaletteItem>();
        if (query.StartsWith('>'))
        {
            var q = query[1..];
            items.AddRange(Commands().Where(c => Fuzzy(q, c.Text)).OrderByDescending(c => Score(q, c.Text))
                .Select(c => new PaletteItem("Lệnh", c.Text, c.Hint, Done(c.Run))));
            EmptyText = "Không có lệnh nào khớp.";
        }
        else if (query.StartsWith('@'))
        {
            var q = query[1..];
            foreach (var a in _main.Services.Adapters.Values.Where(a => Fuzzy(q, a.DisplayName) || Fuzzy(q, a.Id)))
            {
                var id = a.Id;
                var installed = a.Detect().Installed;
                items.Add(new PaletteItem("Client", a.DisplayName, installed ? "Lọc Của tôi theo client này" : "Chưa thấy trên máy",
                    Done(() => { _main.Lens = Lens.Mine; _main.Mine.FilterBy(id); return Task.CompletedTask; })));
            }
            EmptyText = "Không có client nào khớp.";
        }
        else if (query.StartsWith('#'))
        {
            var q = query[1..];
            await _main.Project.RefreshAsync();
            if (gen != _generation) return;
            foreach (var p in _main.Project.Recent.Where(p => Fuzzy(q, p.Name) || Fuzzy(q, p.Path)))
            {
                var path = p.Path;
                items.Add(new PaletteItem("Dự án", p.Name, p.Path, Done(() => _main.Project.OpenAsync(path))));
            }
            items.Add(new PaletteItem("Dự án", "Mở thư mục…", "Chọn thư mục khác", Done(() => _main.Project.PickAsync())));
            EmptyText = "";
        }
        else if (!string.IsNullOrWhiteSpace(query) && _main.Lens != Lens.Discover)
        {
            foreach (var c in _main.InstalledNames.Where(n => Fuzzy(query, n)).Take(5))
            {
                var name = c;
                items.Add(new PaletteItem("Của tôi", name, null, Done(() => { _main.Lens = Lens.Mine; _main.Mine.Reveal(name); return Task.CompletedTask; })));
            }
            var hits = await _main.Services.Db(conn => new Toolbox.Core.Catalog.CatalogStore(conn).Search(query, null, 5));
            if (gen != _generation) return;
            foreach (var h in hits)
            {
                var name = h.Name;
                items.Add(new PaletteItem("Khám phá", h.Title is { Length: > 0 } t ? t : name, name,
                    Done(async () => { _main.Lens = Lens.Discover; await _main.Discover.RefreshAsync(); _main.Discover.Expand(name); })));
            }
            foreach (var p in _main.Project.Recent.Where(p => Fuzzy(query, p.Name)).Take(3))
            {
                var path = p.Path;
                items.Add(new PaletteItem("Dự án", p.Name, p.Path, Done(() => _main.Project.OpenAsync(path))));
            }
            EmptyText = "Không có kết quả.";
        }
        if (gen != _generation) return;

        Items.Clear();
        string? last = null;
        foreach (var i in items)
        {
            i.ShowGroup = i.Group != last;
            last = i.Group;
            Items.Add(i);
        }
        if (Items.Count > 0) Items[0].IsSelected = true;
        IsOpen = query.Length > 0 && (query[0] is '>' or '@' or '#' || _main.Lens != Lens.Discover);
        OnPropertyChanged(nameof(HasItems));
    }

    /// <summary>Chạy mục rồi xoá ô omnibar, đóng menu.</summary>
    private Func<Task> Done(Func<Task> run) => async () =>
    {
        Close();
        _main.Query = "";
        await run();
    };

    public void Close()
    {
        IsOpen = false;
        _generation++;
    }

    public void Move(int delta)
    {
        if (Items.Count == 0) return;
        var i = Items.ToList().FindIndex(x => x.IsSelected);
        var next = Math.Clamp(i + delta, 0, Items.Count - 1);
        for (var k = 0; k < Items.Count; k++) Items[k].IsSelected = k == next;
    }

    public async Task<bool> RunSelectedAsync()
    {
        if (!IsOpen || Items.FirstOrDefault(i => i.IsSelected) is not { } item) return false;
        await item.Run();
        return true;
    }

    // ---------------- tìm mờ ----------------

    /// <summary>Bỏ dấu tiếng Việt và chữ hoa để "dong bo" khớp "Đồng bộ".</summary>
    internal static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString().Replace('đ', 'd').Replace('Đ', 'D').ToLowerInvariant();
    }

    /// <summary>Mọi ký tự của truy vấn (bỏ khoảng trắng) xuất hiện theo thứ tự trong chữ.</summary>
    internal static bool Fuzzy(string query, string text)
    {
        var q = Fold(query).Replace(" ", "");
        if (q.Length == 0) return true;
        var t = Fold(text);
        var i = 0;
        foreach (var ch in t)
            if (i < q.Length && ch == q[i]) i++;
        return i == q.Length;
    }

    /// <summary>Ưu tiên khớp liền (chứa nguyên cụm) và khớp đầu chữ.</summary>
    internal static int Score(string query, string text)
    {
        var q = Fold(query).Trim();
        var t = Fold(text);
        return q.Length == 0 ? 0 : t.StartsWith(q, StringComparison.Ordinal) ? 3 : t.Contains(q, StringComparison.Ordinal) ? 2 : 1;
    }
}
