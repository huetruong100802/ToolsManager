using System;
using System.Collections.Generic;
using System.Linq;
using Toolbox.Core;
using Toolbox.Core.Workspaces;
using Xunit;

namespace Toolbox.Tests
{
    /// <summary>ADR-011 D1: phép sửa workflow dạng đồ thị (StackGraphEditor).</summary>
    public class StackGraphEditorTests
    {
        private static StackStep Step(string cmd, string id = null, params string[] needs) =>
            new StackStep { Kind = TaskKey.Custom, ActionId = cmd, Id = id, Needs = needs.ToList() };

        private static StackDef Def(params StackStep[] steps) => new StackDef { Id = "s", Label = "x", Steps = steps.ToList() };

        [Fact]
        public void Clone_ChepDuCacTruongVaTachKhoiBanGoc()
        {
            var src = new StackDef { Id = "s", Label = "x", Graph = true, OnFail = "stop", Steps = { Step("a", "a"), Step("b", "b", "a") } };
            src.Steps[1].WaitLog = "ready";
            src.Steps[1].TimeoutSec = 9;
            src.Steps[1].Exports.Add("URL");

            var copy = src.Clone();
            copy.Steps[1].Needs.Clear();

            Assert.True(copy.Graph);
            Assert.Equal("stop", copy.OnFail);
            Assert.Equal("ready", copy.Steps[1].WaitLog);
            Assert.Equal(9, copy.Steps[1].TimeoutSec);
            Assert.Equal(new[] { "URL" }, copy.Steps[1].Exports.ToArray());
            Assert.Equal(new[] { "a" }, src.Steps[1].Needs.ToArray());
        }

        [Fact]
        public void ToGraph_WorkflowTuanTu_MoiBuocChoBuocTruoc()
        {
            var graph = StackGraphEditor.ToGraph(Def(Step("a"), Step("b"), Step("c")));

            Assert.True(graph.Graph);
            Assert.Equal(new[] { "s1", "s2", "s3" }, graph.Steps.Select(s => s.Id).ToArray());
            Assert.Empty(graph.Steps[0].Needs);
            Assert.Equal(new[] { "s1" }, graph.Steps[1].Needs.ToArray());
            Assert.Equal(new[] { "s2" }, graph.Steps[2].Needs.ToArray());
            Assert.Null(StackPlan.Validate(graph));
        }

        [Fact]
        public void ToGraph_WorkflowCoNhom_GiuHanhViCu()
        {
            var def = Def(Step("a"), Step("b"), Step("c"), Step("d"));
            def.Steps[1].Group = 1;
            def.Steps[2].Group = 1;

            var graph = StackGraphEditor.ToGraph(def);

            Assert.Equal(new[] { "s1" }, graph.Steps[1].Needs.ToArray());
            Assert.Equal(new[] { "s1" }, graph.Steps[2].Needs.ToArray());
            Assert.Equal(new[] { "s2", "s3" }, graph.Steps[3].Needs.ToArray());
            Assert.All(graph.Steps, s => Assert.Equal(0, s.Group));
            Assert.Null(StackPlan.Validate(graph));
            Assert.Equal(1, def.Steps[1].Group);   // bản gốc không đổi
        }

        [Fact]
        public void ToGraph_WorkflowDoThi_GiuNeedsVaCapIdConThieu()
        {
            var def = Def(Step("a", "a"), Step("b"), Step("c", "c", "a"));
            def.Graph = true;

            var graph = StackGraphEditor.ToGraph(def);

            Assert.Equal("a", graph.Steps[0].Id);
            Assert.Equal("s1", graph.Steps[1].Id);
            Assert.Equal(new[] { "a" }, graph.Steps[2].Needs.ToArray());
            Assert.Empty(graph.Steps[1].Needs);
        }

        [Fact]
        public void ToGraph_NhomSai_NemLoi()
        {
            var def = Def(Step("a"), Step("b"), Step("c"));
            def.Steps[0].Group = 1;
            def.Steps[2].Group = 1;

            Assert.Throws<ArgumentException>(() => StackGraphEditor.ToGraph(def));
        }

        [Fact]
        public void Add_CapIdMoiKhongTrungVaKhongChoAi()
        {
            var def = Def(Step("a", "s1"), Step("b", "s3"));
            def.Graph = true;

            var step = StackGraphEditor.Add(def, Step("c", needs: "s1"));

            Assert.Equal("s2", step.Id);
            Assert.Empty(step.Needs);
            Assert.Equal(3, def.Steps.Count);
        }

        [Fact]
        public void Remove_GoBuocKhoiNeedsCuaCacBuocKhac()
        {
            var def = Def(Step("a", "a"), Step("b", "b"), Step("c", "c", "a", "b"));
            def.Graph = true;

            StackGraphEditor.Remove(def, 0);

            Assert.Equal(2, def.Steps.Count);
            Assert.Equal(new[] { "b" }, def.Steps[1].Needs.ToArray());
            Assert.Null(StackPlan.Validate(def));
        }

        [Fact]
        public void Move_HopLe_DoiChoVaGiuThuTuTopo()
        {
            var def = Def(Step("a", "a"), Step("b", "b"), Step("c", "c", "a"));
            def.Graph = true;

            Assert.Null(StackGraphEditor.Move(def, 1, 1));   // b xuống: c chỉ chờ a nên vẫn hợp lệ

            Assert.Equal(new[] { "a", "c", "b" }, def.Steps.Select(s => s.Id).ToArray());
        }

        [Fact]
        public void Move_PhaVoPhuThuoc_BaoLoiVaGiuNguyen()
        {
            var def = Def(Step("a", "a"), Step("b", "b", "a"));
            def.Graph = true;

            var up = StackGraphEditor.Move(def, 1, -1);     // b lên trước a, mà b chờ a
            var down = StackGraphEditor.Move(def, 0, 1);    // a xuống sau b, mà b chờ a
            var edge = StackGraphEditor.Move(def, 0, -1);

            Assert.NotNull(up);
            Assert.NotNull(down);
            Assert.NotNull(edge);
            Assert.Equal(new[] { "a", "b" }, def.Steps.Select(s => s.Id).ToArray());
        }

        [Fact]
        public void SetNeeds_ChiNhanBuocDungTruoc()
        {
            var def = Def(Step("a", "a"), Step("b", "b"), Step("c", "c"));
            def.Graph = true;

            Assert.Null(StackGraphEditor.SetNeeds(def, 2, new[] { "a", "B", "a" }));
            Assert.Equal(new[] { "a", "B" }, def.Steps[2].Needs.ToArray());

            Assert.NotNull(StackGraphEditor.SetNeeds(def, 0, new[] { "c" }));      // trỏ về sau
            Assert.NotNull(StackGraphEditor.SetNeeds(def, 1, new[] { "b" }));      // trỏ chính mình
            Assert.NotNull(StackGraphEditor.SetNeeds(def, 1, new[] { "khong-co" }));
            Assert.Empty(def.Steps[0].Needs);
            Assert.Null(StackPlan.Validate(def));
        }

        [Fact]
        public void StepFor_ProfileVaLenhRieng()
        {
            var custom = StackGraphEditor.StepFor(new CustomCommand { Id = "lint", Label = "Lint" });
            var profile = StackGraphEditor.StepFor(new Profile { Id = "p1", Kind = "git", ActionId = "status", VariantId = "v" });

            Assert.Equal(TaskKey.Custom, custom.Kind);
            Assert.Equal("lint", custom.ActionId);
            Assert.Equal("p1", profile.ProfileId);
            Assert.Equal("status", profile.ActionId);
        }

        [Theory]
        [InlineData("A, B", 2)]
        [InlineData("A;B  C", 3)]
        [InlineData("", 0)]
        [InlineData("A,a", 1)]
        public void ParseNames(string text, int count) => Assert.Equal(count, StackGraphEditor.ParseNames(text).Count);
    }
}
