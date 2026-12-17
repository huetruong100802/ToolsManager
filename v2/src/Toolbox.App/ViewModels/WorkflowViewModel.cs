using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.App.Controls;
using Toolbox.Core.Flow;
using Toolbox.Core.Projects;

namespace Toolbox.App.ViewModels;

/// <summary>Một nút trên sơ đồ: task mise ở vị trí tính bởi <see cref="FlowGraph"/>.</summary>
public sealed partial class FlowNodeViewModel(WorkflowViewModel owner, FlowNode node, double x, double y) : ObservableObject
{
    public FlowNode Node { get; } = node;
    public string Name => Node.Name;
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Width => WorkflowViewModel.NodeWidth;
    public double Height => WorkflowViewModel.NodeHeight;

    /// <summary>Dòng phụ: mô tả, nếu không có thì lệnh đầu.</summary>
    public string Meta => Node.Task.Description ?? (Node.Task.Run.Count > 0 ? Node.Task.Run[0] : Node.Task.RunHasTaskSteps ? "gọi task khác" : "");

    /// <summary>Task chờ một task không có trong file (mise sẽ báo lỗi).</summary>
    public bool HasProblem => Node.Unknown.Count > 0 || owner.InCycle(Name);

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Select() => owner.Select(this);
}

/// <summary>Một mục trong danh sách chờ của task đang sửa.</summary>
public sealed partial class NeedChipViewModel(WorkflowViewModel owner, string text) : ObservableObject
{
    public string Text { get; } = text;

    [RelayCommand]
    private void Remove() => owner.RemoveNeed(Text);
}

/// <summary>
/// Sơ đồ workflow (T-404, R-41, §5.5): nút = task mise, cạnh = <c>depends</c>. Mở toàn vùng nội dung của lăng kính Dự án;
/// bấm nút thì bảng sửa nở ra bên dưới. Mọi phép ghi qua <see cref="FlowEditor"/> nên phần không sửa của mise.toml giữ nguyên.
/// </summary>
public sealed partial class WorkflowViewModel(ProjectViewModel project) : ObservableObject
{
    public const double NodeWidth = 184, NodeHeight = 56, ColumnGap = 64, LaneGap = 20, Pad = 16;

    private MiseFile? _file;
    private string _loadedText = "";
    private FlowGraph? _graph;

    public string? Dir { get; private set; }
    public string FilePath => Dir is null ? "" : Path.Combine(Dir, StackTemplates.FileName);

    public ObservableCollection<FlowNodeViewModel> Nodes { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<FlowEdgeLine> _edges = [];

    [ObservableProperty]
    private double _canvasWidth;

    [ObservableProperty]
    private double _canvasHeight;

    [ObservableProperty]
    private string _summary = "";

    /// <summary>Lỗi hay cảnh báo của phép vừa làm (vòng phụ thuộc, task không có, file đổi ngoài Toolbox…).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    public bool HasMessage => Message.Length > 0;
    public bool HasNodes => Nodes.Count > 0;

    // ---------- bảng sửa ----------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedName), nameof(RunLocked))]
    private FlowNodeViewModel? _selected;

    public bool HasSelection => Selected is not null;
    public string SelectedName => Selected?.Name ?? "";
    public bool RunLocked => Selected?.Node.Task.RunHasTaskSteps == true;

    [ObservableProperty]
    private string _editRun = "";

    [ObservableProperty]
    private string _editDescription = "";

    [ObservableProperty]
    private string _editSources = "";

    [ObservableProperty]
    private string _editOutputs = "";

    [ObservableProperty]
    private string _editTimeout = "";

    public ObservableCollection<NeedChipViewModel> Needs { get; } = [];

    /// <summary>Task có thể thêm vào danh sách chờ mà không tạo vòng.</summary>
    public ObservableCollection<string> Candidates { get; } = [];

    [ObservableProperty]
    private string? _candidate;

    public bool HasCandidates => Candidates.Count > 0;

    // ---------- thêm task ----------

    [ObservableProperty]
    private string _newName = "";

    [ObservableProperty]
    private string _newRun = "";

    public void Open(string dir)
    {
        Dir = dir;
        Selected = null;
        Message = "";
        Reload();
    }

    /// <summary>Đọc lại mise.toml và dựng lại sơ đồ, giữ task đang chọn nếu còn.</summary>
    [RelayCommand]
    public void Reload()
    {
        var keep = Selected?.Name;
        Nodes.Clear();
        Edges = [];
        _file = null;
        _graph = null;
        if (Dir is null) return;
        if (!File.Exists(FilePath))
        {
            Summary = "Dự án chưa có mise.toml.";
            OnPropertyChanged(nameof(HasNodes));
            Selected = null;
            return;
        }
        try
        {
            _loadedText = File.ReadAllText(FilePath);
            _file = MiseFile.Parse(_loadedText, FilePath);
        }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            Summary = "Không đọc được mise.toml: " + ex.Message;
            OnPropertyChanged(nameof(HasNodes));
            Selected = null;
            return;
        }
        _graph = FlowGraph.Build(_file);
        foreach (var n in _graph.Nodes)
            Nodes.Add(new FlowNodeViewModel(this, n, Pad + n.Cell.Column * (NodeWidth + ColumnGap), Pad + n.Cell.Lane * (NodeHeight + LaneGap)));
        CanvasWidth = Pad * 2 + Math.Max(1, _graph.Columns) * (NodeWidth + ColumnGap) - ColumnGap;
        CanvasHeight = Pad * 2 + Math.Max(1, _graph.Lanes) * (NodeHeight + LaneGap) - LaneGap;
        Summary = _graph.Nodes.Count == 0 ? "mise.toml chưa có task nào."
            : $"{_graph.Nodes.Count} task, {_graph.Edges.Count()} phụ thuộc" + (_graph.Cycle.Count > 0 ? $". Vòng phụ thuộc: {string.Join(", ", _graph.Cycle)}" : "");
        OnPropertyChanged(nameof(HasNodes));
        Selected = null;
        if (keep is not null && Nodes.FirstOrDefault(n => n.Name == keep) is { } again) Select(again);
        else UpdateEdges();
    }

    internal bool InCycle(string name) => _graph?.Cycle.Contains(name) == true;

    public void Select(FlowNodeViewModel node)
    {
        if (Selected is { } old) old.IsSelected = false;
        Selected = node;
        node.IsSelected = true;
        var t = node.Node.Task;
        EditRun = string.Join("\n", t.Run);
        EditDescription = t.Description ?? "";
        EditSources = string.Join("\n", t.Sources);
        EditOutputs = string.Join("\n", t.Outputs);
        EditTimeout = t.Timeout ?? "";
        Needs.Clear();
        foreach (var d in t.Depends) Needs.Add(new NeedChipViewModel(this, d));
        Candidates.Clear();
        if (_graph is not null)
            foreach (var other in _graph.Nodes.Where(o => o.Name != node.Name && !node.Node.Needs.Contains(o.Name) && !_graph.DependsOn(o.Name, node.Name)))
                Candidates.Add(other.Name);
        Candidate = Candidates.FirstOrDefault();
        OnPropertyChanged(nameof(HasCandidates));
        UpdateEdges();
    }

    [RelayCommand]
    private void CloseEditor()
    {
        if (Selected is { } old) old.IsSelected = false;
        Selected = null;
        UpdateEdges();
    }

    private void UpdateEdges()
    {
        var byName = Nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
        var sel = Selected?.Name;
        Edges = _graph is null ? [] : _graph.Edges
            .Where(e => byName.ContainsKey(e.From) && byName.ContainsKey(e.To))
            .Select(e =>
            {
                var a = byName[e.From];
                var b = byName[e.To];
                return new FlowEdgeLine(new Point(a.X + NodeWidth, a.Y + NodeHeight / 2), new Point(b.X, b.Y + NodeHeight / 2), sel is not null && (e.From == sel || e.To == sel));
            }).ToList();
    }

    [RelayCommand]
    private void Save()
    {
        if (Selected is not { } s) return;
        Apply(f => FlowEditor.Save(f, s.Name, new TaskEdit(EditRun, EditDescription, EditSources, EditOutputs, EditTimeout)), $"Đã lưu task {s.Name}.");
    }

    [RelayCommand]
    private void AddNeed()
    {
        if (Selected is not { } s || Candidate is not { } c) return;
        Apply(f => FlowEditor.Link(f, s.Name, c), $"{s.Name} chờ {c}.");
    }

    internal void RemoveNeed(string text)
    {
        if (Selected is not { } s) return;
        Apply(f => FlowEditor.SetNeeds(f, s.Name, s.Node.Task.Depends.Where(d => d != text).ToList()), $"{s.Name} thôi chờ {text}.");
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { } s) return;
        var name = s.Name;
        Selected = null;
        Apply(f => FlowEditor.Remove(f, name), $"Đã xoá task {name} và bỏ nó khỏi danh sách chờ của task khác.");
    }

    [RelayCommand]
    private void AddTask()
    {
        var name = NewName.Trim();
        if (Apply(f => FlowEditor.Add(f, name, NewRun), $"Đã thêm task {name}."))
        {
            NewName = "";
            NewRun = "";
            if (Nodes.FirstOrDefault(n => n.Name == name) is { } node) Select(node);
        }
    }

    /// <summary>
    /// Sửa rồi ghi mise.toml. File bị đổi ngoài Toolbox từ lúc đọc thì không ghi đè: tải lại và báo.
    /// </summary>
    private bool Apply(Func<MiseFile, string?> edit, string done)
    {
        if (_file is null || Dir is null) return false;
        var onDisk = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "";
        if (onDisk != _loadedText)
        {
            Reload();
            Message = "mise.toml vừa đổi ngoài Toolbox; đã tải lại, chưa ghi gì. Làm lại thao tác.";
            return false;
        }
        var error = edit(_file);
        if (error is not null)
        {
            Message = error;
            _file = MiseFile.Parse(_loadedText, FilePath); // bỏ phần sửa dở
            return false;
        }
        _file.Save(FilePath);
        Message = done;
        Reload();
        return true;
    }

    [RelayCommand]
    private Task OpenFileAsync() => Dir is null ? Task.CompletedTask : project.Main.Host.OpenAsync(FilePath);

    [RelayCommand]
    private void Back() => project.CloseWorkflow();
}
