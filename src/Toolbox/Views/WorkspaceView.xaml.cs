using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Toolbox.Core;
using Toolbox.Core.Agents;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>Thân trang workspace: tab theo tool, lệnh với biến thể và tham số, profile, lệnh riêng.</summary>
    public partial class WorkspaceView : UserControl
    {
        private TaskHost _tasks;
        private Func<bool> _save;
        private Workspace _workspace;
        private readonly List<TabRow> _tabs = new List<TabRow>();
        private List<TabRow> _topTabs = new List<TabRow>();
        private readonly HashSet<string> _newIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private TabRow _tab;

        // Giữ form đã điền khi chuyển qua lại giữa các trang: workspaceId → "kind|action" → dòng.
        private readonly Dictionary<string, Dictionary<string, ActionRow>> _actionCache =
            new Dictionary<string, Dictionary<string, ActionRow>>(StringComparer.OrdinalIgnoreCase);

        // Tab đang chọn của từng workspace (kind, hoặc "" là Lệnh riêng).
        private readonly Dictionary<string, string> _selectedTab = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private List<ActionRow> _actions = new List<ActionRow>();
        private List<ProfileRow> _profiles = new List<ProfileRow>();
        private List<CustomRow> _customs = new List<CustomRow>();
        private List<StackRow> _stacks = new List<StackRow>();

        // Lần chạy gần nhất của từng workflow ("workspaceId|stackId"), giữ khi chuyển trang để còn thấy kết quả.
        private readonly Dictionary<string, StackRun> _runs = new Dictionary<string, StackRun>(StringComparer.OrdinalIgnoreCase);
        private StackRunner _runner;

        public WorkspaceView()
        {
            InitializeComponent();
            PackPage.ImportRequested += ImportPackIntoWorkspace;
        }

        /// <summary>Lệnh khớp ô tìm: tên, id, hoặc tên cách chạy (không phân biệt hoa thường và dấu).</summary>
        private static bool MatchesAction(ActionRow row, string query)
        {
            if (query.Length == 0)
                return true;
            var haystack = row.Title + " " + row.Action.Id + " " + string.Join(" ", row.Variants.Select(v => v.Label)) + " " + row.Preview;
            return Core.Text.Fold(haystack).Contains(query);
        }

        private Window Host => Window.GetWindow(this);

        /// <param name="tasks">Tác vụ ngầm dùng chung.</param>
        /// <param name="save">Ghi workspace xuống đĩa; false nếu lỗi (người dùng đã được báo).</param>
        public void Initialize(TaskHost tasks, Func<bool> save)
        {
            _tasks = tasks;
            _save = save;
            _runner = new StackRunner(tasks);
            ReadyPanel.FixRequested += OnReadinessFix;
            // Thời gian đã chờ của bước đang chạy tăng theo giây: chỉ chạy khi có workflow đang chạy.
            var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += (s, e) =>
            {
                if (IsVisible && _stacks.Any(r => r.Run?.IsActive == true))
                    foreach (var stack in _stacks)
                        stack.Update(RunOf(stack.Stack.Id));
            };
            clock.Start();
        }

        /// <summary>Hiện workspace này. Gọi lại cho cùng workspace thì giữ tab và form đã điền.</summary>
        public void Load(Workspace workspace)
        {
            _workspace = workspace;
            Rebuild();
        }

        /// <summary>Workspace bị gỡ: bỏ form đã nhớ.</summary>
        public void Forget(string workspaceId)
        {
            _actionCache.Remove(workspaceId);
            _selectedTab.Remove(workspaceId);
            foreach (var key in _runs.Keys.Where(k => k.StartsWith(workspaceId + "|", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _runs[key].Stop();
                _runs.Remove(key);
            }
            if (_workspace != null && string.Equals(_workspace.Id, workspaceId, StringComparison.OrdinalIgnoreCase))
                _workspace = null;
        }

        /// <summary>Cập nhật trạng thái đang chạy / chạy được của mọi dòng (tác vụ đổi, hoặc quay lại cửa sổ).</summary>
        public void Refresh()
        {
            if (_workspace == null || _tasks == null)
                return;
            var running = _tasks.Running().Where(t => IsMine(t.Spec.Key)).ToList();
            var canRun = _workspace.PathExists;
            foreach (var row in _actions.Cast<RunRow>().Concat(_profiles).Concat(_customs).ToList())
            {
                row.UpdateRunning(running);
                if (!(row is ProfileRow p) || p.Problem == null)
                    row.CanRun = canRun;
            }
            // Cổng trống/bận thay đổi theo tác vụ đang chạy.
            foreach (var action in _actions)
                if (!action.IsRunning)
                    action.Revalidate();
            foreach (var stack in _stacks)
                stack.Update(RunOf(stack.Stack.Id));
        }

        private bool IsMine(string key) =>
            string.Equals(TaskKey.Split(key)[0], _workspace.Id, StringComparison.OrdinalIgnoreCase);

        // ---- Dựng giao diện ----

        private void Rebuild()
        {
            var ws = _workspace;
            _tabs.Clear();
            _tabs.Add(TabRow.Run());
            _tabs.Add(TabRow.Stacks());
            _tabs.Add(new TabRow("Chia sẻ", null, PackTab.TabId));
            _tabs.Add(new TabRow("Biến", null, VariablesPage.TabId));

            _selectedTab.TryGetValue(ws.Id, out var remembered);
            var pick = _tabs.FirstOrDefault(t => string.Equals(t.Id, remembered ?? "\u0001", StringComparison.OrdinalIgnoreCase))
                       ?? _tabs[0];
            _topTabs = _tabs;
            TabStrip.ItemsSource = null;
            TabStrip.ItemsSource = _topTabs;
            Select(pick);
        }

        private void Select(TabRow tab)
        {
            _tab = tab;
            foreach (var t in _tabs)
                t.IsSelected = ReferenceEquals(t, tab);
            _selectedTab[_workspace.Id] = tab.Id;

            var isPack = string.Equals(tab.Id, PackTab.TabId, StringComparison.Ordinal);
            var isVars = string.Equals(tab.Id, VariablesPage.TabId, StringComparison.Ordinal);
            PackPage.Visibility = isPack ? Visibility.Visible : Visibility.Collapsed;
            VarsPage.Visibility = isVars ? Visibility.Visible : Visibility.Collapsed;
            RunPage.Visibility = tab.IsRun ? Visibility.Visible : Visibility.Collapsed;
            StackPage.Visibility = tab.IsStacks ? Visibility.Visible : Visibility.Collapsed;
            _stacks = new List<StackRow>();
            if (isPack)
                PackPage.Load(_workspace, LoadLibraryStore);
            else if (isVars)
                VarsPage.Load(_workspace, Mutate);
            else if (tab.IsRun)
                BuildRun();
            else
                BuildStacks();
            Refresh();
        }

        /// <summary>Dòng lệnh của một tool đã gắn. Dùng lại dòng cũ (giữ form đã điền) khi action không đổi.</summary>
        private List<ActionRow> ActionsOf(ToolBinding binding, ToolDef tool)
        {
            var ws = _workspace;
            var cwd = ToolDir(binding);
            if (!_actionCache.TryGetValue(ws.Id, out var cache))
                _actionCache[ws.Id] = cache = new Dictionary<string, ActionRow>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<ActionRow>();
            foreach (var action in ToolCatalog.ActionsFor(ws, binding))
            {
                var key = binding.ToolId + "|" + action.Id;
                // Dòng cũ chỉ dùng lại khi action cùng thư mục chạy (npm đổi script thì tạo lại).
                if (!cache.TryGetValue(key, out var row) || !ReferenceEquals(row.Binding, binding) || row.Action.Variants.Count != action.Variants.Count)
                    cache[key] = row = new ActionRow(tool, binding, action, () => _tasks.UsedPorts(), cwd);
                else
                    row.RefreshSuggestions();
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>Chú dưới tên tool: tool không còn, thư mục chạy không có, hoặc chưa đọc được lệnh nào; null nếu ổn.</summary>
        private string ToolNote(ToolBinding binding, ToolDef tool, int actionCount)
        {
            if (tool == null)
                return $"Tool \"{binding.ToolId}\" không còn trong thư viện. Mở menu ⋯ rồi chọn \"Gỡ tool khỏi workspace\" để dọn.";
            var cwd = ToolDir(binding);
            if (!Directory.Exists(cwd))
                return "Không tìm thấy thư mục chạy: " + cwd;
            // Dòng chạy lệnh gốc luôn có; chỉ báo "chưa có lệnh" khi ngoài nó không còn gì.
            if (actionCount <= 1)
                return tool.ActionsFrom != null
                    ? "Không đọc được lệnh nào từ " + tool.ActionsFrom.Source.File + " tại thư mục chạy. Mở menu ⋯ → \"Lệnh…\" để quét hoặc nhập tay."
                    : "Tool chưa có lệnh nào ngoài lệnh gốc. Mở menu ⋯ → \"Lệnh…\" để quét từ trợ giúp hoặc nhập tay.";
            return null;
        }

        /// <summary>Thư mục chạy thật của một tool đã gắn (ghi đè theo workspace, thư mục đăng ký của tool, hoặc gốc workspace).</summary>
        private string ToolDir(ToolBinding binding) =>
            CommandBuilder.ToolCwd(_workspace, binding, ToolCatalog.FindEntry(binding.ToolId));

        /// <summary>Tên nhóm việc trên tab Chạy, theo thứ tự <see cref="CommandCategory.All"/>.</summary>
        private static readonly Dictionary<string, string> CategoryTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [CommandCategory.Run] = "Chạy",
            [CommandCategory.Test] = "Kiểm thử",
            [CommandCategory.Build] = "Build",
            [CommandCategory.Migrate] = "Dữ liệu",
            [CommandCategory.Device] = "Thiết bị",
            [CommandCategory.Script] = "Script",
            [CommandCategory.Other] = "Khác",
        };

        /// <summary>Cách nhóm lệnh trên tab Chạy, nhớ trong phiên: theo việc (mặc định) hoặc theo tool như trước.</summary>
        private static bool _groupByTool;

        /// <summary>Chỉ hiện lệnh chưa chạy được trên máy này.</summary>
        private bool _blockedOnly;

        /// <summary>
        /// Tab Chạy: workflow, rồi lệnh đã ghim, rồi mọi lệnh nhóm theo việc (chạy, kiểm thử, build...) hoặc theo tool. Mỗi dòng mang
        /// trạng thái sẵn sàng của <see cref="CommandMap"/> (cùng mã lý do agent thấy qua overview) và nút sửa khớp với khung Chưa sẵn sàng.
        /// </summary>
        private void BuildRun()
        {
            var ws = _workspace;
            var query = Core.Text.Fold((RunSearch.Text ?? "").Trim());
            var items = new List<object>();

            _stacks = ws.Stacks.Select(s => new StackRow(ws, s) { IsNew = _newIds.Contains(s.Id) }).ToList();
            RunStackList.ItemsSource = null;
            RunStackList.ItemsSource = _stacks;
            NoRunStacks.Visibility = _stacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var (issues, map, library) = ReadinessData(ws);

            _profiles = ws.Profiles
                .Where(p => query.Length == 0 || Core.Text.Fold(p.Label ?? "").Contains(query))
                .Select(p => new ProfileRow(ws, p) { IsNew = _newIds.Contains(p.Id) })
                .ToList();
            foreach (var row in _profiles)
                ApplyReadiness(row, map, CommandMap.ProfilePrefix + ":" + row.Profile.Id, issues, quiet: row.Problem != null);

            _actions = new List<ActionRow>();
            var toolGroups = new List<(ToolBinding Binding, ToolDef Tool, List<ActionRow> Rows)>();
            foreach (var binding in ws.Bindings)
            {
                var tool = ToolCatalog.Find(binding.ToolId);
                var rows = tool == null ? new List<ActionRow>() : ActionsOf(binding, tool);
                foreach (var row in rows)
                {
                    if (string.IsNullOrEmpty(row.Action.Id))
                        RootReadiness(ws, row, library, issues);
                    else
                        ApplyReadiness(row, map, CommandMap.ActionPrefix + ":" + binding.ToolId + ":" + row.Action.Id, issues);
                }
                _actions.AddRange(rows);
                toolGroups.Add((binding, tool, rows));
            }

            _customs = ws.Customs
                .Where(c => query.Length == 0 || Core.Text.Fold((c.Label ?? "") + " " + (c.CommandLine ?? "")).Contains(query))
                .Select(c => new CustomRow(c))
                .ToList();
            foreach (var row in _customs)
                ApplyReadiness(row, map, CommandMap.CustomPrefix + ":" + row.Command.Id, issues);

            bool Shown(RunRow row) => !_blockedOnly || row.IsBlocked;

            var pinned = _profiles.Where(Shown).ToList();
            if (pinned.Count > 0)
            {
                items.Add(new GroupRow("Lệnh đã ghim"));
                items.AddRange(pinned);
            }

            if (_groupByTool)
            {
                // Như trước: mỗi tool đã gắn một nhóm có menu ⋯; khi đang tìm thì nhóm không khớp ẩn đi.
                foreach (var (binding, tool, rows) in toolGroups)
                {
                    var shown = rows.Where(r => MatchesAction(r, query) && Shown(r)).ToList();
                    if ((query.Length > 0 || _blockedOnly) && shown.Count == 0)
                        continue;
                    items.Add(new GroupRow(tool?.Name ?? binding.ToolId, binding, query.Length == 0 && !_blockedOnly ? ToolNote(binding, tool, rows.Count) : null));
                    items.AddRange(shown);
                }
                var customs = _customs.Where(Shown).ToList();
                if (customs.Count > 0)
                {
                    items.Add(new GroupRow(QuickCommands.CustomGroup));
                    items.AddRange(customs);
                }
            }
            else
            {
                // Theo việc: lệnh của mọi tool và lệnh riêng trộn chung, nguồn đọc được ở dòng lệnh bên dưới tên.
                var all = toolGroups.SelectMany(g => g.Rows.Where(r => MatchesAction(r, query))).Cast<RunRow>()
                    .Concat(_customs)
                    .Where(Shown)
                    .ToList();
                foreach (var category in CommandCategory.All)
                {
                    var rows = all.Where(r => string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (rows.Count == 0)
                        continue;
                    items.Add(new GroupRow(CategoryTitles[category], count: rows.Count));
                    items.AddRange(rows);
                }
                // Tool cần xem lại (chưa đọc được lệnh, thư mục chạy mất…) giữ tiêu đề có menu ⋯ ở cuối, để vẫn sửa được từ đây.
                if (query.Length == 0 && !_blockedOnly)
                    foreach (var (binding, tool, rows) in toolGroups)
                    {
                        var note = ToolNote(binding, tool, rows.Count);
                        if (note != null)
                            items.Add(new GroupRow(tool?.Name ?? binding.ToolId, binding, note));
                    }
            }

            RunList.ItemsSource = null;
            RunList.ItemsSource = items;

            var blocked = _actions.Cast<RunRow>().Concat(_profiles).Concat(_customs).Count(r => r.IsBlocked);
            BlockedOnlyToggle.Visibility = blocked > 0 || _blockedOnly ? Visibility.Visible : Visibility.Collapsed;
            BlockedOnlyToggle.IsChecked = _blockedOnly;
            BlockedOnlyToggle.Content = $"Chỉ lệnh chưa chạy được ({blocked})";
            GroupByWork.IsChecked = !_groupByTool;
            GroupByTool.IsChecked = _groupByTool;

            var anything = ws.Bindings.Count > 0 || ws.Customs.Count > 0 || ws.Profiles.Count > 0;
            NoRunItems.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoRunItems.Text = !anything
                ? "Workspace chưa có lệnh nào. Mở \"Tool của workspace…\" để thêm tool hoặc lệnh riêng."
                : _blockedOnly && query.Length == 0
                    ? "Mọi lệnh đều chạy được trên máy này."
                    : $"Không có lệnh nào khớp \"{RunSearch.Text}\".";
            ReadyPanel.Show(issues);
            AskSetupButton.Visibility = ws.Profiles.Count == 0 && ws.Stacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
        }

        /// <summary>Việc cần làm của workspace và bản đồ lệnh (theo id), đọc một lần cho cả tab. Lỗi đọc thư viện thì coi như không biết gì.</summary>
        private (List<ReadinessIssue> Issues, Dictionary<string, MapCommand> Map, ToolStore Library) ReadinessData(Workspace ws)
        {
            try
            {
                var library = ToolStore.Peek(ToolStore.DefaultPath);
                var exists = MemoOnPath();
                var issues = Readiness.Check(ws, library, exists);
                var map = new Dictionary<string, MapCommand>(StringComparer.OrdinalIgnoreCase);
                foreach (var command in CommandMap.ForWorkspace(ws, library, exists))
                    if (!map.ContainsKey(command.Id))
                        map[command.Id] = command;
                return (issues, map, library);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return (null, new Dictionary<string, MapCommand>(StringComparer.OrdinalIgnoreCase), null);
            }
        }

        /// <summary>Mỗi tên chương trình chỉ tra PATH một lần cho cả lần dựng tab.</summary>
        private static Func<string, bool> MemoOnPath()
        {
            var cache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            return name =>
            {
                if (name == null)
                    return Readiness.OnPath(null);
                if (!cache.TryGetValue(name, out var found))
                    cache[name] = found = Readiness.OnPath(name);
                return found;
            };
        }

        /// <summary>Gán nhóm việc và trạng thái sẵn sàng của một dòng theo mục cùng id trong bản đồ lệnh.</summary>
        private static void ApplyReadiness(RunRow row, Dictionary<string, MapCommand> map, string id, List<ReadinessIssue> issues, bool quiet = false)
        {
            if (!map.TryGetValue(id, out var command))
            {
                row.SetReadiness(null, null, null, null);
                return;
            }
            row.Category = command.Category ?? CommandCategory.Other;
            var fix = ReadinessText.FixFor(command.Reason, issues);
            row.SetReadiness(command.Reason, quiet ? null : ReadinessText.Describe(command.Reason), fix, ReadinessText.FixLabel(command.Reason, fix));
        }

        /// <summary>Lệnh gốc của tool (không có trong bản đồ lệnh): kiểm như mọi lệnh của tool, xếp vào nhóm Khác.</summary>
        private void RootReadiness(Workspace ws, ActionRow row, ToolStore library, List<ReadinessIssue> issues)
        {
            row.Category = CommandCategory.Other;
            if (library == null)
            {
                row.SetReadiness(null, null, null, null);
                return;
            }
            var entry = StackResolver.FindTool(row.Binding.ToolId, library);
            var reason = Readiness.ForCommand(ws, entry, row.Binding.ToolId, ToolDir(row.Binding), row.Action.Default?.Template).Reason;
            var fix = ReadinessText.FixFor(reason, issues);
            row.SetReadiness(reason, ReadinessText.Describe(reason), fix, ReadinessText.FixLabel(reason, fix));
        }

        private void OnGroupMode(object sender, RoutedEventArgs e)
        {
            var byTool = ReferenceEquals(sender, GroupByTool);
            if (_groupByTool == byTool || _workspace == null)
                return;
            _groupByTool = byTool;
            BuildRun();
        }

        private void OnBlockedOnly(object sender, RoutedEventArgs e)
        {
            _blockedOnly = BlockedOnlyToggle.IsChecked == true;
            if (_workspace != null)
                BuildRun();
        }

        /// <summary>Nút sửa trên dòng lệnh bị chặn: làm đúng việc của nút cùng lý do trong khung Chưa sẵn sàng.</summary>
        private void OnRowFix(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RunRow row && row.FixIssue != null)
                OnReadinessFix(row.FixIssue);
        }

        private void OnRunSearch(object sender, EventArgs e)
        {
            if (_workspace != null && _tab != null && _tab.IsRun)
                BuildRun();
        }

        /// <summary>Lệnh đã ghim thay đổi: dựng lại danh sách lệnh (ghim nằm cùng danh sách).</summary>
        private void BuildProfiles(string kind) => BuildRun();

        private void BuildCustoms() => BuildRun();

        private void BuildStacks()
        {
            if (_tab != null && _tab.IsRun)
            {
                BuildRun();
                return;
            }
            _actions = new List<ActionRow>();
            _profiles = new List<ProfileRow>();
            _customs = new List<CustomRow>();
            _stacks = _workspace.Stacks.Select(s => new StackRow(_workspace, s) { IsNew = _newIds.Contains(s.Id) }).ToList();
            StackList.ItemsSource = null;
            StackList.ItemsSource = _stacks;
            NoStacks.Visibility = _stacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AttachBackgroundRuns();
        }

        // ---- Tab / tool ----

        private void OnTabClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is TabRow tab)
                SelectTop(tab);
        }

        /// <summary>Chọn một trong bốn tab cố định. Tab Tool mở lại tool đã xem lần trước (hoặc tool đầu tiên).</summary>
        /// <summary>Chọn một trong ba tab cố định: Chạy, Workflow, Chia sẻ.</summary>
        private void SelectTop(TabRow top)
        {
            if (_workspace == null)
                return;
            // Rời tab Biến khi còn nháp chưa lưu: hỏi trước. Ở lại thì dựng lại thanh tab để nút chọn không lệch.
            var leavingVars = _tab != null && string.Equals(_tab.Id, VariablesPage.TabId, StringComparison.Ordinal)
                              && !string.Equals(top.Id, VariablesPage.TabId, StringComparison.Ordinal);
            if (leavingVars && !VarsPage.ConfirmLeave())
            {
                TabStrip.ItemsSource = null;
                TabStrip.ItemsSource = _topTabs;
                return;
            }
            Select(_tabs.FirstOrDefault(t => string.Equals(t.Id, top.Id, StringComparison.Ordinal)) ?? _tabs[0]);
        }

        /// <summary>Cấu hình worktree (file local, lệnh cài đặt) và chuẩn bị một worktree. Cùng dữ liệu với MCP prepare_worktree.</summary>
        private void OnWorktreeSetup(object sender, RoutedEventArgs e)
        {
            var workspace = _workspace;
            if (workspace == null)
                return;

            var dialog = new WorktreeSetupWindow(workspace, (path, command) =>
            {
                var full = Path.GetFullPath(path);
                Start(new TaskSpec
                {
                    WorkspaceId = workspace.Id,
                    Label = "Cài đặt worktree",
                    CommandLine = command,
                    Cwd = full,
                    Key = string.Join("|", workspace.Id, "worktree", "install", full, ""),
                });
            }) { Owner = Host };
            if (dialog.ShowDialog() != true)
                return;

            Mutate(() =>
            {
                workspace.Worktree.Files = dialog.Files;
                workspace.Worktree.Command = dialog.Command;
            });
        }

        private void OnAddTool(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var library = LoadLibraryStore();
            if (library == null)
                return;
            var dialog = new AddToolWindow(_workspace, library) { Owner = Host };
            if (dialog.ShowDialog() != true || dialog.Picks.Count == 0)
                return;

            // Tool chưa có trong thư viện (gợi ý từ thư mục hoặc đăng ký mới) vào thư viện trước, rồi mới gắn vào workspace.
            var bindings = new List<ToolBinding>();
            try
            {
                foreach (var pick in dialog.Picks)
                {
                    var entry = pick.IsNew ? library.Add(pick.Entry) : pick.Entry;
                    bindings.Add(new ToolBinding { ToolId = entry.Id, Cwd = pick.Cwd });
                }
                if (dialog.Picks.Any(p => p.IsNew))
                    library.Save();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(Host, "Không đăng ký được tool vào thư viện: " + ex.Message);
                return;
            }

            if (!Mutate(() =>
            {
                foreach (var binding in bindings.Where(b => _workspace.Binding(b.ToolId) == null))
                    _workspace.Bindings.Add(binding);
            }))
                return;
            _selectedTab[_workspace.Id] = TabRow.RunId;
            Rebuild();
        }

        /// <summary>Gắn tool có sẵn trong thư viện vào workspace này. Tool vẫn nằm trong thư viện, không copy.</summary>
        /// <summary>Trang một tool thư viện: đường dẫn, tham số riêng của workspace, nút chạy và gỡ.</summary>
        /// <summary>
        /// Nhận gói vào workspace này: tool vào thư viện (theo lựa chọn ở hộp thoại), còn profile, workflow, lệnh riêng
        /// vào workspace. Lưu thư viện trước, rồi workspace; lỗi thì báo, không ghi đè thầm.
        /// </summary>
        private void ImportPackIntoWorkspace()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Chọn gói cần nhập vào workspace",
                Filter = "Gói Toolbox (*.toolbox;*.zip)|*.toolbox;*.zip",
            };
            if (dialog.ShowDialog(Host) != true)
                return;

            PackManifest manifest;
            try
            {
                manifest = Packer.ReadManifest(dialog.FileName);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(Host, "Không mở được gói: " + ex.Message);
                return;
            }

            var library = LoadLibraryStore();
            if (library == null)
                return;
            var choices = new ImportWindow(manifest, library) { Owner = Host };
            if (choices.ShowDialog() != true)
                return;

            WorkspaceImportResult result;
            try
            {
                result = PackageImporter.ImportIntoWorkspace(library, _workspace, dialog.FileName, choices.Destination, choices.Choices);
                library.Save();
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                Dialogs.Error(Host, "Không nhập được gói: " + ex.Message);
                return;
            }
            if (!_save())
                return;

            PackPage.Load(_workspace, LoadLibraryStore);
            Refresh();
            SelectTop(_topTabs[0]);
            var summary = $"Đã nhập {result.Tools.Count} tool, {result.ProfilesAdded} lệnh đã ghim, {result.StacksAdded} workflow, {result.CustomsAdded} lệnh riêng.";
            if (result.Warnings.Count > 0)
                summary += "\n\nCảnh báo:\n" + string.Join("\n", result.Warnings);
            if (result.Warnings.Count == 0)
                Dialogs.Success(summary, seconds: 8);
            else
                MessageBox.Show(Host, summary, "Toolbox", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private ToolStore LoadLibraryStore()
        {
            try
            {
                return ToolStore.Load(ToolStore.DefaultPath);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(Host, "Không đọc được thư viện: " + ex.Message);
                return null;
            }
        }

        /// <summary>Cửa sổ chính mở một sheet bên phải (thay cho hộp thoại modal); <c>done</c> chạy khi sheet xong.</summary>
        public event Action<SheetBase, Action<bool>> SheetRequested;

        /// <summary>Người dùng bấm "Nhờ agent…" mà chưa có agent nào: mở cửa sổ Kết nối agent.</summary>
        public event Action<string> ConnectAgentRequested;

        private void AskAgent(string prompt) => AgentAsk.Send(prompt, () => ConnectAgentRequested?.Invoke(_workspace?.ResolvedPath));

        private void OnConnectAgent(object sender, RoutedEventArgs e) => ConnectAgentRequested?.Invoke(_workspace?.ResolvedPath);

        private void OnAskSetup(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var detected = _workspace.Bindings.Select(b => ToolCatalog.Find(b.ToolId)?.Name ?? b.ToolId).ToList();
            var sheet = new AiSetupSheet(_workspace, detected);
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null || sheet.Approved.Count == 0)
                    return;
                var added = 0;
                if (!Mutate(() => added = SetupProposals.Apply(_workspace, sheet.Approved)))
                    return;
                BuildCustoms();
                BuildRun();
                Refresh();
                Toasts.Show("Đã thêm " + added + " lệnh vào tab Chạy.", ToastKind.Success);
            });
        }

        private void OnAskWorkflow(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var prompt = new PromptWindow("Nhờ agent dựng workflow", "Bạn muốn workflow làm gì?", "", "Ví dụ: bật API, chờ cổng 5000 mở, rồi bật web. Có thể để trống để agent hỏi lại.") { Owner = Host };
            if (prompt.ShowDialog() != true)
                return;
            AskAgent(AgentPrompts.BuildWorkflow(_workspace, prompt.Value));
        }

        private void OpenSheet(SheetBase sheet, Action<bool> done)
        {
            if (SheetRequested == null)
                throw new InvalidOperationException("Chưa có nơi hiện sheet.");
            SheetRequested(sheet, done);
        }

        /// <summary>Mở bảng lệnh của tool (cờ đọc từ trợ giúp, cờ cổng, mục nhập tay). Đóng cửa sổ thì vẽ lại tab.</summary>
        private void OnCapabilities(object sender, RoutedEventArgs e)
        {
            var binding = BindingOf(sender);
            var tool = binding == null ? null : ToolCatalog.Find(binding.ToolId);
            if (binding == null || tool == null)
                return;
            var kind = binding.ToolId;
            var sheet = new CommandsSheet(tool, _workspace.ResolveCwd(binding.Cwd), () => ClearActionCache(kind),
                ask: () => AskAgent(AgentPrompts.ReadToolCommands(_workspace, tool.Name, tool.Command, FailureHints.RelativeCwd(_workspace.ResolvedPath, _workspace.ResolveCwd(binding.Cwd)))));
            OpenSheet(sheet, ok =>
            {
                ClearActionCache(kind);
                if (_workspace != null)
                    BuildRun();
            });
        }

        private void ClearActionCache(string kind)
        {
            if (_actionCache.TryGetValue(_workspace.Id, out var cache))
                foreach (var key in cache.Keys.Where(k => k.StartsWith(kind + "|", StringComparison.OrdinalIgnoreCase)).ToList())
                    cache.Remove(key);
        }

        private void OnEditTool(object sender, RoutedEventArgs e)
        {
            var binding = BindingOf(sender);
            if (binding == null)
                return;
            var sheet = new ToolBindingSheet(_workspace, binding, ToolCatalog.FindEntry(binding.ToolId));
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null)
                    return;
                var oldCwd = binding.Cwd;
                var oldArgs = binding.Args;
                if (!Mutate(() => { binding.Cwd = sheet.Result.Cwd; binding.Args = sheet.Result.Args; },
                            () => { binding.Cwd = oldCwd; binding.Args = oldArgs; }))
                    return;
                // Đổi thư mục chạy có thể đổi danh sách script npm và cổng; tạo lại form của tool này.
                ClearActionCache(binding.ToolId);
                BuildRun();
            });
        }

        /// <summary>Sửa chính tool trong thư viện (cùng form với trang Thư viện). Mọi workspace dùng tool này đều thấy thay đổi.</summary>
        private void OnEditToolEntry(object sender, RoutedEventArgs e)
        {
            var binding = BindingOf(sender);
            var library = binding == null ? null : LoadLibraryStore();
            var entry = library?.Find(binding.ToolId);
            if (entry == null)
            {
                if (library != null)
                    Dialogs.Error(Host, "Tool này không còn trong thư viện.");
                return;
            }
            var copy = entry.Clone();
            var dialog = new ToolEditWindow(copy, isNew: false) { Owner = Host };
            if (dialog.ShowDialog() != true)
                return;
            try
            {
                library.Update(copy);
                library.Save();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(Host, "Không lưu được tool: " + ex.Message);
                return;
            }
            ClearActionCache(binding.ToolId);
            Rebuild();
        }

        private void OnRemoveTool(object sender, RoutedEventArgs e)
        {
            var binding = BindingOf(sender);
            if (binding == null)
                return;

            var tool = ToolCatalog.Find(binding.ToolId);
            var name = tool?.Name ?? binding.ToolId;
            var running = _tasks.Running()
                .Where(t => IsMine(t.Spec.Key) && string.Equals(TaskKey.Split(t.Spec.Key)[1], binding.ToolId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var profileCount = _workspace.Profiles.Count(p => string.Equals(p.Kind, binding.ToolId, StringComparison.OrdinalIgnoreCase));
            var stackSteps = _workspace.Stacks.Sum(s => s.Steps.Count(st => string.Equals(st.Kind, binding.ToolId, StringComparison.OrdinalIgnoreCase)));

            var message = $"Gỡ tool \"{name}\" khỏi workspace \"{_workspace.Name}\"?";
            if (profileCount > 0)
                message += $"\n\n{profileCount} lệnh đã ghim của tool này cũng bị xoá.";
            if (stackSteps > 0)
                message += $"\n\n{stackSteps} bước trong workflow đang dùng tool này sẽ không chạy được cho tới khi gắn lại.";
            if (running.Count > 0)
                message += $"\n\nĐang có {running.Count} tác vụ của tool này chạy ngầm; gỡ sẽ dừng chúng.";
            if (!Dialogs.Confirm(Host, message, running.Count > 0 || stackSteps > 0))
                return;

            foreach (var task in running)
                _tasks.Stop(task.Id);
            var kind = binding.ToolId;
            if (!Mutate(() =>
            {
                _workspace.Bindings.Remove(binding);
                _workspace.Profiles.RemoveAll(p => string.Equals(p.Kind, kind, StringComparison.OrdinalIgnoreCase));
            }))
                return;

            if (_actionCache.TryGetValue(_workspace.Id, out var cache))
                foreach (var key in cache.Keys.Where(k => k.StartsWith(kind + "|", StringComparison.OrdinalIgnoreCase)).ToList())
                    cache.Remove(key);
            _selectedTab.Remove(_workspace.Id);
            Rebuild();
        }

        // ---- Menu và sheet của tab Chạy ----

        /// <summary>Binding của tool mà menu ⋯ đang mở (DataContext của mục menu là <see cref="GroupRow"/>).</summary>
        private static ToolBinding BindingOf(object sender) =>
            ((sender as FrameworkElement)?.DataContext as GroupRow)?.Binding;

        private static MenuItem MenuEntry(string header, RoutedEventHandler click, object context)
        {
            var item = new MenuItem { Header = header, DataContext = context };
            item.Click += click;
            return item;
        }

        private static void ShowMenu(FrameworkElement anchor, ContextMenu menu)
        {
            menu.PlacementTarget = anchor;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void AddToolEntries(ItemCollection items, GroupRow group)
        {
            items.Add(MenuEntry("Lệnh…", OnCapabilities, group));
            items.Add(MenuEntry("Thư mục chạy và tham số…", OnEditTool, group));
            items.Add(MenuEntry("Sửa tool trong thư viện…", OnEditToolEntry, group));
            items.Add(new Separator());
            items.Add(MenuEntry("Gỡ tool khỏi workspace", OnRemoveTool, group));
        }

        /// <summary>Menu "Tool của workspace…": thêm tool, lệnh riêng, worktree, và quản lý từng tool đã gắn.</summary>
        private void OnToolMenu(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var menu = new ContextMenu();
            menu.Items.Add(MenuEntry("Thêm tool…", OnAddTool, null));
            menu.Items.Add(MenuEntry("Thêm lệnh riêng…", OnAddCommand, null));
            menu.Items.Add(MenuEntry("Ghim lệnh từ tool hoặc lệnh riêng…", OnNewProfile, null));
            menu.Items.Add(MenuEntry("Worktree…", OnWorktreeSetup, null));
            if (_workspace.Bindings.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var binding in _workspace.Bindings)
                {
                    var group = new GroupRow(ToolCatalog.Find(binding.ToolId)?.Name ?? binding.ToolId, binding);
                    var sub = new MenuItem { Header = group.Title };
                    AddToolEntries(sub.Items, group);
                    menu.Items.Add(sub);
                }
            }
            ShowMenu((FrameworkElement)sender, menu);
        }

        /// <summary>Menu ⋯ ở tiêu đề nhóm một tool.</summary>
        private void OnGroupMenu(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is GroupRow group) || group.Binding == null)
                return;
            var menu = new ContextMenu();
            AddToolEntries(menu.Items, group);
            ShowMenu((FrameworkElement)sender, menu);
        }

        /// <summary>Menu ⋯ của một dòng lệnh: tham số, ghim, sửa, xoá tuỳ loại dòng.</summary>
        private void OnRowMenu(object sender, RoutedEventArgs e)
        {
            var context = (sender as FrameworkElement)?.DataContext;
            var menu = new ContextMenu();
            switch (context)
            {
                case ActionRow _:
                    menu.Items.Add(MenuEntry("Tham số…", OnOpenParams, context));
                    menu.Items.Add(MenuEntry("Ghim lệnh", OnPinAction, context));
                    break;
                case ProfileRow profileRow:
                    menu.Items.Add(MenuEntry("Tham số…", OnEditPairs, context));
                    menu.Items.Add(GroupMenu(profileRow));
                    menu.Items.Add(MenuEntry("Đổi tên", OnRenameProfile, context));
                    menu.Items.Add(MenuEntry("Nhân bản", OnDuplicateProfile, context));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MenuEntry("Bỏ ghim", OnDeleteProfile, context));
                    break;
                case CustomRow _:
                    menu.Items.Add(MenuEntry("Sửa", OnEditCommand, context));
                    menu.Items.Add(MenuEntry("Xoá", OnDeleteCommand, context));
                    break;
                case StackRow stack:
                    var diagram = MenuEntry("Sửa bằng sơ đồ…", OnDiagramStack, context);
                    var edit = MenuEntry("Sửa dạng danh sách…", OnEditStack, context);
                    var delete = MenuEntry("Xoá", OnDeleteStack, context);
                    diagram.IsEnabled = edit.IsEnabled = delete.IsEnabled = stack.CanEdit;
                    menu.Items.Add(MenuEntry("Xem sơ đồ chạy…", OnStackGraph, context));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(diagram);
                    menu.Items.Add(edit);
                    menu.Items.Add(new Separator());
                    menu.Items.Add(delete);
                    break;
                default:
                    return;
            }
            ShowMenu((FrameworkElement)sender, menu);
        }

        private void OnPinAction(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ActionRow row)
                SaveProfile(row);
        }

        /// <summary>Mở sheet tham số của một lệnh; từ sheet chạy hoặc ghim luôn.</summary>
        private void OnOpenParams(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ActionRow row)
                OpenParams(row);
        }

        private void OpenParams(ActionRow row)
        {
            var sheet = new ActionSheet(row);
            OpenSheet(sheet, ok =>
            {
                if (!ok)
                    return;
                if (sheet.Outcome == ActionSheet.RunOutcome)
                    RunAction(row);
                else if (sheet.Outcome == ActionSheet.PinOutcome)
                    SaveProfile(row);
            });
        }

        /// <summary>Agent vừa đổi các mục này (id profile, workflow...): đánh dấu "mới" cho tới khi bạn xem xong (rời trang).</summary>
        public void MarkNew(IEnumerable<string> ids)
        {
            var added = false;
            foreach (var id in ids ?? new string[0])
                added |= _newIds.Add(id);
            if (added && _workspace != null && _tab != null)
                Select(_tab);
        }

        /// <summary>Bỏ các dấu "mới" (người dùng đã xem trang này).</summary>
        public void ClearNew() => _newIds.Clear();

        // ---- Sẵn sàng ----

        /// <summary>Yêu cầu trỏ lại thư mục workspace (cửa sổ chính mở hộp chọn thư mục).</summary>
        public event Action RelocateRequested;

        /// <summary>Yêu cầu mở một tool trong Thư viện để sửa đường dẫn hoặc cài đặt.</summary>
        public event Action<string> OpenToolRequested;

        /// <summary>Kiểm workspace này chạy được trên máy này không và hiện kết quả ở đầu tab Chạy.</summary>
        public void RefreshReadiness()
        {
            if (_workspace == null)
                return;
            if (_tab != null && _tab.IsRun)
            {
                // Dòng lệnh cũng mang trạng thái sẵn sàng: dựng lại cả tab để khung và từng dòng nói cùng một điều.
                BuildRun();
                return;
            }
            try
            {
                ReadyPanel.Show(Readiness.Check(_workspace, ToolStore.Peek(ToolStore.DefaultPath)));
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                ReadyPanel.Show(null);
            }
        }

        private void OnReadinessFix(ReadinessIssue issue)
        {
            switch (issue.Fix)
            {
                case ReadinessFix.RelocateWorkspace:
                    RelocateRequested?.Invoke();
                    break;
                case ReadinessFix.EditTool:
                case ReadinessFix.InstallTool:
                    OpenToolRequested?.Invoke(issue.TargetId);
                    break;
                case ReadinessFix.UnbindTool:
                    var binding = _workspace.Binding(issue.TargetId);
                    if (binding != null && Mutate(() => _workspace.Bindings.Remove(binding), () => _workspace.Bindings.Add(binding)))
                        Rebuild();
                    break;
                case ReadinessFix.OpenProfile:
                    var profile = _workspace.Profiles.FirstOrDefault(p => string.Equals(p.Id, issue.TargetId, StringComparison.OrdinalIgnoreCase));
                    RunSearch.Text = profile?.Label ?? "";
                    break;
                case ReadinessFix.OpenWorkflow:
                    SelectTop(_topTabs.First(t => t.IsStacks));
                    break;
                case ReadinessFix.AttachTool:
                    AttachMissingTool(issue.TargetId);
                    break;
                case ReadinessFix.EnterVariables:
                    OpenVariableGroup(issue.TargetId, focusMissing: true);
                    break;
            }
        }

        /// <summary>
        /// Máy này chưa có tool <paramref name="missingId"/>: cho chọn tool có sẵn hoặc đăng ký mới, rồi trỏ mọi chỗ dùng
        /// (binding, profile, bước workflow) sang tool đó. Tool mới đăng ký thì lưu thư viện trước, rồi mới sửa workspace.
        /// </summary>
        private void AttachMissingTool(string missingId)
        {
            if (_workspace == null || string.IsNullOrEmpty(missingId))
                return;
            var library = LoadLibraryStore();
            if (library == null)
                return;
            var name = _workspace.LibraryBindings.Find(b => string.Equals(b.ToolId, missingId, StringComparison.OrdinalIgnoreCase))?.Name;
            var dialog = new AddToolWindow(_workspace, library, string.IsNullOrWhiteSpace(name) ? missingId : name) { Owner = Host };
            if (dialog.ShowDialog() != true || dialog.Picks.Count == 0)
                return;

            var pick = dialog.Picks[0];
            ToolEntry entry;
            try
            {
                entry = pick.IsNew ? library.Add(pick.Entry) : pick.Entry;
                if (pick.IsNew)
                    library.Save();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                Dialogs.Error(Host, "Không đăng ký được tool vào thư viện: " + ex.Message);
                return;
            }

            var before = Json.Clone(_workspace);
            string problem = null;
            if (!Mutate(() => problem = WorkspaceEditor.ReplaceTool(_workspace, missingId, entry), () => RestoreFrom(before)))
                return;
            if (problem != null)
            {
                Dialogs.Error(Host, problem);
                return;
            }
            Rebuild();
            Dialogs.Success($"Đã gắn \"{entry.Name}\" thay cho \"{name ?? missingId}\".");
        }

        /// <summary>Hoàn tác ReplaceTool khi lưu lỗi: chép lại các danh sách bị sửa từ bản trước.</summary>
        private void RestoreFrom(Workspace before)
        {
            _workspace.Bindings = before.Bindings;
            _workspace.LibraryBindings = before.LibraryBindings;
            _workspace.Profiles = before.Profiles;
            _workspace.Stacks = before.Stacks;
        }

        // ---- Bàn phím ----

        /// <summary>Ctrl+Tab / Ctrl+Shift+Tab: sang tab kế hoặc trước, quay vòng.</summary>
        public void CycleTab(int delta)
        {
            if (_workspace == null || _topTabs.Count == 0)
                return;
            var index = Math.Max(0, _topTabs.FindIndex(t => t.IsSelected));
            SelectTop(_topTabs[((index + delta) % _topTabs.Count + _topTabs.Count) % _topTabs.Count]);
        }

        /// <summary>F5: chạy dòng đang có con trỏ bàn phím (profile, lệnh, workflow, lệnh riêng). false nếu không có dòng nào.</summary>
        public bool RunFocused()
        {
            switch ((System.Windows.Input.Keyboard.FocusedElement as FrameworkElement)?.DataContext)
            {
                case ActionRow action:
                    RunAction(action);
                    return true;
                case ProfileRow profile:
                    Used("profile", profile.Profile.Id);
                    RunProfile(profile);
                    return true;
                case CustomRow custom:
                    Used("custom", custom.Command.Id);
                    RunCustom(custom);
                    return true;
                case StackRow stack:
                    StartStack(stack);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Shift+F5: dừng dòng đang có con trỏ bàn phím nếu nó đang chạy.</summary>
        public bool StopFocused()
        {
            switch ((System.Windows.Input.Keyboard.FocusedElement as FrameworkElement)?.DataContext)
            {
                case RunRow row when row.RunningTaskId != null:
                    _tasks.Stop(row.RunningTaskId);
                    return true;
                case StackRow stack when stack.Run != null:
                    stack.Run.Stop();
                    return true;
                default:
                    return false;
            }
        }

        // ---- Chạy / dừng ----

        private void OnRun(object sender, RoutedEventArgs e)
        {
            switch ((sender as FrameworkElement)?.DataContext)
            {
                case ActionRow action:
                    RunAction(action);
                    break;
                case ProfileRow profile:
                    Used("profile", profile.Profile.Id);
                    RunProfile(profile);
                    break;
                case CustomRow custom:
                    Used("custom", custom.Command.Id);
                    RunCustom(custom);
                    break;
            }
        }

        private void OnStop(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RunRow row && row.RunningTaskId != null)
                _tasks.Stop(row.RunningTaskId);
        }

        private void RunAction(ActionRow row)
        {
            if (!CanStartTool(row.Binding))
                return;
            if (row.Revalidate())
            {
                // Tham số nằm trong sheet nên lỗi (thiếu giá trị, cổng bận) phải mở sheet mới thấy.
                OpenParams(row);
                return;
            }
            var pairs = row.Pairs;
            if (pairs.Count > 0)
            {
                // Cặp "hỏi lúc chạy": hỏi trước, rồi điền vào bản sao dùng cho lần chạy này.
                var answers = AskAnswers(new Profile { Label = row.Title, Pairs = pairs });
                if (answers == null)
                    return;
                pairs = PairLine.Resolve(pairs, answers);
            }
            Start(SpecFor(row.Tool, row.Binding, row.Action, row.Variant, row.Values(), null,
                TaskKey.ForAction(_workspace.Id, row.Tool.Kind, row.Action.Id, row.Variant.Id), pairs));
        }

        private void RunProfile(ProfileRow row)
        {
            var answers = AskAnswers(row.Profile);
            if (answers == null)
                return;
            if (ProfileKind.IsCustom(row.Profile.Kind))
            {
                // Lệnh riêng: không thuộc tool nào, resolve qua workflow.
                var resolved = ResolveProfile(row.Profile, answers);
                if (resolved.IsBroken)
                {
                    Dialogs.Error(Host, $"Không chạy được profile \"{row.Profile.Label}\":\n" + resolved.Problem);
                    return;
                }
                Start(resolved.Spec);
                return;
            }
            if (row.Problem != null || !CanStartTool(row.Binding))
                return;
            var vals = row.Profile.Vals;
            if (row.Profile.HasPairs)
            {
                // Cặp thay cho ô {args}; các ô còn lại (cổng...) vẫn kiểm trùng cổng như thường.
                vals = new Dictionary<string, string>(vals ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase) { [ProfileKind.ArgsKey] = "" };
            }
            var errors = CommandBuilder.Validate(row.Variant, vals, _tasks.UsedPorts());
            if (errors.Count > 0)
            {
                Dialogs.Error(Host, $"Không chạy được profile \"{row.Profile.Label}\":\n" + string.Join("\n", errors.Values)
                    + "\n\nDừng tác vụ đang giữ cổng, hoặc chọn cổng khác ở thẻ lệnh rồi ghim lại lệnh.");
                return;
            }
            if (row.Profile.HasPairs)
            {
                var resolved = ResolveProfile(row.Profile, answers);
                if (resolved.IsBroken)
                {
                    Dialogs.Error(Host, $"Không chạy được profile \"{row.Profile.Label}\":\n" + resolved.Problem);
                    return;
                }
                Start(resolved.Spec);
                return;
            }
            var spec = SpecFor(row.Tool, row.Binding, row.Action, row.Variant, row.Profile.Vals, row.Profile.Label,
                TaskKey.ForProfile(_workspace.Id, row.Profile));
            // Nhóm biến của profile: cùng luật với bộ chạy (thiếu secret, nhóm không còn → báo, không chạy).
            var variablesError = StackResolver.ApplyVariables(_workspace, spec, row.Profile.VariableGroupId);
            if (variablesError != null)
            {
                Dialogs.Error(Host, $"Không chạy được profile \"{row.Profile.Label}\":\n" + variablesError);
                return;
            }
            Start(spec);
        }

        private ResolvedStep ResolveProfile(Profile profile, IList<string> answers) =>
            StackResolver.Resolve(_workspace, new StackStep
            {
                Kind = profile.Kind,
                ActionId = profile.ActionId,
                VariantId = profile.VariantId,
                ProfileId = profile.Id,
                Answers = answers,
            }, 0);

        /// <summary>
        /// Hỏi giá trị cho các cặp "hỏi lúc chạy" của profile, lần lượt từng ô. Trả danh sách (rỗng nếu không có gì để hỏi);
        /// null nếu người dùng huỷ.
        /// </summary>
        private List<string> AskAnswers(Profile profile)
        {
            var answers = new List<string>();
            foreach (var pair in profile.PendingAsks)
            {
                var name = string.IsNullOrWhiteSpace(pair.Key) ? "đối số" : pair.Key.Trim();
                var prompt = new PromptWindow("Nhập giá trị", $"Giá trị cho {name} *", "",
                    $"Lệnh đã ghim \"{profile.Label}\" hỏi giá trị này mỗi lần chạy.") { Owner = Host };
                if (prompt.ShowDialog() != true)
                    return null;
                answers.Add(prompt.Value);
            }
            return answers;
        }

        private void RunCustom(CustomRow row) => RunCustomCommand(row.Command);

        private void RunCustomCommand(CustomCommand command)
        {
            if (!CanStartIn(command.Cwd))
                return;
            Start(new TaskSpec
            {
                WorkspaceId = _workspace.Id,
                Label = command.Label,
                CommandLine = command.CommandLine,
                Cwd = _workspace.ResolveCwd(command.Cwd),
                Window = command.Window,
                Key = TaskKey.ForCustom(_workspace.Id, command.Id),
            });
        }

        private void Used(string kind, string id)
        {
            if (_workspace != null)
                UsageStore.Shared.Record(UsageStore.Key(kind, id, _workspace.Id));
        }

        /// <summary>Bảng lệnh Ctrl+Enter: đưa người dùng tới mục (không chạy): profile và workflow ở tab Chạy, lệnh riêng ở tab Lệnh riêng.</summary>
        public void Reveal(SearchKind kind, string id)
        {
            if (_workspace == null)
                return;
            if (kind == SearchKind.Custom)
            {
                Select(_tabs[0]);
                return;
            }
            var label = kind == SearchKind.Profile ? _workspace.Profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))?.Label
                : kind == SearchKind.Quick ? QuickCommands.For(_workspace).FirstOrDefault(q => q.Id == id)?.Title : "";
            RunSearch.Text = label ?? "";
            Select(_tabs[0]);
        }

        /// <summary>
        /// Chạy một mục từ bảng lệnh Ctrl+K: mở tab Chạy rồi chạy profile, workflow hoặc lệnh riêng theo id,
        /// dùng đúng đường chạy của nút Chạy (hỏi giá trị lúc chạy, kiểm cổng, kiểm thư mục).
        /// </summary>
        /// <summary>Chạy một lệnh chạy nhanh (script, lệnh của tool) theo <see cref="QuickCommand.Id"/>. False nếu lệnh không còn.</summary>
        private bool RunQuick(string quickId)
        {
            var quick = QuickCommands.For(_workspace).FirstOrDefault(q => string.Equals(q.Id, quickId, StringComparison.OrdinalIgnoreCase));
            if (quick == null || quick.Binding == null)
                return false;
            var row = _actions.FirstOrDefault(r => ReferenceEquals(r.Binding, quick.Binding)
                && string.Equals(r.Action.Id ?? "", quick.ActionId ?? "", StringComparison.OrdinalIgnoreCase));
            if (row == null)
                return false;
            var variant = row.Variants.FirstOrDefault(v => string.Equals(v.Id ?? "", quick.VariantId ?? "", StringComparison.OrdinalIgnoreCase));
            if (variant != null)
                row.Variant = variant;
            RunAction(row);
            return true;
        }

        public bool RunTarget(SearchKind kind, string id)
        {
            if (_workspace == null || _tasks == null)
                return false;
            RunSearch.Text = "";
            Select(_tabs[0]);
            switch (kind)
            {
                case SearchKind.Profile:
                    var profile = _profiles.FirstOrDefault(p => string.Equals(p.Profile.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (profile == null)
                        return false;
                    Used("profile", id);
                    RunProfile(profile);
                    return true;
                case SearchKind.Workflow:
                    var stack = _stacks.FirstOrDefault(r => string.Equals(r.Stack.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (stack == null)
                        return false;
                    StartStack(stack);
                    return true;
                case SearchKind.Custom:
                    var custom = _workspace.Customs.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (custom == null)
                        return false;
                    Used("custom", id);
                    RunCustomCommand(custom);
                    return true;
                case SearchKind.Quick:
                    return RunQuick(id);
                default:
                    return false;
            }
        }

        private TaskSpec SpecFor(ToolDef tool, ToolBinding binding, ActionDef action, VariantDef variant,
            IDictionary<string, string> vals, string profileLabel, string key, IList<ParamPair> pairs = null)
        {
            var hasPairs = pairs != null && pairs.Count > 0;
            var port = CommandBuilder.PortOf(variant, vals);
            var label = profileLabel ?? StackResolver.ActionLabel(tool, action, variant, port);
            // Lệnh gốc (lệnh rỗng) dựng qua đường chung của mọi tool để tool file chạy cũng đúng cách chạy theo đuôi file.
            var commandLine = action.Id.Length == 0
                ? CommandBuilder.ToolCommandLine(ToolCatalog.FindEntry(binding.ToolId), binding, hasPairs ? PairLine.Render(pairs) : Values(vals, "args"))
                : hasPairs ? CommandBuilder.BuildWithPairs(variant, vals, pairs) : CommandBuilder.Build(variant, vals);
            return new TaskSpec
            {
                WorkspaceId = _workspace.Id,
                Label = label,
                CommandLine = commandLine,
                Cwd = ToolDir(binding),
                Port = port,
                Key = key,
            };
        }

        private static string Values(IDictionary<string, string> vals, string key) =>
            vals != null && vals.TryGetValue(key, out var value) ? value : null;

        /// <summary>Workspace và thư mục chạy còn tồn tại; không thì báo lỗi rõ ràng thay vì để tiến trình chết im lặng.</summary>
        private bool CanStartIn(string cwd) =>
            WorkspaceExists() && CanStartInFull(_workspace.ResolveCwd(cwd));

        /// <summary>Như <see cref="CanStartIn"/> nhưng cho tool đã gắn: thư mục chạy theo <see cref="ToolDir"/>.</summary>
        private bool CanStartTool(ToolBinding binding) =>
            WorkspaceExists() && CanStartInFull(ToolDir(binding));

        private bool WorkspaceExists()
        {
            if (_workspace.PathExists)
                return true;
            Dialogs.Error(Host, "Không tìm thấy thư mục workspace: " + _workspace.Path + "\nHãy trỏ lại thư mục trước khi chạy.");
            return false;
        }

        /// <summary>Thư mục chạy đã là đường dẫn đầy đủ còn tồn tại.</summary>
        private bool CanStartInFull(string full)
        {
            if (!Directory.Exists(full))
            {
                Dialogs.Error(Host, "Không tìm thấy thư mục chạy: " + full);
                return false;
            }
            return true;
        }

        private void Start(TaskSpec spec)
        {
            try
            {
                _tasks.Start(spec);
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is ArgumentException || ex is IOException)
            {
                Dialogs.Error(Host, "Không chạy được lệnh: " + ex.Message);
            }
        }

        // ---- Workflow ----

        private string RunKey(string stackId) => _workspace.Id + "|" + stackId;

        private StackRun RunOf(string stackId) => _runs.TryGetValue(RunKey(stackId), out var run) ? run : null;

        private void OnAddStack(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var sheet = new StackEditSheet(_workspace);
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null)
                    return;
                var stack = sheet.Result;
                stack.Id = WorkspaceStore.NewId();
                if (!Mutate(() => _workspace.Stacks.Add(stack)))
                    return;
                BuildStacks();
                Refresh();
            });
        }

        /// <summary>Dựng workflow mới bằng sơ đồ.</summary>
        private void OnDiagramNew(object sender, RoutedEventArgs e)
        {
            var stack = StackDiagram.ShowDialog(Host, _workspace, null);
            if (stack == null)
                return;
            stack.Id = WorkspaceStore.NewId();
            if (!Mutate(() => _workspace.Stacks.Add(stack)))
                return;
            BuildStacks();
            Refresh();
        }

        /// <summary>Sửa workflow bằng sơ đồ; cửa sổ danh sách (Sửa) vẫn là dạng xem thứ hai của cùng dữ liệu.</summary>
        private void OnDiagramStack(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is StackRow row))
                return;
            var index = _workspace.Stacks.IndexOf(row.Stack);
            if (index < 0)
                return;
            // Sơ đồ chỉ vẽ được đợt tuần tự và song song; workflow chạy theo phụ thuộc sửa bằng form (ADR-009 D8).
            if (StackPlan.IsGraph(row.Stack))
            {
                OnEditStack(sender, e);
                return;
            }
            var edited = StackDiagram.ShowDialog(Host, _workspace, row.Stack);
            if (edited == null)
                return;
            if (!Mutate(() => _workspace.Stacks[index] = edited))
                return;
            _runs.Remove(RunKey(edited.Id));
            BuildStacks();
            Refresh();
        }

        private void OnEditStack(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is StackRow row))
                return;
            var original = row.Stack;
            if (_workspace.Stacks.IndexOf(original) < 0)
                return;
            var sheet = new StackEditSheet(_workspace, original);
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null)
                    return;
                // Sheet mở lâu: tìm lại vị trí, workflow có thể đã bị xoá hay dời trong lúc sửa.
                var index = _workspace.Stacks.IndexOf(original);
                if (index < 0)
                    return;
                var edited = sheet.Result;
                if (!Mutate(() => _workspace.Stacks[index] = edited))
                    return;
                // Kết quả cũ thuộc về các bước cũ.
                _runs.Remove(RunKey(edited.Id));
                BuildStacks();
                Refresh();
            });
        }

        private void OnDeleteStack(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is StackRow row))
                return;
            var message = $"Xoá workflow \"{row.Title}\"?";
            if (row.CanStop)
                message += "\n\nCác tác vụ đã bật vẫn đang chạy; xoá workflow không dừng chúng.";
            if (!Dialogs.Confirm(Host, message))
                return;
            if (!Mutate(() => _workspace.Stacks.Remove(row.Stack)))
                return;
            _runs.Remove(RunKey(row.Stack.Id));
            BuildStacks();
            Refresh();
        }

        private void OnRunStack(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StackRow row)
                StartStack(row);
        }

        /// <summary>Yêu cầu mở log một tác vụ (panel log của cửa sổ chính).</summary>
        public event Action<TaskInfo> ShowLogRequested;

        private void OnRetryStack(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StackRow row && row.HasFailedStep)
                StartStack(row, row.FailedIndex);
        }

        private void OnFailedLog(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is StackRow row) || row.FailedTaskId == null)
                return;
            var task = _tasks.Find(row.FailedTaskId);
            if (task != null)
                ShowLogRequested?.Invoke(task);
        }

        private void StartStack(StackRow row, int fromIndex = 0, IReadOnlyCollection<int> to = null, IDictionary<int, string> uses = null)
        {
            var hasUses = uses != null && uses.Count > 0;
            if (!row.CanRun && fromIndex == 0 && to == null && !hasUses || row.Run?.IsActive == true)
                return;
            Used("workflow", row.Stack.Id);
            StackRun run;
            try
            {
                run = hasUses ? _runner.StartWith(_workspace, row.Stack, to, uses)
                    : to == null ? _runner.Start(_workspace, row.Stack, fromIndex) : _runner.StartTo(_workspace, row.Stack, to);
            }
            catch (ArgumentException ex)
            {
                Dialogs.Error(Host, ex.Message);
                return;
            }
            _runs[RunKey(row.Stack.Id)] = run;
            // Tiến độ đến từ luồng nền: chuyển về luồng giao diện.
            run.Changed += () => Dispatcher.BeginInvoke(new Action(Refresh));
            Refresh();
        }

        /// <summary>Mở sơ đồ chạy của workflow (ADR-010): xem trạng thái từng bước, chạy tới một bước.</summary>
        private void OnStackGraph(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is StackRow row))
                return;
            var workspace = _workspace;
            var stackId = row.Stack.Id;
            var window = new StackGraphWindow(Host, workspace, row.Stack,
                () => _workspace == workspace ? workspace.Stacks.FirstOrDefault(s => s.Id == stackId) : null,
                () => _runs.TryGetValue(workspace.Id + "|" + stackId, out var run) ? run : null,
                (targets, uses) =>
                {
                    var current = _stacks.FirstOrDefault(r => r.Stack.Id == stackId);
                    if (_workspace == workspace && current != null)
                        StartStack(current, 0, targets, uses);
                },
                () =>
                {
                    if (_runs.TryGetValue(workspace.Id + "|" + stackId, out var run))
                        run.Stop();
                },
                taskId =>
                {
                    if (taskId.StartsWith(DetachedRuns.LogPrefix, StringComparison.Ordinal))
                    {
                        OpenLogFile(taskId.Substring(DetachedRuns.LogPrefix.Length));
                        return;
                    }
                    var task = _tasks.Find(taskId);
                    if (task != null)
                        ShowLogRequested?.Invoke(task);
                },
                edited =>
                {
                    // Sơ đồ sửa xong: thay workflow cùng id, bỏ kết quả lần chạy cũ (thuộc về các bước cũ).
                    if (_workspace != workspace)
                        return false;
                    var index = workspace.Stacks.FindIndex(s => s.Id == stackId);
                    if (index < 0)
                        return false;
                    edited.Id = stackId;
                    if (!Mutate(() => workspace.Stacks[index] = edited))
                        return false;
                    _runs.Remove(RunKey(stackId));
                    BuildStacks();
                    Refresh();
                    return true;
                },
                (targets, uses) =>
                {
                    var current = _stacks.FirstOrDefault(r => r.Stack.Id == stackId);
                    if (_workspace == workspace && current != null)
                        StartBackground(current, targets, uses);
                },
                taskId =>
                {
                    if (taskId.StartsWith(DetachedRuns.LogPrefix, StringComparison.Ordinal))
                        return ReadLogTail(taskId.Substring(DetachedRuns.LogPrefix.Length));
                    return _tasks.Find(taskId)?.Lines();
                },
                () => DetachedRuns.List(TaskHost.DefaultRunsDir)
                    .Where(s => string.Equals(s.WorkspaceId, workspace.Id, StringComparison.OrdinalIgnoreCase) && string.Equals(s.StackId, stackId, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(s => s.StartedAt).Take(30).ToList(),
                status =>
                {
                    // Xem một lần chạy nền: chỉ khi workflow không đang chạy ở đây; lần đang chạy thì gắn để theo dõi, lần đã xong thì chỉ hiện kết quả.
                    var current = workspace.Stacks.FirstOrDefault(s => s.Id == stackId);
                    if (_workspace != workspace || current == null)
                        return;
                    var existing = RunOf(stackId);
                    if (existing != null && (existing.IsActive || existing.HasRunningTasks))
                    {
                        Dialogs.Error(Host, "Workflow đang chạy; dừng nó trước khi xem một lần chạy nền khác.");
                        return;
                    }
                    var live = (!status.Finished || status.TasksRunning > 0) && DetachedRuns.IsAlive(status);
                    AttachBackground(status, current, history: !live);
                    Refresh();
                },
                runId => DetachedRuns.RequestStop(TaskHost.DefaultRunsDir, runId),
                resume =>
                {
                    if (_workspace != workspace)
                        return false;
                    var target = workspace.Stacks.FirstOrDefault(s => s.Id == stackId);
                    if (target == null || !Mutate(() => target.ResumeOnLogon = resume, () => target.ResumeOnLogon = !resume))
                        return false;
                    App.SyncAutoResume();
                    return true;
                });
            window.Show();
        }

        // ---- Chạy nền (ADR-012 D3) ----

        /// <summary>
        /// Chạy workflow bằng một tiến trình Toolbox riêng: đóng Toolbox không dừng nó, mở lại thì thấy tiếp (gắn lại ở <see cref="AttachBackgroundRuns"/>).
        /// Tác vụ của lần chạy này nằm ở tiến trình đó nên không hiện ở tab Tác vụ; dừng bằng nút Dừng của workflow.
        /// </summary>
        private void StartBackground(StackRow row, IReadOnlyCollection<int> to, IDictionary<int, string> uses)
        {
            if (row.Run != null && (row.Run.IsActive || row.Run.HasRunningTasks))
                return;
            if (!Dialogs.Confirm(Host, $"Chạy \"{row.Stack.Label}\" bằng một tiến trình nền?\n\nĐóng Toolbox không dừng lần chạy này; mở lại sẽ thấy tiếp và dừng được bằng nút Dừng. "
                + "Các tác vụ của nó không hiện ở tab Tác vụ."))
                return;
            Used("workflow", row.Stack.Id);
            try
            {
                var request = new DetachedRequest
                {
                    WorkspaceId = _workspace.Id, StackId = row.Stack.Id,
                    To = to?.ToList() ?? new List<int>(),
                    Uses = uses == null ? new Dictionary<int, string>() : new Dictionary<int, string>(uses),
                };
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                var status = DetachedRuns.Launch(exe, TaskHost.DefaultRunsDir, request);
                AttachBackground(status, row.Stack);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
            {
                Dialogs.Error(Host, "Không chạy nền được: " + ex.Message);
                return;
            }
            Refresh();
        }

        private void AttachBackground(DetachedStatus status, StackDef stack, bool history = false)
        {
            var mirror = new DetachedMirror(_tasks, _workspace, stack, status, TaskHost.DefaultRunsDir);
            _runs[RunKey(stack.Id)] = mirror.Run;
            mirror.Run.Changed += () => Dispatcher.BeginInvoke(new Action(Refresh));
            if (history)
                mirror.Refresh();   // lần chạy đã xong: chỉ cần hiện kết quả, không cần đọc tiếp
            else
                mirror.Start();
        }

        /// <summary>Mở workspace: workflow nào còn đang chạy nền (từ lần mở Toolbox trước) thì gắn lại để thấy tiến độ và dừng được.</summary>
        private void AttachBackgroundRuns()
        {
            var attached = false;
            foreach (var stack in _workspace.Stacks)
            {
                if (RunOf(stack.Id) != null)
                    continue;
                var active = DetachedRuns.FindActive(TaskHost.DefaultRunsDir, _workspace.Id, stack.Id);
                if (active != null)
                {
                    AttachBackground(active, stack);
                    attached = true;
                    continue;
                }
                // Không có lần nào đang chạy: hiện kết quả lần chạy nền gần nhất (trong 24 giờ) để xem lại sau khi mở Toolbox.
                var last = DetachedRuns.FindLatestFinished(TaskHost.DefaultRunsDir, _workspace.Id, stack.Id, TimeSpan.FromHours(24));
                if (last != null)
                {
                    AttachBackground(last, stack, history: true);
                    attached = true;
                }
            }
            if (attached)
                Dispatcher.BeginInvoke(new Action(Refresh));
        }

        private static string[] ReadLogTail(string path)
        {
            try
            {
                using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                using (var reader = new System.IO.StreamReader(stream))
                {
                    var tail = new Queue<string>();
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        tail.Enqueue(line);
                        if (tail.Count > LogAnalysis.MaxLines)
                            tail.Dequeue();
                    }
                    return tail.ToArray();
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                return new string[0];
            }
        }

        private void OpenLogFile(string path)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is System.IO.FileNotFoundException)
            {
                try
                {
                    System.Diagnostics.Process.Start("notepad.exe", "\"" + path + "\"");
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Dialogs.Error(Host, "Không mở được file log: " + path);
                }
            }
        }

        private void OnStopStack(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StackRow row)
                row.Run?.Stop();
        }

        // ---- Profile ----

        /// <summary>Ghim cách chạy hiện tại của một lệnh (lệnh + tham số) thành lệnh đã ghim (profile trong dữ liệu).</summary>
        private void SaveProfile(ActionRow row)
        {
            // Lưu thì không cần cổng đang trống; chỉ cần giá trị hợp lệ.
            var errors = CommandBuilder.Validate(row.Variant, row.Values());
            if (errors.Count > 0)
            {
                row.Revalidate();
                Dialogs.Error(Host, "Chưa ghim được lệnh:\n" + string.Join("\n", errors.Values));
                return;
            }

            if (row.Editor.Error != null)
            {
                Dialogs.Error(Host, "Chưa ghim được lệnh:\n" + row.Editor.Error);
                return;
            }
            var vals = new Dictionary<string, string>(CommandBuilder.Effective(row.Variant, row.Values()));
            var suggested = $"{row.Tool.Name} · {row.Action.Label}";
            if (row.Action.Variants.Count > 1)
                suggested += " · " + row.Variant.Label;
            var port = CommandBuilder.PortOf(row.Variant, vals);
            if (port.HasValue)
                suggested += " · :" + port.Value;

            var prompt = new PromptWindow("Ghim lệnh", "Tên lệnh đã ghim *", suggested,
                "Lệnh đã ghim nhớ lệnh và tham số hiện tại, nằm ở đầu danh sách để chạy lại bằng một cú bấm.") { Owner = Host };
            if (prompt.ShowDialog() != true)
                return;

            var label = prompt.Value;
            var same = _workspace.Profiles.FirstOrDefault(p => string.Equals(p.Label, label, StringComparison.OrdinalIgnoreCase));
            if (same != null && !Dialogs.Confirm(Host, $"Đã có lệnh ghim \"{label}\". Ghi đè bằng cấu hình này?", false))
                return;

            var profile = new Profile
            {
                Id = same?.Id ?? WorkspaceStore.NewId(),
                Label = label,
                Kind = row.Tool.Kind,
                ActionId = row.Action.Id,
                VariantId = row.Variant.Id,
                Vals = vals,
                Pairs = row.Pairs.Count > 0 ? row.Pairs : null,
            };
            if (!Mutate(() =>
            {
                if (same != null)
                    _workspace.Profiles.Remove(same);
                _workspace.Profiles.Add(profile);
            }))
                return;
            BuildProfiles(row.Tool.Kind);
            Refresh();
        }

        /// <summary>Hộp thoại ba bước: tạo profile cho tool dựng sẵn, tool thư viện hoặc lệnh riêng.</summary>
        private void OnNewProfile(object sender, RoutedEventArgs e)
        {
            var dialog = new ProfileSheet(_workspace, () => _tasks.UsedPorts());
            OpenSheet(dialog, confirmed => FinishNewProfile(dialog, confirmed));
        }

        private void FinishNewProfile(ProfileSheet dialog, bool confirmed)
        {
            if (_workspace == null)
                return;
            if (dialog.RequestCustomTool)
            {
                OnAddCommand(this, null);
                return;
            }
            if (!confirmed || dialog.Result == null)
                return;

            var profile = dialog.Result;
            var same = _workspace.Profiles.FirstOrDefault(p => string.Equals(p.Label, profile.Label, StringComparison.OrdinalIgnoreCase));
            if (same != null && !Dialogs.Confirm(Host, $"Đã có lệnh ghim \"{profile.Label}\". Ghi đè bằng cấu hình này?", false))
                return;

            string problem = null;
            var saved = Mutate(() =>
            {
                if (same != null)
                    profile.Id = same.Id;
                var index = same == null ? -1 : _workspace.Profiles.IndexOf(same);
                if (same != null)
                    _workspace.Profiles.Remove(same);
                problem = WorkspaceEditor.CreateProfile(_workspace, profile);
                // Ghi đè mà tạo lỗi thì trả bản cũ về, tránh mất profile.
                if (problem != null && same != null)
                    _workspace.Profiles.Insert(Math.Max(0, index), same);
            });
            if (problem != null)
            {
                Dialogs.Error(Host, "Chưa lưu được lệnh đã ghim:\n" + problem);
                return;
            }
            if (!saved)
                return;

            Refresh();
            if (dialog.RunAfter)
                RunProfile(new ProfileRow(_workspace, profile));
        }

        /// <summary>Sửa cặp tham số của profile đã lưu. Profile cũ chỉ có chuỗi args thì được tách thành cặp trước khi sửa.</summary>
        private void OnEditPairs(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ProfileRow row))
                return;
            var profile = row.Profile;
            var custom = ProfileKind.IsCustom(profile.Kind);
            var suggestions = custom ? new CapabilityEntry[0] : PairEditor.SuggestionsFor(profile.Kind, profile.ActionId ?? "");
            var initial = profile.HasPairs
                ? profile.Pairs
                : PairLine.Parse(profile.ExtraArgs, key =>
                {
                    var known = suggestions.FirstOrDefault(s => s.Name == key);
                    return known == null || known.TakesValue; // cờ ngoài bảng quét: token kế tiếp là giá trị
                });

            var dialog = new PairsSheet(profile.Label, initial, suggestions,
                profile.HasPairs ? null : "Tham số cũ được tách thành các cặp; lưu để chuyển hẳn sang dạng cặp.");
            OpenSheet(dialog, ok => { if (ok) FinishEditPairs(profile, dialog.Result); });
        }

        private void FinishEditPairs(Profile profile, List<ParamPair> result)
        {
            if (_workspace == null)
                return;
            var oldPairs = profile.Pairs;
            var oldVals = new Dictionary<string, string>(profile.Vals ?? new Dictionary<string, string>());
            var newPairs = result.Count > 0 ? result : null;
            var saved = Mutate(() =>
            {
                profile.Pairs = newPairs;
                profile.Vals = new Dictionary<string, string>(oldVals);
                profile.Vals.Remove(ProfileKind.ArgsKey);   // cặp là nguồn duy nhất, tránh nối hai lần
            }, () =>
            {
                profile.Pairs = oldPairs;
                profile.Vals = oldVals;
            });
            if (!saved)
                return;
            BuildProfiles(profile.Kind);
            Refresh();
        }

        private void OnRenameProfile(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ProfileRow row))
                return;
            var prompt = new PromptWindow("Đổi tên profile", "Tên profile *", row.Profile.Label) { Owner = Host };
            if (prompt.ShowDialog() != true)
                return;

            var old = row.Profile.Label;
            if (!Mutate(() => row.Profile.Label = prompt.Value, () => row.Profile.Label = old))
                return;
            BuildProfiles(row.Profile.Kind);
            Refresh();
        }

        // ---- Nhóm biến của lệnh đã ghim ----

        /// <summary>Mục "Nhóm biến" ở menu ⋯ của lệnh đã ghim: chọn nhóm để liên kết (nhóm đang gắn có dấu chọn), bỏ liên kết, mở nhóm.</summary>
        private MenuItem GroupMenu(ProfileRow row)
        {
            var root = new MenuItem { Header = "Nhóm biến" };
            var linked = row.Profile.VariableGroupId;
            var groups = _workspace.VariableGroups.OrderBy(g => g.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (groups.Count == 0)
                root.Items.Add(new MenuItem { Header = "Chưa có nhóm. Tạo ở tab Biến.", IsEnabled = false });
            foreach (var group in groups)
            {
                var id = group.Id;
                var item = new MenuItem
                {
                    Header = group.Label,
                    IsChecked = string.Equals(linked, id, StringComparison.OrdinalIgnoreCase),
                    ToolTip = string.IsNullOrWhiteSpace(group.Description) ? null : group.Description,
                };
                item.Click += (s, e) => SetProfileGroup(row, id);
                root.Items.Add(item);
            }
            root.Items.Add(new Separator());
            var unlink = MenuEntry("Bỏ liên kết", (s, e) => SetProfileGroup(row, null), row);
            unlink.IsEnabled = !string.IsNullOrWhiteSpace(linked);
            root.Items.Add(unlink);
            var open = MenuEntry("Mở nhóm ở tab Biến", (s, e) => OpenVariableGroup(row.Profile.VariableGroupId), row);
            open.IsEnabled = VariableGroups.Find(_workspace, linked) != null;
            root.Items.Add(open);
            return root;
        }

        /// <summary>Gắn nhóm (id) vào lệnh đã ghim, hoặc bỏ liên kết (null). Lưu lỗi thì Mutate trả liên kết cũ.</summary>
        private void SetProfileGroup(ProfileRow row, string groupId)
        {
            if (_workspace == null || string.Equals(row.Profile.VariableGroupId ?? "", groupId ?? "", StringComparison.OrdinalIgnoreCase))
                return;
            if (!Mutate(() => row.Profile.VariableGroupId = groupId))
                return;
            BuildProfiles(row.Profile.Kind);
            Refresh();
        }

        /// <summary>Chuyển sang tab Biến và mở nhóm. Nhóm không còn thì không làm gì (chip đã báo "nhóm đã xoá").</summary>
        private void OpenVariableGroup(string groupId, bool focusMissing = false)
        {
            if (_workspace == null || VariableGroups.Find(_workspace, groupId) == null)
                return;
            var tab = _tabs.FirstOrDefault(t => string.Equals(t.Id, VariablesPage.TabId, StringComparison.Ordinal));
            if (tab == null)
                return;
            Select(tab);
            VarsPage.Select(groupId, focusMissing);
        }

        private void OnOpenGroupChip(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ProfileRow row)
            {
                OpenVariableGroup(row.Profile.VariableGroupId);
                e.Handled = true;
            }
        }

        /// <summary>Mở danh sách gợi ý của một ô tham số (nút ▾).</summary>
        private void OnPickOptions(object sender, RoutedEventArgs e) => ParamOptionMenu.Open((Button)sender);

        /// <summary>Nhân bản profile: bản sao có Id mới, cùng lệnh và tham số; đổi tên sau.</summary>
        private void OnDuplicateProfile(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ProfileRow row))
                return;
            var source = row.Profile;
            var copy = new Profile
            {
                Id = WorkspaceStore.NewId(),
                Label = source.Label + " (bản sao)",
                Kind = source.Kind,
                ActionId = source.ActionId,
                VariantId = source.VariantId,
                RefId = source.RefId,
                VariableGroupId = source.VariableGroupId,
                Vals = new Dictionary<string, string>(source.Vals ?? new Dictionary<string, string>()),
                Pairs = source.HasPairs ? source.Pairs.Select(x => x.Clone()).ToList() : null,
            };
            if (!Mutate(() => _workspace.Profiles.Add(copy), () => _workspace.Profiles.Remove(copy)))
                return;
            BuildProfiles(copy.Kind);
            Refresh();
        }

        private void OnDeleteProfile(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is ProfileRow row))
                return;
            var usedBy = _workspace.Stacks.Count(s => s.Steps.Any(st => string.Equals(st.ProfileId, row.Profile.Id, StringComparison.OrdinalIgnoreCase)));
            var message = $"Xoá profile \"{row.Profile.Label}\"?";
            if (usedBy > 0)
                message += $"\n\n{usedBy} workflow đang dùng lệnh đã ghim này; các bước đó sẽ chạy với tham số mặc định.";
            if (!Dialogs.Confirm(Host, message, usedBy > 0))
                return;

            if (row.RunningTaskId != null)
                _tasks.Stop(row.RunningTaskId);
            if (!Mutate(() =>
            {
                _workspace.Profiles.Remove(row.Profile);
                foreach (var step in _workspace.Stacks.SelectMany(s => s.Steps).Where(st => string.Equals(st.ProfileId, row.Profile.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    step.ProfileId = null;
                    // Profile library/custom: giữ tham chiếu để bước vẫn trỏ đúng tool/lệnh riêng.
                    if (ProfileKind.IsRef(row.Profile.Kind))
                        step.ActionId = row.Profile.RefId;
                }
            }))
                return;
            BuildProfiles(row.Profile.Kind);
            Refresh();
        }

        // ---- Lệnh riêng ----

        private void OnAddCommand(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return;
            var sheet = new CommandEditSheet(_workspace);
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null)
                    return;
                var command = sheet.Result;
                command.Id = WorkspaceStore.NewId();
                if (!Mutate(() => _workspace.Customs.Add(command)))
                    return;
                BuildCustoms();
                BuildRun();
                Refresh();
            });
        }

        private void OnEditCommand(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is CustomRow row))
                return;
            var old = row.Command;
            var sheet = new CommandEditSheet(_workspace, old);
            OpenSheet(sheet, ok =>
            {
                if (!ok || _workspace == null)
                    return;
                var index = _workspace.Customs.IndexOf(old);
                if (index < 0)
                    return;
                if (!Mutate(() => _workspace.Customs[index] = sheet.Result, () => _workspace.Customs[index] = old))
                    return;
                // Lệnh đang chạy giữ nguyên bản cũ tới khi chạy lại; chỉ báo để không gây hiểu nhầm.
                BuildCustoms();
                BuildRun();
                Refresh();
            });
        }

        private void OnDeleteCommand(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.DataContext is CustomRow row))
                return;
            var usedBy = _workspace.Stacks.Count(s => s.Steps.Any(st =>
                string.Equals(st.Kind, TaskKey.Custom, StringComparison.OrdinalIgnoreCase)
                && string.Equals(st.ActionId, row.Command.Id, StringComparison.OrdinalIgnoreCase)));
            var message = $"Xoá lệnh \"{row.Command.Label}\"?";
            if (usedBy > 0)
                message += $"\n\n{usedBy} workflow đang dùng lệnh này; các bước đó sẽ không chạy được.";
            if (row.IsRunning)
                message += "\n\nLệnh đang chạy ngầm; xoá sẽ dừng nó.";
            if (!Dialogs.Confirm(Host, message, row.IsRunning || usedBy > 0))
                return;

            if (row.RunningTaskId != null)
                _tasks.Stop(row.RunningTaskId);
            if (!Mutate(() => _workspace.Customs.Remove(row.Command)))
                return;
            BuildCustoms();
            Refresh();
        }

        // ---- Lưu ----

        /// <summary>
        /// Áp thay đổi rồi lưu. Lưu lỗi thì khôi phục danh sách như cũ (và <paramref name="revert"/> nếu có, cho thay đổi
        /// thuộc tính của một mục) để bộ nhớ không lệch với đĩa.
        /// </summary>
        private bool Mutate(Action change, Action revert = null)
        {
            var bindings = _workspace.Bindings.ToList();
            var customs = _workspace.Customs.ToList();
            var profiles = _workspace.Profiles.ToList();
            var stacks = _workspace.Stacks.ToList();
            var libraries = _workspace.LibraryBindings.ToList();
            var stackProfiles = _workspace.Stacks.SelectMany(s => s.Steps).Select(st => Tuple.Create(st, st.ProfileId)).ToList();
            var groups = _workspace.VariableGroups.ToList();
            var profileGroups = _workspace.Profiles.Select(p => Tuple.Create(p, p.VariableGroupId)).ToList();

            change();
            if (_save())
                return true;

            _workspace.Bindings = bindings;
            _workspace.Customs = customs;
            _workspace.Profiles = profiles;
            _workspace.Stacks = stacks;
            _workspace.LibraryBindings = libraries;
            foreach (var pair in stackProfiles)
                pair.Item1.ProfileId = pair.Item2;
            _workspace.VariableGroups = groups;
            foreach (var pair in profileGroups)
                pair.Item1.VariableGroupId = pair.Item2;
            revert?.Invoke();
            return false;
        }
    }
}
