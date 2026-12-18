using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using TrustSP.Helpers;
using TrustSP.Helpers.Presentation;
using TrustSP.Models.Toolkit;
using TrustSP.Services.Interfaces;
using TrustSP.Services.Toolkit;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point2f = OpenCvSharp.Point2f;
using Rect = OpenCvSharp.Rect;

namespace TrustSP.ViewModels
{
    /// <summary>图像编辑器 VM —— 缩放 / 二值化 / 颜色表命令 / 载入图片 / 保存 / 另存为 / 返回。</summary>
    public partial class ScreenshotEditorViewModel
    {
        // ============ 其他命令 ============
        [RelayCommand] private void ZoomIn() => Scale = Math.Min(8.0, Scale * 1.2);
        [RelayCommand] private void ZoomOut() => Scale = Math.Max(0.5, Scale / 1.2);
        [RelayCommand] private void ZoomActualSize() => Scale = 1.0;

        [RelayCommand]
        private void Binarize()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null) return;
            PushUndo();
            var result = ScreenEditorOps.Binarize(_editMat, BinThreshold);
            lock (_editMatLock)
            {
                _editMat.Dispose();
                _editMat = result;
            }
            RefreshImage();
            StatusText = $"已二值化(灰度阈值 {BinThreshold})";
        }

        [RelayCommand]
        private void RemoveColor()
        {
            if (SelectedColor == null) return;
            Colors.Remove(SelectedColor);
            SaveColorsSoon();
        }

        /// <summary>清空整个颜色列表（颜色列表上方那批色块）。</summary>
        [RelayCommand]
        private void ClearColors()
        {
            int n = Colors.Count;
            if (n == 0)
            {
                StatusText = "颜色列表已是空的";
                return;
            }
            Colors.Clear();
            SelectedColor = null;
            SaveColorsSoon();
            StatusText = $"已清空颜色列表（{n} 项）";
            _log.LogDebug($"[图像编辑] 清空颜色列表: {n} 项");
        }

        [RelayCommand]
        private void LoadSelectedColor()
        {
            if (SelectedColor != null) RgbInput = "#" + SelectedColor.Hex;
        }

        [RelayCommand]
        private void CopyRect()
        {
            if (string.IsNullOrEmpty(RectResult))
            {
                StatusText = "还没有选框结果";
                return;
            }
            if (_clipboard.SetText(RectResult)) StatusText = $"已复制: {RectResult}";
            else StatusText = "复制失败:剪贴板被占用";
        }

        [RelayCommand]
        private void LoadImageFromFile()
        {
            //   图集画布上「载入图片」= 导入为当前画布的新图层
            if (IsAtlasCanvas)
            {
                ImportImageToLayer();
                return;
            }
            var path = _fileDialogs.PickOpenFile("图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp", "");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
                if (mat.Empty())
                {
                    StatusText = "图片解码失败";
                    return;
                }
                int maxSide = Math.Max(mat.Cols, mat.Rows);
                if (maxSide > MaxImageSide)
                {
                    double k = (double)MaxImageSide / maxSide;
                    Cv2.Resize(mat, mat, new OpenCvSharp.Size((int)(mat.Cols * k), (int)(mat.Rows * k)));
                }
                if (mat.Channels() == 4) Cv2.CvtColor(mat, mat, ColorConversionCodes.BGRA2BGR);
                LoadFromFrame(mat);
            }
            catch (Exception ex)
            {
                StatusText = $"载入失败: {ex.Message}";
            }
        }

        /// <summary>【保存】防重复决策：
        /// ① 内容没变且已保存过 → 不写盘，只提示（连点不会存出一堆副本）；
        /// ② 内容变过且已保存过 → 覆盖同一个文件（一个编辑会话一个文件）；
        /// ③ 第一次保存 → 自动命名写入默认目录 UserData\DeveloperTools\DeveloperTools_Image。
        /// 保存后窗口保持打开。</summary>
        [RelayCommand]
        private void Save()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null)
            {
                StatusText = "没有可保存的图片";
                return;
            }
            if (_savedPath != null && !_dirtySinceSave)
            {
                StatusText = $"内容未变化，不重复保存: {_savedPath}";
                return;
            }
            string path = _savedPath ?? Path.Combine(DevToolsWindowViewModel.ImageDir, $"Edit_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            if (WriteEdited(path))
            {
                _savedPath = path;
                _dirtySinceSave = false;
            }
        }

        /// <summary>【另存为】：弹保存对话框自选位置，初始目录为默认截图目录；另存成功后，后续【保存】改写到新位置。保存后窗口保持打开。</summary>
        [RelayCommand]
        private void SaveAs()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_editMat == null)
            {
                StatusText = "没有可保存的图片";
                return;
            }
            string defaultName = _savedPath != null ? Path.GetFileName(_savedPath) : $"Edit_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            var path = _fileDialogs.PickSaveFile("PNG 图片|*.png", defaultName, DevToolsWindowViewModel.ImageDir);
            if (string.IsNullOrEmpty(path)) return;
            if (WriteEdited(path))
            {
                _savedPath = path;
                _dirtySinceSave = false;
            }
        }

        /// <summary>把当前编辑结果写盘（有选区掩膜时合成透明通道）。成功返回 true 并提示路径。</summary>
        private bool WriteEdited(string path)
        {
            Mat? composed = null;
            Mat toSave = _editMat!;
            if (_mask != null)
            {
                composed = ComposeBgraWithAlpha();
                toSave = composed;
            }
            bool ok;
            try
            {
                ok = Cv2.ImWrite(path, toSave);
            }
            finally
            {
                composed?.Dispose();
            }
            if (ok)
            {
                StatusText = $"已保存: {path}";
                _log.LogInfo($"[截图器] 编辑图已保存: {path}");
            }
            else StatusText = "保存失败";
            return ok;
        }

        /// <summary>【返回】：不保存直接关闭窗口。</summary>
        [RelayCommand]
        private void Discard() => CloseRequested?.Invoke();
    }
}
