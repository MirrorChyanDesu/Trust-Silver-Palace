using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

// 本项目 GlobalUsings 全局引入了 System.Windows.Forms / System.Drawing:裸写 Size 会撞名(CS0104)
using Size = System.Windows.Size;

namespace TrustSP.Services.Toolkit
{
    /// <summary>
    /// 悬浮放大镜:独立置顶无边框小窗,贴「当前宿主窗口」左侧外面并随窗口移动。
    ///   宿主自动切换(60ms 轮询):图像编辑器可见 → 跟编辑器;否则跟「开发者工具」窗口;
    /// 两个宿主都关闭 → 收起放大镜(之后有内容推送时会重新显示)。
    /// 玩家 Ctrl+拖动一次即脱钩(_userMoved),本次运行期间不再跟随。
    /// 内容由取色器预览 / 编辑器鼠标悬停推送;开关在开发者工具工具栏。
    /// </summary>
    public partial class MagnifierService : ObservableObject
    {
        private Views.MagnifierWindow? _window;

        // ============ 放大镜贴宿主窗口 + 可拖动脱钩 ============
        private Window? _ownerWindow;      // 宿主:图像编辑器 或 开发者工具窗口
        private bool _userMoved;           //   玩家拖过 → 永久停止跟随(本次运行)
        private bool _ctrlWasDown;         // Ctrl 状态缓存(用于切换穿透)
        private bool _dragging;
        private System.Drawing.Point _dragLastMouse;

        private const int VK_CONTROL = 0x11;
        private const int VK_LBUTTON = 0x01;

        // 常驻轮询:放大镜穿透时窗口收不到鼠标事件,只能全局读键鼠状态。
        // 独立于取色器/编辑器的刷新节奏,保证放大镜在任何场景都能拖动。
        //   同时承担宿主开关检测(PollHost):编辑器开/关后最多 60ms 自动换跟随对象。
        private readonly DispatcherTimer _interactPoll = new() { Interval = TimeSpan.FromMilliseconds(60) };

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        public MagnifierService()
        {
            _interactPoll.Tick += (_, _) => PollDrag();
            _interactPoll.Start();
        }

        [ObservableProperty]
        private ImageSource? _zoomImage;

        [ObservableProperty]
        private string _info = "";

        private bool _enabled = true;
        public bool Enabled
        {
            get => _enabled;
            set { if (SetProperty(ref _enabled, value) && !value) Hide(); }
        }

        /// <summary>
        /// 悬停方(UI 线程事件)调用;内部兜底派发。未开启时直接忽略。
        /// 改 Background 优先级:不再插队到输入处理之前(原 Normal 优先级会让拖动/点击发涩);
        /// 同一时刻只保留一个待更新委托,避免鼠标高频移动时排队。
        /// </summary>
        public void Update(ImageSource? zoom, string info)
        {
            var app = Application.Current?.Dispatcher;
            if (app == null) return;
            if (Interlocked.Exchange(ref _pendingUpdate, 1) == 1) return; // 已有一次更新在排队,丢弃本次
            app.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref _pendingUpdate, 0);
                if (!_enabled) return;
                EnsureShow();
                ZoomImage = zoom;
                Info = info;
            }));
        }

        private int _pendingUpdate;

        private void EnsureShow()
        {
            // 每次都尝试绑定宿主(幂等):宿主窗口后开、或放大镜先于宿主出现时都能补绑
            AttachOwner(FindHostWindow()); //   原来写死只找 DevToolsWindow,现在按优先级解析宿主
            // 窗口一旦被 Close（应用退出、代码关闭），缓存实例就不能再 Show()/Hide()：
            // WPF 会抛 InvalidOperationException「关闭窗口后，无法设置可见性…」。
            // 用 Closed 事件把 _window 置 null 让下次自动重建即可；不用 IsLoaded 判断——
            // Show() 刚返回时 Loaded 尚未触发，IsLoaded 可能短暂为 false，会误判成已关闭。
            if (_window != null && _window.IsVisible) return;
            if (_window == null)
            {
                _window = new Views.MagnifierWindow { DataContext = this };
                // 首次 Loaded 定位:跟随宿主窗口(找不到宿主则退回屏幕左上角 8,8)
                _window.Positioner = _ =>
                {
                    var (x, y) = GetDefaultPosition();
                    return new Point(x, y);
                };
                _window.Closed += (_, _) => { DetachOwner(); _window = null; };
            }
            _window.SetHitThrough(true); // 显示态不可交互:不挡点击、不拖走
            _window.Show();
            // 没被玩家拖过才摆到默认位置;拖过则保持用户摆好的位置(Hide/Show 也不重置)
            if (!_userMoved)
            {
                var (x, y) = GetDefaultPosition();
                _window.Left = x;
                _window.Top = y;
            }
        }

        // ============ 宿主解析 / 绑定 / 跟随 ============

        /// <summary>
        ///   解析当前该跟随的宿主:图像编辑器可见 → 跟编辑器;否则 → 开发者工具窗口;都没有 → null。
        /// </summary>
        private static Window? FindHostWindow()
        {
            try
            {
                var wins = Application.Current?.Windows;
                if (wins == null) return null;
                var editor = wins.OfType<Views.ImageEditorWindow>().FirstOrDefault(w => w.IsVisible);
                if (editor != null) return editor;
                return wins.OfType<Views.DevToolsWindow>().FirstOrDefault(w => w.IsVisible);
            }
            catch { return null; }
        }

        /// <summary>
        ///   宿主自动切换(由 PollDrag 每 60ms 调用):
        /// 编辑器打开 → 换绑到编辑器并贴其左侧;编辑器关闭 → 退回工具窗口;
        /// 两个宿主都关闭 → 收起放大镜。
        /// </summary>
        private void PollHost()
        {
            var host = FindHostWindow();
            if (ReferenceEquals(_ownerWindow, host)) return; // 宿主没变(常规路径,直接返回)
            AttachOwner(host);                               // 换绑;!_userMoved 时 AttachOwner 内部会立刻贴过去
            if (host == null && _window is { IsVisible: true })
                Hide(); //   两个宿主窗口都关闭 → 放大镜跟着收起
        }

        private void AttachOwner(Window? owner)
        {
            if (ReferenceEquals(_ownerWindow, owner)) return;
            DetachOwner();
            _ownerWindow = owner;
            if (_ownerWindow != null)
            {
                _ownerWindow.LocationChanged += Owner_LocationChanged;
                // 绑定成功立刻贴过去(应对"放大镜已显示、宿主窗口才打开/切换"的顺序)
                if (!_userMoved) Owner_LocationChanged(_ownerWindow, EventArgs.Empty);
            }
        }

        private void DetachOwner()
        {
            if (_ownerWindow != null)
                _ownerWindow.LocationChanged -= Owner_LocationChanged;
            _ownerWindow = null;
        }

        private void Owner_LocationChanged(object? sender, EventArgs e)
        {
            var win = _window;
            if (_userMoved || win == null || !win.IsVisible || _ownerWindow == null) return;
            if (_ownerWindow.WindowState == WindowState.Minimized) return; //   宿主最小化时不重新定位(避免贴到最小化坐标上)
            var (x, y) = GetDefaultPosition();
            win.Left = x;
            win.Top = y;
        }

        private (double X, double Y) GetDefaultPosition()
        {
            if (_ownerWindow != null && _ownerWindow.IsVisible)
            {
                //   修复遮挡的另一半原因:SizeToContent 窗口的 Width 属性恒为 NaN,旧代码会退回 175;
                //   实际宽约 240(Grid 220 + 内边距/边框),导致放大镜右缘伸进宿主窗口 ~65px。
                //   改用 ActualWidth,取不到时退回 240。
                double w = 240;
                if (_window != null && _window.ActualWidth > 0) w = _window.ActualWidth;
                // 停到宿主窗口【左侧外面】:放大镜右缘距窗口左缘 8px,顶部与窗口顶对齐
                double x = _ownerWindow.Left - w - 8;
                double y = _ownerWindow.Top + 8;
                if (x < SystemParameters.WorkArea.Left)
                {
                    //   左侧放不下 → 先试宿主右侧外面;右侧也放不下 → 退回窗口内部左上角(原位置)
                    double hostW = _ownerWindow.ActualWidth > 0 ? _ownerWindow.ActualWidth
                                 : (_ownerWindow.Width > 0 ? _ownerWindow.Width : 800);
                    double rx = _ownerWindow.Left + hostW + 8;
                    x = (rx + w <= SystemParameters.WorkArea.Right) ? rx : _ownerWindow.Left + 16;
                }
                return (x, y);
            }
            return (8, 8); // 兜底:找不到宿主才退回屏幕左上角
        }

        // ============ Ctrl+左键拖动检测(穿透窗口收不到鼠标事件,只能全局轮询) ============
        private void PollDrag()
        {
            PollHost(); //   每轮先解析宿主(编辑器开→跟编辑器;关→退回工具箱;都关→收起)
            var win = _window;
            if (win == null || !win.IsVisible) return;
            bool ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            bool lmb = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
            // Ctrl 按住期间临时关穿透:能拖、且点击不会漏到下面的游戏/桌面;松开自动恢复穿透
            if (ctrl != _ctrlWasDown)
            {
                win.SetHitThrough(!ctrl);
                _ctrlWasDown = ctrl;
                if (!ctrl) _dragging = false;
            }
            if (ctrl && lmb)
            {
                var mouse = System.Windows.Forms.Cursor.Position; // 物理像素
                if (!_dragging)
                {
                    // 只在放大镜窗口边界内按下才启动拖动；边界外按住 Ctrl+左键
                    // （比如在游戏里操作）不应移动放大镜，更不应触发永久脱钩
                    var src0 = PresentationSource.FromVisual(win);
                    double d2x = src0?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    double d2y = src0?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                    var winRect = new System.Drawing.Rectangle(
                        (int)(win.Left * d2x), (int)(win.Top * d2y),
                        Math.Max(1, (int)(win.ActualWidth * d2x)),
                        Math.Max(1, (int)(win.ActualHeight * d2y)));
                    if (!winRect.Contains(mouse)) return;
                    _dragging = true;
                    _dragLastMouse = mouse;
                }
                else
                {
                    double dx = mouse.X - _dragLastMouse.X;
                    double dy = mouse.Y - _dragLastMouse.Y;
                    if (dx != 0 || dy != 0)
                    {
                        // 物理像素 → WPF 单位(DIP),高 DPI 屏才不会拖得比鼠标慢/快
                        var src = PresentationSource.FromVisual(win);
                        double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
                        double sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
                        win.Left += dx * sx;
                        win.Top += dy * sy;
                        _dragLastMouse = mouse;
                        _userMoved = true; //  玩家动了 → 从此不再跟随(本次运行)
                    }
                }
            }
            else
            {
                _dragging = false;
            }
        }

        public void Hide()
        {
            var app = Application.Current?.Dispatcher;
            app?.BeginInvoke(() =>
            {
                if (_window == null) return;
                // Hide() 内部会改 Visibility，对已关闭窗口同样会抛；Closed 事件通常已把引用置空，
                // 这里再兜一层，避免事件时序竞态导致异常外泄。
                try { _window.Hide(); }
                catch (InvalidOperationException) { _window = null; }
            });
        }
    }
}
