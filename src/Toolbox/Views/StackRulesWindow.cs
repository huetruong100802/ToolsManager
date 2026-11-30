using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>
    /// Sửa quy tắc "Khi… thì…" của một workflow (ADR-012 D1): mỗi hàng là một quy tắc. Chỉ có ba việc (dừng, ghi chú, nhờ agent phân tích log).
    /// </summary>
    public sealed class StackRulesWindow : Window
    {
        private sealed class RuleRow
        {
            public TextBox Name, Param;
            public ComboBox Step, On, Do, Target;
            public Border Box;
        }

        private static readonly string[] OnNames = { RuleOn.Failed, RuleOn.Slow, RuleOn.Log, RuleOn.Exited };
        private static readonly string[] OnTexts = { "Bước lỗi", "Bước chạy quá (giây)", "Log có dòng chứa", "Tác vụ của bước thoát" };
        private static readonly string[] DoNames = { RuleDo.Note, RuleDo.Stop, RuleDo.StopDeps, RuleDo.Run, RuleDo.Agent };
        private static readonly string[] DoTexts = { "Ghi chú", "Dừng workflow", "Dừng các bước phụ thuộc", "Chạy bước khác", "Nhờ agent phân tích log" };

        private readonly List<(string Id, string Label)> _steps;
        private readonly Func<List<StackRule>, string> _commit;
        private readonly List<RuleRow> _rows = new List<RuleRow>();
        private readonly StackPanel _list = new StackPanel();
        private readonly TextBlock _error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

        /// <param name="commit">Kiểm và lưu; trả về lỗi để hiện (cửa sổ giữ mở), hoặc null khi đã lưu.</param>
        public StackRulesWindow(Window owner, IEnumerable<StackRule> rules, List<(string Id, string Label)> steps, Func<List<StackRule>, string> commit)
        {
            _steps = steps;
            _commit = commit;
            Title = "Quy tắc của workflow";
            Owner = owner;
            Width = 900;
            Height = 520;
            MinWidth = 700;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Style = (Style)Application.Current.Resources["AppWindow"];
            AutomationProperties.SetName(this, "Quy tắc của workflow");

            var root = new DockPanel { Margin = new Thickness(20) };
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = "Quy tắc: khi … thì …", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brush("Ink") });
            head.Children.Add(new TextBlock
            {
                Text = "Mỗi quy tắc chạy một lần cho mỗi bước trong một lần chạy. Tối đa " + StackRule.MaxRules + " quy tắc. Quy tắc chỉ dừng, ghi chú hoặc nhờ agent đọc log; không chạy lệnh mới.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted"), FontSize = 12, Margin = new Thickness(0, 4, 0, 12),
            });
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var add = Button("+ Thêm quy tắc", "SoftButton", "Thêm quy tắc", () => AddRow(null));
            var cancel = Button("Huỷ", "SoftButton", "Huỷ", () => DialogResult = false);
            var save = Button("Lưu", "PrimaryButton", "Lưu quy tắc", Save);
            buttons.Children.Add(add);
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            var foot = new StackPanel();
            foot.Children.Add(new TextBlock
            {
                Text = "Quy tắc \"Nhờ agent\" gửi phần cuối log của bước cho lệnh agent trong Cài đặt mỗi khi kích hoạt. Toolbox che giá trị secret của nhóm biến nhưng không che gì khác. Kết quả chỉ được ghi chú.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brush("Muted"), FontSize = 12,
            });
            _error.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            foot.Children.Add(_error);
            foot.Children.Add(buttons);
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);

            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list });
            Content = root;

            foreach (var rule in rules ?? new List<StackRule>())
                AddRow(rule);
        }

        /// <summary>Quy tắc đã nhập, theo thứ tự hàng.</summary>
        private List<StackRule> Collect()
        {
            var list = new List<StackRule>();
            foreach (var row in _rows)
            {
                var on = OnNames[Math.Max(0, row.On.SelectedIndex)];
                var rule = new StackRule
                {
                    Name = row.Name.Text.Trim(),
                    Step = (row.Step.SelectedItem as ComboBoxItem)?.Tag as string,
                    On = on,
                    Do = DoNames[Math.Max(0, row.Do.SelectedIndex)],
                };
                if (rule.Do == RuleDo.Run)
                    rule.Target = (row.Target.SelectedItem as ComboBoxItem)?.Tag as string;
                if (on == RuleOn.Log)
                    rule.Match = row.Param.Text.Trim();
                else if (on == RuleOn.Slow)
                    rule.AfterSec = int.TryParse(row.Param.Text.Trim(), out var seconds) ? seconds : 0;
                list.Add(rule);
            }
            return list;
        }

        private void Save()
        {
            var problem = _commit(Collect());
            if (problem != null)
            {
                _error.Text = problem;
                return;
            }
            DialogResult = true;
        }

        private void AddRow(StackRule rule)
        {
            var row = new RuleRow();
            var grid = new Grid { Margin = new Thickness(12) };
            foreach (var width in new[] { 120.0, 120, 140, 80, 140, 130, 44 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });

            row.Name = new TextBox { Text = rule?.Name ?? "", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Tên quy tắc" };
            AutomationProperties.SetName(row.Name, "Tên quy tắc");
            row.Step = new ComboBox { Margin = new Thickness(0, 0, 8, 0), ToolTip = "Bước theo dõi (chỉ bước có id)" };
            AutomationProperties.SetName(row.Step, "Bước theo dõi");
            row.Step.Items.Add(new ComboBoxItem { Content = "Mọi bước", Tag = null });
            foreach (var step in _steps)
                row.Step.Items.Add(new ComboBoxItem { Content = step.Label, Tag = step.Id });
            row.Step.SelectedIndex = Math.Max(0, row.Step.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => rule != null && string.Equals(i.Tag as string, rule.Step?.Trim(), StringComparison.OrdinalIgnoreCase)));
            row.On = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(row.On, "Khi");
            foreach (var text in OnTexts)
                row.On.Items.Add(text);
            row.On.SelectedIndex = Math.Max(0, Array.IndexOf(OnNames, rule?.On));
            row.Param = new TextBox { Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(row.Param, "Chuỗi cần tìm hoặc số giây");
            row.Param.Text = rule == null ? "" : rule.On == RuleOn.Log ? rule.Match ?? "" : rule.On == RuleOn.Slow ? rule.AfterSec.ToString() : "";
            row.Do = new ComboBox { Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(row.Do, "Thì");
            foreach (var text in DoTexts)
                row.Do.Items.Add(text);
            row.Do.SelectedIndex = Math.Max(0, Array.IndexOf(DoNames, rule?.Do));
            row.Target = new ComboBox { Margin = new Thickness(0, 0, 8, 0), ToolTip = "Bước cần chạy" };
            AutomationProperties.SetName(row.Target, "Bước cần chạy");
            foreach (var step in _steps)
                row.Target.Items.Add(new ComboBoxItem { Content = step.Label, Tag = step.Id });
            row.Target.SelectedIndex = Math.Max(0, row.Target.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => rule != null && string.Equals(i.Tag as string, rule.Target?.Trim(), StringComparison.OrdinalIgnoreCase)));
            var remove = new Button { Content = "✕", Style = (Style)Application.Current.Resources["SoftButton"], ToolTip = "Xoá quy tắc", MinWidth = 32 };
            AutomationProperties.SetName(remove, "Xoá quy tắc");

            void SyncParam()
            {
                var on = OnNames[Math.Max(0, row.On.SelectedIndex)];
                row.Param.IsEnabled = on == RuleOn.Log || on == RuleOn.Slow;
                row.Target.IsEnabled = DoNames[Math.Max(0, row.Do.SelectedIndex)] == RuleDo.Run;
                row.Param.ToolTip = on == RuleOn.Log ? "Chuỗi cần thấy trong một dòng log (không phân biệt hoa thường)" : on == RuleOn.Slow ? "Số giây (1–86400)" : "Không cần";
            }
            row.On.SelectionChanged += (s, e) => SyncParam();
            row.Do.SelectionChanged += (s, e) => SyncParam();
            SyncParam();

            var cells = new UIElement[] { row.Name, row.Step, row.On, row.Param, row.Do, row.Target, remove };
            for (var i = 0; i < cells.Length; i++)
            {
                Grid.SetColumn(cells[i], i);
                grid.Children.Add(cells[i]);
            }
            row.Box = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8), Child = grid };
            row.Box.SetResourceReference(Border.BorderBrushProperty, "Line");
            row.Box.SetResourceReference(Border.BackgroundProperty, "Card");
            remove.Click += (s, e) =>
            {
                _rows.Remove(row);
                _list.Children.Remove(row.Box);
            };
            _rows.Add(row);
            _list.Children.Add(row.Box);
        }

        private static System.Windows.Media.Brush Brush(string key) => (System.Windows.Media.Brush)Application.Current.Resources[key];

        private static Button Button(string text, string style, string automation, Action click)
        {
            var button = new Button { Content = text, MinWidth = 88, Style = (Style)Application.Current.Resources[style], Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(button, automation);
            button.Click += (s, e) => click();
            return button;
        }
    }
}
