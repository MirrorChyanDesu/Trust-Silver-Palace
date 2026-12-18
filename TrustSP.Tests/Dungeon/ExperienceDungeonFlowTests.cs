using OpenCvSharp;
using System.Linq;
using TrustSP.Models.Dungeon;
using TrustSP.Models.Dungeon.Routes;
using TrustSP.Services.Dungeon;
using Xunit;

namespace TrustSP.Tests.Dungeon
{
    /// <summary>副本进本流程的纯逻辑校验：步骤表完整性 + ROI 换算 + 点击中心 + 各副本路线。</summary>
    public class ExperienceDungeonFlowTests
    {
        [Fact]
        public void Steps_覆盖完整进本链路且顺序正确()
        {
            var groups = ExperienceDungeonFlow.DungeonSteps;
            Assert.Equal(7, groups.Length);
            Assert.Equal(
                new[]
                {
                    "Nte_ExplorationGuide", "Nte_DungeonList", "Nte_ExperienceAndArmorCoin",
                    "Nte_ExperienceAndArmorCoin_Page", "Nte_Go", "Nte_HoudiniMagicStage", "Nte_Teleport"
                },
                groups.Select(s => s.Group).ToArray());
        }

        [Fact]
        public void Steps_仅探索指南与认证页为纯定位不点击()
        {
            var noClick = ExperienceDungeonFlow.DungeonSteps
                .Where(s => s.Action == StepAction.Verify)
                .Select(s => s.Group).ToArray();
            Assert.Equal(new[] { "Nte_ExplorationGuide", "Nte_ExperienceAndArmorCoin_Page" }, noClick);
        }

        [Theory]
        [InlineData(103, 28, 162, 65)]    // 探索指南
        [InlineData(73, 572, 58, 65)]     // 副本列表
        [InlineData(1726, 290, 68, 43)]   // 前往
        [InlineData(1539, 57, 258, 81)]   // 胡迪尼的魔术舞台
        [InlineData(1583, 928, 124, 56)]  // 传送
        public void Roi_均落在1920x1080画面内且尺寸为正(int x, int y, int w, int h)
        {
            var roi = new Rect(x, y, w, h);
            Assert.True(roi.Width > 0 && roi.Height > 0);
            Assert.True(roi.Right <= 1920 && roi.Bottom <= 1080);
        }

        [Fact]
        public void ClickCenter_取模板命中矩形中心()
        {
            var (x, y) = ExperienceDungeonFlow.ClickCenter(new Rect(100, 200, 40, 20));
            Assert.Equal(120, x);
            Assert.Equal(210, y);
        }

        [Fact]
        public void 四条材料本路线_结构一致且认证页不点击()
        {
            var routes = new[] { ExperienceRoute.Build(), AbilityMaterialRoute.Build(),
                                 ArcPlateRoute.Build(), EmptyCurtainRoute.Build() };
            foreach (var r in routes)
            {
                Assert.Equal(7, r.Steps.Count);
                Assert.Equal("Nte_ExplorationGuide", r.Steps[0].Group);
                Assert.Equal(StepAction.Verify, r.Steps[0].Action);
                Assert.Equal("Nte_Go", r.Steps[4].Group);
                Assert.Equal(StepAction.Verify, r.Steps[3].Action); // 认证页只校验
                Assert.Equal(StepAction.Teleport, r.Steps[6].Action);
            }
        }

        [Fact]
        public void 所有材料本ROI_均在画面内且为正()
        {
            var routes = new[] { ExperienceRoute.Build(), AbilityMaterialRoute.Build(),
                                 ArcPlateRoute.Build(), EmptyCurtainRoute.Build() };
            foreach (var step in routes.SelectMany(r => r.Steps))
            {
                Assert.True(step.Roi.Width > 0 && step.Roi.Height > 0, $"{step.Group} 宽高非正");
                Assert.True(step.Roi.Right <= 1920 && step.Roi.Bottom <= 1080, $"{step.Group} 越界");
            }
        }

        [Fact]
        public void 异象巡礼_四BOSS各有专属前往ROI且末尾有真正传送按钮()
        {
            Assert.Equal(4, PilgrimageRoute.Targets.Length);
            foreach (var target in PilgrimageRoute.Targets)
            {
                var steps = PilgrimageRoute.Build(target).Steps;
                Assert.Equal(8, steps.Count);
                Assert.Equal("Nte_AnomalyPilgrimage", steps[2].Group);
                Assert.Equal(StepAction.Verify, steps[3].Action); // 巡礼认证页不点击
                Assert.Equal("Nte_Go", steps[5].Group);
                Assert.Equal(StepAction.Click, steps[6].Action);      // ICO 只是选中 BOSS
                Assert.Equal("Nte_Teleport", steps[7].Group);         // 真正的传送按钮
                Assert.Equal(StepAction.Teleport, steps[7].Action);
            }
            var goRois = PilgrimageRoute.Targets
                .Select(t => PilgrimageRoute.Build(t).Steps[5].Roi).Distinct().Count();
            Assert.Equal(4, goRois);
        }

        [Fact]
        public void 异象追猎_七BOSS含三只需滚动且末尾有真正传送按钮()
        {
            Assert.Equal(7, HuntRoute.Targets.Length);
            foreach (var target in HuntRoute.Targets)
            {
                var steps = HuntRoute.Build(target).Steps;
                Assert.Equal(8, steps.Count);
                Assert.Equal("Nte_AnomalyHunt", steps[2].Group);
                Assert.Equal(StepAction.Verify, steps[3].Action);
                Assert.Equal(StepAction.Click, steps[6].Action);      // ICO 只是选中 BOSS
                Assert.Equal("Nte_Teleport", steps[7].Group);
                Assert.Equal(StepAction.Teleport, steps[7].Action);
            }
            // 这三个所在列表不吃滚轮、只认按住左键拖拽，必须是 DragDown
            var needDrag = HuntRoute.Targets
                .Where(t => HuntRoute.Build(t).Steps[4].Scroll == ScrollDirection.DragDown).ToArray();
            Assert.Equal(new[] { "海囚", "囿巢鸟", "斑蝶" }, needDrag);
            // 前四个 BOSS 不需要任何滚动
            var needWheel = HuntRoute.Targets
                .Where(t => HuntRoute.Build(t).Steps[4].Scroll == ScrollDirection.Down).ToArray();
            Assert.Empty(needWheel);
        }

        [Fact]
        public void 追加路线_所有ROI均在1920x1080内且斑蝶键名已修正()
        {
            var routes = PilgrimageRoute.Targets.Select(PilgrimageRoute.Build)
                .Concat(HuntRoute.Targets.Select(HuntRoute.Build));
            foreach (var step in routes.SelectMany(r => r.Steps))
            {
                Assert.True(step.Roi.Width > 0 && step.Roi.Height > 0, $"{step.Group} 宽高非正");
                Assert.True(step.Roi.Right <= 1920 && step.Roi.Bottom <= 1080, $"{step.Group} 越界");
            }
            var banDie = HuntRoute.Build("斑蝶").Steps;
            Assert.Contains(banDie, s => s.Group == "Nte_Hunt_BanDie");
            Assert.Contains(banDie, s => s.Group == "Nte_Hunt_BanDie_ICO");
        }
    }
}
