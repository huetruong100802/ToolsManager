using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>Danh sách các lần chạy nền của một workflow (ADR-012 D3): xem lại kết quả một lần, hoặc dừng lần đang chạy.</summary>
    public sealed class StackRunsWindow : Window
    {
        private readonly Func<List<DetachedStatus>> _list;
        private readonly Action<DetachedStatus> _show;
        private readonly Action<string> _stop;
        private readonly ListBox _box = new ListBox { Margin = new Thickness(0, 8, 0, 8) };
        private List<DetachedStatus> _items = new List<DetachedStatus>();
        private readonly Button _showButton, _stopButton;
        private readonly CheckBox _resumeBox = new CheckBox { Margin = new Thickness(0, 0, 0, 10) };
        private bool _settingResume;

        public StackRunsWindow(Window owner, Func<List<DetachedStatus>> list, Action<DetachedStatus> show, Action<string> stop,
            Func<bool> getResume = null, Func<bool, bool> setResume = null)
        {
            _list = list;
            _show = show;
            _stop = stop;
            Title = "Các lần chạy nền";
            Owner = owner;
            Width = 720;
            Height = 440;
            MinWidth = 520;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Style = (Style)Application.Current.Resources["AppWindow"];
            AutomationProperties.SetName(this, "Các lần chạy nền");
            AutomationProperties.SetName(_box, "Danh sách lần chạy nền");

            var root = new DockPanel { Margin = new Thickness(20) };
            var head = new TextBlock
            {
                Text = "Lần chạy nền của workflow (mới nhất trước). Trạng thái cũ hơn 7 ngày tự bị dọn.", TextWrapping = TextWrapping.Wrap, FontSize = 12,
                Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Muted"],
            };
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _stopButton = Add(buttons, "Dừng lần này", "DangerButton", "Dừng lần chạy nền đã chọn", StopSelected);
            _showButton = Add(buttons, "Xem kết quả", "PrimaryButton", "Xem kết quả lần chạy nền đã chọn", ShowSelected);
            Add(buttons, "Đóng", "SoftButton", "Đóng", () => Close());
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            if (getResume != null && setResume != null)
            {
                _resumeBox.Content = new TextBlock
                {
                    Text = "Chạy lại lần chạy nền bị ngắt khi tôi đăng nhập Windows (sau khởi động lại hoặc đăng xuất)", TextWrapping = TextWrapping.Wrap,
                };
                _resumeBox.ToolTip = "Đăng ký một mục khởi động của riêng bạn (HKCU\\...\\Run, không cần quyền quản trị). Mặc định tắt; bật cho từng workflow.";
                AutomationProperties.SetName(_resumeBox, "Chạy lại sau khi đăng nhập Windows");
                _settingResume = true;
                _resumeBox.IsChecked = getResume();
                _settingResume = false;
                _resumeBox.Click += (s, e) =>
                {
                    if (_settingResume)
                        return;
                    var want = _resumeBox.IsChecked == true;
                    if (want && !Dialogs.Confirm(this, "Bật chạy lại sau khi đăng nhập?\n\nMỗi lần bạn đăng nhập Windows, Toolbox sẽ chạy lại workflow này nếu lần chạy nền của nó bị ngắt giữa chừng "
                        + "(máy khởi động lại hoặc đăng xuất). Workflow chạy lại từ đầu, bằng lệnh và tài khoản của bạn, như khi bạn bấm Chạy nền.\n\n"
                        + "Toolbox thêm một mục khởi động của riêng bạn (HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run); tắt công tắc này thì mục đó được gỡ khi không còn workflow nào bật."))
                    {
                        _resumeBox.IsChecked = false;
                        return;
                    }
                    if (!setResume(want))
                    {
                        _settingResume = true;
                        _resumeBox.IsChecked = !want;
                        _settingResume = false;
                        Dialogs.Error(this, "Không lưu được (workflow có thể đã đổi hoặc bị xoá ở nơi khác).");
                    }
                };
                DockPanel.SetDock(_resumeBox, Dock.Bottom);
                root.Children.Add(_resumeBox);
            }
            root.Children.Add(_box);
            Content = root;
            _box.SelectionChanged += (s, e) => Sync();
            Reload();
        }

        private static Button Add(Panel parent, string text, string style, string automation, Action click)
        {
            var button = new Button { Content = text, MinWidth = 100, Style = (Style)Application.Current.Resources[style], Margin = new Thickness(8, 0, 0, 0) };
            AutomationProperties.SetName(button, automation);
            button.Click += (s, e) => click();
            parent.Children.Add(button);
            return button;
        }

        private static string Describe(DetachedStatus s)
        {
            var started = DetachedRuns.ParseTime(s.StartedAt)?.ToLocalTime().ToString("dd/MM HH:mm:ss") ?? "?";
            var done = (s.Steps ?? new List<DetachedStep>()).Count(x => x.Status == "done");
            var total = (s.Steps ?? new List<DetachedStep>()).Count;
            var alive = !s.Finished || s.TasksRunning > 0 ? DetachedRuns.IsAlive(s) : false;
            var state = alive ? "đang chạy" : s.State == "succeeded" ? "xong" : s.State == "cancelled" ? "đã dừng" : s.State == "failed" ? "lỗi" : "dừng đột ngột";
            return $"{started}  ·  {state}  ·  {done}/{total} bước xong" + (string.IsNullOrWhiteSpace(s.Message) ? "" : "  ·  " + s.Message.Trim());
        }

        private void Reload()
        {
            _items = _list();
            _box.Items.Clear();
            foreach (var item in _items)
                _box.Items.Add(new ListBoxItem { Content = Describe(item), ToolTip = Describe(item) });
            if (_items.Count == 0)
                _box.Items.Add(new ListBoxItem { Content = "Chưa có lần chạy nền nào.", IsEnabled = false });
            else
                _box.SelectedIndex = 0;
            Sync();
        }

        private DetachedStatus Selected => _box.SelectedIndex >= 0 && _box.SelectedIndex < _items.Count ? _items[_box.SelectedIndex] : null;

        private void Sync()
        {
            var s = Selected;
            _showButton.IsEnabled = s != null;
            _stopButton.IsEnabled = s != null && (!s.Finished || s.TasksRunning > 0) && DetachedRuns.IsAlive(s);
        }

        private void ShowSelected()
        {
            var s = Selected;
            if (s == null)
                return;
            _show(s);
            Close();
        }

        private void StopSelected()
        {
            var s = Selected;
            if (s == null)
                return;
            _stop(s.RunId);
            System.Threading.Thread.Sleep(600);
            Reload();
        }
    }
}
