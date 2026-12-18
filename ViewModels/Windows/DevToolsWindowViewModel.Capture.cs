using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TrustSP.Models.Toolkit;
using TrustSP.Services;

namespace TrustSP.ViewModels
{
    /// <summary>
    /// 开发者工具箱 VM —— 截图/保存部分。
    /// 职责：手动抓帧、自动保存连拍、送编辑器、框选截图、目录管理。
    /// 字段全部声明在 DevToolsWindowViewModel.cs。
    /// </summary>
    public partial class DevToolsWindowViewModel : ObservableObject
    {
        // ============ 基础命令 ============

        [RelayCommand]
        private void GrabOnce()
        {
            if (!EngineGuard.EnsureReady()) return; // 引擎没开:弹窗,不空跑
            Task.Run(() => GrabOneFrame());
        }

        // ============ 目录 ============

        /// <summary>当前生效的截图目录：自动保存 / 手动保存 / 打开目录 三个入口统一走这里。
        /// 配置留空或等于默认值 → 沿用原有 UserData 根查找（兼容 bin\Debug 与发布目录）；
        /// 用户自定义 → 相对路径基于 exe 目录解析，绝对路径直接使用。</summary>
        public string CurrentImageDir
        {
            get
            {
                string configured = string.IsNullOrWhiteSpace(AutoSavePath) ? "" : AutoSavePath.Trim();
                bool isDefault = configured.Length == 0 || string.Equals(configured.Replace('/', '\\').TrimEnd('\\'), DevToolsConfig.DefaultAutoSavePath.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                string target;
                if (isDefault)
                    target = Path.Combine(FindUserDataRoot(), "DeveloperTools", "DeveloperTools_Image");
                else if (Path.IsPathRooted(configured))
                    target = configured;
                else
                    target = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configured));
                Directory.CreateDirectory(target); // 幂等：目录被外部删了也能自动重建
                return target;
            }
        }

        /// <summary>yyyyMMdd_HHmmss_fff_序号.png，极小概率重名时追加 (2)(3)…</summary>
        private static string NextAvailablePath(string dir, string fileName)
        {
            string path = Path.Combine(dir, fileName);
            if (!File.Exists(path)) return path;
            string stem = Path.GetFileNameWithoutExtension(fileName);
            for (int n = 2; ; n++)
            {
                path = Path.Combine(dir, $"{stem}({n}).png");
                if (!File.Exists(path)) return path;
            }
        }

        // ============ 自动保存连拍 ============

        /// <summary>
        /// 自动保存连拍：roi=null 存整帧，否则每帧按同一 ROI 裁剪。全程后台线程，不卡实时预览。
        /// 并发保护：热键可能与面板操作同时触发,统一走 _isSaving 互斥;
        /// 参数在入口处一次性快照,避免运行中配置被改导致前后不一致。
        /// </summary>
        private async Task RunAutoSaveAsync(OpenCvSharp.Rect? roi)
        {
            if (Interlocked.CompareExchange(ref _isSaving, 1, 0) != 0)
            {
                _log.LogDebug("[工具箱] 连拍进行中，忽略本次重复触发");
                return;
            }
            int count = Math.Clamp(AutoSaveCount, 1, 10); // 入口快照
            int interval = Math.Clamp(AutoSaveIntervalMs, 50, 5000);
            string dir;
            try { dir = CurrentImageDir; }
            catch (Exception ex)
            {
                _isSaving = 0;
                SetStatus($"保存目录不可用: {ex.Message}");
                _log.LogWarning($"[工具箱] 自动保存目录创建失败: {ex.Message}");
                return;
            }
            _log.LogDebug("[工具箱] IsSaving 0→1，暂停预览取帧（原因位，用户开关不动）");
            SuspendPreview(PauseReasonAutoSave);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                _log.LogDebug($"[工具箱] 自动保存入口 张数={count} 间隔={interval}ms 目录={dir} 框选={(roi.HasValue ? roi.Value.ToString() : "否")}");
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                int saved = 0;
                for (int i = 1; i <= count; i++)
                {
                    var frame = GrabOneFrame(toEditor: true); // 每拍重新抓一帧，不碰预览显示
                    if (frame == null) { SetStatus("未获取到画面，自动保存已中断"); break; }
                    using (frame)
                    {
                        _log.LogDebug($"[工具箱] 第 {i}/{count} 张取帧 {frame.Width}×{frame.Height}");
                        if (i == 1) SetLastCapture(frame); // 记住这一批的第一张 → 之后【编辑】打开的就是它
                        Mat shot = frame;
                        Mat? cropped = null;
                        try
                        {
                            if (roi.HasValue)
                            {
                                var r = roi.Value;
                                int x = Math.Clamp(r.X, 0, Math.Max(0, frame.Width - 1));
                                int y = Math.Clamp(r.Y, 0, Math.Max(0, frame.Height - 1));
                                int w = Math.Clamp(r.Width, 1, Math.Max(1, frame.Width - x));
                                int h = Math.Clamp(r.Height, 1, Math.Max(1, frame.Height - y));
                                using var roiView = new Mat(frame, new OpenCvSharp.Rect(x, y, w, h));
                                cropped = roiView.Clone();
                                shot = cropped;
                            }
                            string path = NextAvailablePath(dir, $"{stamp}_{i}.png");
                            bool ok = Cv2.ImWrite(path, shot);
                            _log.LogDebug($"[工具箱] 第 {i} 张写盘 {(ok ? "成功" : "失败")} {path}");
                            if (ok) saved++;
                            else _log.LogWarning($"[工具箱] 写盘失败: {path}");
                        }
                        finally { cropped?.Dispose(); }
                    }
                    if (i < count) await Task.Delay(interval).ConfigureAwait(false);
                }
                string msg = $"已保存 {saved} 张 → {dir}";
                SetStatus(msg);
                _log.LogInfo($"[工具箱] 自动保存 {msg}（张数 {count}，间隔 {interval}ms，框选 {(roi.HasValue ? "是" : "否")}，耗时 {sw.ElapsedMilliseconds}ms）");
            }
            catch (Exception ex)
            {
                SetStatus($"自动保存失败: {ex.Message}");
                _log.LogError($"[工具箱] 自动保存异常: {ex.Message}");
            }
            finally
            {
                ResumePreview(PauseReasonAutoSave);
                Interlocked.Exchange(ref _isSaving, 0);
                _log.LogDebug("[工具箱] IsSaving 1→0，恢复预览取帧");
            }
        }

        /// <summary>工具箱截图热键入口（完全静默）：后台抓帧直接落盘，
        /// 不弹工具箱窗口、不弹图片编辑器、不抢焦点。面板的「自动保存」开关只作用于手动点【截图】按钮。</summary>
        public void AutoScreenshotFromHotkey()
        {
            _log.LogDebug($"[工具箱] 热键触发：静默截图 → 后台连拍落盘（张数={AutoSaveCount} 间隔={AutoSaveIntervalMs}ms 目录={_cfg.AutoSavePath}）");
            _ = Task.Run(async () =>
            {
                try { await RunAutoSaveAsync(null).ConfigureAwait(false); }
                catch (Exception ex) { _log.LogError($"[工具箱] 热键截图失败: {ex.Message}"); }
            });
        }

        /// <summary>浏览选择自动保存目录（相对/绝对路径均可，写入配置后即时落盘）。</summary>
        [RelayCommand]
        private void BrowseAutoSavePath()
        {
            string initial;
            try { initial = CurrentImageDir; }
            catch { initial = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures); }
            using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择截图自动保存目录", ShowNewFolderButton = true, SelectedPath = initial };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                AutoSavePath = dlg.SelectedPath;
        }

        // ============ 手动保存 ============

        [RelayCommand]
        private void SaveImage()
        {
            if (AutoSaveEnabled)
            {
                StatusText = "已开启自动保存：截图即落盘，无需手动保存";
                return;
            }
            // ImWrite 挪到后台线程:1080P PNG 编码 50~200ms,在 UI 线程写盘每次点【保存】都会顿一下。
            // 先克隆一份再交给后台,避免写入期间 _frame 被预览线程替换(替换会 Dispose 旧帧)。
            var frame = _frame;
            if (frame == null || frame.Empty()) { StatusText = "还没有画面可保存"; return; }
            var snapshot = frame.Clone();
            string path;
            try { path = Path.Combine(CurrentImageDir, $"DevTools_{DateTime.Now:yyyyMMdd_HHmmss}.png"); }
            catch (Exception ex)
            {
                snapshot.Dispose();
                StatusText = $"保存目录不可用: {ex.Message}";
                return;
            }
            _ = Task.Run(() =>
            {
                bool ok;
                try { ok = Cv2.ImWrite(path, snapshot); }
                finally { snapshot.Dispose(); }
                if (ok)
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        CopyText(path);
                        StatusText = $"已保存: {path}";
                    }));
                    _log.LogInfo($"[工具箱] 画面已保存: {path}");
                }
                else SetStatus("保存失败");
            });
        }

        [RelayCommand]
        private void OpenImageDir()
        {
            try { _shell.OpenFolder(CurrentImageDir); }
            catch (Exception ex) { StatusText = $"打开目录失败: {ex.Message}"; }
        }

        // ============ 送编辑器 ============

        [RelayCommand]
        private void CaptureToEditor()
        {
            if (AutoSaveEnabled) // 勾选后：【截图】= 直接落盘，编辑器与手动保存都不再需要
            {
                _log.LogDebug("[工具箱] 【截图】按钮：已勾选自动保存 → 跳过编辑器，直接落盘");
                _ = Task.Run(() => RunAutoSaveAsync(null));
                return;
            }
            CaptureLatestToEditor();
        }

        /// <summary>热键入口：抓最新游戏帧 → 换入打开中的编辑器画布。
        /// 编辑器是否打开、引擎是否就绪由热键侧(ImageEditorWindowService.IsOpen / EngineGuard.IsReady)静默守卫，
        /// 这里直接复用编辑器【截图】按钮的同款流程。</summary>
        public void CaptureToEditorFromHotkey()
        {
            _log.LogDebug("[工具箱] 编辑器截图热键触发");
            CaptureLatestToEditor();
        }

        /// <summary>抓最新一帧 → 记为「最近一次截图」→ 送编辑器。【截图】(未勾自动保存)/【编辑】兜底/编辑器内截图按钮共用。</summary>
        private void CaptureLatestToEditor()
        {
            Task.Run(() =>
            {
                var m = GrabOneFrame(toEditor: true);
                if (m == null) return;
                SetLastCapture(m);
                // BeginInvoke:不阻塞抓帧线程,也不抢 UI 线程优先级
                Application.Current?.Dispatcher?.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                {
                    _editorWindows.Show(m); // 所有权移交编辑器（SetLastCapture 内部已克隆留档）
                    StatusText = "已截图 → 编辑器";
                }));
            });
        }

        /// <summary>【编辑】按钮：有截图记录 → 打开最近一次截图的那张图；一次都没截过 → 才抓最新一帧。</summary>
        [RelayCommand]
        private void OpenEditor()
        {
            Mat? last;
            lock (_lastCaptureLock) { last = _lastCapture; _lastCapture = null; }
            if (last != null && !last.Empty())
            {
                _log.LogDebug("[工具箱] 【编辑】：打开最近一次截图的图");
                _editorWindows.Show(last); // 所有权移交编辑器
                StatusText = "编辑器 ← 最近一次截图";
                return;
            }
            last?.Dispose();
            _log.LogDebug("[工具箱] 【编辑】：还没有截图记录 → 抓取最新一帧");
            CaptureLatestToEditor();
        }

        /// <summary>记录「最近一次截图」。存独立克隆,不能直接持有调用方还要用的帧。</summary>
        private void SetLastCapture(Mat frame)
        {
            try
            {
                Mat? old;
                var copy = frame.Clone();
                lock (_lastCaptureLock) { old = _lastCapture; _lastCapture = copy; }
                old?.Dispose();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[工具箱] 记录最近截图失败: {ex.Message}");
            }
        }

        // ============ 框选截图(按下冻结快照 → 松手裁快照,所见即所得) ============

        /// <summary>截图器页按下鼠标开始拖框:冻结画面并快照当前帧。</summary>
        public void BeginRegionCapture()
        {
            if (_frame == null || _frame.Empty())
            {
                StatusText = "还没有画面:先抓取或开启实时预览";
                return;
            }
            _regionBase?.Dispose();
            _regionBase = _frame.Clone();
            _freezeRestore = IsFrozen;
            IsFrozen = true; // 拖框期间画面定住
        }

        /// <summary>拖框取消/无效:恢复拖框前状态。</summary>
        public void CancelRegionCapture()
        {
            IsFrozen = _freezeRestore;
            _regionBase?.Dispose();
            _regionBase = null;
        }

        /// <summary>松手:从按下瞬间的快照里裁出框选区域送编辑器。</summary>
        public void CaptureRegion(int x, int y, int w, int h)
        {
            IsFrozen = _freezeRestore;
            bool ownSrc = _regionBase != null;
            var src = _regionBase ?? _frame;
            _regionBase = null;
            if (src == null || src.Empty())
            {
                if (ownSrc) src?.Dispose();
                StatusText = "还没有画面:先抓取或开启实时预览";
                return;
            }
            x = Math.Clamp(x, 0, Math.Max(0, src.Width - 2));
            y = Math.Clamp(y, 0, Math.Max(0, src.Height - 2));
            w = Math.Clamp(w, 1, Math.Max(1, src.Width - x));
            h = Math.Clamp(h, 1, Math.Max(1, src.Height - y));
            Mat region;
            try
            {
                using var roiView = new Mat(src, new OpenCvSharp.Rect(x, y, w, h));
                region = roiView.Clone();
            }
            catch
            {
                if (ownSrc) src.Dispose();
                StatusText = "框选区域无效";
                return;
            }
            finally
            {
                if (ownSrc) src.Dispose();
            }
            // region 直接移交编辑器;旧的「最近截图」在这里释放,避免重复分配一份 6MB。
            Mat? stale;
            lock (_lastCaptureLock) { stale = _lastCapture; _lastCapture = null; }
            stale?.Dispose();
            _editorWindows.Show(region); // 所有权移交编辑器
            StatusText = $"已框选截图 {w}×{h} → 编辑器";
            if (AutoSaveEnabled)
            {
                _log.LogDebug($"[工具箱] 框选截图 {w}×{h} → 触发自动保存连拍（沿用同一 ROI）");
                _ = Task.Run(() => RunAutoSaveAsync(new OpenCvSharp.Rect(x, y, w, h)));
            }
        }
    }
}
