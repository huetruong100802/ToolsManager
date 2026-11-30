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
        private readonly StackDef _stack;
        private readonly Func<StackDef> _current;
        private readonly Func<StackRun> _getRun;
        private readonly Action _start;
        private readonly Action<List<int>> _startTo;
        private readonly Action _stop;
        private readonly Action<string> _openLog;
        private readonly IReadOnlyList<ResolvedStep> _resolved;
        private readonly string _problem;
        private readonly List<int>[] _needs;
        private readonly List<Node> _nodes = new List<Node>();
        private readonly List<Edge> _edges = new List<Edge>();
        private readonly DispatcherTimer _timer;

        private readonly Canvas _canvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        private readonly StackPanel _panel = new StackPanel();
        private readonly TextBlock _message = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        private readonly TextBlock _banner = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _runButton;
        private readonly Button _stopButton;
        private int _selected = -1;
        private int _hover = -1;

        public StackGraphWindow(Window owner, Workspace workspace, StackDef stack, Func<StackDef> current, Func<StackRun> getRun,
            Action start, Action<List<int>> startTo, Action stop, Action<string> openLog)
        {
            _workspace = workspace;
            _stack = stack;
            _current = current;
            _getRun = getRun;
            _start = start;
            _startTo = startTo;
            _stop = stop;
            _openLog = openLog;
            _resolved = StackResolver.ResolveAll(workspace, stack);
            _problem = StackPlan.Validate(stack);
            _needs = _problem == null ? StackPlan.NeedsOf(stack) : stack.Steps.Select(s => new List<int>()).ToArray();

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
            _runButton.Click += (s, e) => { _start(); Tick(); };
            _stopButton = new Button { Content = "Dừng", MinWidth = 80, Style = Sty("DangerButton"), Visibility = Visibility.Collapsed };
            _stopButton.Click += (s, e) => { _stop(); Tick(); };
            AutomationProperties.SetName(_runButton, "Chạy tất cả các bước");
            AutomationProperties.SetName(_stopButton, "Dừng workflow");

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
            var mode = StackPlan.IsGraph(_stack) ? " · theo phụ thuộc" : "";
            title.Children.Add(new TextBlock { Text = $"{_stack.Steps.Count} bước{mode}", FontSize = 12, Foreground = Res("Muted") });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _runButton, _stopButton } };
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

            var scroll = new ScrollViewer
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
            var cells = StackGraphLayout.Compute(_stack);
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
            var run = _getRun();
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
            s == StepStatus.Done ? "✓" : s == StepStatus.Failed ? "✗" : s == StepStatus.Running ? "▶" : s == StepStatus.Skipped ? "–" : "○";

        private void Tick()
        {
            var run = _getRun();
            var stale = _current() != _stack;
            var canStop = run != null && (run.IsActive || run.HasRunningTasks);
            var anyBroken = _resolved.Any(r => r.IsBroken);

            _runButton.Visibility = canStop ? Visibility.Collapsed : Visibility.Visible;
            _runButton.IsEnabled = !stale && _problem == null && !anyBroken && _workspace.PathExists;
            _stopButton.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;

            _message.Text = _problem != null ? "Workflow chưa hợp lệ: " + _problem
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
            node.Glyph.SetResourceReference(TextBlock.ForegroundProperty, status == StepStatus.Pending || status == StepStatus.Skipped ? "Faint" : BorderKey(status));

            var sub = r.IsBroken ? "Hỏng: " + r.Problem : !string.IsNullOrEmpty(progress?.Detail) ? progress.Detail : StackStepRow.WaitTextFor(r);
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
            _problem != null || index < 0 || index >= _resolved.Count ? null : StackPlan.RunTo(_stack, new[] { index });

        private bool CanRunTo(int index, out string why)
        {
            why = null;
            var run = _getRun();
            if (_current() != _stack)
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
            _startTo(new List<int> { index });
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
            if (r.Spec != null && !string.IsNullOrEmpty(r.Spec.CommandLine))
            {
                _panel.Children.Add(Label("LỆNH"));
                _panel.Children.Add(new TextBlock { Text = r.Spec.CommandLine, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12, Foreground = Res("Muted") });
            }

            _runToButton = new Button { Content = "Chạy tới bước này", Style = Sty("PrimaryButton"), Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(_runToButton, "Chạy tới bước này");
            _runToButton.Click += (s, e) => RunTo(index);
            _logButton = new Button { Content = "Mở log", Style = Sty("SoftButton"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(_logButton, "Mở log của bước");
            _logButton.Click += (s, e) => OpenLog(index);
            _panel.Children.Add(_runToButton);
            _panel.Children.Add(_logButton);
            _panel.Children.Add(_previewText);
        }

        /// <summary>Cập nhật phần đổi theo thời gian của panel (trạng thái, nút, dòng "sẽ chạy N bước") mà không dựng lại panel.</summary>
        private void ShowPanelLiveParts()
        {
            var focus = _selected >= 0 ? _selected : _hover;
            if (_selected >= 0 && _selected < _resolved.Count)
            {
                var status = StatusOf(_selected);
                var progress = ProgressOf(_selected);
                var text = status == StepStatus.Skipped ? "Không thuộc phần chạy"
                    : status == StepStatus.Failed ? "Lỗi"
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
            }

            var closure = ClosureOf(focus);
            _previewText.Text = closure == null ? ""
                : closure.Count == _resolved.Count ? $"Chạy tới bước {focus + 1} = chạy cả {closure.Count} bước."
                : $"Chạy tới bước {focus + 1} = chạy {closure.Count}/{_resolved.Count} bước: " + string.Join(", ", closure.Select(i => (i + 1).ToString())) + ".";
            _previewText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        }
    }
}
