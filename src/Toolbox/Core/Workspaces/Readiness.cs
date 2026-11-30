using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    public enum ReadinessFix
    {
        /// <summary>Không có nút sửa tự động; chỉ cần đọc lời giải thích.</summary>
        None,
        RelocateWorkspace,
        /// <summary>Gỡ tool khỏi workspace (tool không còn trong thư viện).</summary>
        UnbindTool,
        /// <summary>Mở tool trong Thư viện để sửa đường dẫn hoặc lệnh.</summary>
        EditTool,
        /// <summary>Tool cần chạy bộ cài kèm theo.</summary>
        InstallTool,
        /// <summary>Mở profile hỏng để sửa hoặc xoá.</summary>
        OpenProfile,
        /// <summary>Mở workflow có bước hỏng.</summary>
        OpenWorkflow,
        /// <summary>Gắn một tool có sẵn (hoặc đăng ký mới) thay cho tool máy này chưa có; mọi chỗ dùng trỏ sang tool đó.</summary>
        AttachTool,
        /// <summary>Mở nhóm biến ở tab Biến để nhập secret còn thiếu.</summary>
        EnterVariables,
    }

    public enum ReadinessLevel { Warning, Error }

    /// <summary>Một thứ còn thiếu trên máy này để workspace chạy được, kèm cách sửa.</summary>
    public sealed class ReadinessIssue
    {
        public ReadinessLevel Level { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public ReadinessFix Fix { get; set; }
        public string FixText { get; set; }

        /// <summary>Id tool, profile hoặc workflow liên quan (tuỳ <see cref="Fix"/>).</summary>
        public string TargetId { get; set; }

        /// <summary>
        /// Mã máy đọc được, dạng <c>loại:đối-tượng</c> (<c>missing_tool:npm</c>, <c>missing_command:make</c>...), để agent biết
        /// phải nhờ người dùng làm gì mà không cần đọc câu tiếng Việt. Các loại ở <see cref="ReadinessCodes"/>.
        /// </summary>
        public string Code { get; set; }
    }

    /// <summary>Loại mã của <see cref="ReadinessIssue.Code"/> và <see cref="CommandReadiness.Reason"/>.</summary>
    public static class ReadinessCodes
    {
        public const string MissingWorkspace = "missing_workspace";
        public const string MissingTool = "missing_tool";
        public const string InstallTool = "install_tool";
        public const string MissingCommand = "missing_command";
        public const string MissingPath = "missing_path";
        public const string MissingCwd = "missing_cwd";
        public const string MissingSecret = "missing_secret";
        public const string BrokenProfile = "broken_profile";
        public const string BrokenWorkflow = "broken_workflow";
        /// <summary>Lệnh của thư mục chưa đăng ký làm workspace: chỉ xem được, không chạy được.</summary>
        public const string NotRegistered = "not_registered";

        public static string Of(string kind, string target) => string.IsNullOrEmpty(target) ? kind : kind + ":" + target;
    }

    /// <summary>Một lệnh chạy được ngay trên máy này không (<see cref="Ready"/>), và nếu không thì vì sao (<see cref="Reason"/>, một mã).</summary>
    public sealed class CommandReadiness
    {
        public static readonly CommandReadiness Ok = new CommandReadiness(null);

        public CommandReadiness(string reason) => Reason = reason;

        public bool Ready => Reason == null;
        public string Reason { get; }
    }

    /// <summary>
    /// Kiểm một workspace có chạy được trên máy này không (sau khi nhận gói của đồng nghiệp, hoặc sau khi đổi máy):
    /// thư mục còn không, tool mất đường dẫn hay cần cài, lệnh gốc có trên PATH không, profile và workflow có trỏ vào thứ không còn không.
    /// Trả danh sách kèm cách sửa; danh sách rỗng nghĩa là sẵn sàng.
    /// </summary>
    public static class Readiness
    {
        /// <param name="library">Thư viện tool đang dùng.</param>
        /// <param name="commandExists">Lệnh (tên chương trình) có chạy được không; mặc định tìm trên PATH. Truyền vào để test.</param>
        public static List<ReadinessIssue> Check(Workspace workspace, ToolStore library, Func<string, bool> commandExists = null)
        {
            var issues = new List<ReadinessIssue>();
            commandExists = commandExists ?? OnPath;

            if (!workspace.PathExists)
                issues.Add(new ReadinessIssue
                {
                    Level = ReadinessLevel.Error, Title = "Không tìm thấy thư mục workspace",
                    Detail = "Thư mục đã đổi tên, di chuyển hoặc chưa có trên máy này. Lệnh không chạy được cho tới khi trỏ lại.",
                    Fix = ReadinessFix.RelocateWorkspace, FixText = "Trỏ lại thư mục",
                    Code = ReadinessCodes.MissingWorkspace,
                });

            // Tool workspace cần mà thư viện máy này chưa có: một dòng cho mỗi tool, kể luôn những chỗ dùng nó,
            // thay vì để từng profile và workflow tự báo hỏng với nút sửa không giải quyết được gì.
            var missing = library == null ? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase) : MissingTools(workspace, library);
            foreach (var pair in missing)
            {
                var name = workspace.LibraryBindings?.Find(b => string.Equals(b.ToolId, pair.Key, StringComparison.OrdinalIgnoreCase))?.Name;
                var detail = "Workspace dùng tool này nhưng thư viện của máy này chưa có, thường gặp khi nhận gói hoặc đổi máy. "
                             + "Gắn một tool có sẵn trong thư viện hoặc đăng ký tool mới, mọi chỗ dùng sẽ trỏ sang tool đó.";
                if (pair.Value.Count > 0)
                    detail += " Đang dùng ở: " + string.Join(", ", pair.Value) + ".";
                issues.Add(new ReadinessIssue
                {
                    Level = ReadinessLevel.Error, Title = $"Máy này chưa có tool \"{(string.IsNullOrWhiteSpace(name) ? pair.Key : name)}\"",
                    Detail = detail, Fix = ReadinessFix.AttachTool, FixText = "Gắn tool…", TargetId = pair.Key,
                    Code = ReadinessCodes.Of(ReadinessCodes.MissingTool, pair.Key),
                });
            }

            foreach (var binding in workspace.Bindings)
            {
                var tool = library?.Find(binding.ToolId);
                if (tool != null)
                    CheckTool(tool, issues, commandExists);
            }

            // Secret chưa nhập: một dòng cho mỗi nhóm biến đang được dùng, nút sửa mở thẳng nhóm đó ở tab Biến.
            var secretGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in workspace.VariableGroups ?? new List<VariableGroup>())
            {
                var needs = group.Variables.Where(v => v != null && v.NeedsInput).Select(v => v.Name).ToList();
                var users = VariableGroups.UsedBy(workspace, group.Id);
                if (needs.Count == 0 || users.Count == 0)
                    continue;
                secretGroups.Add(group.Id);
                issues.Add(new ReadinessIssue
                {
                    Level = ReadinessLevel.Warning, Title = $"Nhóm biến \"{group.Label}\" cần nhập {string.Join(", ", needs)}",
                    Detail = "Giá trị secret không đi theo gói chia sẻ, mỗi máy tự nhập một lần. Đang dùng ở: "
                             + string.Join(", ", users.Select(p => $"profile \"{p.Label}\"")) + ".",
                    Fix = ReadinessFix.EnterVariables, FixText = "Nhập biến", TargetId = group.Id,
                    Code = ReadinessCodes.Of(ReadinessCodes.MissingSecret, needs[0]),
                });
            }

            if (library != null)
            {
                using (StackResolver.UseLibrary(library))
                {
                    foreach (var profile in workspace.Profiles)
                    {
                        var resolved = StackResolver.Resolve(workspace, new StackStep
                        {
                            Kind = profile.Kind, ActionId = profile.ActionId, VariantId = profile.VariantId, ProfileId = profile.Id,
                        }, 0, library);
                        if (resolved.IsBroken && !CoveredAbove(workspace, resolved, missing, secretGroups))
                            issues.Add(new ReadinessIssue
                            {
                                Level = ReadinessLevel.Warning, Title = $"Profile \"{profile.Label}\" không dùng được",
                                Detail = resolved.Problem, Fix = ReadinessFix.OpenProfile, FixText = "Mở profile", TargetId = profile.Id,
                                Code = ReadinessCodes.Of(ReadinessCodes.BrokenProfile, profile.Id),
                            });
                    }
                    foreach (var stack in workspace.Stacks)
                    {
                        var planProblem = StackPlan.Validate(stack);
                        if (planProblem != null)
                            issues.Add(new ReadinessIssue
                            {
                                Level = ReadinessLevel.Warning, Title = $"Workflow \"{stack.Label}\" cấu hình sai",
                                Detail = planProblem, Fix = ReadinessFix.OpenWorkflow, FixText = "Mở workflow", TargetId = stack.Id,
                                Code = ReadinessCodes.Of(ReadinessCodes.BrokenWorkflow, stack.Id),
                            });
                        var broken = StackResolver.ResolveAll(workspace, stack, library)
                            .Where(r => r.IsBroken && !CoveredAbove(workspace, r, missing, secretGroups)).ToList();
                        if (broken.Count > 0)
                            issues.Add(new ReadinessIssue
                            {
                                Level = ReadinessLevel.Warning, Title = $"Workflow \"{stack.Label}\" có {broken.Count} bước hỏng",
                                Detail = $"Bước {broken[0].Index + 1}: {broken[0].Problem}", Fix = ReadinessFix.OpenWorkflow, FixText = "Mở workflow", TargetId = stack.Id,
                                Code = ReadinessCodes.Of(ReadinessCodes.BrokenWorkflow, stack.Id),
                            });
                    }
                }
            }
            return issues;
        }

        /// <summary>
        /// Id tool mà binding, profile hoặc bước workflow của workspace trỏ tới nhưng thư viện không có, kèm tên các profile và
        /// workflow dùng nó (để người dùng biết gắn tool xong thì những gì chạy lại được).
        /// </summary>
        internal static Dictionary<string, List<string>> MissingTools(Workspace workspace, ToolStore library)
        {
            var missing = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            bool IsMissing(string kind) =>
                !string.IsNullOrWhiteSpace(kind) && !ProfileKind.IsRef(kind) && !string.Equals(kind, TaskKey.Custom, StringComparison.OrdinalIgnoreCase)
                && library.Find(kind) == null;
            void Note(string kind, string user)
            {
                if (!IsMissing(kind))
                    return;
                if (!missing.TryGetValue(kind, out var users))
                    missing[kind] = users = new List<string>();
                if (user != null && !users.Contains(user))
                    users.Add(user);
            }

            foreach (var binding in workspace.Bindings)
                Note(binding.ToolId, null);
            foreach (var profile in workspace.Profiles)
                Note(profile.Kind, $"profile \"{profile.Label}\"");
            foreach (var stack in workspace.Stacks)
                foreach (var step in stack.Steps ?? new List<StackStep>())
                    Note(StepKind(workspace, step), $"workflow \"{stack.Label}\"");
            return missing;
        }

        /// <summary>Tool thật của bước: bước chỉ ghi profile thì lấy tool của profile.</summary>
        private static string StepKind(Workspace workspace, StackStep step)
        {
            if (!string.IsNullOrEmpty(step.ProfileId))
            {
                var profile = workspace.Profiles.Find(p => string.Equals(p.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase));
                if (profile != null)
                    return profile.Kind;
            }
            return step.Kind;
        }

        /// <summary>Bước hoặc profile hỏng chỉ vì tool chưa có hoặc secret chưa nhập: đã có dòng riêng ở trên, không báo lặp.</summary>
        private static bool CoveredAbove(Workspace workspace, ResolvedStep resolved, Dictionary<string, List<string>> missing, HashSet<string> secretGroups)
        {
            var step = resolved.Step;
            if (step == null)
                return false;
            if (missing.ContainsKey(StepKind(workspace, step) ?? ""))
                return true;
            var profile = string.IsNullOrEmpty(step.ProfileId) ? null
                : workspace.Profiles.Find(p => string.Equals(p.Id, step.ProfileId, StringComparison.OrdinalIgnoreCase));
            var groupId = profile?.VariableGroupId;
            return !string.IsNullOrEmpty(groupId) && secretGroups.Contains(groupId)
                   && resolved.Problem == VariableGroups.Resolve(workspace, groupId).Error;
        }

        private static void CheckTool(ToolEntry tool, List<ReadinessIssue> issues, Func<string, bool> commandExists)
        {
            if (tool.CanInstall)
            {
                issues.Add(new ReadinessIssue
                {
                    Level = ReadinessLevel.Error, Title = $"Tool \"{tool.Name}\" cần cài",
                    Detail = "Gói có kèm bộ cài; chạy bộ cài rồi dùng được.", Fix = ReadinessFix.InstallTool, FixText = "Cài đặt", TargetId = tool.Id,
                    Code = ReadinessCodes.Of(ReadinessCodes.InstallTool, tool.Id),
                });
                return;
            }

            if (tool.IsCommand)
            {
                var program = FirstToken(tool.Command);
                if (program != null && !commandExists(program))
                    issues.Add(new ReadinessIssue
                    {
                        Level = ReadinessLevel.Error, Title = $"Lệnh \"{program}\" không có trên máy này",
                        Detail = $"Tool \"{tool.Name}\" chạy lệnh này. Cài chương trình đó hoặc thêm vào PATH.",
                        Fix = ReadinessFix.EditTool, FixText = "Mở tool", TargetId = tool.Id,
                        Code = ReadinessCodes.Of(ReadinessCodes.MissingCommand, program),
                    });
                return;
            }

            if (!string.IsNullOrWhiteSpace(tool.Path) && !tool.PathExists)
                issues.Add(new ReadinessIssue
                {
                    Level = ReadinessLevel.Error, Title = $"Tool \"{tool.Name}\" mất đường dẫn",
                    Detail = "File hoặc thư mục của tool không còn ở đường dẫn đã đăng ký trên máy này. Bấm \"Trỏ lại\" ở dòng của tool trong Thư viện để Toolbox tìm lại file.",
                    Fix = ReadinessFix.EditTool, FixText = "Mở trong Thư viện", TargetId = tool.Id,
                    Code = ReadinessCodes.Of(ReadinessCodes.MissingPath, tool.Id),
                });
        }

        /// <summary>
        /// Một lệnh cụ thể (action của tool, profile, lệnh riêng) có chạy được ngay trên máy này không, theo thứ tự: thư mục
        /// workspace còn không, thư mục chạy còn không, tool có trong thư viện và dùng được không (như <see cref="Check"/>),
        /// chương trình đầu dòng lệnh có không (đường dẫn tương đối thì tính từ thư mục chạy), và nhóm biến gắn kèm có secret nào
        /// chưa có giá trị trên máy này không (gói chia sẻ chỉ mang tên secret). Chỉ đọc đĩa và PATH, không chạy tiến trình.
        /// </summary>
        /// <param name="tool">Tool của lệnh; null với lệnh riêng không thuộc tool nào, hoặc khi tool không còn trong thư viện.</param>
        /// <param name="toolId">Id tool khi lệnh thuộc một tool (để báo <c>missing_tool</c> nếu <paramref name="tool"/> null); null nếu không.</param>
        /// <param name="cwd">Thư mục chạy tuyệt đối.</param>
        /// <param name="commandLine">Dòng lệnh sẽ chạy (đã điền template); null thì bỏ qua bước kiểm chương trình.</param>
        public static CommandReadiness ForCommand(Workspace workspace, ToolEntry tool, string toolId, string cwd, string commandLine,
            VariableGroup group = null, Func<string, bool> commandExists = null)
        {
            commandExists = commandExists ?? OnPath;
            if (workspace != null && !workspace.PathExists)
                return new CommandReadiness(ReadinessCodes.MissingWorkspace);
            if (!string.IsNullOrEmpty(cwd) && !Directory.Exists(cwd))
                return new CommandReadiness(ReadinessCodes.Of(ReadinessCodes.MissingCwd, RelativeTo(workspace, cwd)));

            if (tool == null && !string.IsNullOrEmpty(toolId))
                return new CommandReadiness(ReadinessCodes.Of(ReadinessCodes.MissingTool, toolId));
            if (tool != null)
            {
                var issues = new List<ReadinessIssue>();
                CheckTool(tool, issues, commandExists);
                if (issues.Count > 0)
                    return new CommandReadiness(issues[0].Code);
            }

            var program = FirstToken(commandLine);
            if (program != null && !ProgramExists(program, cwd, commandExists))
                return new CommandReadiness(ReadinessCodes.Of(ReadinessCodes.MissingCommand, program));

            var secret = group?.Variables?.FirstOrDefault(v => v != null && v.Secret && string.IsNullOrEmpty(v.Enc) && string.IsNullOrEmpty(v.Value));
            if (secret != null)
                return new CommandReadiness(ReadinessCodes.Of(ReadinessCodes.MissingSecret, secret.Name));
            return CommandReadiness.Ok;
        }

        /// <summary>Chương trình có không: đường dẫn tương đối (<c>scripts\x.cmd</c>) tính từ thư mục chạy; còn lại như <see cref="OnPath"/>.</summary>
        private static bool ProgramExists(string program, string cwd, Func<string, bool> commandExists)
        {
            var name = Environment.ExpandEnvironmentVariables(program);
            if (name.IndexOfAny(new[] { '\\', '/' }) >= 0 && !Path.IsPathRooted(name) && !string.IsNullOrEmpty(cwd))
            {
                try
                {
                    var full = Path.Combine(cwd, name);
                    return File.Exists(full) || Directory.Exists(full);
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }
            return commandExists(program);
        }

        /// <summary>Đường dẫn tương đối so với gốc workspace nếu nằm trong đó (để mã lý do không lộ đường dẫn máy); không thì giữ nguyên.</summary>
        private static string RelativeTo(Workspace workspace, string path)
        {
            var root = workspace?.ResolvedPath?.TrimEnd('\\', '/');
            return !string.IsNullOrEmpty(root) && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
                ? path.Substring(root.Length + 1)
                : path;
        }

        /// <summary>Chương trình đầu tiên của dòng lệnh ("npm run dev" → npm; có dấu nháy thì lấy trong nháy).</summary>
        public static string FirstToken(string commandLine)
        {
            var text = (commandLine ?? "").Trim();
            if (text.Length == 0)
                return null;
            if (text[0] == '"')
            {
                var end = text.IndexOf('"', 1);
                return end > 1 ? text.Substring(1, end - 1) : text.Trim('"');
            }
            var space = text.IndexOf(' ');
            return space < 0 ? text : text.Substring(0, space);
        }

        private static readonly string[] Builtins = { "cmd", "echo", "dir", "set", "start", "powershell", "pwsh", "type", "cd", "copy", "del", "mkdir", "where", "ping" };

        /// <summary>Có thể chạy tên này không: đường dẫn tồn tại, lệnh dựng sẵn của shell, hoặc có trên PATH (thử các đuôi chạy được).</summary>
        public static bool OnPath(string program)
        {
            if (string.IsNullOrWhiteSpace(program))
                return false;
            var name = Environment.ExpandEnvironmentVariables(program);
            if (Builtins.Contains(name, StringComparer.OrdinalIgnoreCase))
                return true;
            if (name.IndexOfAny(new[] { '\\', '/' }) >= 0)
                return File.Exists(name) || Directory.Exists(name);

            var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM").Split(';').Where(e => e.Length > 0).ToList();
            var names = Path.HasExtension(name) ? new[] { name } : new[] { name }.Concat(extensions.Select(e => name + e)).ToArray();
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Select(d => d.Trim().Trim('"'))
                .Where(d => d.Length > 0)
                .Any(d =>
                {
                    try { return names.Any(n => File.Exists(Path.Combine(d, n))); }
                    catch (ArgumentException) { return false; }
                });
        }
    }
}
