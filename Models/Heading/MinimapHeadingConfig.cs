namespace TrustSP.Models.Heading
{
    /// <summary>
    /// 小地图朝向识别参数（挂 AppConfig.Heading，照 PositionCapture 先例；改后下次 Start 生效）。
    /// </summary>
    public sealed class MinimapHeadingConfig
    {
        /// <summary>粗匹配旋转步长（度）：0~360 每步生成一个旋转模板。</summary>
        public int RotationStepDeg { get; set; } = 10;

        /// <summary>细匹配步长（度），在粗匹配最优角 ±粗步长 内进行。</summary>
        public int FineStepDeg { get; set; } = 2;

        /// <summary>置信度阈值（0~1），低于判识别失败。</summary>
        public double MinConfidence { get; set; } = 0.60;

        /// <summary>箭头模板缩放目标尺寸（像素，长边）。须 ≤ 小地图裁剪图尺寸。</summary>
        public int ArrowTemplateSizePx { get; set; } = 48;

        /// <summary>
        /// 资产基准朝向（度）：YH_UI_map_location.png 中箭头默认指向（0=上,90=右,180=下,270=左）。
        /// 实际朝向 = 模板旋转角 + 本值。首测若有固定偏移只改这里。
        /// </summary>
        public int AssetBaseHeadingDeg { get; set; } = 270;

        /// <summary>匹配中心允许偏离小地图图中心的最大距离（像素）。箭头恒在中心，超出一律判失败。</summary>
        public int MaxArrowCenterOffsetPx { get; set; } = 50;

        /// <summary>实时检测循环周期（毫秒）。</summary>
        public int LoopIntervalMs { get; set; } = 100;
    }
}
