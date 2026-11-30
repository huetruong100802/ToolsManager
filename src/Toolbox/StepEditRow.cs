using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Toolbox.Core.Workspaces;

namespace Toolbox
{
    /// <summary>Một lệnh có thể làm bước: action của tool đã gắn, hoặc lệnh riêng.</summary>
    public sealed class StepTarget
    {
        public string Kind { get; set; }
        public string ActionId { get; set; }
        public string Display { get; set; }
        /// <summary>Null với lệnh riêng.</summary>
        public ActionDef Action { get; set; }
    }

    public sealed class ProfileOption
    {
        /// <summary>Null là dùng tham số mặc định.</summary>
        public Profile Profile { get; set; }
        public string Text { get; set; }
    }

    public sealed class WaitOption
    {
        public string Kind { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Một dòng bước trong trình sửa workflow; chọn lệnh thì danh sách profile/biến thể đổi theo.</summary>
    public sealed class StepEditRow : INotifyPropertyChanged
    {
        public static readonly IReadOnlyList<WaitOption> WaitChoices = new[]
        {
            new WaitOption { Kind = WaitKind.None, Text = "Bật rồi đi tiếp ngay" },
            new WaitOption { Kind = WaitKind.Port, Text = "Chờ cổng mở" },
            new WaitOption { Kind = WaitKind.Exit, Text = "Chờ lệnh thoát (mã 0)" },
            new WaitOption { Kind = WaitKind.Log, Text = "Chờ dòng log" },
        };

        private readonly Workspace _workspace;
        private StepTarget _target;
        private ProfileOption _profile;
        private VariantDef _variant;
        private WaitOption _wait = WaitChoices[0];
        private string _portText = "";
        private string _logText = "";
        private string _timeoutText = "";
        private string _needsText = "";
        private string _exportsText = "";
        private bool _graphMode;
        private int _group;
        private string _problem;
        private int _number;
        private IReadOnlyList<ProfileOption> _profiles = new ProfileOption[0];
        private IReadOnlyList<VariantDef> _variants = new VariantDef[0];

        public StepEditRow(Workspace workspace, IReadOnlyList<StepTarget> targets, StackStep step)
        {
            _workspace = workspace;
            Targets = targets;
            if (step == null)
                return;

            // Bước trỏ profile của lệnh riêng: đích là lệnh riêng mà profile tham chiếu (RefId).
            var actionId = step.ActionId;
            if (ProfileKind.IsCustom(step.Kind) && !string.IsNullOrEmpty(step.ProfileId))
                actionId = workspace.Profiles.Find(p => string.Equals(p.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase))?.RefId ?? actionId;
            _target = targets.FirstOrDefault(t => string.Equals(t.Kind, step.Kind, StringComparison.OrdinalIgnoreCase)
                                                  && string.Equals(t.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
            _wait = WaitChoices.FirstOrDefault(w => w.Kind == StackResolver.NormalizeWait(step.Wait)) ?? WaitChoices[0];
            _portText = step.Port > 0 ? step.Port.ToString() : "";
            _group = step.Group;
            _exportsText = string.Join(", ", step.Exports ?? new List<string>());
            StepId = step.Id;
            Retry = step.Retry;
            RetryDelaySec = step.RetryDelaySec;
            NeedsIds.AddRange(step.Needs ?? new List<string>());
            _logText = step.WaitLog ?? "";
            _timeoutText = step.TimeoutSec > 0 ? step.TimeoutSec.ToString() : "";
            Rebuild();
            if (_target != null)
            {
                _profile = _profiles.FirstOrDefault(p => p.Profile != null && string.Equals(p.Profile.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase))
                           ?? _profiles.FirstOrDefault();
                _variant = _variants.FirstOrDefault(v => string.Equals(v.Id, step.VariantId, StringComparison.OrdinalIgnoreCase))
                           ?? _variants.FirstOrDefault();
            }
            // Bước hỏng: giữ lý do để người dùng biết cần chọn lại gì.
            _problem = StackResolver.Resolve(workspace, step, 0).Problem;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Id của bước trong workflow (lưu vào <see cref="StackStep.Id"/>); người dùng không thấy, form tự cấp khi bật chạy theo phụ thuộc.</summary>
        public string StepId { get; set; }

        /// <summary>Thử lại khi lỗi (ADR-011 D3): form không có ô riêng, chỉ giữ nguyên để sửa bằng form không làm mất; sửa ở sơ đồ.</summary>
        public int Retry { get; set; }

        public int RetryDelaySec { get; set; }

        /// <summary>Id các bước mà bước này chờ. Nguồn thật; <see cref="NeedsText"/> chỉ là cách hiện bằng số bước.</summary>
        public List<string> NeedsIds { get; } = new List<string>();

        /// <summary>Nhóm song song của workflow cũ; form chỉ giữ nguyên để không làm mất khi sửa.</summary>
        public int Group
        {
            get => _group;
            set => _group = value;
        }

        /// <summary>Workflow đang chạy theo phụ thuộc: hiện ô "Chạy sau bước".</summary>
        public bool GraphMode
        {
            get => _graphMode;
            set
            {
                _graphMode = value;
                Raise(nameof(GraphMode));
                Raise(nameof(NeedsVisibility));
            }
        }

        public Visibility NeedsVisibility => _graphMode ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Tên biến bước này xuất cho các bước sau, cách nhau dấu phẩy ("API_URL, TOKEN_ID"). Để trống: không xuất.</summary>
        public string ExportsText
        {
            get => _exportsText;
            set
            {
                _exportsText = value ?? "";
                Raise(nameof(ExportsText));
            }
        }

        /// <summary>Số các bước phải xong trước, ví dụ "1, 3". Để trống: bắt đầu ngay khi workflow chạy.</summary>
        public string NeedsText
        {
            get => _needsText;
            set
            {
                _needsText = value ?? "";
                Raise(nameof(NeedsText));
            }
        }

        /// <summary>
        /// Đọc <see cref="NeedsText"/> theo số bước hiện tại của <paramref name="rows"/> và ghi vào <see cref="NeedsIds"/>.
        /// Chỉ nhận số của các bước đứng trước. Phải gọi trước khi đổi thứ tự hay xoá bước, kẻo số trỏ sai bước.
        /// </summary>
        public bool CommitNeeds(IReadOnlyList<StepEditRow> rows, out string error)
        {
            error = null;
            var ids = new List<string>();
            foreach (var token in _needsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(token, out var n) || n < 1 || n >= _number || n > rows.Count)
                {
                    error = _number <= 1
                        ? "bước đầu tiên không có bước nào đứng trước để chờ; xoá số ở ô \"Chạy sau bước\"."
                        : $"\"Chạy sau bước\" chỉ nhận số của các bước đứng trước (từ 1 đến {_number - 1}), đang là \"{token}\".";
                    return false;
                }
                var id = rows[n - 1].StepId;
                if (!string.IsNullOrEmpty(id) && !ids.Contains(id))
                    ids.Add(id);
            }
            NeedsIds.Clear();
            NeedsIds.AddRange(ids);
            return true;
        }

        /// <summary>Hiện lại <see cref="NeedsIds"/> bằng số bước hiện tại; phụ thuộc vào bước đã xoá thì bỏ.</summary>
        public void RefreshNeedsText(IReadOnlyList<StepEditRow> rows)
        {
            NeedsIds.RemoveAll(id => !rows.Any(r => r.StepId == id));
            NeedsText = string.Join(", ", NeedsIds.Select(id => rows.First(r => r.StepId == id).Number).OrderBy(n => n));
        }

        public IReadOnlyList<StepTarget> Targets { get; }

        public IReadOnlyList<WaitOption> WaitOptions => WaitChoices;

        public IReadOnlyList<ProfileOption> Profiles => _profiles;

        public IReadOnlyList<VariantDef> Variants => _variants;

        public int Number
        {
            get => _number;
            set
            {
                _number = value;
                Raise(nameof(Number));
            }
        }

        public StepTarget Target
        {
            get => _target;
            set
            {
                if (ReferenceEquals(_target, value))
                    return;
                _target = value;
                _problem = null;
                Rebuild();
                // Đổi ItemsSource làm ComboBox xả lựa chọn (đẩy null về setter, bị bỏ qua): chọn lại sau khi đã báo danh sách mới.
                Raise(nameof(Profiles));
                Raise(nameof(Variants));
                _profile = _profiles.FirstOrDefault();
                _variant = _variants.FirstOrDefault();
                Raise(nameof(Profile));
                Raise(nameof(Variant));
                Raise(nameof(ProfileVisibility));
                Raise(nameof(VariantVisibility));
                Raise(nameof(Problem));
                Raise(nameof(ProblemVisibility));
            }
        }

        public ProfileOption Profile
        {
            get => _profile;
            set
            {
                if (value == null)
                    return;
                _profile = value;
                _problem = null;
                Raise(nameof(Profile));
                Raise(nameof(VariantVisibility));
                Raise(nameof(Problem));
                Raise(nameof(ProblemVisibility));
            }
        }

        public VariantDef Variant
        {
            get => _variant;
            set
            {
                if (value == null)
                    return;
                _variant = value;
                Raise(nameof(Variant));
            }
        }

        public WaitOption Wait
        {
            get => _wait;
            set
            {
                _wait = value ?? WaitChoices[0];
                Raise(nameof(Wait));
                Raise(nameof(PortVisibility));
                Raise(nameof(LogVisibility));
                Raise(nameof(TimeoutVisibility));
            }
        }

        /// <summary>Chuỗi cần thấy trong output khi chờ dòng log.</summary>
        public string LogText
        {
            get => _logText;
            set
            {
                _logText = value ?? "";
                Raise(nameof(LogText));
            }
        }

        /// <summary>Hạn chờ (giây); để trống là mặc định.</summary>
        public string TimeoutText
        {
            get => _timeoutText;
            set
            {
                _timeoutText = value ?? "";
                Raise(nameof(TimeoutText));
            }
        }

        public string PortText
        {
            get => _portText;
            set
            {
                _portText = value ?? "";
                Raise(nameof(PortText));
            }
        }

        public string Problem => _problem;

        public Visibility ProblemVisibility => _problem == null ? Visibility.Collapsed : Visibility.Visible;

        public Visibility ProfileVisibility => _profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Có profile thì biến thể do profile quyết định, không chọn ở đây.</summary>
        public Visibility VariantVisibility =>
            _variants.Count > 1 && (_profile == null || _profile.Profile == null) ? Visibility.Visible : Visibility.Collapsed;

        public Visibility PortVisibility => _wait.Kind == WaitKind.Port ? Visibility.Visible : Visibility.Collapsed;

        public Visibility LogVisibility => _wait.Kind == WaitKind.Log ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Bước không chờ gì thì hạn chờ vô nghĩa.</summary>
        public Visibility TimeoutVisibility => _wait.Kind == WaitKind.None ? Visibility.Collapsed : Visibility.Visible;

        /// <summary>Bước theo lựa chọn hiện tại; null nếu chưa chọn lệnh hoặc cổng gõ sai (<paramref name="error"/> nói rõ).</summary>
        public StackStep ToStep(out string error)
        {
            error = null;
            if (_target == null)
            {
                error = "chưa chọn lệnh.";
                return null;
            }
            var port = 0;
            if (_portText.Trim().Length > 0)
            {
                if (!PortRules.TryParse(_portText, out port))
                {
                    error = PortRules.Check(_portText);
                    return null;
                }
            }
            var timeout = 0;
            if (_wait.Kind != WaitKind.None && _timeoutText.Trim().Length > 0
                && (!int.TryParse(_timeoutText.Trim(), out timeout) || timeout < 0 || timeout > StackStep.MaxTimeoutSec))
            {
                error = $"hạn chờ phải là số giây từ 0 đến {StackStep.MaxTimeoutSec}.";
                return null;
            }
            if (_wait.Kind == WaitKind.Log && _logText.Trim().Length == 0)
            {
                error = "chưa nhập chuỗi cần chờ trong log.";
                return null;
            }
            var exports = _exportsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var name in exports)
            {
                var nameError = StepExports.CheckName(name);
                if (nameError != null)
                {
                    error = nameError;
                    return null;
                }
            }
            var byProfile = _profile?.Profile;
            return new StackStep
            {
                Kind = _target.Kind,
                ActionId = _target.ActionId,
                ProfileId = byProfile?.Id,
                VariantId = byProfile == null && _variants.Count > 0 ? _variant?.Id : null,
                Wait = _wait.Kind == WaitKind.None ? null : _wait.Kind,
                // Cổng chỉ có nghĩa khi chờ cổng.
                Port = _wait.Kind == WaitKind.Port ? port : 0,
                WaitLog = _wait.Kind == WaitKind.Log ? _logText.Trim() : null,
                TimeoutSec = _wait.Kind == WaitKind.None ? 0 : timeout,
                // Chế độ phụ thuộc không dùng nhóm song song; chế độ cũ giữ nhóm để sửa workflow không làm mất nó.
                Group = _graphMode ? 0 : _group,
                Id = string.IsNullOrEmpty(StepId) ? null : StepId,
                Needs = _graphMode ? new List<string>(NeedsIds) : new List<string>(),
                Exports = exports,
                Retry = Retry,
                RetryDelaySec = RetryDelaySec,
            };
        }

        private void Rebuild()
        {
            if (_target != null && _target.Action == null && ProfileKind.IsCustom(_target.Kind))
            {
                // Lệnh riêng: không có action; profile chọn được là profile cùng loại trỏ tới đúng tool/lệnh này.
                var refOptions = new List<ProfileOption> { new ProfileOption { Text = "Tham số mặc định" } };
                refOptions.AddRange(_workspace.Profiles
                    .Where(p => string.Equals(p.Kind, _target.Kind, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(p.RefId, _target.ActionId, StringComparison.OrdinalIgnoreCase))
                    .Select(p => new ProfileOption { Profile = p, Text = p.Label }));
                _profiles = refOptions;
                _variants = new VariantDef[0];
                return;
            }
            if (_target?.Action == null)
            {
                _profiles = new ProfileOption[0];
                _variants = new VariantDef[0];
                return;
            }
            var options = new List<ProfileOption> { new ProfileOption { Text = "Tham số mặc định" } };
            options.AddRange(_workspace.Profiles
                .Where(p => string.Equals(p.Kind, _target.Kind, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(p.ActionId, _target.ActionId, StringComparison.OrdinalIgnoreCase))
                .Select(p => new ProfileOption { Profile = p, Text = p.Label }));
            _profiles = options;
            _variants = _target.Action.Variants.ToList();
        }

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
