using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-011 D5: dòng thời gian của lần chạy.</summary>
    [Collection("ChayTienTrinh")]
    public class StackTimelineTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

        private static List<DateTime?> L(params DateTime?[] items) => items.ToList();

        [Fact]
        public void Compute_ThanhTheoTiLeVaBuocDangChayKeoToiBayGio()
        {
            var bars = StackTimeline.Compute(L(T0, T0.AddSeconds(10), null), L(T0.AddSeconds(10), null, null), T0, T0.AddSeconds(40), out var span);

            Assert.Equal(TimeSpan.FromSeconds(40), span);
            Assert.True(bars[0].Drawn);
            Assert.Equal(0, bars[0].From, 6);
            Assert.Equal(0.25, bars[0].To, 6);
            Assert.Equal(0.25, bars[1].From, 6);
            Assert.Equal(1, bars[1].To, 6);   // còn chạy: tới "bây giờ"
            Assert.False(bars[2].Drawn);      // chưa bắt đầu
        }

        [Fact]
        public void Compute_LanChayNhieuGio_VanVuaMotBeRong()
        {
            var bars = StackTimeline.Compute(L(T0, T0.AddHours(3)), L(T0.AddHours(3), T0.AddHours(7)), T0, T0.AddHours(8), out var span);

            Assert.Equal(TimeSpan.FromHours(7), span);
            Assert.Equal(3.0 / 7, bars[1].From, 6);
            Assert.Equal(1, bars[1].To, 6);
            Assert.True(StackTimeline.TickStep(span) >= TimeSpan.FromHours(1));
        }

        [Fact]
        public void Compute_KhongCoBuocNaoBatDau_KhoangToiThieuMotGiay()
        {
            StackTimeline.Compute(L(null, null), L(null, null), T0, T0.AddMinutes(5), out var span);

            Assert.Equal(TimeSpan.FromSeconds(1), span);
        }

        [Theory]
        [InlineData(4, 1)]
        [InlineData(40, 5)]
        [InlineData(600, 120)]
        [InlineData(7 * 3600, 3600 * 1)]
        public void TickStep_KhongQuaTamVach(int spanSeconds, int maxStepSeconds)
        {
            var step = StackTimeline.TickStep(TimeSpan.FromSeconds(spanSeconds));

            Assert.True(spanSeconds / step.TotalSeconds <= 8);
            Assert.True(step.TotalSeconds >= Math.Min(maxStepSeconds, 1));
        }

        [Fact]
        public void Run_GhiGioBatDauVaKetThucTungBuoc()
        {
            using (var dir = new TempDir())
            {
                var host = new TaskHost(dir.Combine("runs"));
                try
                {
                    var ws = new Workspace { Id = "w1", Name = "T", Path = dir.Path };
                    ws.Customs.Add(new CustomCommand { Id = "a", Label = "a", CommandLine = "ping -n 2 127.0.0.1 >nul" });
                    ws.Customs.Add(new CustomCommand { Id = "b", Label = "b", CommandLine = "echo b" });
                    var stack = new StackDef
                    {
                        Id = "s", Label = "x", Graph = true,
                        Steps =
                        {
                            new StackStep { Kind = TaskKey.Custom, ActionId = "a", Id = "a", Wait = WaitKind.Exit },
                            new StackStep { Kind = TaskKey.Custom, ActionId = "b", Id = "b", Wait = WaitKind.Exit, Needs = { "a" } },
                        },
                    };

                    var run = new StackRunner(host) { PollInterval = TimeSpan.FromMilliseconds(30) }.Start(ws, stack);
                    Assert.True(run.Completion.Wait(TimeSpan.FromSeconds(30)));

                    Assert.Equal(RunState.Succeeded, run.State);
                    foreach (var step in run.Steps)
                    {
                        Assert.NotNull(step.StartedAt);
                        Assert.NotNull(step.FinishedAt);
                        Assert.True(step.FinishedAt >= step.StartedAt);
                    }
                    Assert.True(run.Steps[1].StartedAt >= run.Steps[0].FinishedAt);   // b chờ a
                    Assert.True(run.Steps[0].StartedAt >= run.StartedAtUtc);
                }
                finally
                {
                    host.StopAll();
                    SpinWait.SpinUntil(() => host.Running().Count == 0, TimeSpan.FromSeconds(10));
                }
            }
        }
    }
}
