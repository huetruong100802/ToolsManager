using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;

namespace Toolbox.Core
{
    /// <summary>Khi đóng gói lấy gì từ tool.</summary>
    public enum PackMode
    {
        /// <summary>Cả thư mục chứa file chạy (hoặc chính thư mục nếu path là thư mục).</summary>
        Folder,
        /// <summary>Chỉ file chạy.</summary>
        File,
        /// <summary>Chỉ gửi thông tin, không kèm file (vd: app phải cài đặt).</summary>
        None,
        /// <summary>App phải cài đặt: gửi kèm file bộ cài (<see cref="ToolEntry.Setup"/>), path giữ nguyên như None.</summary>
        Setup,
    }

    /// <summary>Cách giữ file của tool.</summary>
    public enum StoreMode
    {
        /// <summary>Path trỏ tới chỗ gốc của file.</summary>
        Link,
        /// <summary>Path trỏ tới bản chép trong thư viện Toolbox (không mất khi file gốc bị di chuyển).</summary>
        Copy,
    }

    [DataContract]
    public class ToolEntry
    {
        [DataMember(Name = "id", Order = 0)]
        public string Id { get; set; }

        [DataMember(Name = "name", Order = 1)]
        public string Name { get; set; }

        /// <summary>File chạy hoặc thư mục; cho phép biến môi trường như %ProgramFiles%.</summary>
        [DataMember(Name = "path", Order = 2)]
        public string Path { get; set; }

        [DataMember(Name = "args", Order = 3, EmitDefaultValue = false)]
        public string Args { get; set; }

        /// <summary>
        /// Lệnh chạy tại thư mục <see cref="Path"/>, vd: <c>python -m ai_autopilot</c>. Có lệnh thì tool là lệnh:
        /// Path là thư mục làm việc, không chép và không đóng gói (thư mục có thể chứa .env, DB).
        /// </summary>
        [DataMember(Name = "command", Order = 13, EmitDefaultValue = false)]
        public string Command { get; set; }

        [IgnoreDataMember]
        public bool IsCommand => !string.IsNullOrWhiteSpace(Command);

        /// <summary>
        /// Tool chỉ là nguồn lệnh đọc từ repo (script, task VS Code, launchSettings): không có lệnh gốc hay file riêng, mỗi lệnh
        /// tự đủ và chạy tại thư mục workspace. Không có gì trên đĩa để mất, nên thư viện không báo thiếu file.
        /// </summary>
        [IgnoreDataMember]
        public bool IsSourceOnly => !IsCommand && string.IsNullOrWhiteSpace(Path) && SuffixSource != null;

        /// <summary>
        /// Lệnh gốc để ghép hậu tố: <see cref="Command"/> nếu tool là lệnh, ngược lại file chạy đặt trong ngoặc kép;
        /// null nếu tool không có cả hai.
        /// </summary>
        [IgnoreDataMember]
        public string BaseCommand => IsCommand
            ? Command.Trim()
            : string.IsNullOrWhiteSpace(ResolvedPath) ? null : "\"" + ResolvedPath.Trim() + "\"";

        /// <summary>Nguồn hậu tố đọc trong thư mục chạy, vd script trong package.json (null nếu hậu tố lấy từ bảng khả năng).</summary>
        [DataMember(Name = "suffixSource", Order = 14, EmitDefaultValue = false)]
        public SuffixSource SuffixSource { get; set; }

        /// <summary>
        /// Lệnh lấy trợ giúp để quét hậu tố/cờ; <c>{base}</c> = <see cref="BaseCommand"/>, <c>{tokens}</c> = hậu tố đang quét (rỗng khi quét chính tool).
        /// Trống = <c>{base} {tokens} --help</c>. Đổi được cho tool có trợ giúp kiểu khác (ví dụ <c>{base} help {tokens}</c>).
        /// </summary>
        [DataMember(Name = "helpTemplate", Order = 15, EmitDefaultValue = false)]
        public string HelpTemplate { get; set; }

        [DataMember(Name = "description", Order = 4, EmitDefaultValue = false)]
        public string Description { get; set; }

        [DataMember(Name = "tags", Order = 5)]
        public List<string> Tags { get; set; } = new List<string>();

        [IgnoreDataMember]
        public PackMode Pack { get; set; } = PackMode.Folder;

        // Lưu enum dạng chuỗi ("folder"/"file"/"none"/"setup") cho dễ đọc khi mở tools.json.
        [DataMember(Name = "pack", Order = 6)]
        private string PackValue
        {
            get => Pack.ToString().ToLowerInvariant();
            set
            {
                if (string.IsNullOrEmpty(value))
                    Pack = PackMode.Folder;
                else if (Enum.TryParse(value, ignoreCase: true, out PackMode mode) && Enum.IsDefined(typeof(PackMode), mode))
                    Pack = mode;
                else
                    throw new SerializationException($"Giá trị pack không hợp lệ: \"{value}\" (chỉ nhận folder, file, none, setup).");
            }
        }

        /// <summary>File bộ cài (exe/msi) gửi kèm khi pack=setup. Trong gói là đường dẫn tương đối "id/...".</summary>
        [DataMember(Name = "setup", Order = 7, EmitDefaultValue = false)]
        public string Setup { get; set; }

        [IgnoreDataMember]
        public StoreMode Store { get; set; } = StoreMode.Link;

        // Mặc định link nên tools.json cũ không có trường này vẫn đọc đúng.
        [DataMember(Name = "store", Order = 8, EmitDefaultValue = false)]
        private string StoreValue
        {
            get => Store == StoreMode.Copy ? "copy" : null;
            set
            {
                if (string.IsNullOrEmpty(value) || string.Equals(value, "link", StringComparison.OrdinalIgnoreCase))
                    Store = StoreMode.Link;
                else if (string.Equals(value, "copy", StringComparison.OrdinalIgnoreCase))
                    Store = StoreMode.Copy;
                else
                    throw new SerializationException($"Giá trị store không hợp lệ: \"{value}\" (chỉ nhận link, copy).");
            }
        }

        /// <summary>Tên + dung lượng + SHA-256 của file chính, ghi khi đăng ký. Thư mục không có.</summary>
        [DataMember(Name = "fingerprint", Order = 9, EmitDefaultValue = false)]
        public string Fingerprint { get; set; }

        /// <summary>Ghi chú của agent: cách dùng, lưu ý.</summary>
        [DataMember(Name = "notes", Order = 10, EmitDefaultValue = false)]
        public string Notes { get; set; }

        [IgnoreDataMember]
        public DateTime? LastUsedAt { get; set; }

        // Lưu dạng ISO 8601 (UTC) thay vì định dạng /Date(...)/ của DataContractJsonSerializer.
        [DataMember(Name = "lastUsedAt", Order = 11, EmitDefaultValue = false)]
        private string LastUsedAtValue
        {
            get => LastUsedAt?.ToString("o", CultureInfo.InvariantCulture);
            set => LastUsedAt = string.IsNullOrEmpty(value)
                ? (DateTime?)null
                : DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }

        /// <summary>Số lần chạy qua MCP run_tool.</summary>
        [DataMember(Name = "runCount", Order = 12, EmitDefaultValue = false)]
        public int RunCount { get; set; }

        /// <summary>Ghim lên Trang chủ để mở nhanh.</summary>
        [DataMember(Name = "pinned", Order = 16, EmitDefaultValue = false)]
        public bool Pinned { get; set; }

        [IgnoreDataMember]
        public string ResolvedPath => Environment.ExpandEnvironmentVariables(Path ?? "");

        [IgnoreDataMember]
        public bool PathExists => File.Exists(ResolvedPath) || Directory.Exists(ResolvedPath);

        [IgnoreDataMember]
        public string ResolvedSetup => Environment.ExpandEnvironmentVariables(Setup ?? "");

        /// <summary>Máy này chưa có app nhưng có bộ cài đi kèm.</summary>
        [IgnoreDataMember]
        public bool CanInstall => Pack == PackMode.Setup && !PathExists && File.Exists(ResolvedSetup);

        public ToolEntry Clone()
        {
            var copy = (ToolEntry)MemberwiseClone();
            copy.Tags = new List<string>(Tags ?? new List<string>());
            copy.SuffixSource = SuffixSource?.Clone();
            return copy;
        }

        // DataContractJsonSerializer không chạy constructor/initializer khi đọc.
        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Tags == null)
                Tags = new List<string>();
        }
    }

    /// <summary>
    /// Nguồn hậu tố của tool, một trong ba dạng: <c>file</c> + <c>jsonPath</c> (khoá của object JSON),
    /// <c>file</c> + <c>pattern</c> (nhóm 1 của regex, mỗi dòng khớp một mục) hoặc <c>values</c> (danh sách ghi sẵn).
    /// <see cref="Template"/> có <c>{id}</c> cho tên mục; bỏ trống thì là lệnh gốc của tool cộng <c>{id}</c>.
    /// File luôn tương đối với thư mục chạy.
    /// </summary>
    [DataContract]
    public sealed class SuffixSource
    {
        [DataMember(Name = "file", Order = 0, EmitDefaultValue = false)]
        public string File { get; set; }

        [DataMember(Name = "jsonPath", Order = 1, EmitDefaultValue = false)]
        public string JsonPath { get; set; }

        [DataMember(Name = "pattern", Order = 2, EmitDefaultValue = false)]
        public string Pattern { get; set; }

        [DataMember(Name = "values", Order = 3, EmitDefaultValue = false)]
        public List<string> Values { get; set; }

        [DataMember(Name = "template", Order = 4, EmitDefaultValue = false)]
        public string Template { get; set; }

        /// <summary>Tên bộ đọc viết bằng code (xem <c>SourceReaders</c>); mỗi mục có lệnh riêng nên không cần template.</summary>
        [DataMember(Name = "reader", Order = 5, EmitDefaultValue = false)]
        public string Reader { get; set; }

        /// <summary>Mẫu tên file (vd. <c>*.ps1</c>); mỗi file khớp là một mục có lệnh riêng.</summary>
        [DataMember(Name = "glob", Order = 6, EmitDefaultValue = false)]
        public List<string> Glob { get; set; }

        /// <summary>Thư mục (tương đối với thư mục chạy) mà <see cref="Glob"/> tìm file; trống là chính thư mục chạy.</summary>
        [DataMember(Name = "folders", Order = 7, EmitDefaultValue = false)]
        public List<string> Folders { get; set; }

        /// <summary>Nguồn chỉ chỉnh được trong tools.json (pattern, values, glob, bộ đọc), không phải dạng file + jsonPath của form.</summary>
        public bool IsAdvanced =>
            !string.IsNullOrEmpty(Pattern) || (Values != null && Values.Count > 0)
            || !string.IsNullOrEmpty(Reader) || (Glob != null && Glob.Count > 0);

        public SuffixSource Clone()
        {
            var copy = (SuffixSource)MemberwiseClone();
            copy.Values = Values == null ? null : new List<string>(Values);
            copy.Glob = Glob == null ? null : new List<string>(Glob);
            copy.Folders = Folders == null ? null : new List<string>(Folders);
            return copy;
        }
    }
}
