using OpenCvSharp;
using System;

namespace TrustSP.Helpers.MiniMap
{
    /// <summary>
    /// 小地图模板匹配参数。
    ///
    /// ⚠️ 尺度（TemplateSizeCandidates）是白银之城特有的未知数，必须靠多尺度扫描标定：
    ///   - 同类游戏的小地图 156px 对应的世界范围是已知常数，可直接写死 RoughSize/ExactSize。
    ///   - 白银之城小地图 220px 对应多少世界范围未知 → 因此用候选尺寸列表扫描，取分数最高者。
    ///
    /// 当前候选基于：主城地图 1px = 30.501754 世界单位。
    ///   若小地图 220px 覆盖世界范围 R，则它在主城地图上占 R/30.501754 像素。
    ///   常见可能：覆盖 1000~8000 世界单位 → 33~262 地图像素。
    /// </summary>
    public static class MiniMapMatchConfig
    {
        /// <summary>小地图取值区边长（像素）。实测白银之城 1920×1080 下小地图直径 ≈ 220。</summary>
        public const int OriginalSize = 220;

        /// <summary>
        ///   核心未知数：小地图 220px 在主城地图上对应多少像素。
        /// 分两段扫描：
        ///   粗扫候选（少、粗）→ 先定位大致尺度
        ///   精扫候选（在粗扫最优附近加密）
        /// </summary>
        public static readonly int[] CoarseSizeCandidates = { 60, 110, 200, 360, 650, 1180 };

        /// <summary>粗扫命中后，在最优尺寸附近 ±40% 范围内加密扫描。</summary>
        public static readonly double[] FineSizeFactors = { 0.7, 0.85, 1.0, 1.18, 1.4 };

        /// <summary>粗匹配用的降采样比例（相对主城地图）。1/16 = 1632²，保证扫描速度。</summary>
        public const double CoarseDownsample = 0.0625;

        /// <summary>粗匹配局部搜索半径（粗图像素）。</summary>
        public const int CoarseSearchRadius = 30;

        /// <summary>精匹配局部搜索半径（精图像素）。</summary>
        public const int ExactSearchRadius = 40;

        /// <summary>单次定位的总超时（毫秒）。超时直接返回失败，不卡界面。</summary>
        public const int MatchTimeoutMs = 3000;

        /// <summary>
        /// 置信度阈值（NCC 相关系数，CCorrNormed 输出 0~1）。
        /// NCC 的典型分布：
        ///   完全不相关 ≈ 0.1~0.3
        ///   弱相关     ≈ 0.3~0.5
        ///   正确匹配   ≈ 0.5~0.85
        ///   完美匹配   ≈ 0.85+
        /// </summary>
        public const double MinConfidence = 0.35;

        /// <summary>
        /// 最优/次优 分数比下限。
        /// 真匹配时最优尺度会明显领先（常 1.2 倍以上）；
        /// 分数全平时说明模板与地图无对应关系。
        /// </summary>
        public const double MinScoreRatio = 1.10;

        /// <summary>位置跳变阈值（主城图像素）。超过则判定为定位失败。</summary>
        public const float JumpThreshold = 800f;

        /// <summary>坐标缓存时长（毫秒）。</summary>
        public const int CoordinateCacheMs = 900;

        // ────────────── 掩码参数（白银之城实测）──────────────

        /// <summary>
        /// 中心箭头挖除半径（小地图原尺寸像素，绝对值）。
        /// 白银之城箭头是固定 UI 像素（约 55px 直径），不随小地图直径缩放。
        /// </summary>
        public const int ArrowMaskRadiusPx = 30;

        /// <summary>视野锥挖掉的角度范围（度）。</summary>
        public const float SectorAngleSpan = 90f;

        /// <summary>边缘内缩比例（百分比）。</summary>
        public const int EdgeInsetRatio = 10;
    }
}
