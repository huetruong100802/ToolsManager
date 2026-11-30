using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Toolbox.Core.Workspaces
{
    /// <summary>Một dòng của bản đồ lệnh: id gọi được bằng <c>run</c>, nguồn, nhóm, mô tả ngắn, và lý do bị chặn (null nếu chạy được).</summary>
    public sealed class MapCommand
    {
        /// <summary><c>profile:x</c>, <c>stack:x</c>, <c>custom:x</c>, <c>tool:x</c>, <c>action:kind:x</c>; thư mục chưa đăng ký: <c>detected:kind:x</c>.</summary>
        public string Id { get; set; }
        /// <summary>profile, workflow, custom, library, hoặc kind của tool sinh ra action (npm, make, compose...).</summary>
        public string Source { get; set; }
        public string Category { get; set; }
        public string Description { get; set; }
        /// <summary>Mã lý do (<see cref="ReadinessCodes"/>); null nếu chạy được ngay.</summary>
        public string Reason { get; set; }
        public bool Ready => Reason == null;
    }

    /// <summary>Kết quả quét một thư mục chưa đăng ký: các lệnh (chỉ để xem) và cờ hết giờ quét.</summary>
    public sealed class FolderMap
    {
        public List<MapCommand> Commands { get; } = new List<MapCommand>();
        public bool Truncated { get; set; }
    }

    /// <summary>
    /// Bản đồ lệnh của một workspace cho agent (MCP <c>overview</c>): mọi profile, workflow, lệnh riêng, tool thư viện và action
    /// của tool đã gắn, mỗi mục một id ổn định, một nhóm (<see cref="CommandCategory"/>) và trạng thái chạy được hay không
    /// (<see cref="Readiness.ForCommand"/>). Thứ tự: profile, workflow, lệnh riêng, tool, action. Chỉ đọc đĩa và PATH, không chạy gì.
    /// </summary>
    public static class CommandMap
    {
        public const int MaxDescription = 100;

        public const string ProfilePrefix = "profile";
        public const string StackPrefix = "stack";
        public const string CustomPrefix = "custom";
        public const string ToolPrefix = "tool";
        public const string ActionPrefix = "action";
        /// <summary>Lệnh của thư mục chưa đăng ký: không bao giờ chạy được qua <c>run</c>.</summary>
        public const string DetectedPrefix = "detected";

        public static List<MapCommand> ForWorkspace(Workspace ws, ToolStore library, Func<string, bool> commandExists = null)
        {
            var exists = Memo(commandExists ?? Readiness.OnPath);
            var list = new List<MapCommand>();
            using (StackResolver.UseLibrary(library))
            {
                foreach (var profile in ws.Profiles)
                    list.Add(FromProfile(ws, profile, library, exists));
                foreach (var stack in ws.Stacks)
                    list.Add(FromStack(ws, stack, library, exists));
                foreach (var custom in ws.Customs)
                    list.Add(FromCustom(ws, custom, exists));

                var actions = new List<MapCommand>();
                foreach (var binding in ws.Bindings)
                {
                    var entry = StackResolver.FindTool(binding.ToolId, library);
                    if (entry == null)
                    {
                        list.Add(new MapCommand
                        {
                            Id = ToolPrefix + ":" + binding.ToolId, Source = "library", Category = CommandCategory.Other,
                            Description = binding.ToolId, Reason = ReadinessCodes.Of(ReadinessCodes.MissingTool, binding.ToolId),
                        });
                        continue;
                    }
                    if (!entry.IsCommand && !entry.IsSourceOnly)
                    {
                        list.Add(new MapCommand
                        {
                            Id = ToolPrefix + ":" + entry.Id, Source = "library",
                            Category = CommandCategory.Classify(entry.Id + " " + Text.Fold(entry.Name ?? "")),
                            Description = Short(string.IsNullOrWhiteSpace(entry.Description) ? entry.Name : entry.Name + ": " + entry.Description),
                            Reason = Readiness.ForCommand(ws, entry, entry.Id, null, null, null, exists).Reason,
                        });
                        continue;
                    }
                    actions.AddRange(FromActions(ws, binding, entry, ActionPrefix, exists));
                }
                list.AddRange(actions);
            }
            return list;
        }

        /// <summary>
        /// Lệnh của một thư mục chưa đăng ký làm workspace, theo <see cref="WorkspaceDetector.DetectAll"/> chạy ngay lúc gọi.
        /// Mọi mục bị chặn: lý do thật nếu có (thiếu chương trình...), không thì <see cref="ReadinessCodes.NotRegistered"/>.
        /// </summary>
        public static FolderMap ForFolder(string folder, Func<string, bool> commandExists = null, TimeSpan? budget = null)
        {
            var exists = Memo(commandExists ?? Readiness.OnPath);
            var map = new FolderMap();
            var scan = WorkspaceDetector.DetectAll(folder, budget);
            map.Truncated = scan.Truncated;
            var ws = new Workspace { Id = "", Name = WorkspaceDetector.SuggestName(folder), Path = folder };
            foreach (var detection in scan.Detections)
            {
                var entry = ToolCatalog.FindEntry(detection.Kind);
                if (entry == null)
                {
                    var preset = ToolPresets.Find(detection.Kind);
                    entry = preset == null ? null : ToolPresets.ToEntry(preset);
                }
                if (entry == null)
                    continue;
                var binding = new ToolBinding { ToolId = detection.Kind, Cwd = detection.Cwd };
                foreach (var command in FromActions(ws, binding, entry, DetectedPrefix, exists))
                {
                    command.Reason = command.Reason ?? ReadinessCodes.NotRegistered;
                    map.Commands.Add(command);
                }
            }
            return map;
        }

        /// <summary>
        /// Tách id của bản đồ thành loại cho <c>run</c> và phần còn lại. <c>action:kind:x</c> cho <paramref name="kind"/> và
        /// <paramref name="rest"/> = id action (có thể chứa dấu <c>:</c>, ví dụ <c>up:db</c>). Sai dạng thì false.
        /// </summary>
        public static bool TryParseId(string id, out string type, out string kind, out string rest)
        {
            type = kind = rest = null;
            var text = (id ?? "").Trim();
            var colon = text.IndexOf(':');
            if (colon <= 0)
                return false;
            type = text.Substring(0, colon).ToLowerInvariant();
            var tail = text.Substring(colon + 1);
            switch (type)
            {
                case ProfilePrefix:
                case StackPrefix:
                case CustomPrefix:
                case ToolPrefix:
                    rest = tail;
                    return rest.Length > 0;
                case ActionPrefix:
                case DetectedPrefix:
                    var second = tail.IndexOf(':');
                    if (second <= 0)
                        return false;
                    kind = tail.Substring(0, second);
                    rest = tail.Substring(second + 1);
                    return rest.Length > 0;
                default:
                    type = null;
                    return false;
            }
        }

        private static MapCommand FromProfile(Workspace ws, Profile profile, ToolStore library, Func<string, bool> exists)
        {
            var custom = ProfileKind.IsCustom(profile.Kind);
            var asks = profile.PendingAsks.Count;
            // Profile hỏi giá trị lúc chạy: điền tạm để kiểm phần còn lại; agent truyền answers khi chạy thật.
            var answers = Enumerable.Repeat("x", asks).ToList();
            var resolved = StackResolver.Resolve(ws, new StackStep
            {
                Kind = profile.Kind, ActionId = profile.ActionId, VariantId = profile.VariantId, ProfileId = profile.Id,
            }, 0, library, answers);
            var group = string.IsNullOrWhiteSpace(profile.VariableGroupId) ? null : VariableGroups.Find(ws, profile.VariableGroupId);
            var tool = custom ? null : StackResolver.FindTool(profile.Kind, library);
            var toolId = custom ? null : profile.Kind;

            string reason;
            if (resolved.IsBroken)
                reason = BrokenReason(ws, tool, toolId, group, ReadinessCodes.Of(ReadinessCodes.BrokenProfile, profile.Id));
            else
                reason = Readiness.ForCommand(ws, tool, toolId, resolved.Spec.Cwd, resolved.Spec.CommandLine, group, exists).Reason;

            var what = custom ? "lệnh riêng " + profile.RefId : (profile.Kind + " " + (profile.ActionId ?? "")).Trim();
            var desc = (profile.Label ?? profile.Id) + " (" + what + ")" + (asks > 0 ? $", hỏi {asks} giá trị lúc chạy" : "");
            return new MapCommand
            {
                Id = ProfilePrefix + ":" + profile.Id,
                Source = "profile",
                Category = CommandCategory.Classify((profile.ActionId ?? "") + " " + Text.Fold(profile.Label ?? ""), custom ? null : resolved.Spec?.CommandLine),
                Description = Short(desc),
                Reason = reason,
            };
        }

        private static MapCommand FromStack(Workspace ws, StackDef stack, ToolStore library, Func<string, bool> exists)
        {
            var steps = StackResolver.ResolveAll(ws, stack, library);
            string reason = null;
            if (steps.Any(s => s.IsBroken) || StackPlan.Validate(stack) != null)
                reason = ws.PathExists ? ReadinessCodes.Of(ReadinessCodes.BrokenWorkflow, stack.Id) : ReadinessCodes.MissingWorkspace;
            else
                foreach (var step in steps)
                {
                    var custom = ProfileKind.IsCustom(step.Step.Kind) || string.Equals(step.Step.Kind, TaskKey.Custom, StringComparison.OrdinalIgnoreCase);
                    var tool = custom ? null : StackResolver.FindTool(step.Step.Kind, library);
                    reason = Readiness.ForCommand(ws, tool, custom ? null : step.Step.Kind, step.Spec.Cwd, step.Spec.CommandLine, null, exists).Reason;
                    if (reason != null)
                        break;
                }

            // Workflow thường là "bật cả hệ thống", nên không khớp nhóm nào thì coi là run.
            var category = CommandCategory.Classify(stack.Id + " " + Text.Fold(stack.Label ?? ""));
            return new MapCommand
            {
                Id = StackPrefix + ":" + stack.Id,
                Source = "workflow",
                Category = category == CommandCategory.Other ? CommandCategory.Run : category,
                Description = Short($"{stack.Label ?? stack.Id} ({stack.Steps.Count} bước: {string.Join(", ", steps.Select(s => s.Label))})"),
                Reason = reason,
            };
        }

        private static MapCommand FromCustom(Workspace ws, CustomCommand custom, Func<string, bool> exists)
        {
            var resolved = StackResolver.ResolveCustom(ws, new StackStep { Kind = TaskKey.Custom, ActionId = custom.Id });
            var reason = resolved.IsBroken
                ? BrokenReason(ws, null, null, null, ReadinessCodes.Of(ReadinessCodes.BrokenProfile, custom.Id))
                : Readiness.ForCommand(ws, null, null, resolved.Spec.Cwd, resolved.Spec.CommandLine, null, exists).Reason;
            return new MapCommand
            {
                Id = CustomPrefix + ":" + custom.Id,
                Source = "custom",
                Category = CommandCategory.Classify(custom.Id + " " + Text.Fold(custom.Label ?? ""), custom.CommandLine),
                Description = Short((custom.Label ?? custom.Id) + ": " + custom.CommandLine),
                Reason = reason,
            };
        }

        /// <summary>Action của một tool, trừ action gốc (lệnh trần kèm <c>{args}</c>, đã có ở <c>search type=tool</c>).</summary>
        private static IEnumerable<MapCommand> FromActions(Workspace ws, ToolBinding binding, ToolEntry entry, string prefix, Func<string, bool> exists)
        {
            var source = ToolDef.From(entry).ActionsFrom?.Source;
            var own = source?.HasOwnCommands == true;
            var fromScript = source?.Kind == SourceKind.Glob;
            var cwd = CommandBuilder.ToolCwd(ws, binding, entry);
            CommandReadiness toolReady = null;

            foreach (var action in ToolCatalog.ActionsFor(ws, binding, entry))
            {
                if (string.IsNullOrEmpty(action.Id))
                    continue;
                var variant = action.Default;
                var template = variant.Template ?? "";
                // Kiểm theo tool một lần; chỉ lệnh riêng của mục (script, launchSettings) mới cần kiểm lại chương trình đầu dòng.
                var ready = own || toolReady == null
                    ? Readiness.ForCommand(ws, entry, entry.Id, cwd, template, null, exists)
                    : toolReady;
                if (!own)
                    toolReady = ready;

                var needs = variant.Params.Where(p => p.Key != "args" && string.IsNullOrEmpty(p.Default)).Select(p => p.Key).ToList();
                var shown = template.Replace(" {args}", "");
                var desc = string.IsNullOrWhiteSpace(action.Description) ? shown : action.Description;
                if (needs.Count > 0)
                    desc += " (cần vals: " + string.Join(", ", needs) + ")";
                yield return new MapCommand
                {
                    Id = prefix + ":" + binding.ToolId + ":" + action.Id,
                    Source = binding.ToolId,
                    Category = CommandCategory.Classify(action.Id, own ? template : null, fromScript),
                    Description = Short(desc),
                    Reason = ready.Reason,
                };
            }
        }

        private static string BrokenReason(Workspace ws, ToolEntry tool, string toolId, VariableGroup group, string fallback)
        {
            if (!ws.PathExists)
                return ReadinessCodes.MissingWorkspace;
            if (tool == null && !string.IsNullOrEmpty(toolId))
                return ReadinessCodes.Of(ReadinessCodes.MissingTool, toolId);
            var secret = group?.Variables?.FirstOrDefault(v => v != null && v.Secret && string.IsNullOrEmpty(v.Enc) && string.IsNullOrEmpty(v.Value));
            return secret != null ? ReadinessCodes.Of(ReadinessCodes.MissingSecret, secret.Name) : fallback;
        }

        private static string Short(string text)
        {
            text = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length <= MaxDescription ? text : text.Substring(0, MaxDescription - 1) + "…";
        }

        /// <summary>Mỗi tên chương trình chỉ tra PATH một lần cho cả bản đồ.</summary>
        private static Func<string, bool> Memo(Func<string, bool> inner)
        {
            var cache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            return name =>
            {
                if (name == null)
                    return inner(null);
                if (!cache.TryGetValue(name, out var found))
                    cache[name] = found = inner(name);
                return found;
            };
        }
    }
}
