using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace TrustSP.Helpers
{
    /// <summary>
    /// 截图器纯 OpenCV 算子(按规范:图像处理归 Helpers\Imaging)。
    /// 除 FloodFill 原地修改外,一律不改入参;返回新 Mat 的调用方负责释放(红线3)。
    /// 注意:所有输出转回 BGR 3 通道 —— ImageHelper.MatToBitmapSource 对灰度图会错乱(像素格式硬编码 Bgra32)。
    /// </summary>
    public static class ScreenEditorOps
    {
        /// <summary>吸管:取一点 BGR。</summary>
        public static (byte r, byte g, byte b) PickColor(Mat bgr, int x, int y)
        {
            x = Math.Clamp(x, 0, bgr.Cols - 1);
            y = Math.Clamp(y, 0, bgr.Rows - 1);
            var v = bgr.At<Vec3b>(y, x);
            return (v.Item2, v.Item1, v.Item0);
        }

        /// <summary>
        /// [蚂蚁线专用] 由二值掩膜(255=选中)提取"贴像素外沿"的闭合边界,与 PS 蚂蚁线一致。
        /// 与 Cv2.FindContours 的区别:FindContours 的点在像素中心(蚂蚁线会内缩半像素),
        /// 本方法的点在像素外沿(±0.5 网格),蚂蚁线外沿 == 选区外沿 == 裁剪边界。
        /// </summary>
        public static List<System.Windows.Point[]> MaskEdgePolygons(Mat mask)
        {
            var result = new List<System.Windows.Point[]>();
            if (mask == null || mask.Empty() || mask.Type() != MatType.CV_8UC1) return result;
            int w = mask.Cols, h = mask.Rows;
            var data = new byte[w * h];
            System.Runtime.InteropServices.Marshal.Copy(mask.Data, data, 0, data.Length);
            byte At(int x, int y) => (uint)x < (uint)w && (uint)y < (uint)h ? data[y * w + x] : (byte)0;
            // 1) 选中像素与未选中邻居的公共边 → 边界小段(端点都落在 ±0.5 网格上)
            var segs = new List<(System.Windows.Point A, System.Windows.Point B)>();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (At(x, y) == 0) continue;
                    double L = x - 0.5, R = x + 0.5, T = y - 0.5, B = y + 0.5;
                    if (At(x, y - 1) == 0) segs.Add((new System.Windows.Point(L, T), new System.Windows.Point(R, T))); // 上
                    if (At(x, y + 1) == 0) segs.Add((new System.Windows.Point(L, B), new System.Windows.Point(R, B))); // 下
                    if (At(x - 1, y) == 0) segs.Add((new System.Windows.Point(L, T), new System.Windows.Point(L, B))); // 左
                    if (At(x + 1, y) == 0) segs.Add((new System.Windows.Point(R, T), new System.Windows.Point(R, B))); // 右
                }
            }
            if (segs.Count == 0) return result;
            // 2) 端点→段索引(端点×2 取整作为 key)
            static (int, int) Key(System.Windows.Point p) => ((int)Math.Round(p.X * 2), (int)Math.Round(p.Y * 2));
            var map = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < segs.Count; i++)
            {
                foreach (var k in new[] { Key(segs[i].A), Key(segs[i].B) })
                {
                    if (!map.TryGetValue(k, out var list)) map[k] = list = new List<int>();
                    list.Add(i);
                }
            }
            // 3) 小段首尾相连成闭合多边形
            var used = new bool[segs.Count];
            for (int i = 0; i < segs.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var poly = new List<System.Windows.Point> { segs[i].A, segs[i].B };
                var startKey = Key(poly[0]);
                while (true)
                {
                    var tailKey = Key(poly[poly.Count - 1]);
                    int next = -1;
                    foreach (var idx in map[tailKey])
                        if (!used[idx]) { next = idx; break; }
                    if (next < 0) break;                              // 断链(棋盘角),就地闭合
                    used[next] = true;
                    var (na, nb) = segs[next];
                    var np = Key(na) == tailKey ? nb : na;
                    if (Key(np) == startKey) break;                   // 回到起点,闭合
                    poly.Add(np);
                }
                if (poly.Count >= 4) result.Add(poly.ToArray());
            }
            return result;
        }

        /// <summary>油漆桶:种子填充,种子色 ± tolerance(固定范围)。原地修改,返回是否填充。</summary>
        public static bool FloodFill(Mat bgr, int x, int y, byte r, byte g, byte b, int tolerance)
        {
            if (bgr.Empty()) return false;
            x = Math.Clamp(x, 0, bgr.Cols - 1);
            y = Math.Clamp(y, 0, bgr.Rows - 1);
            var seed = bgr.At<Vec3b>(y, x);
            // 种子==填充色时 OpenCV 会异常,提前拦截
            if (seed.Item0 == b && seed.Item1 == g && seed.Item2 == r) return false;
            var lo = new Scalar(Math.Max(0, seed.Item0 - tolerance), Math.Max(0, seed.Item1 - tolerance), Math.Max(0, seed.Item2 - tolerance));
            var hi = new Scalar(Math.Min(255, seed.Item0 + tolerance), Math.Min(255, seed.Item1 + tolerance), Math.Min(255, seed.Item2 + tolerance));
            try
            {
                Cv2.FloodFill(bgr, new Point(x, y), new Scalar(b, g, r), out _, lo, hi, FloodFillFlags.Link4 | FloodFillFlags.FixedRange);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>魔棒选区:从种子点选中与「种子点颜色」色差在容差内的四连通区域(PS 魔棒"邻近的"语义)。
        /// tolerance: 0-100 百分比(线性映射到每通道 ±0~255);不修改原图。
        /// 返回 8UC1 掩膜(255=选中),与原图同尺寸;失败返回 null。</summary>
        public static Mat? MagicWandSelection(Mat srcBgr, int seedX, int seedY, int tolerance, out Rect bounds)
        {
            bounds = default;
            if (srcBgr == null || srcBgr.Empty() || srcBgr.Channels() != 3) return null;
            if (seedX < 0 || seedY < 0 || seedX >= srcBgr.Cols || seedY >= srcBgr.Rows) return null;

            // 0-100 百分比 → 每通道 0-255 差值的满量程映射
            double tol = Math.Clamp(tolerance, 0, 100) * 255.0 / 100.0;

            // FloodFill 掩膜必须比原图宽高各 +2,且全 0 —— 错在这里就是"全图选中"
            using var floodMask = new Mat(srcBgr.Rows + 2, srcBgr.Cols + 2, MatType.CV_8UC1, Scalar.All(0));

            // Link4=四连通(PS 默认) | FixedRange=与种子点颜色比较(不是与邻点比较)
            // MaskOnly=只写掩膜不改图 | 255<<8=选中的像素在掩膜里写 255
            const int maskFillValue = 255;
            var flags = FloodFillFlags.Link4 | FloodFillFlags.FixedRange | FloodFillFlags.MaskOnly | (FloodFillFlags)(maskFillValue << 8);

            try
            {
                // MaskOnly 本不改图,克隆是保险(注释见方法头);如需省一次拷贝可直接传 srcBgr。
                using var work = srcBgr.Clone();
                Cv2.FloodFill(work, floodMask, new Point(seedX, seedY), Scalar.All(0), out _, Scalar.All(tol), Scalar.All(tol), flags);

                // 裁掉掩膜外圈 1px 边框,得到与原图同尺寸的选区
                var result = new Mat(floodMask, new Rect(1, 1, srcBgr.Cols, srcBgr.Rows)).Clone();
                if (Cv2.CountNonZero(result) == 0)
                {
                    result.Dispose();
                    return null;
                }

                // ── 模拟 PS「消除锯齿」:把选区边缘 1px 内、颜色仍接近种子色的过渡像素并入选区 ──
                // grown = 严格选区外扩 1px;loose = 种子色 ±70 的宽松色带;
                // 两者取交集 → 只吞掉抗锯齿过渡环,不会漏进深色背景。
                using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(3, 3)))
                using (var grown = new Mat())
                {
                    Cv2.Dilate(result, grown, kernel);

                    var seed = srcBgr.At<Vec3b>(seedY, seedX);
                    var lo = new Scalar(
                        Math.Max(0, seed.Item0 - 70),
                        Math.Max(0, seed.Item1 - 70),
                        Math.Max(0, seed.Item2 - 70));
                    var hi = new Scalar(
                        Math.Min(255, seed.Item0 + 70),
                        Math.Min(255, seed.Item1 + 70),
                        Math.Min(255, seed.Item2 + 70));

                    using var loose = new Mat();
                    Cv2.InRange(srcBgr, lo, hi, loose);   // 宽松色带
                    Cv2.BitwiseAnd(grown, loose, loose);   // 外扩环 ∩ 宽松色带 = 过渡像素
                    Cv2.BitwiseOr(result, loose, result);  // 并入选区
                }

                // 抗锯齿合并后选区可能外扩 1px,按最终掩膜重新计算包围盒(供状态栏/选框显示)
                bounds = Cv2.BoundingRect(result);
                return result;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>画笔:绘制带圆头的连续线段；若图像已有透明掩膜，笔画区域恢复为不透明。</summary>
        public static void DrawBrushSegment(Mat bgr, Mat? alpha, Point from, Point to, byte r, byte g, byte b, int width)
        {
            if (bgr.Empty()) return;
            width = Math.Clamp(width, 1, 100);
            var color = new Scalar(b, g, r);
            int radius = Math.Max(0, width / 2);
            Cv2.Line(bgr, from, to, color, width, LineTypes.AntiAlias);
            Cv2.Circle(bgr, to, radius, color, -1, LineTypes.AntiAlias);
            if (alpha == null || alpha.Empty() || alpha.Size() != bgr.Size()) return;
            Cv2.Line(alpha, from, to, Scalar.All(255), width, LineTypes.AntiAlias);
            Cv2.Circle(alpha, to, radius, Scalar.All(255), -1, LineTypes.AntiAlias);
        }

        /// <summary>
        /// 自动剪裁:四角(内缩2px)颜色在容差内视为背景色,裁出前景包围盒。
        /// 四角不同色返回 null(无效);找不到前景也返回 null。
        /// </summary>
        public static Mat? AutoCrop(Mat src, int tolerance)
        {
            if (src.Empty()) return null;
            int w = src.Cols, h = src.Rows;
            if (w < 8 || h < 8) return null;
            var c1 = src.At<Vec3b>(2, 2);
            var c2 = src.At<Vec3b>(2, w - 3);
            var c3 = src.At<Vec3b>(h - 3, 2);
            var c4 = src.At<Vec3b>(h - 3, w - 3);
            if (!Similar(c1, c2, tolerance) || !Similar(c1, c3, tolerance) || !Similar(c1, c4, tolerance)) return null;
            using var bg = new Mat(src.Rows, src.Cols, src.Type(), new Scalar(c1.Item0, c1.Item1, c1.Item2));
            using var diff = new Mat();
            Cv2.Absdiff(src, bg, diff);
            using var gray = new Mat();
            Cv2.CvtColor(diff, gray, ColorConversionCodes.BGR2GRAY);
            using var mask = new Mat();
            Cv2.Threshold(gray, mask, tolerance, 255, ThresholdTypes.Binary);
            Cv2.MedianBlur(mask, mask, 3); // 去孤立噪点,防包围盒被撑大
            var rect = Cv2.BoundingRect(mask);
            if (rect.Width < 2 || rect.Height < 2) return null;
            return src[rect].Clone();
        }

        /// <summary>灰度二值化(阈值 0~255),结果转回 BGR(绕开 ImageHelper 灰度坑)。</summary>
        public static Mat Binarize(Mat src, int threshold)
        {
            using var gray = new Mat();
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            using var bin = new Mat();
            Cv2.Threshold(gray, bin, Math.Clamp(threshold, 0, 255), 255, ThresholdTypes.Binary);
            var result = new Mat();
            Cv2.CvtColor(bin, result, ColorConversionCodes.GRAY2BGR);
            return result;
        }

        /// <summary>灰度化(转回 BGR 以兼容 ImageHelper)。</summary>
        public static Mat ToGray(Mat src)
        {
            using var gray = new Mat();
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            var result = new Mat();
            Cv2.CvtColor(gray, result, ColorConversionCodes.GRAY2BGR);
            return result;
        }

        /// <summary>反色。</summary>
        public static Mat Invert(Mat src)
        {
            var result = new Mat();
            Cv2.BitwiseNot(src, result);
            return result;
        }

        private static bool Similar(Vec3b a, Vec3b b, int t) =>
            Math.Abs(a.Item0 - b.Item0) <= t && Math.Abs(a.Item1 - b.Item1) <= t && Math.Abs(a.Item2 - b.Item2) <= t;
    }
}
