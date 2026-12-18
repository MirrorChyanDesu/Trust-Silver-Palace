using System;
using System.IO;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Models.Toolkit;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 图像编辑器 VM —— 剪贴板粘贴：图集画布上 Ctrl+V，剪贴板图片 → 新图层（置顶、居中、可撤销）。
    /// 来源①任意软件复制的位图；②资源管理器里复制的图片文件（.png/.jpg/.jpeg/.bmp/.webp）。
    /// </summary>
    public partial class ScreenshotEditorViewModel
    {
        // ---------- 剪贴板 → 图层 ----------
        /// <summary>Ctrl+V：把剪贴板图片粘贴为当前图集画布的新图层。</summary>
        [RelayCommand]
        private void PasteImageToLayer()
        {
            var c = ActiveCanvas;
            if (c == null)
            {
                StatusText = "请先切换到图集画布再粘贴（游戏画布是像素编辑区，不接收粘贴）";
                return;
            }
            if (c.Layers.Count >= MaxLayerCount)
            {
                StatusText = $"图层数已达上限 {MaxLayerCount}";
                return;
            }

            var (bgra, source) = TryGetClipboardImage();
            if (bgra == null)
            {
                StatusText = "剪贴板里没有图片（先截图或复制一张图片，再按 Ctrl+V）";
                return;
            }

            c.PushUndo(_cfg.UndoDepth);
            var layer = new EditorLayer(bgra,
                (EditorCanvas.CanvasWidth - bgra.Width) / 2, (EditorCanvas.CanvasHeight - bgra.Height) / 2,
                NextLayerName(c));
            c.Layers.Insert(0, layer); // 置顶 = 最上层
            c.ActiveLayer = layer;
            HookLayer(c, layer);
            StatusText = $"已粘贴 {source} → 图层 {layer.Name}（{bgra.Width}×{bgra.Height}）";
            _log.LogInfo($"[图像编辑] 剪贴板粘贴 → {layer.Name}（{bgra.Width}×{bgra.Height}，{source}）→ 画布 {c.Name}");
            RefreshUndoState();
            RequestRefresh();
        }

        /// <summary>读剪贴板图片，统一转成 BGRA Mat。失败返回 null。</summary>
        private (Mat? Mat, string Source) TryGetClipboardImage()
        {
            try
            {
                // ① 剪贴板位图（截图工具 / 浏览器 / 聊天软件里"复制图片"都是这种）
                if (System.Windows.Clipboard.ContainsImage())
                {
                    var bmp = System.Windows.Clipboard.GetImage();
                    if (bmp != null && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
                        return (BitmapSourceToBgraMat(bmp), "剪贴板图片");
                }
                // ② 资源管理器里对图片文件 Ctrl+C（剪贴板里是文件路径，不是位图）
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var files = System.Windows.Clipboard.GetFileDropList();
                    if (files.Count > 0 && !string.IsNullOrEmpty(files[0]))
                    {
                        string file = files[0]!;                              // 上一行已判空
                        string name = Path.GetFileName(file) ?? "图片";        // 供状态栏显示
                        string ext = (Path.GetExtension(file) ?? "").ToLowerInvariant();
                        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp")
                        {
                            var raw = Cv2.ImDecode(File.ReadAllBytes(file), ImreadModes.Unchanged);
                            if (!raw.Empty())
                            {
                                if (raw.Channels() == 1)
                                {
                                    var cvt = new Mat(); Cv2.CvtColor(raw, cvt, ColorConversionCodes.GRAY2BGRA); raw.Dispose();
                                    return (cvt, name);
                                }
                                if (raw.Channels() == 3)
                                {
                                    var cvt = new Mat(); Cv2.CvtColor(raw, cvt, ColorConversionCodes.BGR2BGRA); raw.Dispose();
                                    return (cvt, name);
                                }
                                return (raw, name);
                            }
                        }
                    }
                }
            }
            catch (Exception) { /* 剪贴板被占用/格式异常 → 按无图片处理 */ }
            return (null, "");
        }

        /// <summary>WPF BitmapSource → OpenCV BGRA Mat（任何像素格式统一转 Bgra32 再拷贝原始像素，DPI 元数据不影响结果）。</summary>
        private static Mat BitmapSourceToBgraMat(System.Windows.Media.Imaging.BitmapSource src)
        {
            var bmp = src.Format == System.Windows.Media.PixelFormats.Bgra32
                ? src
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(src, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
            var buf = new byte[stride * h];
            bmp.CopyPixels(buf, stride, 0);
            var mat = new Mat(h, w, MatType.CV_8UC4);
            Marshal.Copy(buf, 0, mat.Data, buf.Length);
            return mat;
        }
    }
}
