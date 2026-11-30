using System.Collections.Generic;
using Toolbox.Core.Workspaces;
using Toolbox.Ui;
using Toolbox.Views;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>Câu lý do và nút sửa trên dòng lệnh của tab Chạy, và cỡ giao diện tự động.</summary>
    public class RunTabReadinessTests
    {
        private static readonly List<ReadinessIssue> Issues = new List<ReadinessIssue>
        {
            new ReadinessIssue { Code = "missing_command:make", Fix = ReadinessFix.EditTool, FixText = "Mở tool", TargetId = "make" },
            new ReadinessIssue { Code = "missing_secret:MODBUS_KEY", Title = "Nhóm biến \"Gateway\" cần nhập MODBUS_KEY, API_TOKEN",
                                 Fix = ReadinessFix.EnterVariables, FixText = "Nhập biến", TargetId = "g1" },
            new ReadinessIssue { Code = "missing_tool:vspe", Fix = ReadinessFix.AttachTool, FixText = "Gắn tool…", TargetId = "vspe" },
        };

        [Fact]
        public void Describe_NoiRoViecThieu()
        {
            Assert.Null(ReadinessText.Describe(null));
            Assert.Contains("make", ReadinessText.Describe("missing_command:make"));
            Assert.Contains("MODBUS_KEY", ReadinessText.Describe("missing_secret:MODBUS_KEY"));
        }

        [Fact]
        public void FixFor_KhopDungMa_RoiTheoTenSecret()
        {
            Assert.Equal("make", ReadinessText.FixFor("missing_command:make", Issues).TargetId);
            // Secret thứ hai của nhóm: mã của khung chỉ mang tên đầu, vẫn phải ra đúng nhóm.
            Assert.Equal("g1", ReadinessText.FixFor("missing_secret:API_TOKEN", Issues).TargetId);
            Assert.Null(ReadinessText.FixFor("missing_cwd:src", Issues));
        }

        [Fact]
        public void FixLabel_SecretGhiTenBien()
        {
            var fix = ReadinessText.FixFor("missing_secret:MODBUS_KEY", Issues);
            Assert.Equal("Nhập MODBUS_KEY", ReadinessText.FixLabel("missing_secret:MODBUS_KEY", fix));
            Assert.Equal("Mở tool", ReadinessText.FixLabel("missing_command:make", Issues[0]));
        }

        [Fact]
        public void Summary_GomTheoLoai()
        {
            Assert.Equal("Thiếu make. Thư viện chưa có tool vspe. Chưa nhập MODBUS_KEY, API_TOKEN.", ReadinessText.Summary(Issues));
        }

        [Theory]
        [InlineData(1000, 1.0)]
        [InlineData(1180, 1.0)]
        [InlineData(1536, 1.3)]
        [InlineData(2560, 1.4)]
        public void UiScale_TuDongTheoBeRong(double width, double expected)
        {
            Assert.Equal(expected, UiScale.ForWidth(width), 3);
        }

        [Fact]
        public void UiScale_ChonCoDinhVaVongLai()
        {
            Assert.Equal(1.2, UiScale.Effective(1.2, 3000), 3);
            Assert.Equal(1.0, UiScale.Cycle(UiScale.Auto), 3);
            Assert.Equal(UiScale.Auto, UiScale.Cycle(1.5), 3);
            Assert.Equal(1.4, UiScale.Larger(1.3), 3);
            Assert.Equal(1.0, UiScale.Smaller(1.0), 3);
            Assert.Equal("Cỡ chữ: Tự động (130%)", UiScale.Label(UiScale.Auto, 1536));
        }
    }
}
