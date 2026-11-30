using System;
using System.IO;
using System.Runtime.Serialization;

namespace Toolbox.Core
{
    /// <summary>Cài đặt giao diện của người dùng, lưu ở settings.json trong thư mục dữ liệu. File hỏng hoặc thiếu thì dùng mặc định.</summary>
    [DataContract]
    public class Settings
    {
        /// <summary>"system" (theo Windows), "light" hoặc "dark".</summary>
        /// <summary>Tắt thông báo khi tác vụ chạy lâu kết thúc (mặc định bật).</summary>
        [DataMember(Name = "notifyOff", EmitDefaultValue = false)]
        public bool NotifyOff { get; set; }

        [DataMember(Name = "onboardingDismissed", EmitDefaultValue = false)]
        public bool OnboardingDismissed { get; set; }

        /// <summary>Đã đóng banner "Cài vào máy" ở Thư viện; không hiện lại.</summary>
        [DataMember(Name = "installBannerDismissed", EmitDefaultValue = false)]
        public bool InstallBannerDismissed { get; set; }

        /// <summary>Thứ tự dòng trong Thư viện: trống (theo tên), "recent" hoặc "pinned".</summary>
        [DataMember(Name = "librarySort", EmitDefaultValue = false)]
        public string LibrarySort { get; set; }

        /// <summary>Vị trí và kích thước cửa sổ lần trước, dạng "trái,trên,rộng,cao"; trống thì mở giữa màn hình.</summary>
        [DataMember(Name = "windowBounds", EmitDefaultValue = false)]
        public string WindowBounds { get; set; }

        [DataMember(Name = "windowMaximized", EmitDefaultValue = false)]
        public bool WindowMaximized { get; set; }

        [DataMember(Name = "theme", EmitDefaultValue = false)]
        public string Theme { get; set; }

        /// <summary>Cỡ giao diện cố định (1 = 100%); 0 hoặc không có là Tự động theo bề rộng cửa sổ (<see cref="Ui.UiScale"/>).</summary>
        [DataMember(Name = "uiScale", EmitDefaultValue = false)]
        public double UiScale { get; set; }

        /// <summary>Lệnh gọi CLI agent ở chế độ không tương tác, prompt đưa qua stdin. Trống = <see cref="Agents.AgentRunner.DefaultCommand"/>.</summary>
        [DataMember(Name = "agentCommand", EmitDefaultValue = false)]
        public string AgentCommand { get; set; }

        public static string DefaultPath => Path.Combine(DataDir.Root, "settings.json");

        /// <summary>Đọc, sửa rồi ghi lại trong một bước, để mỗi nơi chỉ đổi đúng phần của mình và không đè cài đặt do nơi khác vừa ghi.</summary>
        public static Settings Update(Action<Settings> change, string path = null)
        {
            var settings = Load(path);
            change(settings);
            settings.Save(path);
            return settings;
        }

        public static Settings Load(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path))
                    return new Settings();
                using (var stream = File.OpenRead(path))
                    return Json.Read<Settings>(stream) ?? new Settings();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SerializationException)
            {
                return new Settings();
            }
        }

        /// <summary>Ghi bằng file tạm rồi thay thế. Lỗi ghi bị bỏ qua: cài đặt không đáng làm hỏng thao tác của người dùng.</summary>
        public void Save(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                var temp = path + ".tmp";
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                    Json.Write(stream, this);
                if (File.Exists(path))
                    File.Replace(temp, path, destinationBackupFileName: null);
                else
                    File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }
    }
}
