using System;
using OpenCvSharp;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrustSP.Helpers.Imaging
{
    /// <summary>
    /// PS 风格魔术棒选区渲染:未选中区压暗 + 蚂蚁线沿真实轮廓(含洞)。
    /// 缓冲全部复用,动画刷新零托管分配。
    /// </summary>
    public sealed class MarchingAntsOverlay : IDisposable
    {
        private const double Dash = 4.0, Gap = 3.0;                      // 蚂蚁线节距(图像像素)
        private static readonly Scalar AntColor = new(0, 255, 255, 255); // 亮黄 BGRA
        private static readonly Scalar DimColor = new(0, 0, 0, 110);     // 未选中压暗;想要纯 PS 样式把 110 改成 0

        private Mat? _tint;                          // 压暗层(选区变化时只建一次)
        private Mat? _buf;                           // 每帧合成缓冲(复用)
        private WriteableBitmap? _wb;                // 输出位图(复用,WritePixels 触发重绘)
        private OpenCvSharp.Point[][] _contours = Array.Empty<OpenCvSharp.Point[]>();
        private int _w, _h;

        /// <summary>选区变化时调用一次:缓存轮廓 + 建压暗层。</summary>
        public void SetSelection(Mat mask)
        {
            if (mask.Empty()) { _tint?.Dispose(); _tint = null; _contours = Array.Empty<OpenCvSharp.Point[]>(); return; }

            _w = mask.Width; _h = mask.Height;

            // List 模式:外轮廓 + 洞轮廓全部描(PS 就是这样)
            Cv2.FindContours(mask, out _contours, out _,
                RetrievalModes.List, ContourApproximationModes.ApproxNone);

            _tint?.Dispose();
            _tint = new Mat(_h, _w, MatType.CV_8UC4, Scalar.All(0));
            using var inv = new Mat();
            Cv2.BitwiseNot(mask, inv);
            _tint.SetTo(DimColor, inv);
        }

        /// <summary>每帧调用:phase 0~1 控制蚂蚁线位移。</summary>
        public WriteableBitmap? Render(double phase)
        {
            if (_tint == null || _tint.IsDisposed) return null;

            _buf ??= new Mat();
            _tint.CopyTo(_buf);                     // 压暗层打底(复用,不新建)

            foreach (var c in _contours)
                DrawAnts(_buf, c, phase);

            if (_wb == null || _wb.PixelWidth != _w || _wb.PixelHeight != _h)
                _wb = new WriteableBitmap(_w, _h, 96, 96, PixelFormats.Bgra32, null);

            int stride = _w * 4;
            _wb!.WritePixels(new Int32Rect(0, 0, _w, _h), _buf.Data, stride * _h, stride);
            return _wb;
        }

        private static void DrawAnts(Mat img, OpenCvSharp.Point[] pts, double phase)
        {
            if (pts.Length < 2) return;
            double period = Dash + Gap;
            double off = ((phase % 1.0) + 1.0) % 1.0 * period;
            bool down = off < Dash;
            double remain = down ? Dash - off : period - off;

            int n = pts.Length;
            for (int i = 0; i < n; i++)
            {
                var a = pts[i]; var b = pts[(i + 1) % n];       // 闭合
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9) continue;
                double ux = dx / len, uy = dy / len;
                double t = 0;
                while (t < len)
                {
                    double step = Math.Min(remain, len - t);
                    if (down && step >= 0.5)
                    {
                        int x1 = (int)Math.Round(a.X + ux * t), y1 = (int)Math.Round(a.Y + uy * t);
                        int x2 = (int)Math.Round(a.X + ux * (t + step)), y2 = (int)Math.Round(a.Y + uy * (t + step));
                        Cv2.Line(img, new OpenCvSharp.Point(x1, y1), new OpenCvSharp.Point(x2, y2),
                            AntColor, 1, LineTypes.Link8, 0);

                    }
                    t += step; remain -= step;
                    if (remain <= 1e-9) { down = !down; remain = down ? Dash : Gap; }
                }
            }
        }

        public void Dispose() { _tint?.Dispose(); _tint = null; _buf?.Dispose(); _buf = null; }
    }
}
