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
    /// <summary>图像编辑器 VM —— 撤销/重做栈（游戏画布像素级 + 图集画布图层结构级）+ 还原。</summary>
    public partial class ScreenshotEditorViewModel
    {
        // ============ 撤销(含掩膜) ============
        /// <summary>单帧快照字节数（图像 Mat + 掩码 Mat）。用于内存预算自动降级。</summary>
        private long BytesPerFrame
        {
            get
            {
                long imgBytes = _editMat != null ? _editMat.Total() * _editMat.ElemSize() : 0;
                long maskBytes = _mask != null ? _mask.Total() * _mask.ElemSize() : 0;
                return imgBytes + maskBytes;
            }
        }

        /// <summary>生效的撤销上限：min(用户设置, 内存预算÷单帧字节数)，范围 1~50。</summary>
        private int EffectiveMaxUndo
        {
            get
            {
                int budgetLimit = (int)(UndoMemoryBudgetBytes / Math.Max(1, BytesPerFrame));
                return Math.Clamp(budgetLimit, 1, _cfg.UndoDepth);
            }
        }

        private void PushUndo()
        {
            if (_editMat == null) return;
            _dirtySinceSave = true;
            _undoStack.Add((_editMat.Clone(), _mask?.Clone()));
            // 内存预算封顶：超限时从栈底淘汰最旧帧，并 Dispose 释放非托管 Mat
            while (_undoStack.Count > EffectiveMaxUndo)
            {
                var (img, mask) = _undoStack[0];
                _undoStack.RemoveAt(0);
                img.Dispose();
                mask?.Dispose();
            }
            ClearRedo(); // 新操作后:清空重做栈
            CanUndo = true;
        }

        /// <summary>清空整个撤销栈（载入新图/释放资源时调用）。所有出队帧都会 Dispose。</summary>
        private void ClearUndoStack()
        {
            foreach (var (img, mask) in _undoStack)
            {
                img.Dispose();
                mask?.Dispose();
            }
            _undoStack.Clear();
            CanUndo = false;
        }

        [RelayCommand]
        private void Undo()
        {
            //   图集画布 → 图层结构撤销（不碰 _undoStack）
            if (IsAtlasCanvas && ActiveCanvas != null)
            {
                var cname = ActiveCanvas.Name;
                ActiveCanvas.Undo();
                HookAllLayers(ActiveCanvas); // 恢复的是新实例，重新挂钩显隐刷新
                RefreshUndoState();
                RequestRefresh();
                StatusText = $"已撤销（画布 {cname}）";
                _log.LogDebug($"[图像编辑] 图层撤销 ← 画布 {cname}");
                return;
            }
            if (_undoStack.Count == 0 || _editMat == null) return;
            // 当前状态压入重做栈，Ctrl+Y / Ctrl+Shift+Z 可恢复
            _redoStack.Add((_editMat.Clone(), _mask?.Clone()));
            // 从撤销栈取最近一次，直接接管 Mat（不再 Clone，避免多余拷贝）
            var (img, mask) = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            lock (_editMatLock)
            {
                _editMat.Dispose();
                _editMat = img;
            }
            _mask?.Dispose();
            _mask = mask;
            CanRedo = true;
            CanUndo = _undoStack.Count > 0;
            _dirtySinceSave = true;
            RefreshImage();
            StatusText = "已撤销";
        }

        /// <summary>清空重做栈（新操作或载入新图时调用）。所有出队帧都会 Dispose。</summary>
        private void ClearRedo()
        {
            foreach (var (img, mask) in _redoStack)
            {
                img.Dispose();
                mask?.Dispose();
            }
            _redoStack.Clear();
            CanRedo = false;
        }

        /// <summary>重做:恢复刚撤销的操作。</summary>
        [RelayCommand]
        private void Redo()
        {
            //   图集画布 → 图层结构重做
            if (IsAtlasCanvas && ActiveCanvas != null)
            {
                var cname = ActiveCanvas.Name;
                ActiveCanvas.Redo();
                HookAllLayers(ActiveCanvas);
                RefreshUndoState();
                RequestRefresh();
                StatusText = $"已重做（画布 {cname}）";
                _log.LogDebug($"[图像编辑] 图层重做 ← 画布 {cname}");
                return;
            }
            if (_redoStack.Count == 0 || _editMat == null) return;
            // 当前状态回撤销栈,Ctrl+Z 仍可回退
            _undoStack.Add((_editMat.Clone(), _mask?.Clone()));
            while (_undoStack.Count > EffectiveMaxUndo)
            {
                var (img, mask) = _undoStack[0];
                _undoStack.RemoveAt(0);
                img.Dispose();
                mask?.Dispose();
            }
            // 从重做栈取最近一次，直接接管 Mat
            var (redoImg, redoMask) = _redoStack[^1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            lock (_editMatLock)
            {
                _editMat.Dispose();
                _editMat = redoImg;
            }
            _mask?.Dispose();
            _mask = redoMask;
            CanUndo = true;
            CanRedo = _redoStack.Count > 0;
            _dirtySinceSave = true; // 重做后内容已偏离上次保存状态
            RefreshImage();
            StatusText = "已重做";
        }

        /// <summary>还原:放弃全部修改回到原图;入撤销栈,Ctrl+Z 可回来。</summary>
        [RelayCommand]
        private void Revert()
        {
            if (IsAtlasCanvas)
            {
                StatusText = "图集画布不支持像素编辑，请在游戏画布操作";
                return;
            }
            if (_originalMat == null || _originalMat.Empty() || _editMat == null)
            {
                StatusText = "没有可还原的原图";
                return;
            }
            PushUndo();
            lock (_editMatLock)
            {
                _editMat.Dispose();
                _editMat = _originalMat.Clone();
            }
            _mask?.Dispose();
            _mask = null; // 还原:掩膜清空(全不透明)
            ClearSelection();
            RefreshImage();
            StatusText = "已还原到原图 — Ctrl+Z 可撤销回编辑状态";
        }
    }
}
