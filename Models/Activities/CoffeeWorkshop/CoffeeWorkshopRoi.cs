using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TrustSP.Models.Activities.CoffeeWorkshop
{
    /// <summary>roi.json 反序列化 DTO。坐标为 1920x1080 客户区，rect=[x1,y1,x2,y2]。</summary>
    public class GameRoi
    {
        [JsonPropertyName("coordinateSystem")] public string CoordinateSystem { get; set; } = "";
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("orderBar")] public OrderBarRoi OrderBar { get; set; } = new();
        [JsonPropertyName("panelA")] public PanelARoi PanelA { get; set; } = new();
        [JsonPropertyName("panelB")] public PanelBRoi PanelB { get; set; } = new();
        [JsonPropertyName("nextButton")] public ButtonRoi NextButton { get; set; } = new();
        [JsonPropertyName("frothButton")] public FrothButtonRoi FrothButton { get; set; } = new();
        /// <summary>牛奶打发(Step4)判据：判断色带 + 指针色带重合 → 按一次空格；CoffeeBean 出现 = 下一位客人。</summary>
        [JsonPropertyName("froth")] public FrothRoi Froth { get; set; } = new();
        [JsonPropertyName("joystick")] public JoystickRoi Joystick { get; set; } = new();
        [JsonPropertyName("gauge")] public GaugeRoi Gauge { get; set; } = new();
        [JsonPropertyName("resetButton")] public ButtonRoi ResetButton { get; set; } = new();
        /// <summary>点过重置↺后必现的「重新制作」按钮：点它才回到第一位客人重开本单。</summary>
        [JsonPropertyName("remakeButton")] public ButtonRoi RemakeButton { get; set; } = new();
        [JsonPropertyName("stepLabel")] public StepLabelRoi StepLabel { get; set; } = new();
        [JsonPropertyName("coin")] public NamedRoi Coin { get; set; } = new();
        [JsonPropertyName("timer")] public NamedRoi Timer { get; set; } = new();
        [JsonPropertyName("entry")] public EntryRoi Entry { get; set; } = new();
        [JsonPropertyName("stamina")] public StaminaRoi Stamina { get; set; } = new();
        [JsonPropertyName("settlement")] public SettlementRoi Settlement { get; set; } = new();
        /// <summary>页面标题判定：第一页「咖啡豆」= CoffeeBean，第二页「基础配料选择」= BasicIngredientSelection。</summary>
        [JsonPropertyName("pageTitle")] public PageTitleRoi PageTitle { get; set; } = new();
    }

    /// <summary>页面标题判定配置（roi.json → pageTitle）。</summary>
    public class PageTitleRoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("threshold")] public double Threshold { get; set; } = 0.85;
        [JsonPropertyName("page1")] public TitleTemplateRoi Page1 { get; set; } = new();
        [JsonPropertyName("page2")] public TitleTemplateRoi Page2 { get; set; } = new();
    }

    public class TitleTemplateRoi
    {
        [JsonPropertyName("template")] public string Template { get; set; } = "";
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = System.Array.Empty<int>();
    }

    /// <summary>入口开始按钮（模板匹配，非坐标盲点）。</summary>
    public class EntryRoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("daily")] public EntryButtonRoi Daily { get; set; } = new();
        [JsonPropertyName("peak")] public EntryButtonRoi Peak { get; set; } = new();
        /// <summary>本轮要打的关卡 ID（可选）。>0 时入口处据此自动配置 NeedGrind（33671005 起为 true）；0=由外部注入。</summary>
        [JsonPropertyName("levelId")] public int LevelId { get; set; }
    }

    public class EntryButtonRoi
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("click")] public int[] Click { get; set; } = new int[2];
        [JsonPropertyName("template")] public string Template { get; set; } = "";
    }

    public class StaminaRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("costPerRound")] public int CostPerRound { get; set; }
        [JsonPropertyName("minToStart")] public int MinToStart { get; set; }
        [JsonPropertyName("note")] public string Note { get; set; } = "";
    }

    public class OrderBarRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("avatarSlotCenter")] public int[] AvatarSlotCenter { get; set; } = new int[2];
        [JsonPropertyName("itemSlotCentersX")] public int[] ItemSlotCentersX { get; set; } = new int[4];
        [JsonPropertyName("slotYCenter")] public int SlotYCenter { get; set; }
        [JsonPropertyName("slotWidth")] public int SlotWidth { get; set; } = 110;
        [JsonPropertyName("slotHeight")] public int SlotHeight { get; set; } = 130;
        [JsonPropertyName("cannyLow")] public int CannyLow { get; set; } = 80;
        [JsonPropertyName("cannyHigh")] public int CannyHigh { get; set; } = 200;
        [JsonPropertyName("emptyEdgeDensityThreshold")] public double EmptyEdgeDensityThreshold { get; set; } = 0.05;
        [JsonPropertyName("occupiedEdgeDensityThreshold")] public double OccupiedEdgeDensityThreshold { get; set; } = 0.065;
        [JsonPropertyName("templateScoreAccept")] public double TemplateScoreAccept { get; set; } = 0.55;
        [JsonPropertyName("templateScoreReview")] public double TemplateScoreReview { get; set; } = 0.45;
        [JsonPropertyName("stabileFramesRequired")] public int StabileFramesRequired { get; set; }
        [JsonPropertyName("slideInScale")] public double SlideInScale { get; set; }
        [JsonPropertyName("skipRightPxLastSlot")] public int SkipRightPxLastSlot { get; set; } = 20;
        [JsonPropertyName("avatarGoldRing")] public AvatarGoldRingRoi AvatarGoldRing { get; set; } = new();
        [JsonPropertyName("emptyNote")] public string EmptyNote { get; set; } = "";

        // ── 实测重标定（用户实测，1920x1080客户区）：两位客户 × 4 需求位，rect=[x1,y1,x2,y2] ──
        // 只预判"第二位客户"（第一位走后第二位升上来），第三位不用管。
        [JsonPropertyName("customerSlots")] public CustomerSlotsRoi CustomerSlots { get; set; } = new();
    }

    /// <summary>
    /// 客户需求位实测框。每行 4 个槽（槽1=豆，槽2=杯/基础配料，槽3=糖浆/基础配料，槽4=雪顶）。
    /// 只识别 Second（第二位客户）：第一位服务完后第二位升上来。
    /// </summary>
    public class CustomerSlotsRoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("first")] public CustomerRowRoi First { get; set; } = new();
        [JsonPropertyName("second")] public CustomerRowRoi Second { get; set; } = new();
        /// <summary>识别目标行：second=只预判第二位客户（默认），first=识别正在服务的第一位。</summary>
        [JsonPropertyName("targetRow")] public string TargetRow { get; set; } = "second";
    }

    public class CustomerRowRoi
    {
        [JsonPropertyName("slot1Bean")] public int[] Slot1Bean { get; set; } = new int[4];
        [JsonPropertyName("slot2CupOrBase")] public int[] Slot2CupOrBase { get; set; } = new int[4];
        [JsonPropertyName("slot3SyrupOrBase")] public int[] Slot3SyrupOrBase { get; set; } = new int[4];
        [JsonPropertyName("slot4Snowcap")] public int[] Slot4Snowcap { get; set; } = new int[4];

        public int[]? ByIndex(int i) => i switch
        {
            0 => Slot1, 1 => Slot2, 2 => Slot3, 3 => Slot4, _ => null
        };
        // 属性别名供 ByIndex 使用
        public int[] Slot1 => Slot1Bean;
        public int[] Slot2 => Slot2CupOrBase;
        public int[] Slot3 => Slot3SyrupOrBase;
        public int[] Slot4 => Slot4Snowcap;
    }

    /// <summary>头像槽金色环检测：不认是谁，只认当前客户标记。</summary>
    public class AvatarGoldRingRoi
    {
        [JsonPropertyName("hMin")] public int HMin { get; set; } = 20;
        [JsonPropertyName("hMax")] public int HMax { get; set; } = 40;
        [JsonPropertyName("sMin")] public int SMin { get; set; } = 100;
        [JsonPropertyName("vMin")] public int VMin { get; set; } = 120;
        [JsonPropertyName("ratioThreshold")] public double RatioThreshold { get; set; } = 0.10;
        [JsonPropertyName("note")] public string Note { get; set; } = "";
    }

    public class PanelARoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("beans")] public Dictionary<string, int[]> Beans { get; set; } = new();
        [JsonPropertyName("cups")] public Dictionary<string, int[]> Cups { get; set; } = new();
        [JsonPropertyName("selectedDotCheck")] public string SelectedDotCheck { get; set; } = "";
        [JsonPropertyName("selectedDot")] public SelectedDotRoi SelectedDot { get; set; } = new();
    }

    /// <summary>面板亮灯回执：点完等 waitMs 后同格右上角 30x30 平均亮度 > 阈值 = 已选。</summary>
    public class SelectedDotRoi
    {
        [JsonPropertyName("offsetXFromRight")] public int OffsetXFromRight { get; set; } = 67;
        [JsonPropertyName("offsetYFromTop")] public int OffsetYFromTop { get; set; } = 5;
        [JsonPropertyName("size")] public int Size { get; set; } = 30;
        [JsonPropertyName("brightnessThreshold")] public double BrightnessThreshold { get; set; } = 90;
        /// <summary>选中图标模板匹配阈值（0-1）：1yixuanzhong/yes 得分≥此值算已选。实测选中0.89~0.91、未选<0.4。</summary>
        [JsonPropertyName("selectedThreshold")] public double SelectedThreshold { get; set; } = 0.70;
        [JsonPropertyName("waitMsAfterClick")] public int WaitMsAfterClick { get; set; } = 150;
        [JsonPropertyName("maxRetries")] public int MaxRetries { get; set; } = 3;
    }

    public class PanelBRoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("base")] public Dictionary<string, int[]> Base { get; set; } = new();
        [JsonPropertyName("syrup")] public Dictionary<string, int[]> Syrup { get; set; } = new();
        [JsonPropertyName("snowcap")] public int[] Snowcap { get; set; } = new int[4];
    }

    public class ButtonRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("click")] public int[] Click { get; set; } = new int[2];
        [JsonPropertyName("note")] public string Note { get; set; } = "";
    }

    public class FrothButtonRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("activeWhiteRatio")] public double ActiveWhiteRatio { get; set; }
        [JsonPropertyName("whitePixelThreshold")] public int WhitePixelThreshold { get; set; } = 200;
        [JsonPropertyName("note")] public string Note { get; set; } = "";
    }

    /// <summary>
    /// 牛奶打发(Step4)判据（用户实测）：
    ///   · 打奶判断区 rect 内出现 judgeColor（efcf8a）色带；
    ///   · 指针区 rect 内出现 pointerColor（fff5c4）指针；
    ///   · 两条色带的 y 区间重合 = 到位 → 按一次空格；
    ///   · nextCustomerRect 内匹配到 CoffeeBean 模板 = 下一位客人（本单结束）。
    /// </summary>
    public class FrothRoi
    {
        [JsonPropertyName("note")] public string Note { get; set; } = "";
        [JsonPropertyName("judgeRect")] public int[] JudgeRect { get; set; } = new int[4];
        [JsonPropertyName("judgeColor")] public string JudgeColor { get; set; } = "efcf8a";
        [JsonPropertyName("pointerRect")] public int[] PointerRect { get; set; } = new int[4];
        [JsonPropertyName("pointerColor")] public string PointerColor { get; set; } = "fff5c4";
        /// <summary>逐通道颜色容差（0-255）。</summary>
        [JsonPropertyName("colorTolerance")] public int ColorTolerance { get; set; } = 26;
        /// <summary>一个色带至少要有多少像素才算"这个颜色在画面上"。</summary>
        [JsonPropertyName("minPixels")] public int MinPixels { get; set; } = 40;
        /// <summary>两次空格之间的最小间隔(ms)，防止色带停留时连点。</summary>
        [JsonPropertyName("pressCooldownMs")] public int PressCooldownMs { get; set; } = 320;
        /// <summary>单次打发外层硬上限(ms)，超了强制结束本段。</summary>
        [JsonPropertyName("maxSessionMs")] public int MaxSessionMs { get; set; } = 20000;
        [JsonPropertyName("nextCustomerRect")] public int[] NextCustomerRect { get; set; } = new int[4];
        [JsonPropertyName("nextCustomerTemplate")] public string NextCustomerTemplate { get; set; } = "CoffeeBean";
        [JsonPropertyName("nextCustomerThreshold")] public double NextCustomerThreshold { get; set; } = 0.70;
    }

    public class JoystickRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("center")] public int[] Center { get; set; } = new int[2];
    }

    public class GaugeRoi
    {
        /// <summary>控火槽全程 rect=[x1,y1,x2,y2]（游标不越界范围）。</summary>
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        /// <summary>"精确火候"文字标签区，仅用于阶段识别/日志锚点，非强判据。</summary>
        [JsonPropertyName("labelRect")] public int[] LabelRect { get; set; } = new int[4];
        [JsonPropertyName("pointerTemplate")] public string PointerTemplate { get; set; } = "";
        [JsonPropertyName("control")] public GaugeControlRoi Control { get; set; } = new();
        [JsonPropertyName("note")] public string Note { get; set; } = "";

        /// <summary>判停带 rect=[x1,y1,x2,y2]：长按空格游标上升，此带内出现 stopColor 即松手。</summary>
        [JsonPropertyName("perfectZone")] public int[] PerfectZone { get; set; } = new int[4];
        /// <summary>判停颜色十六进制（RGB，如 f6ecc3=米黄），内部转 BGR 逐通道容差比对。</summary>
        [JsonPropertyName("stopColor")] public string StopColor { get; set; } = "f6ecc3";
        /// <summary>判停颜色逐通道容差（0-255）。</summary>
        [JsonPropertyName("colorTolerance")] public int ColorTolerance { get; set; } = 28;
        /// <summary>判停带内命中像素占比阈值（0-1），超过即判定到位。</summary>
        [JsonPropertyName("hitRatio")] public double HitRatio { get; set; } = 0.25;
        /// <summary>牛奶打发槽全程 rect（与控火槽近似，备用）。</summary>
        [JsonPropertyName("frothSlotRect")] public int[] FrothSlotRect { get; set; } = new int[4];
    }

    public class GaugeControlRoi
    {
        [JsonPropertyName("periodMs")] public int PeriodMs { get; set; }
        [JsonPropertyName("deadZonePx")] public int DeadZonePx { get; set; }
        [JsonPropertyName("mode")] public string Mode { get; set; } = "";
        [JsonPropertyName("adaptiveToFrameDt")] public bool AdaptiveToFrameDt { get; set; }

        // ── 研磨 QTE 停点判定（规则文档 P_CoffeeConfig，均未写进 roi.json 时用下列默认值）──
        /// <summary>研磨会话硬上限(ms)：从 gauge 首次出现起算，到点自动退出，不看步骤名跳变。官方 GrindMaxTime=5000。</summary>
        [JsonPropertyName("maxDurationMs")] public int MaxDurationMs { get; set; } = 5000;
        /// <summary>settle 后收紧死区(px)：进入完美区后由 DeadZonePx 收紧到此值，把指针稳持在黄区中心。</summary>
        [JsonPropertyName("settleDeadZonePx")] public int SettleDeadZonePx { get; set; } = 2;
        /// <summary>settle 后拨杆幅度(px)：由默认 30 减到此值，宁可少动不可过冲。</summary>
        [JsonPropertyName("settlePushPx")] public int SettlePushPx { get; set; } = 12;
        /// <summary>进入完美区的初始死区阈值(px)，<=DeadZonePx 时判定已进入完美区。默认取 DeadZonePx。</summary>
        [JsonPropertyName("enterPerfectPx")] public int EnterPerfectPx { get; set; } = 4;
    }

    public class StepLabelRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("states")] public Dictionary<string, string> States { get; set; } = new();
    }

    public class NamedRoi
    {
        [JsonPropertyName("rect")] public int[] Rect { get; set; } = new int[4];
        [JsonPropertyName("note")] public string Note { get; set; } = "";
    }

    public class SettlementRoi
    {
        [JsonPropertyName("titleTemplate")] public string TitleTemplate { get; set; } = "";
        [JsonPropertyName("buttons")] public Dictionary<string, int[]> Buttons { get; set; } = new();
        [JsonPropertyName("offsetWarning")] public string OffsetWarning { get; set; } = "";
    }
}
