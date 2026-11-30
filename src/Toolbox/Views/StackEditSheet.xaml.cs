using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>Thêm hoặc sửa một workflow của workspace.</summary>
    public partial class StackEditSheet : SheetBase
    {
        private readonly Workspace _workspace;
        private readonly StackDef _existing;
        private readonly List<StepTarget> _targets = new List<StepTarget>();
        private readonly ObservableCollection<StepEditRow> _rows = new ObservableCollection<StepEditRow>();
        private bool _graph;

        /// <param name="existing">Có giá trị thì là sửa (giữ nguyên Id); null là thêm mới.</param>
        public StackEditSheet(Workspace workspace, StackDef existing = null)
        {
            InitializeComponent();
            _workspace = workspace;
            _existing = existing;
            SheetTitle = existing == null ? "Thêm workflow" : "Sửa workflow";
            BuildTargets();
            StepList.ItemsSource = _rows;
            _rows.CollectionChanged += (s, e) => UpdateState();

            if (existing != null)
            {
                LabelBox.Text = existing.Label;
                foreach (var step in existing.Steps)
                    _rows.Add(new StepEditRow(workspace, _targets, step));
                _graph = StackPlan.IsGraph(existing);
            }
            GraphBox.IsChecked = _graph;
            OnFailBox.SelectedIndex = OnFailKind.IsStop(existing?.OnFail) ? 1 : 0;
            foreach (var row in _rows)
                row.GraphMode = _graph;
            if (_graph)
                EnsureIds();
            Renumber();
            Loaded += (s, e) => LabelBox.Focus();
            UpdateState();
        }

        public override double SheetWidth => 640;

        private void OnCancel(object sender, RoutedEventArgs e) => Close();

        /// <summary>Workflow sau khi lưu; Id giữ nguyên khi sửa, rỗng khi thêm mới (người gọi cấp).</summary>
        public StackDef Result { get; private set; }

        private void BuildTargets()
        {
            foreach (var binding in _workspace.Bindings)
            {
                var tool = ToolCatalog.Find(binding.ToolId);
                if (tool == null)
                    continue;
                foreach (var action in ToolCatalog.ActionsFor(_workspace, binding))
                    _targets.Add(new StepTarget { Kind = tool.Kind, ActionId = action.Id, Action = action, Display = $"{tool.Name} · {action.Label}" });
            }
            foreach (var command in _workspace.Customs)
                _targets.Add(new StepTarget { Kind = TaskKey.Custom, ActionId = command.Id, Display = "Lệnh riêng · " + command.Label });
        }

        private void Renumber()
        {
            for (var i = 0; i < _rows.Count; i++)
                _rows[i].Number = i + 1;
            foreach (var row in _rows)
                row.RefreshNeedsText(_rows);
        }

        /// <summary>Cấp id cho bước chưa có (s1, s2…), không trùng id đã dùng.</summary>
        private void EnsureIds()
        {
            var taken = new HashSet<string>(_rows.Select(r => r.StepId).Where(id => !string.IsNullOrEmpty(id)), System.StringComparer.OrdinalIgnoreCase);
            var next = 1;
            foreach (var row in _rows.Where(r => string.IsNullOrEmpty(r.StepId)))
            {
                while (taken.Contains("s" + next))
                    next++;
                row.StepId = "s" + next;
                taken.Add(row.StepId);
            }
        }

        /// <summary>Đọc ô "Chạy sau bước" của mọi bước theo số hiện tại; bước đầu lỗi thì trả thông báo.</summary>
        private string CommitNeeds()
        {
            if (!_graph)
                return null;
            foreach (var row in _rows)
                if (!row.CommitNeeds(_rows, out var error))
                    return $"Bước {row.Number}: {error}";
            return null;
        }

        private void OnGraphToggled(object sender, RoutedEventArgs e)
        {
            var on = GraphBox.IsChecked == true;
            if (on == _graph)
                return;
            if (on)
            {
                // Giữ nguyên hành vi hiện có: mỗi bước chờ các bước của đợt liền trước (bước tuần tự: bước ngay trước).
                EnsureIds();
                var needs = StackPlan.LegacyNeeds(_rows.Select(r => new StackStep { Group = r.Group }));
                for (var i = 0; i < _rows.Count; i++)
                {
                    _rows[i].NeedsIds.Clear();
                    _rows[i].NeedsIds.AddRange(needs[i].Select(n => _rows[n].StepId));
                    _rows[i].Group = 0;
                }
            }
            else
            {
                foreach (var row in _rows)
                    row.NeedsIds.Clear();
            }
            _graph = on;
            foreach (var row in _rows)
                row.GraphMode = on;
            Renumber();
        }

        private void UpdateState()
        {
            // Có thể gọi trong InitializeComponent khi các phần tử chưa dựng xong.
            if (OkButton == null || NoSteps == null)
                return;
            NoSteps.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoTargets.Visibility = _targets.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AddStepButton.IsEnabled = _targets.Count > 0;
            OkButton.IsEnabled = LabelBox.Text.Trim().Length > 0 && _rows.Count > 0;
        }

        private void OnLabelChanged(object sender, TextChangedEventArgs e) => UpdateState();

        private void OnAddStep(object sender, RoutedEventArgs e)
        {
            CommitNeeds();
            var previous = _rows.Count > 0 ? _rows[_rows.Count - 1] : null;
            var row = new StepEditRow(_workspace, _targets, null) { Number = _rows.Count + 1, GraphMode = _graph };
            _rows.Add(row);
            if (_graph)
            {
                EnsureIds();
                // Bước mới chờ bước ngay trước, như workflow tuần tự; người dùng bỏ hoặc đổi số nếu muốn chạy song song.
                if (previous != null)
                    row.NeedsIds.Add(previous.StepId);
            }
            Renumber();
        }

        private StepEditRow RowOf(object sender) => (sender as FrameworkElement)?.DataContext as StepEditRow;

        private void OnMoveUp(object sender, RoutedEventArgs e) => Move(RowOf(sender), -1);

        private void OnMoveDown(object sender, RoutedEventArgs e) => Move(RowOf(sender), 1);

        private void Move(StepEditRow row, int delta)
        {
            var from = row == null ? -1 : _rows.IndexOf(row);
            var to = from + delta;
            if (from < 0 || to < 0 || to >= _rows.Count)
                return;
            CommitNeeds();   // đọc số theo thứ tự cũ trước khi đổi chỗ
            _rows.Move(from, to);
            Renumber();
        }

        private void OnRemoveStep(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null)
                return;
            CommitNeeds();
            _rows.Remove(row);
            Renumber();
        }

        private void OnOk(object sender, RoutedEventArgs e)
        {
            var needsError = CommitNeeds();
            if (needsError != null)
            {
                Dialogs.Error(Host, needsError);
                return;
            }
            var steps = new List<StackStep>();
            foreach (var row in _rows)
            {
                var step = row.ToStep(out var error);
                if (step == null)
                {
                    Dialogs.Error(Host, $"Bước {row.Number}: {error}");
                    return;
                }
                // Cùng bộ kiểm với lúc chạy: tham số hợp lệ, chờ cổng thì phải biết cổng.
                var resolved = StackResolver.Resolve(_workspace, step, row.Number - 1);
                if (resolved.IsBroken)
                {
                    Dialogs.Error(Host, $"Bước {row.Number} \"{resolved.Label}\": {resolved.Problem}");
                    return;
                }
                steps.Add(step);
            }

            var result = new StackDef { Id = _existing?.Id, Label = LabelBox.Text.Trim(), Steps = steps, Graph = _graph,
                OnFail = OnFailBox.SelectedIndex == 1 ? OnFailKind.Stop : null,
                // Form không sửa preset: giữ nguyên, bỏ tham chiếu tới bước đã xoá.
                Presets = _existing?.Clone().Presets ?? new List<StackPreset>(),
                Rules = _existing?.Clone().Rules ?? new List<StackRule>(),
                ResumeOnLogon = _existing?.ResumeOnLogon ?? false,
            };
            StackPlan.PrunePresets(result);
            var planProblem = StackPlan.Validate(result);
            if (planProblem != null)
            {
                Dialogs.Error(Host, planProblem);
                return;
            }
            Result = result;
            DialogResult = true;
        }
    }
}
