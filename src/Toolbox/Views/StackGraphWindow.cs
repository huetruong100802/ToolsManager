using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>
    /// Sơ đồ chạy của một workflow (ADR-010): các bước thành nút trên canvas, nối theo phụ thuộc, nhánh nằm trên từng làn.
    /// Trạng thái lần chạy hiện trực tiếp (đọc <see cref="StackRun"/> mỗi 500 ms). Bấm nút xem chi tiết; "Chạy tới bước này"
    /// chỉ chạy bước đó và các bước nó cần. Chỉ xem và chạy, không sửa.
    /// </summary>
    public sealed class StackGraphWindow : Window
    {
        private const double NodeW = 212, NodeH = 66, GapX = 60, GapY = 20, Pad = 28;

        private sealed class Node
        {
            public int Index;
            public Border Box;
            public TextBlock Glyph, Title, Sub, Time;
        }

        private sealed class Edge
        {
            public int From, To;
            public Path Line;
            public Polygon Arrow;
        }

        private readonly Workspace _workspace;
        private StackDef _stack;          // bản đã lưu (so với `_current()` để biết workflow bị sửa ở nơi khác)
        private StackDef _shown;          // bản đang vẽ: bản đã lưu, hoặc bản đang sửa
        private readonly Func<StackDef, bool> _save;
        private bool _editing;
        private readonly Func<StackDef> _current;
        private readonly Func<StackRun> _getRun;
        private readonly Action<List<int>, IDictionary<int, string>> _start;   // (đích hoặc null = cả workflow, đổi profile)
        private readonly Dictionary<int, string> _overrides = new Dictionary<int, string>();   // đổi profile cho lần chạy kế tiếp
        private ComboBox _presetBox;
        private Button _savePresetButton, _deletePresetButton;
        private ComboBox _profileBox;
        private TextBox _retryBox, _retryDelayBox;
        private readonly Action _stop;
        private readonly Action<string> _openLog;
        private readonly Action<List<int>, IDictionary<int, string>> _startBackground;   // chạy nền, sống tiếp khi đóng Toolbox (ADR-012 D3)
        private readonly Func<string, string[]> _readLog;                               // các dòng log của một tác vụ hoặc file log, để nhờ agent phân tích
        private Button _backgroundButton, _rulesButton, _analyzeButton, _runsButton;
        private readonly Func<List<DetachedStatus>> _listRuns;
        private readonly Action<DetachedStatus> _showRun;
        private readonly Action<string> _stopRun;
        private readonly Func<bool, bool> _setResume;
        private int _notesShown;
        private IReadOnlyList<ResolvedStep> _resolved;
        private string _problem;
        private List<int>[] _needs;
        private readonly List<Node> _nodes = new List<Node>();
        private readonly List<Edge> _edges = new List<Edge>();
        private readonly DispatcherTimer _timer;

        private readonly Canvas _timeline = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private ScrollViewer _scroll;
        private Button _viewButton;
        private bool _timelineMode;
        private readonly Canvas _canvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel _panel = new StackPanel();
        private readonly TextBlock _message = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        private readonly TextBlock _subtitle = new TextBlock { FontSize = 12, Foreground = Brushes.Gray };
        private readonly TextBlock _banner = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _runButton;
        private readonly Button _stopButton;
        private int _selected = -1;
        private int _hover = -1;

        public StackGraphWindow(Window owner, Workspace workspace, StackDef stack, Func<StackDef> current, Func<StackRun> getRun,
            Action<List<int>, IDictionary<int, string>> start, Action stop, Action<string> openLog, Func<StackDef, bool> save = null,
            Action<List<int>, IDictionary<int, string>> startBackground = null, Func<string, string[]> readLog = null,
            Func<List<DetachedStatus>> listRuns = null, Action<DetachedStatus> showRun = null, Action<string> stopRun = null,
            Func<bool, bool> setResume = null)
        {
            _setResume = setResume;
            _listRuns = listRuns;
            _showRun = showRun;
            _stopRun = stopRun;
            _startBackground = startBackground;
            _readLog = readLog;
            _save = save;
            _workspace = workspace;
            _stack = stack;
            _current = current;
            _getRun = getRun;
            _start = start;
            _stop = stop;
            _openLog = openLog;
            LoadShown(stack);

            Title = "Sơ đồ chạy · " + stack.Label;
            Owner = owner;
            Width = 1080;
            Height = 660;
            MinWidth = 720;
            MinHeight = 440;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Style = (Style)Application.Current.Resources["AppWindow"];
            AutomationProperties.SetName(this, "Sơ đồ chạy");

            _runButton = new Button { Content = "Chạy tất cả", MinWidth = 96, Style = Sty("PrimaryButton") };
            _runButton.Click += (s, e) => RunAll(false);
            _stopButton = new Button { Content = "Dừng", MinWidth = 80, Style = Sty("DangerButton"), Visibility = Visibility.Collapsed };
            _stopButton.Click += (s, e) => { _stop(); Tick(); };
            AutomationProperties.SetName(_runButton, "Chạy tất cả các bước");
            AutomationProperties.SetName(_stopButton, "Dừng workflow");

            _editButton = HeaderButton("Sửa sơ đồ", "SoftButton", "Sửa sơ đồ", StartEdit, _save == null ? Visibility.Collapsed : Visibility.Visible);
            _addButton = HeaderButton("+ Thêm bước", "SoftButton", "Thêm bước", ShowAddMenu);
            _cancelEditButton = HeaderButton("Huỷ sửa", "SoftButton", "Huỷ sửa", CancelEdit);
            _saveButton = HeaderButton("Lưu", "PrimaryButton", "Lưu workflow", SaveEdit);
            _viewButton = HeaderButton("Dòng thời gian", "SoftButton", "Đổi giữa sơ đồ và dòng thời gian", ToggleTimeline, Visibility.Visible);
            _presetBox = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(_presetBox, "Chọn cách chạy");
            _presetBox.SelectionChanged += (s, e) => { if (IsLoaded) Tick(); };
            _backgroundButton = HeaderButton("Chạy nền", "SoftButton", "Chạy nền, sống tiếp khi đóng Toolbox", () => RunAll(true));
            _backgroundButton.ToolTip = "Chạy bằng một tiến trình riêng: đóng Toolbox không dừng, mở lại sẽ thấy tiếp";
            _runsButton = HeaderButton("Lần chạy nền…", "SoftButton", "Các lần chạy nền", ShowRuns, listRuns == null ? Visibility.Collapsed : Visibility.Visible);
            _rulesButton = HeaderButton("Quy tắc…", "SoftButton", "Quy tắc Khi… thì…", EditRules);
            _savePresetButton = HeaderButton("Lưu preset…", "SoftButton", "Lưu thành preset", SavePreset);
            _deletePresetButton = HeaderButton("Xoá preset", "SoftButton", "Xoá preset", DeletePreset);
            Content = BuildLayout();
            BuildGraph();
            ShowPanel(-1);
            Tick();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            Closed += (s, e) => _timer.Stop();
        }

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private static Style Sty(string key) => (Style)Application.Current.Resources[key];

        // ---- khung cửa sổ ----

        private UIElement BuildLayout()
        {
            var title = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            title.Children.Add(new TextBlock { Text = _stack.Label, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Res("Ink"), TextTrimming = TextTrimming.CharacterEllipsis });
            title.Children.Add(_subtitle);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _addButton, _cancelEditButton, _saveButton, _viewButton, _runsButton, _rulesButton, _presetBox, _deletePresetButton, _savePresetButton, _editButton, _backgroundButton, _runButton, _stopButton } };
            var header = new DockPanel { Margin = new Thickness(20, 14, 20, 6) };
            DockPanel.SetDock(buttons, Dock.Right);
            header.Children.Add(buttons);
            header.Children.Add(title);

            var info = new StackPanel { Margin = new Thickness(20, 0, 20, 8), Children = { _message, _banner } };

            var side = new Border
            {
                Width = 290, Background = Res("Surface"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(16),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _panel },
            };

            var scroll = _scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _canvas, Padding = new Thickness(0),
            };
            _canvas.MouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource == _canvas)
                    Select(-1);
            };

            var root = new DockPanel();
            var top = new StackPanel { Children = { header, info } };
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(side, Dock.Right);
            root.Children.Add(top);
            root.Children.Add(side);
            root.Children.Add(scroll);
            return root;
        }

        // ---- sơ đồ ----

        private void BuildGraph()
        {
            _canvas.Children.Clear();
            _nodes.Clear();
            _edges.Clear();
            var cells = StackGraphLayout.Compute(_shown);
            var columns = cells.Length == 0 ? 1 : cells.Max(c => c.Column) + 1;
            var lanes = cells.Length == 0 ? 1 : cells.Max(c => c.Lane) + 1;
            _canvas.Width = Pad * 2 + columns * NodeW + (columns - 1) * GapX;
            _canvas.Height = Pad * 2 + lanes * NodeH + (lanes - 1) * GapY;

            Point Left(int i) => new Point(Pad + cells[i].Column * (NodeW + GapX), Pad + cells[i].Lane * (NodeH + GapY) + NodeH / 2);
            Point Right(int i) => new Point(Left(i).X + NodeW, Left(i).Y);

            for (var i = 0; i < _needs.Length; i++)
                foreach (var from in _needs[i])
                    _edges.Add(MakeEdge(from, i, Right(from), Left(i)));
            foreach (var edge in _edges)
            {
                _canvas.Children.Add(edge.Line);
                _canvas.Children.Add(edge.Arrow);
            }

            for (var i = 0; i < _resolved.Count; i++)
            {
                var node = MakeNode(i);
                Canvas.SetLeft(node.Box, Left(i).X);
                Canvas.SetTop(node.Box, Left(i).Y - NodeH / 2);
                _canvas.Children.Add(node.Box);
                _nodes.Add(node);
            }
        }

        private static Edge MakeEdge(int from, int to, Point a, Point b)
        {
            var dx = Math.Max(24, (b.X - a.X) / 2);
            var figure = new PathFigure { StartPoint = a };
            figure.Segments.Add(new BezierSegment(new Point(a.X + dx, a.Y), new Point(b.X - dx, b.Y), new Point(b.X - 5, b.Y), true));
            var line = new Path { Data = new PathGeometry { Figures = { figure } }, StrokeThickness = 1.6, IsHitTestVisible = false };
            var arrow = new Polygon
            {
                Points = new PointCollection { new Point(b.X, b.Y), new Point(b.X - 8, b.Y - 4.5), new Point(b.X - 8, b.Y + 4.5) },
                IsHitTestVisible = false,
            };
            return new Edge { From = from, To = to, Line = line, Arrow = arrow };
        }

        private Node MakeNode(int index)
        {
            var r = _resolved[index];
            var node = new Node { Index = index };
            node.Glyph = new TextBlock { FontWeight = FontWeights.SemiBold, Width = 18, VerticalAlignment = VerticalAlignment.Top };
            node.Title = new TextBlock { Text = $"{index + 1}. {r.Label}", FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("Ink") };
            node.Sub = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            node.Time = new TextBlock { FontSize = 11.5, Foreground = Res("Accent"), TextTrimming = TextTrimming.CharacterEllipsis };

            var text = new StackPanel { Children = { node.Title, node.Sub, node.Time } };
            var row = new DockPanel();
            DockPanel.SetDock(node.Glyph, Dock.Left);
            row.Children.Add(node.Glyph);
            row.Children.Add(text);

            node.Box = new Border
            {
                Width = NodeW, Height = NodeH, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8, 8, 6),
                Cursor = Cursors.Hand, Child = row, Focusable = true,
            };
            AutomationProperties.SetName(node.Box, $"Bước {index + 1}: {r.Label}");
            node.Box.MouseLeftButtonDown += (s, e) => { Select(index); node.Box.Focus(); e.Handled = true; };
            node.Box.MouseEnter += (s, e) => SetHover(index);
            node.Box.MouseLeave += (s, e) => SetHover(-1);
            node.Box.GotKeyboardFocus += (s, e) => Select(index);
            node.Box.ContextMenu = BuildNodeMenu(index);
            return node;
        }

        private ContextMenu BuildNodeMenu(int index)
        {
            var menu = new ContextMenu();
            var runTo = new MenuItem { Header = "Chạy tới bước này" };
            runTo.Click += (s, e) => RunTo(index);
            var log = new MenuItem { Header = "Mở log" };
            log.Click += (s, e) => OpenLog(index);
            menu.Opened += (s, e) =>
            {
                runTo.IsEnabled = CanRunTo(index, out _);
                log.IsEnabled = TaskIdOf(index) != null;
            };
            menu.Items.Add(runTo);
            menu.Items.Add(log);
            return menu;
        }

        private StepProgress ProgressOf(int index)
        {
            var run = _editing ? null : _getRun();
            return run != null && index < run.Steps.Count ? run.Steps[index] : null;
        }

        private string TaskIdOf(int index) => ProgressOf(index)?.TaskId;

        private StepStatus StatusOf(int index)
        {
            if (_resolved[index].IsBroken)
                return StepStatus.Failed;
            return ProgressOf(index)?.Status ?? StepStatus.Pending;
        }

        // ---- trạng thái sống ----

        private static string BorderKey(StepStatus s)
        {
            switch (s)
            {
                case StepStatus.Running: return "Accent";
                case StepStatus.Done: return "Ok";
                case StepStatus.Failed: return "Danger";
                default: return "Line";
            }
        }

        private static string GlyphOf(StepStatus s) =>
            s == StepStatus.Done ? "✓" : s == StepStatus.Failed ? "✗" : s == StepStatus.Running ? "▶" : s == StepStatus.Skipped ? "–" : s == StepStatus.Stopped ? "■" : "○";

        private void Tick()
        {
            var run = _getRun();
            var stale = _current() != _stack;
            var canStop = run != null && (run.IsActive || run.HasRunningTasks);
            var anyBroken = _resolved.Any(r => r.IsBroken);

            _subtitle.Text = $"{_shown.Steps.Count} bước" + (StackPlan.IsGraph(_shown) ? " · theo phụ thuộc" : "");
            _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _runButton.Visibility = canStop || _editing ? Visibility.Collapsed : Visibility.Visible;
            _backgroundButton.Visibility = canStop || _editing || _startBackground == null ? Visibility.Collapsed : Visibility.Visible;
            _backgroundButton.IsEnabled = !stale && _problem == null && !_resolved.Any(r => r.IsBroken) && _workspace.PathExists;
            _runsButton.Visibility = _listRuns == null || _editing ? Visibility.Collapsed : Visibility.Visible;
            _rulesButton.Visibility = _save == null || _editing || canStop ? Visibility.Collapsed : Visibility.Visible;
            _rulesButton.IsEnabled = !stale;
            var noteCount = run?.Notes.Count ?? 0;
            if (noteCount != _notesShown && !_editing)
                ShowPanel(_selected);
            _runButton.IsEnabled = !stale && _problem == null && !anyBroken && _workspace.PathExists;
            _stopButton.Visibility = canStop && !_editing ? Visibility.Visible : Visibility.Collapsed;
            _editButton.Visibility = _save == null || _editing ? Visibility.Collapsed : Visibility.Visible;
            _editButton.IsEnabled = !stale && !(run != null && run.IsActive);
            _addButton.Visibility = _cancelEditButton.Visibility = _saveButton.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
            if (!_editing)
                RefreshPresetBox();
            _viewButton.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
            _viewButton.Content = _timelineMode ? "Sơ đồ" : "Dòng thời gian";
            if (_timelineMode && !_editing)
                BuildTimeline();
            var hasPresets = !_editing && (_stack.Presets?.Count ?? 0) > 0;
            _presetBox.Visibility = hasPresets && !canStop ? Visibility.Visible : Visibility.Collapsed;
            _deletePresetButton.Visibility = hasPresets && SelectedPreset != null && !canStop ? Visibility.Visible : Visibility.Collapsed;
            _savePresetButton.Visibility = _save == null || _editing || canStop ? Visibility.Collapsed : Visibility.Visible;
            _savePresetButton.IsEnabled = !stale && _problem == null;
            _runButton.Content = SelectedPreset != null ? "Chạy preset" : "Chạy tất cả";

            _message.Text = _editing ? "Đang sửa sơ đồ" + (_problem != null ? " (chưa hợp lệ: " + _problem + ")" : ". Lưu để ghi vào workflow.")
                : _problem != null ? "Workflow chưa hợp lệ: " + _problem
                : run == null ? "Chưa chạy lần nào trong phiên này. Bấm một bước để xem chi tiết hoặc chạy tới bước đó."
                : (run.IsActive ? "Đang chạy… " : "") + (run.Message ?? "");
            _message.SetResourceReference(TextBlock.ForegroundProperty,
                _problem != null || run?.State == RunState.Failed ? "Danger" : run?.State == RunState.Succeeded ? "Ok" : "Muted");
            _banner.Text = stale ? "Workflow đã được sửa ở nơi khác. Đóng cửa sổ này và mở lại sơ đồ để thấy bản mới." : "";
            _banner.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            _banner.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;

            foreach (var node in _nodes)
                Paint(node);
            foreach (var edge in _edges)
            {
                var from = StatusOf(edge.From);
                var key = from == StepStatus.Done ? "Ok" : from == StepStatus.Running ? "Accent" : "Faint";
                edge.Line.SetResourceReference(Shape.StrokeProperty, key);
                edge.Arrow.SetResourceReference(Shape.FillProperty, key);
            }
            ApplyDim();
            ShowPanelLiveParts();
        }

        private void Paint(Node node)
        {
            var status = StatusOf(node.Index);
            var progress = ProgressOf(node.Index);
            var r = _resolved[node.Index];
            node.Box.SetResourceReference(Border.BorderBrushProperty, node.Index == _selected && status == StepStatus.Pending ? "Accent" : BorderKey(status));
            node.Box.BorderThickness = new Thickness(status == StepStatus.Running || status == StepStatus.Failed || node.Index == _selected ? 2 : 1);
            node.Box.SetResourceReference(Border.BackgroundProperty, status == StepStatus.Running ? "AccentSoft" : "Surface");
            node.Glyph.Text = GlyphOf(status);
            node.Glyph.SetResourceReference(TextBlock.ForegroundProperty, status == StepStatus.Pending || status == StepStatus.Skipped || status == StepStatus.Stopped ? "Faint" : BorderKey(status));

            var sub = r.IsBroken ? "Hỏng: " + r.Problem : !string.IsNullOrEmpty(progress?.Detail) ? progress.Detail : StackStepRow.WaitTextFor(r);
            if (!_editing && progress == null && _overrides.TryGetValue(node.Index, out var overrideId))
                sub = "↔ " + (_workspace.Profiles.Find(p => p.Id == overrideId)?.Label ?? overrideId);
            else if (progress != null && progress.Overridden)
                sub = "↔ " + progress.Resolved.Label + (string.IsNullOrEmpty(progress.Detail) ? "" : " · " + progress.Detail);
            node.Sub.Text = sub;
            node.Sub.SetResourceReference(TextBlock.ForegroundProperty, r.IsBroken || status == StepStatus.Failed ? "Danger" : "Muted");
            node.Sub.ToolTip = sub;
            node.Time.Text = status == StepStatus.Running && progress != null ? "đã " + Core.Text.Duration(DateTime.UtcNow - progress.Since) : "";
        }

        // ---- chọn, xem trước, chạy tới ----

        private void Select(int index)
        {
            if (_selected == index)
                return;
            CommitFields();
            _selected = index;
            ShowPanel(index);
            Tick();
        }

        private void SetHover(int index)
        {
            _hover = index;
            ApplyDim();
            if (_selected < 0)
                ShowPanelLiveParts();
        }

        /// <summary>Phần chạy khi chạy tới bước <paramref name="index"/>; null khi workflow chưa hợp lệ.</summary>
        private SortedSet<int> ClosureOf(int index) =>
            _problem != null || index < 0 || index >= _resolved.Count ? null : StackPlan.RunTo(_shown, new[] { index });

        private bool CanRunTo(int index, out string why)
        {
            why = null;
            var run = _getRun();
            if (_editing)
                why = "Đang sửa: lưu hoặc huỷ trước khi chạy.";
            else if (_current() != _stack)
                why = "Workflow đã đổi, mở lại sơ đồ.";
            else if (_problem != null)
                why = "Workflow chưa hợp lệ.";
            else if (run != null && run.IsActive)
                why = "Đang chạy, dừng trước khi chạy lại.";
            else if (!_workspace.PathExists)
                why = "Không tìm thấy thư mục workspace.";
            else
            {
                var broken = ClosureOf(index).Where(i => _resolved[i].IsBroken).ToList();
                if (broken.Count > 0)
                    why = $"Bước {broken[0] + 1} \"{_resolved[broken[0]].Label}\" hỏng: {_resolved[broken[0]].Problem}";
            }
            return why == null;
        }

        private void RunTo(int index)
        {
            if (!CanRunTo(index, out _))
                return;
            _start(new List<int> { index }, new Dictionary<int, string>(_overrides));
            Tick();
        }

        private void OpenLog(int index)
        {
            var id = TaskIdOf(index);
            if (id != null)
                _openLog(id);
        }

        /// <summary>Làm mờ nút và dây không thuộc phần chạy khi rê chuột lên một nút (xem trước), hoặc bước đã bỏ qua trong lần chạy một phần.</summary>
        private void ApplyDim()
        {
            var preview = _hover >= 0 ? ClosureOf(_hover) : null;
            foreach (var node in _nodes)
            {
                var skipped = StatusOf(node.Index) == StepStatus.Skipped;
                node.Box.Opacity = preview != null ? (preview.Contains(node.Index) ? 1 : 0.35) : skipped ? 0.5 : 1;
            }
            foreach (var edge in _edges)
                edge.Line.Opacity = edge.Arrow.Opacity = preview != null ? (preview.Contains(edge.From) && preview.Contains(edge.To) ? 1 : 0.2) : 1;
        }



        // ---- preset và đổi profile (ADR-011 D2) ----

        private string _presetSig = "";

        private StackPreset SelectedPreset => (_presetBox?.SelectedItem as ComboBoxItem)?.Tag as StackPreset;

        /// <summary>Dựng lại danh sách preset khi tên đổi (sau khi lưu, xoá hoặc workflow đổi); giữ preset đang chọn nếu còn.</summary>
        private void RefreshPresetBox(string select = null)
        {
            var presets = _stack.Presets ?? new List<StackPreset>();
            var sig = string.Join("|", presets.Select(p => p.Name));
            if (sig == _presetSig && select == null)
                return;
            _presetSig = sig;
            var keep = select ?? SelectedPreset?.Name;
            _presetBox.Items.Clear();
            _presetBox.Items.Add(new ComboBoxItem { Content = "Cả workflow", Tag = null });
            foreach (var preset in presets)
                _presetBox.Items.Add(new ComboBoxItem { Content = "Preset · " + preset.Name, Tag = preset });
            var at = keep == null ? 0 : _presetBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (i.Tag as StackPreset)?.Name == keep);
            _presetBox.SelectedIndex = at < 0 ? 0 : at;
        }

        private void RunAll(bool background)
        {
            var start = background ? _startBackground : _start;
            if (start == null)
                return;
            var preset = SelectedPreset;
            if (preset != null)
            {
                if (_problem != null)
                    return;
                start(StackPlan.PresetTargets(_stack, preset), StackPlan.PresetUses(_stack, preset));
            }
            else
                start(null, new Dictionary<int, string>(_overrides));
            Tick();
        }

        // ---- quy tắc và agent (ADR-012) ----

        private void ShowRuns()
        {
            if (_listRuns == null)
                return;
            new StackRunsWindow(this, _listRuns, status => { _showRun?.Invoke(status); Tick(); }, id => _stopRun?.Invoke(id),
                _setResume == null ? (Func<bool>)null : () => _current()?.ResumeOnLogon ?? false, _setResume).ShowDialog();
        }

        private void EditRules()
        {
            var run = _getRun();
            if (_save == null || _editing || _current() != _stack || (run != null && (run.IsActive || run.HasRunningTasks)))
                return;
            var ids = _stack.Steps.Select((s, i) => new { s, i }).Where(x => !string.IsNullOrWhiteSpace(x.s.Id)).Select(x => (x.s.Id.Trim(), $"{x.i + 1}. {_resolved[x.i].Label}")).ToList();
            var dialog = new StackRulesWindow(this, _stack.Rules, ids, rules =>
            {
                var copy = _stack.Clone();
                copy.Rules = rules;
                var problem = StackPlan.Validate(copy);
                if (problem != null)
                    return problem;
                if (!_save(copy))
                    return "Không lưu được (workflow có thể đã bị xoá hoặc đổi ở nơi khác).";
                _stack = _current() ?? _stack;
                LoadShown(_stack);
                BuildGraph();
                ShowPanel(_selected);
                Tick();
                return null;
            });
            dialog.ShowDialog();
        }

        /// <summary>Nhờ agent đọc phần cuối log của một bước. Chỉ chạy khi người dùng bấm và xác nhận; kết quả vào ghi chú của lần chạy.</summary>
        private void AnalyzeLog(int index)
        {
            var run = _getRun();
            var taskId = TaskIdOf(index);
            if (run == null || taskId == null || _readLog == null)
                return;
            var command = string.IsNullOrWhiteSpace(Core.Settings.Load().AgentCommand) ? Core.Agents.AgentRunner.DefaultCommand : Core.Settings.Load().AgentCommand;
            var label = _resolved[index].Label;
            if (!Dialogs.Confirm(this, $"Gửi tối đa {LogAnalysis.MaxLines} dòng cuối log của bước {index + 1} ({label}) cho lệnh agent \"{command}\" để phân tích?\n\n"
                + "Toolbox đã che giá trị secret của nhóm biến, nhưng không che gì khác trong log. Kết quả chỉ để đọc, Toolbox không làm theo nó.", warning: true))
                return;
            var lines = _readLog(taskId) ?? new string[0];
            var prompt = LogAnalysis.BuildPrompt($"{index + 1}. {label}", "người dùng bấm nhờ phân tích", lines);
            run.AddNote($"Đang nhờ agent phân tích log bước {index + 1} ({label})…");
            var workDir = _workspace.Path;
            System.Threading.Tasks.Task.Run(() =>
            {
                string answer;
                try
                {
                    answer = LogAnalysis.Analyze(prompt, workDir);
                }
                catch (Exception ex)
                {
                    answer = "Không phân tích được: " + ex.Message;
                }
                run.AddNote($"Agent phân tích bước {index + 1} ({label}):\n" + answer);
            });
        }

        private void SavePreset()
        {
            var run = _getRun();
            if (_save == null || _editing || _current() != _stack || (run != null && run.IsActive))
                return;
            if (_selected < 0 && _overrides.Count == 0)
            {
                Dialogs.Error(this, "Chọn một bước (chạy tới bước đó) hoặc đổi profile của một bước trước, rồi mới lưu thành preset.");
                return;
            }
            var summary = (_selected >= 0 ? $"Chạy tới bước {_selected + 1}. " : "Chạy cả workflow. ")
                + (_overrides.Count > 0 ? $"Đổi profile {_overrides.Count} bước." : "");
            var prompt = new PromptWindow("Lưu cách chạy", "Tên preset *", "", summary.Trim()) { Owner = this };
            if (prompt.ShowDialog() != true)
                return;
            var copy = _stack.Clone();
            StackGraphEditor.EnsureIds(copy);   // preset trỏ bước bằng id; thêm id không đổi cách chạy
            var preset = new StackPreset { Name = prompt.Value };
            if (_selected >= 0)
                preset.To.Add(copy.Steps[_selected].Id);
            foreach (var pair in _overrides)
                preset.Use.Add(new StackUse { Step = copy.Steps[pair.Key].Id, Profile = pair.Value });
            copy.Presets.RemoveAll(p => string.Equals(p.Name?.Trim(), preset.Name, StringComparison.OrdinalIgnoreCase));
            copy.Presets.Add(preset);
            var problem = StackPlan.Validate(copy);
            if (problem != null)
            {
                Dialogs.Error(this, problem);
                return;
            }
            if (!_save(copy))
            {
                Dialogs.Error(this, "Không lưu được preset (workflow có thể đã bị xoá hoặc đổi ở nơi khác).");
                return;
            }
            _stack = _current() ?? _stack;
            _overrides.Clear();
            LoadShown(_stack);
            BuildGraph();
            RefreshPresetBox(preset.Name);
            ShowPanel(_selected);
            Tick();
        }

        private void DeletePreset()
        {
            var preset = SelectedPreset;
            if (preset == null || _save == null || _editing || _current() != _stack)
                return;
            if (!Dialogs.Confirm(this, $"Xoá preset \"{preset.Name}\"?"))
                return;
            var copy = _stack.Clone();
            copy.Presets.RemoveAll(p => string.Equals(p.Name?.Trim(), preset.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!_save(copy))
                return;
            _stack = _current() ?? _stack;
            LoadShown(_stack);
            BuildGraph();
            RefreshPresetBox();
            Tick();
        }

        private void AddProfilePicker(int index)
        {
            _panel.Children.Add(Label("CHẠY BẰNG PROFILE KHÁC (LẦN CHẠY KẾ TIẾP)"));
            if (_workspace.Profiles.Count == 0)
            {
                _panel.Children.Add(Info("Workspace chưa có profile để đổi sang.", true));
                _profileBox = null;
                return;
            }
            _profileBox = new ComboBox();
            AutomationProperties.SetName(_profileBox, "Chạy bước này bằng profile");
            _profileBox.Items.Add(new ComboBoxItem { Content = "Lệnh gốc của workflow", Tag = null });
            foreach (var profile in _workspace.Profiles)
                _profileBox.Items.Add(new ComboBoxItem { Content = profile.Label, Tag = profile.Id });
            _overrides.TryGetValue(index, out var current);
            var at = current == null ? 0 : _profileBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (string)i.Tag == current);
            _profileBox.SelectedIndex = at < 0 ? 0 : at;
            _profileBox.SelectionChanged += (s, e) =>
            {
                var id = (_profileBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (id == null)
                    _overrides.Remove(index);
                else
                    _overrides[index] = id;
                Tick();
            };
            _panel.Children.Add(_profileBox);
        }

        // ---- sửa trên sơ đồ (ADR-011 D1) ----

        private Button _editButton, _addButton, _cancelEditButton, _saveButton;
        private int _editIndex = -1;
        private TextBox _logBox, _timeoutBox, _exportsBox;
        private StackDef _work;

        private void ToggleTimeline()
        {
            _timelineMode = !_timelineMode;
            _scroll.Content = _timelineMode ? (UIElement)_timeline : _canvas;
            Tick();
        }

        /// <summary>Dòng thời gian (ADR-011 D5): mỗi bước một hàng, thanh từ lúc bắt đầu tới lúc xong (hoặc tới bây giờ), trục co giãn theo lần chạy.</summary>
        private void BuildTimeline()
        {
            const double labelW = 210, barW = 720, rowH = 30, top = 34;
            _timeline.Children.Clear();
            var run = _getRun();
            var count = _resolved.Count;
            _timeline.Width = labelW + barW + 60;
            _timeline.Height = top + count * rowH + 30;
            if (run == null || !run.Steps.Any(s => s.StartedAt.HasValue))
            {
                var empty = new TextBlock { Text = "Chưa có lần chạy nào. Bấm Chạy để thấy từng bước bắt đầu và kết thúc lúc nào.", Margin = new Thickness(28, 24, 0, 0) };
                empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                _timeline.Children.Add(empty);
                return;
            }
            var now = DateTime.UtcNow;
            var bars = StackTimeline.Compute(run.Steps.Select(s => s.StartedAt).ToList(), run.Steps.Select(s => s.FinishedAt).ToList(), run.StartedAtUtc, now, out var span);

            var tick = StackTimeline.TickStep(span);
            for (var t = TimeSpan.Zero; t <= span; t += tick)
            {
                var x = labelW + barW * (t.TotalSeconds / span.TotalSeconds);
                var line = new Line { X1 = x, X2 = x, Y1 = top - 6, Y2 = top + count * rowH, StrokeThickness = 1, IsHitTestVisible = false };
                line.SetResourceReference(Shape.StrokeProperty, "Line");
                _timeline.Children.Add(line);
                var label = new TextBlock { Text = t == TimeSpan.Zero ? "0" : Core.Text.Duration(t), FontSize = 11 };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
                Canvas.SetLeft(label, x - 4);
                Canvas.SetTop(label, 8);
                _timeline.Children.Add(label);
            }

            for (var i = 0; i < Math.Min(count, run.Steps.Count); i++)
            {
                var y = top + i * rowH;
                var name = new TextBlock { Text = $"{i + 1}. {run.Steps[i].Resolved.Label}", Width = labelW - 12, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
                Canvas.SetLeft(name, 24);
                Canvas.SetTop(name, y + 6);
                _timeline.Children.Add(name);
                if (!bars[i].Drawn)
                    continue;
                var status = run.Steps[i].Status;
                var rect = new Border
                {
                    Height = rowH - 10, CornerRadius = new CornerRadius(5), Opacity = status == StepStatus.Running ? 0.85 : 1,
                    Width = Math.Max(4, barW * (bars[i].To - bars[i].From)),
                    ToolTip = $"{run.Steps[i].Resolved.Label}: {Core.Text.Duration((run.Steps[i].FinishedAt ?? now) - run.Steps[i].StartedAt.Value)}" + (string.IsNullOrEmpty(run.Steps[i].Detail) ? "" : " · " + run.Steps[i].Detail),
                };
                rect.SetResourceReference(Border.BackgroundProperty, BorderKey(status) == "Line" ? "Faint" : BorderKey(status));
                Canvas.SetLeft(rect, labelW + barW * bars[i].From);
                Canvas.SetTop(rect, y + 5);
                _timeline.Children.Add(rect);
            }
            var total = new TextBlock { Text = "Tổng " + Core.Text.Duration(span) + (run.IsActive ? " (đang chạy)" : ""), FontSize = 12 };
            total.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Canvas.SetLeft(total, 24);
            Canvas.SetTop(total, top + count * rowH + 6);
            _timeline.Children.Add(total);
        }

        private void LoadShown(StackDef def)
        {
            _shown = def;
            _resolved = StackResolver.ResolveAll(_workspace, def);
            _problem = StackPlan.Validate(def);
            _needs = _problem == null ? StackPlan.NeedsOf(def) : def.Steps.Select(s => new List<int>()).ToArray();
        }

        private Button HeaderButton(string text, string style, string automation, Action click, Visibility visibility = Visibility.Collapsed)
        {
            var button = new Button { Content = text, MinWidth = 88, Style = Sty(style), Margin = new Thickness(0, 0, 8, 0), Visibility = visibility };
            AutomationProperties.SetName(button, automation);
            button.Click += (s, e) => click();
            return button;
        }

        private void StartEdit()
        {
            var run = _getRun();
            if (_save == null || _editing || (run != null && run.IsActive) || _current() != _stack)
                return;
            try
            {
                _work = StackGraphEditor.ToGraph(_stack);
            }
            catch (ArgumentException ex)
            {
                Dialogs.Error(this, ex.Message);
                return;
            }
            _editing = true;
            _overrides.Clear();
            Rebuild(-1);
        }

        private void CancelEdit()
        {
            if (!_editing)
                return;
            _editing = false;
            _work = null;
            LoadShown(_stack);
            BuildGraph();
            _selected = -1;
            ShowPanel(-1);
            Tick();
        }

        private void SaveEdit()
        {
            if (!_editing)
                return;
            CommitFields();
            var problem = _work.Steps.Count == 0 ? "Workflow cần ít nhất một bước."
                : StackPlan.Validate(_work);
            if (problem == null)
            {
                var broken = StackResolver.ResolveAll(_workspace, _work).FirstOrDefault(r => r.IsBroken);
                if (broken != null)
                    problem = $"Bước {broken.Index + 1} \"{broken.Label}\": {broken.Problem}";
            }
            if (problem != null)
            {
                Dialogs.Error(this, problem);
                return;
            }
            if (!_save(_work.Clone()))
            {
                Dialogs.Error(this, "Không lưu được workflow (có thể đã bị xoá hoặc đổi ở nơi khác).");
                return;
            }
            _editing = false;
            _work = null;
            _stack = _current() ?? _stack;
            LoadShown(_stack);
            BuildGraph();
            _selected = -1;
            ShowPanel(-1);
            Tick();
        }

        /// <summary>Dựng lại sơ đồ từ bản đang sửa và chọn bước <paramref name="select"/> (-1: không chọn).</summary>
        private void Rebuild(int select)
        {
            LoadShown(_work);
            BuildGraph();
            _selected = select;
            ShowPanel(select);
            Tick();
        }

        /// <summary>Ghi các ô chữ của panel sửa (log, hạn chờ, biến xuất) vào bước đang chọn.</summary>
        private void CommitFields()
        {
            if (!_editing || _work == null || _editIndex < 0 || _editIndex >= _work.Steps.Count || _timeoutBox == null)
                return;
            var step = _work.Steps[_editIndex];
            if (_logBox != null)
                step.WaitLog = string.IsNullOrWhiteSpace(_logBox.Text) ? null : _logBox.Text.Trim();
            step.TimeoutSec = string.IsNullOrWhiteSpace(_timeoutBox.Text) ? 0 : int.TryParse(_timeoutBox.Text.Trim(), out var seconds) ? seconds : -1;
            step.Exports = StackGraphEditor.ParseNames(_exportsBox.Text);
            if (_retryBox != null)
            {
                step.Retry = string.IsNullOrWhiteSpace(_retryBox.Text) ? 0 : int.TryParse(_retryBox.Text.Trim(), out var tries) ? tries : -1;
                step.RetryDelaySec = string.IsNullOrWhiteSpace(_retryDelayBox.Text) ? 0 : int.TryParse(_retryDelayBox.Text.Trim(), out var wait) ? wait : -1;
            }
        }

        private void ShowAddMenu()
        {
            if (!_editing)
                return;
            CommitFields();
            var menu = new ContextMenu { PlacementTarget = _addButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var profile in _workspace.Profiles)
            {
                var captured = profile;
                var item = new MenuItem { Header = "Profile · " + profile.Label };
                item.Click += (s, e) => AddStep(StackGraphEditor.StepFor(captured));
                menu.Items.Add(item);
            }
            foreach (var command in _workspace.Customs)
            {
                var captured = command;
                var item = new MenuItem { Header = "Lệnh riêng · " + command.Label };
                item.Click += (s, e) => AddStep(StackGraphEditor.StepFor(captured));
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuItem { Header = "Workspace chưa có profile hay lệnh riêng", IsEnabled = false });
            menu.IsOpen = true;
        }

        private void AddStep(StackStep step)
        {
            StackGraphEditor.Add(_work, step);
            Rebuild(_work.Steps.Count - 1);
        }

        private void ShowEditPanel(int index)
        {
            _panel.Children.Clear();
            _logBox = _timeoutBox = _exportsBox = _retryBox = _retryDelayBox = null;
            _editIndex = index >= 0 && index < _work.Steps.Count ? index : -1;
            if (_editIndex < 0)
            {
                _panel.Children.Add(new TextBlock { Text = "Đang sửa sơ đồ", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("Ink") });
                _panel.Children.Add(Info("Bấm một bước để đổi điều kiện chờ, hạn chờ, biến xuất và bước nó phải chờ. Dùng + Thêm bước để thêm. Lưu mới ghi vào workflow; Huỷ sửa bỏ mọi thay đổi.", true));
                return;
            }

            var step = _work.Steps[_editIndex];
            var label = _resolved[_editIndex].Label;
            _panel.Children.Add(new TextBlock { Text = $"{_editIndex + 1}. {label}", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("Ink"), TextWrapping = TextWrapping.Wrap });

            _panel.Children.Add(Label("ĐIỀU KIỆN SANG BƯỚC SAU"));
            var wait = new ComboBox { ItemsSource = StepEditRow.WaitChoices, DisplayMemberPath = "Text" };
            AutomationProperties.SetName(wait, "Điều kiện sang bước sau");
            wait.SelectedItem = StepEditRow.WaitChoices.FirstOrDefault(w => w.Kind == (step.Wait ?? WaitKind.None)) ?? StepEditRow.WaitChoices[0];
            wait.SelectionChanged += (s, e) =>
            {
                if (!(wait.SelectedItem is WaitOption option))
                    return;
                var kind = option.Kind == WaitKind.None ? null : option.Kind;
                if (step.Wait == kind)
                    return;
                CommitFields();
                step.Wait = kind;
                Rebuild(_editIndex);
            };
            _panel.Children.Add(wait);

            if (step.Wait == WaitKind.Log)
            {
                _panel.Children.Add(Label("DÒNG LOG CHỨA"));
                _logBox = new TextBox { Text = step.WaitLog ?? "" };
                AutomationProperties.SetName(_logBox, "Dòng log chứa");
                _panel.Children.Add(_logBox);
            }
            _panel.Children.Add(Label("HẠN CHỜ (GIÂY, 0 = MẶC ĐỊNH)"));
            _timeoutBox = new TextBox { Text = step.TimeoutSec > 0 ? step.TimeoutSec.ToString() : "" };
            AutomationProperties.SetName(_timeoutBox, "Hạn chờ giây");
            _panel.Children.Add(_timeoutBox);
            _panel.Children.Add(Label("XUẤT BIẾN (CÁCH NHAU BẰNG DẤU PHẨY)"));
            _exportsBox = new TextBox { Text = string.Join(", ", step.Exports ?? new List<string>()) };
            AutomationProperties.SetName(_exportsBox, "Xuất biến");
            _panel.Children.Add(_exportsBox);

            _panel.Children.Add(Label("THỬ LẠI KHI LỖI (SỐ LẦN, 0–5)"));
            _retryBox = new TextBox { Text = step.Retry > 0 ? step.Retry.ToString() : "" };
            AutomationProperties.SetName(_retryBox, "Số lần thử lại");
            _panel.Children.Add(_retryBox);
            _panel.Children.Add(Label("CHỜ GIỮA CÁC LẦN THỬ (GIÂY)"));
            _retryDelayBox = new TextBox { Text = step.RetryDelaySec > 0 ? step.RetryDelaySec.ToString() : "" };
            AutomationProperties.SetName(_retryDelayBox, "Chờ giữa các lần thử");
            _panel.Children.Add(_retryDelayBox);

            _panel.Children.Add(Label("CHỜ CÁC BƯỚC"));
            if (_editIndex == 0)
                _panel.Children.Add(Info("Bước đầu danh sách: không chờ ai. Muốn chờ bước khác, dời nó xuống.", true));
            for (var i = 0; i < _editIndex; i++)
            {
                var other = _work.Steps[i];
                var box = new CheckBox
                {
                    Content = $"{i + 1}. {_resolved[i].Label}", IsChecked = (step.Needs ?? new List<string>()).Any(n => string.Equals(n, other.Id, StringComparison.OrdinalIgnoreCase)),
                    Margin = new Thickness(0, 2, 0, 2), Tag = other.Id,
                };
                AutomationProperties.SetName(box, $"Chờ bước {i + 1}");
                box.Click += (s, e) => ApplyNeeds();
                _panel.Children.Add(box);
            }

            var move = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
            move.Children.Add(MiniButton("▲ Lên", "Dời bước lên", () => MoveStep(-1)));
            move.Children.Add(MiniButton("▼ Xuống", "Dời bước xuống", () => MoveStep(1)));
            move.Children.Add(MiniButton("Xoá bước", "Xoá bước", RemoveStep));
            _panel.Children.Add(move);
        }

        private Button MiniButton(string text, string name, Action click)
        {
            var button = new Button { Content = text, Style = Sty("SoftButton"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4) };
            AutomationProperties.SetName(button, name);
            button.Click += (s, e) => click();
            return button;
        }

        private void ApplyNeeds()
        {
            CommitFields();
            var ids = _panel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
            var problem = StackGraphEditor.SetNeeds(_work, _editIndex, ids);
            if (problem != null)
                Dialogs.Error(this, problem);
            Rebuild(_editIndex);
        }

        private void MoveStep(int delta)
        {
            CommitFields();
            var problem = StackGraphEditor.Move(_work, _editIndex, delta);
            if (problem != null)
            {
                Dialogs.Error(this, problem);
                return;
            }
            Rebuild(_editIndex + delta);
        }

        private void RemoveStep()
        {
            CommitFields();
            StackGraphEditor.Remove(_work, _editIndex);
            Rebuild(-1);
        }

        // ---- panel bên phải ----

        private readonly TextBlock _liveStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _previewText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        private Button _runToButton;
        private Button _logButton;

        private static TextBlock Label(string text) => new TextBlock
        {
            Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Res("Faint"), Margin = new Thickness(0, 12, 0, 2),
        };

        private static TextBlock Info(string text, bool muted = false) => new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res(muted ? "Muted" : "Ink"),
        };

        private void ShowPanel(int index)
        {
            if (_editing)
            {
                ShowEditPanel(index);
                return;
            }
            _panel.Children.Clear();
            _runToButton = null;
            _logButton = null;
            if (index < 0 || index >= _resolved.Count)
            {
                _panel.Children.Add(new TextBlock { Text = "Chi tiết", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("Ink") });
                _panel.Children.Add(Info("Bấm một bước để xem điều kiện chờ, biến xuất và chạy tới bước đó. Rê chuột lên một bước để xem phần sẽ chạy.", true));
                _panel.Children.Add(Label("CHÚ GIẢI"));
                _panel.Children.Add(Info("○ chờ   ▶ đang chạy   ✓ xong   ✗ lỗi   – không thuộc phần chạy", true));
                _panel.Children.Add(_previewText);
                AddNotes();
                return;
            }

            var r = _resolved[index];
            var step = r.Step;
            _panel.Children.Add(new TextBlock
            {
                Text = $"{index + 1}. {r.Label}", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("Ink"), TextWrapping = TextWrapping.Wrap,
            });
            _panel.Children.Add(Label("TRẠNG THÁI"));
            _panel.Children.Add(_liveStatus);

            _panel.Children.Add(Label("ĐIỀU KIỆN SANG BƯỚC SAU"));
            var wait = StackStepRow.WaitTextFor(r);
            _panel.Children.Add(Info(string.IsNullOrEmpty(wait) ? "Không chờ" : wait));
            if (step.TimeoutSec > 0)
                _panel.Children.Add(Info("Hạn chờ " + Core.Text.Duration(TimeSpan.FromSeconds(step.TimeoutSec)), true));

            _panel.Children.Add(Label("CHỜ CÁC BƯỚC"));
            var needs = _needs[index];
            _panel.Children.Add(Info(needs.Count == 0 ? "Không chờ ai, chạy ngay khi workflow bắt đầu" : string.Join(", ", needs.Select(n => $"{n + 1}. {_resolved[n].Label}"))));

            if (step.Exports != null && step.Exports.Count > 0)
            {
                _panel.Children.Add(Label("XUẤT BIẾN"));
                _panel.Children.Add(Info(string.Join(", ", step.Exports)));
            }
            var shownSpec = ProgressOf(index)?.Overridden == true ? ProgressOf(index).Resolved.Spec : r.Spec;   // lần chạy đã đổi profile: lệnh thật là của profile
            if (shownSpec != null && !string.IsNullOrEmpty(shownSpec.CommandLine))
            {
                _panel.Children.Add(Label("LỆNH"));
                _panel.Children.Add(new TextBlock { Text = shownSpec.CommandLine, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = Res("Muted") });
            }

            AddProfilePicker(index);
            _runToButton = new Button { Content = "Chạy tới bước này", Style = Sty("PrimaryButton"), Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(_runToButton, "Chạy tới bước này");
            _runToButton.Click += (s, e) => RunTo(index);
            _logButton = new Button { Content = "Mở log", Style = Sty("SoftButton"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(_logButton, "Mở log của bước");
            _logButton.Click += (s, e) => OpenLog(index);
            _panel.Children.Add(_runToButton);
            _panel.Children.Add(_logButton);
            _analyzeButton = null;
            if (_readLog != null)
            {
                _analyzeButton = new Button { Content = "Nhờ agent phân tích log", Style = Sty("SoftButton"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(_analyzeButton, "Nhờ agent phân tích log của bước");
                _analyzeButton.Click += (s, e) => AnalyzeLog(index);
                _panel.Children.Add(_analyzeButton);
            }
            _panel.Children.Add(_previewText);
            AddNotes();
        }

        /// <summary>Ghi chú của lần chạy (quy tắc đã kích hoạt, kết quả agent), 12 dòng cuối, ở cuối panel.</summary>
        private void AddNotes()
        {
            var notes = _getRun()?.Notes ?? new RunNote[0];
            _notesShown = notes.Count;
            if (notes.Count == 0)
                return;
            _panel.Children.Add(Label("GHI CHÚ CỦA LẦN CHẠY"));
            foreach (var note in notes.Skip(Math.Max(0, notes.Count - 12)))
                _panel.Children.Add(new TextBlock
                {
                    Text = note.At.ToLocalTime().ToString("HH:mm:ss") + "  " + note.Text, TextWrapping = TextWrapping.Wrap,
                    Foreground = Res("Ink"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6),
                });
        }

        /// <summary>Cập nhật phần đổi theo thời gian của panel (trạng thái, nút, dòng "sẽ chạy N bước") mà không dựng lại panel.</summary>
        private void ShowPanelLiveParts()
        {
            if (_editing)
                return;
            var focus = _selected >= 0 ? _selected : _hover;
            if (_selected >= 0 && _selected < _resolved.Count)
            {
                var status = StatusOf(_selected);
                var progress = ProgressOf(_selected);
                var text = status == StepStatus.Skipped ? "Không thuộc phần chạy"
                    : status == StepStatus.Failed ? "Lỗi"
                    : status == StepStatus.Stopped ? "Đã dừng"
                    : status == StepStatus.Running ? "Đang chạy"
                    : status == StepStatus.Done ? "Xong" : "Chưa chạy";
                if (!string.IsNullOrEmpty(progress?.Detail))
                    text += ": " + progress.Detail;
                else if (_resolved[_selected].IsBroken)
                    text += ": " + _resolved[_selected].Problem;
                _liveStatus.Text = text;
                _liveStatus.SetResourceReference(TextBlock.ForegroundProperty, BorderKey(status) == "Line" ? "Ink" : BorderKey(status));

                if (_runToButton != null)
                {
                    _runToButton.IsEnabled = CanRunTo(_selected, out var why);
                    _runToButton.ToolTip = why;
                }
                if (_logButton != null)
                    _logButton.IsEnabled = TaskIdOf(_selected) != null;
                if (_analyzeButton != null)
                    _analyzeButton.IsEnabled = TaskIdOf(_selected) != null;
                if (_profileBox != null)
                    _profileBox.IsEnabled = _getRun()?.IsActive != true;
            }

            var closure = ClosureOf(focus);
            _previewText.Text = closure == null ? ""
                : closure.Count == _resolved.Count ? $"Chạy tới bước {focus + 1} = chạy cả {closure.Count} bước."
                : $"Chạy tới bước {focus + 1} = chạy {closure.Count}/{_resolved.Count} bước: " + string.Join(", ", closure.Select(i => (i + 1).ToString())) + ".";
            _previewText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        }
    }
}
