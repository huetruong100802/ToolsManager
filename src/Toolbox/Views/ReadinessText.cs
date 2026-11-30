using System;
using System.Collections.Generic;
using System.Linq;
using Toolbox.Core.Workspaces;

namespace Toolbox.Views
{
    /// <summary>
    /// Đổi mã lý do (<see cref="ReadinessCodes"/>) thành câu ngắn cho dòng lệnh ở tab Chạy, và tìm việc sửa khớp trong danh sách
    /// của <see cref="Readiness.Check"/> để nút trên dòng lệnh làm đúng việc của nút trong khung Chưa sẵn sàng.
    /// </summary>
    public static class ReadinessText
    {
        /// <summary>Câu ngắn nói vì sao lệnh chưa chạy được; null nếu <paramref name="code"/> null.</summary>
        public static string Describe(string code)
        {
            if (code == null)
                return null;
            Split(code, out var kind, out var target);
            switch (kind)
            {
                case ReadinessCodes.MissingWorkspace: return "Không tìm thấy thư mục workspace trên máy này";
                case ReadinessCodes.MissingTool: return $"Thư viện máy này chưa có tool {target}";
                case ReadinessCodes.InstallTool: return $"Tool {target} cần cài trước";
                case ReadinessCodes.MissingCommand: return $"Máy này chưa có {target} (không thấy trên PATH)";
                case ReadinessCodes.MissingPath: return $"Tool {target} không còn ở đường dẫn đã đăng ký";
                case ReadinessCodes.MissingCwd: return $"Không thấy thư mục chạy {target}";
                case ReadinessCodes.MissingSecret: return $"Chưa nhập {target} trên máy này";
                case ReadinessCodes.BrokenProfile: return "Lệnh đã ghim trỏ vào thứ không còn";
                case ReadinessCodes.BrokenWorkflow: return "Workflow có bước hỏng";
                default: return code;
            }
        }

        /// <summary>
        /// Việc sửa cho mã lý do: khớp đúng mã trước, rồi khớp tool (thiếu lệnh của tool đó), rồi secret cùng tên trong nhóm biến.
        /// Null nếu không có việc nào sửa được (vd thư mục chạy không còn).
        /// </summary>
        public static ReadinessIssue FixFor(string code, IReadOnlyList<ReadinessIssue> issues)
        {
            if (code == null || issues == null)
                return null;
            var exact = issues.FirstOrDefault(i => string.Equals(i.Code, code, StringComparison.OrdinalIgnoreCase) && i.Fix != ReadinessFix.None);
            if (exact != null)
                return exact;
            Split(code, out var kind, out var target);
            if (kind == ReadinessCodes.MissingSecret)
                return issues.FirstOrDefault(i => i.Fix == ReadinessFix.EnterVariables
                                                  && (i.Title ?? "").IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0);
            if (kind == ReadinessCodes.MissingWorkspace)
                return issues.FirstOrDefault(i => i.Fix == ReadinessFix.RelocateWorkspace);
            return null;
        }

        /// <summary>Nhãn nút sửa trên dòng lệnh: cụ thể hơn nút chung của khung (Nhập MODBUS_KEY thay cho Nhập biến).</summary>
        public static string FixLabel(string code, ReadinessIssue fix)
        {
            if (fix == null)
                return null;
            Split(code, out var kind, out var target);
            if (kind == ReadinessCodes.MissingSecret && !string.IsNullOrEmpty(target))
                return "Nhập " + target;
            return fix.FixText;
        }

        /// <summary>
        /// Tóm tắt một dòng cho khung Chưa sẵn sàng khi thu gọn: gom chương trình thiếu, tool chưa có và secret chưa nhập,
        /// những việc khác đếm chung. Ví dụ: "Thiếu make, docker. Chưa nhập MODBUS_KEY."
        /// </summary>
        public static string Summary(IReadOnlyList<ReadinessIssue> issues)
        {
            if (issues == null || issues.Count == 0)
                return "";
            var programs = new List<string>();
            var tools = new List<string>();
            var secrets = new List<string>();
            var other = 0;
            foreach (var issue in issues)
            {
                Split(issue.Code ?? "", out var kind, out var target);
                switch (kind)
                {
                    case ReadinessCodes.MissingCommand: Add(programs, target); break;
                    case ReadinessCodes.MissingTool: Add(tools, target); break;
                    case ReadinessCodes.MissingSecret: Add(secrets, SecretNames(issue) ?? target); break;
                    default: other++; break;
                }
            }
            var parts = new List<string>();
            if (programs.Count > 0)
                parts.Add("Thiếu " + string.Join(", ", programs) + ".");
            if (tools.Count > 0)
                parts.Add("Thư viện chưa có tool " + string.Join(", ", tools) + ".");
            if (secrets.Count > 0)
                parts.Add("Chưa nhập " + string.Join(", ", secrets) + ".");
            if (other > 0)
                parts.Add(parts.Count == 0 ? $"{other} việc cần kiểm." : $"Và {other} việc khác.");
            return string.Join(" ", parts);
        }

        /// <summary>Tên mọi secret trong tiêu đề "Nhóm biến "X" cần nhập A, B" (mã chỉ mang tên đầu tiên).</summary>
        private static string SecretNames(ReadinessIssue issue)
        {
            const string marker = "cần nhập ";
            var title = issue.Title ?? "";
            var at = title.IndexOf(marker, StringComparison.Ordinal);
            return at < 0 ? null : title.Substring(at + marker.Length).Trim();
        }

        private static void Add(List<string> list, string value)
        {
            if (!string.IsNullOrEmpty(value) && !list.Contains(value, StringComparer.OrdinalIgnoreCase))
                list.Add(value);
        }

        private static void Split(string code, out string kind, out string target)
        {
            var colon = code.IndexOf(':');
            kind = colon < 0 ? code : code.Substring(0, colon);
            target = colon < 0 ? "" : code.Substring(colon + 1);
        }
    }
}
