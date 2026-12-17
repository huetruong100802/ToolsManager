using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Toolbox.App.Controls;
using Toolbox.Core.Flow;
using Toolbox.Core.Projects;
using Avalonia.Threading;
using Toolbox.Core;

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

    /// <summary>Phần chỉ chạy trong Toolbox (flow.toml): chờ dòng log, quy tắc (R-42, §5.5).</summary>
    public FlowTaskConfig? Config { get; init; }
    public bool HasToolboxPart => Config?.HasToolboxPart == true;
    public string ToolboxTip => Config is null ? "" : "Chỉ chạy trong Toolbox (flow.toml): "
        + string.Join("; ", new[] { Config.ReadyLog is { } r ? $"chờ dòng log \"{r}\"" : null, Config.Rules.Count > 0 ? $"{Config.Rules.Count} quy tắc" : null }.OfType<string>());

    /// <summary>Trạng thái trong lần chạy gần nhất; rỗng khi chưa chạy.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasState), nameof(SubText))]
    private string _stateText = "";

    /// <summary>ok / run / warn / bad / none: chọn màu chữ trạng thái.</summary>
    [ObservableProperty]
    private string _stateKind = "none";

    public bool HasState => StateText.Length > 0;

    /// <summary>Dòng phụ của nút: trạng thái chạy nếu có, không thì mô tả/lệnh.</summary>
    public string SubText => HasState ? StateText : Meta;

    internal void Apply(FlowStep? step)
    {
        if (step is null) { StateText = ""; StateKind = "none"; return; }
        (StateText, StateKind) = step.State switch
        {
            StepState.Waiting => ("chờ", "none"),
            StepState.Running => (step.IsService ? "đang chờ log" : "đang chạy", "run"),
            StepState.Ready => ("sẵn sàng" + (step.Ports.Count > 0 ? " · :" + string.Join(", :", step.Ports) : ""), "ok"),
            StepState.Done => ("xong", "ok"),
            StepState.Failed => ("lỗi: " + step.Detail, "bad"),
            StepState.Stopped => ("đã dừng", "none"),
            StepState.Skipped => ("không chạy", "none"),
            StepState.Exited => (step.Detail ?? "đã thoát", "warn"),
            _ => ("", "none"),
        };
    }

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
    private FlowFile _flow = FlowFile.Parse("");
    private FlowRun? _run;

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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedName), nameof(RunLocked), nameof(RunToText))]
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

    /// <summary>Dòng log báo task dịch vụ đã sẵn sàng (flow.toml, chỉ Toolbox dùng).</summary>
    [ObservableProperty]
    private string _editReadyLog = "";

    /// <summary>Quy tắc của task đang chọn (đọc từ flow.toml; sửa trong file).</summary>
    [ObservableProperty]
    private string _rulesText = "";

    // ---------- chạy (T-405) ----------

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRun))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasLiveProcesses;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRunText))]
    private string _runText = "";

    public bool HasRunText => RunText.Length > 0;
    public ObservableCollection<string> RunNotes { get; } = [];
    public bool HasRunNotes => RunNotes.Count > 0;

    /// <summary>Dự án chưa được tin thì không chạy task (R-33).</summary>
    public bool NeedsTrust => !project.Trusted;
    public bool CanRun => !IsRunning && HasNodes;
    public string RunToText => Selected is { } s ? $"Chạy tới {s.Name}" : "Chạy tới…";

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
        Attach(project.Main.Runs.GetValueOrDefault(dir));
        Reload();
        OnPropertyChanged(nameof(NeedsTrust));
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
        try { _flow = FlowFile.Load(Dir); }
        catch (FormatException ex)
        {
            _flow = FlowFile.Parse("");
            Message = ex.Message;
        }
        _graph = FlowGraph.Build(_file);
        foreach (var n in _graph.Nodes)
            Nodes.Add(new FlowNodeViewModel(this, n, Pad + n.Cell.Column * (NodeWidth + ColumnGap), Pad + n.Cell.Lane * (NodeHeight + LaneGap))
            {
                Config = _flow.Get(n.Name),
            });
        CanvasWidth = Pad * 2 + Math.Max(1, _graph.Columns) * (NodeWidth + ColumnGap) - ColumnGap;
        CanvasHeight = Pad * 2 + Math.Max(1, _graph.Lanes) * (NodeHeight + LaneGap) - LaneGap;
        Summary = _graph.Nodes.Count == 0 ? "mise.toml chưa có task nào."
            : $"{_graph.Nodes.Count} task, {_graph.Edges.Count()} phụ thuộc" + (_graph.Cycle.Count > 0 ? $". Vòng phụ thuộc: {string.Join(", ", _graph.Cycle)}" : "");
        if (_flow.Problems.Count > 0 && Message.Length == 0) Message = "flow.toml: " + string.Join(" ", _flow.Problems);
        OnPropertyChanged(nameof(HasNodes));
        OnPropertyChanged(nameof(CanRun));
        Selected = null;
        if (keep is not null && Nodes.FirstOrDefault(n => n.Name == keep) is { } again) Select(again);
        else UpdateEdges();
        ApplyRun();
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
        EditReadyLog = node.Config?.ReadyLog ?? "";
        RulesText = node.Config is { Rules.Count: > 0 } c
            ? string.Join("\n", c.Rules.Select(r => $"{r.On.ToString().ToLowerInvariant()}{(r.Match is { } m ? $" \"{m}\"" : "")}{(r.After is { } a ? $" sau {a.TotalSeconds:0} giây" : "")} → {r.Do.ToString().ToLowerInvariant()}"))
            : "";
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
        var name = s.Name;
        var ready = string.IsNullOrWhiteSpace(EditReadyLog) ? null : EditReadyLog.Trim();
        var flowChanged = ready != s.Config?.ReadyLog;
        Apply(f => FlowEditor.Save(f, name, new TaskEdit(EditRun, EditDescription, EditSources, EditOutputs, EditTimeout)), $"Đã lưu task {name}.",
            flowChanged ? flow => flow.SetReadyLog(name, ready) : null);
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
        Apply(f => FlowEditor.Remove(f, name), $"Đã xoá task {name} và bỏ nó khỏi danh sách chờ của task khác.",
            flow => flow.RemoveTask(name));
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
    private bool Apply(Func<MiseFile, string?> edit, string done, Action<FlowFile>? flowEdit = null)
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
        if (flowEdit is not null)
        {
            // flow.toml chỉ ghi khi có phần đổi; file không có mà task không có phần Toolbox thì không tạo.
            var before = _flow.ToString();
            flowEdit(_flow);
            if (_flow.ToString() != before) _flow.Save(Dir);
        }
        Message = done;
        Reload();
        return true;
    }

    [RelayCommand]
    private Task OpenFlowFileAsync()
    {
        if (Dir is null) return Task.CompletedTask;
        var path = FlowFile.PathOf(Dir);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "# Phần chỉ Toolbox chạy, khoá theo tên task trong mise.toml.\n# [task.api]\n# ready_log = \"Now listening on\"\n#\n# [[task.api.rule]]\n# on = \"failed\"   # failed | slow | log | exited\n# do = \"stop\"     # stop | note | agent\n");
        }
        return project.Main.Host.OpenAsync(path);
    }

    // ---------------- chạy (T-405, R-42, R-43) ----------------

    [RelayCommand]
    private void RunAll() => StartRun(null);

    [RelayCommand]
    private void RunTo()
    {
        if (Selected is { } s) StartRun([s.Name]);
        else Message = "Chọn một task trên sơ đồ rồi bấm Chạy tới: Toolbox chạy task đó và mọi task nó chờ.";
    }

    [RelayCommand]
    private void Stop() => _run?.Stop();

    /// <summary>Tin dự án ngay từ sơ đồ (vẫn là người bấm trên giao diện, R-33).</summary>
    [RelayCommand]
    private async Task TrustAsync()
    {
        await project.TrustAsync();
        OnPropertyChanged(nameof(NeedsTrust));
        Message = "";
    }

    private void StartRun(IReadOnlyList<string>? targets)
    {
        if (Dir is not { } dir || _file is null || IsRunning) return;
        if (!project.Trusted)
        {
            Message = "Dự án chưa được tin: Toolbox không chạy lệnh của repo lạ. Xem mise.toml rồi bấm \"Tin dự án này\".";
            OnPropertyChanged(nameof(NeedsTrust));
            return;
        }
        var services = project.Main.Services;
        if (services.CreateRunner(out var problem) is not { } runner) { Message = problem ?? "Không chạy được."; return; }
        if (File.Exists(FilePath) && File.ReadAllText(FilePath) != _loadedText) Reload();
        var file = _file;
        var flow = _flow;
        var name = project.Name;
        var title = targets is null ? "Chạy tất cả" : "Chạy tới " + string.Join(", ", targets);
        project.Main.Activity.Run($"{title} · {name}", async (job, ct) =>
        {
            FlowRun run;
            var shown = 0;
            void Flush(FlowRun r)
            {
                var notes = r.Notes;
                for (; shown < notes.Count; shown++) job.Write("Toolbox: " + notes[shown]);
            }
            try
            {
                // Đăng ký nghe log trước khi bật task đầu tiên (attach), để không sót dòng nào.
                run = runner.Start(dir, file!, flow, targets, RunStore.NewLogPath(services.Paths), r =>
                {
                    r.LineReceived += (step, line) => Dispatcher.UIThread.Post(() => job.Write($"[{step.Task}] {line}"));
                    r.Changed += () => Dispatcher.UIThread.Post(() => Flush(r));
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                Message = ex.Message;
                job.Fail(ex.Message);
                return;
            }
            project.Main.Runs[dir] = run;
            Message = "";
            Attach(run);
            using var reg = ct.Register(run.Stop);
            await services.Db(conn =>
            {
                var pid = new ProjectStore(conn).Touch(dir);
                run.Id = new RunStore(conn).Begin(pid, run);
                return 0;
            });
            await run.Completion;
            Flush(run);
            await services.Db(conn => { new RunStore(conn).Save(run); return 0; });
            job.Summary = run.Message;
            if (run.State == RunState.Failed) job.Fail(run.Message);
            ct.ThrowIfCancellationRequested();
        });
    }

    private void Attach(FlowRun? run)
    {
        _run = run;
        if (run is not null) run.Changed += () => Dispatcher.UIThread.Post(() => { if (_run == run) ApplyRun(); });
        ApplyRun();
    }

    private void ApplyRun()
    {
        var run = _run;
        foreach (var n in Nodes) n.Apply(run?[n.Name]);
        RunNotes.Clear();
        if (run is null)
        {
            IsRunning = false;
            HasLiveProcesses = false;
            RunText = "";
        }
        else
        {
            IsRunning = !run.IsFinished;
            HasLiveProcesses = run.HasRunningProcesses;
            foreach (var note in run.Notes) RunNotes.Add(note);
            var live = run.Steps.Where(s => s.State is StepState.Running or StepState.Ready).Select(s => s.Task).ToList();
            RunText = IsRunning
                ? $"{run.Title}: đang chạy {string.Join(", ", live)}"
                : run.Message + (HasLiveProcesses && run.State != RunState.Cancelled ? " Bấm Dừng để tắt." : "");
        }
        OnPropertyChanged(nameof(HasRunNotes));
    }

    [RelayCommand]
    private Task OpenFileAsync() => Dir is null ? Task.CompletedTask : project.Main.Host.OpenAsync(FilePath);

    [RelayCommand]
    private void Back() => project.CloseWorkflow();
}
