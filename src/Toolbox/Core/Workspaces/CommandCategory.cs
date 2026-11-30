using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Toolbox.Core.Workspaces
{
    /// <summary>
    /// Nhóm việc của một lệnh (chạy, test, build, migrate, thiết bị, script, khác) để bản đồ lệnh cho agent và người dùng
    /// gom lệnh theo việc thay vì theo tool. Hàm thuần, chỉ nhìn chữ: không chạy lệnh, không đọc file.
    /// </summary>
    public static class CommandCategory
    {
        public const string Test = "test";
        public const string Build = "build";
        public const string Migrate = "migrate";
        public const string Run = "run";
        public const string Device = "device";
        public const string Script = "script";
        public const string Other = "other";

        /// <summary>Mọi nhóm, theo thứ tự hiển thị.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Run, Test, Build, Migrate, Device, Script, Other };

        private static readonly (string Category, string[] Words)[] Rules =
        {
            (Test, new[] { "test", "tests", "spec", "check", "lint", "verify", "e2e" }),
            (Build, new[] { "build", "compile", "pack", "publish", "bundle" }),
            (Migrate, new[] { "migrate", "migration", "migrations", "ef", "db", "seed" }),
            (Run, new[] { "dev", "start", "serve", "run", "watch", "up" }),
            (Device, new[] { "modbus", "plc", "serial", "sim", "flash" }),
        };

        /// <summary>Cổng COM (com, com3...) là việc với thiết bị; so cả token, nên "compose" hay "commit" không khớp.</summary>
        private static readonly Regex ComPort = new Regex("^com[0-9]*$", RegexOptions.Compiled);

        private static readonly Regex Separators = new Regex(@"[:\-_./\\\s""']+", RegexOptions.Compiled);

        /// <summary>Từ quá chung ("run-tests", "dotnet run"): chỉ dùng khi không còn từ nào khác khớp.</summary>
        private static readonly HashSet<string> Weak = new HashSet<string> { "run" };

        /// <summary>
        /// Nhóm của lệnh. Tách <paramref name="id"/> thành từng từ (theo <c>: - _ . / \</c> và khoảng trắng) rồi lấy từ đầu tiên,
        /// tính từ trái, khớp một nhóm: <c>up:db</c> là run (không phải migrate), <c>db:seed</c> là migrate. Riêng <c>run</c> là từ yếu,
        /// chỉ dùng khi không có từ nào khác khớp: <c>run-tests</c> là test. So cả từ nên
        /// <c>setup</c> không phải run và <c>dbg</c> không phải migrate. Id không khớp thì xét tiếp <paramref name="command"/>; chỉ truyền
        /// lệnh riêng của mục (launchSettings, task, script), vì lệnh sinh từ template như <c>npm run {id}</c> không nói thêm gì.
        /// Không khớp gì: <see cref="Script"/> nếu mục đến từ script trong repo (<paramref name="fromScript"/>), không thì <see cref="Other"/>.
        /// </summary>
        public static string Classify(string id, string command = null, bool fromScript = false)
        {
            return Match(id) ?? Match(command) ?? (fromScript ? Script : Other);
        }

        private static string Match(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var tokens = Separators.Split(text.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToList();
            return First(tokens.Where(t => !Weak.Contains(t))) ?? First(tokens.Where(Weak.Contains));
        }

        private static string First(IEnumerable<string> tokens)
        {
            foreach (var token in tokens)
            {
                if (ComPort.IsMatch(token))
                    return Device;
                foreach (var (category, words) in Rules)
                    if (Array.IndexOf(words, token) >= 0)
                        return category;
            }
            return null;
        }
    }
}
