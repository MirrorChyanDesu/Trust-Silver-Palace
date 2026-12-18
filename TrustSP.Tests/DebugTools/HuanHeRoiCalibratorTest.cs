using System;
using OpenCvSharp;

namespace TrustSP.Tests.DebugTools;

/// <summary>环合 ROI 标定:1/2 切换编辑对象(图标圈/数字区),拖框改选区,D 自动推导数字区,S 保存</summary>
public static class HuanHeRoiCalibratorTest
{
    public static Func<Mat?>? GrabFrame;

    private static Mat _frame = new();
    private static Point _dragStart;
    private static Rect _dragRect;
    private static bool _dragging;
    private static int _edit;              // 0=图标 1=数字
    private static Rect _icon, _digit;

    public static void Run()
    {
        var f = GrabFrame?.Invoke();
        if (f == null || f.Empty()) { Console.WriteLine("❌ 取帧失败,请确认游戏已运行"); return; }
        _frame = f;

        var cfg = HuanHeConfigTest.Load();
        _icon = cfg.IconRoi;
        _digit = cfg.DigitRoi;
        _edit = 0; _dragging = false;

        const string win = "HuanHe ROI [1]图标 [2]数字 拖框=选区 D=自动推导 S=保存 ESC=退出";
        Cv2.NamedWindow(win, WindowFlags.AutoSize);
        Cv2.SetMouseCallback(win, OnMouse, IntPtr.Zero);

        Console.WriteLine("标定:按 1/2 切换编辑对象 → 鼠标拖框 → S 保存 / ESC 退出");
        while (true)
        {
            using var show = _frame.Clone();
            Cv2.Rectangle(show, _icon, Scalar.Green, 2);
            Cv2.Rectangle(show, _digit, new Scalar(0, 215, 255), 2);
            if (_dragging && _dragRect.Width > 0)
                Cv2.Rectangle(show, _dragRect, Scalar.Yellow, 2);
            Cv2.PutText(show, _edit == 0 ? "[1] ICON" : "[2] DIGIT", new OpenCvSharp.Point(12, 24),
                HersheyFonts.HersheySimplex, 0.8,
                _edit == 0 ? Scalar.Lime : new Scalar(0, 215, 255), 2, LineTypes.AntiAlias);
            Cv2.ImShow(win, show);

            int k = Cv2.WaitKey(30);
            if (k == 27) break;
            else if (k is '1' or '2') _edit = k - '1';
            else if (k is 'd' or 'D') _digit = HuanHeDetectorTest.DeriveDigitRoi(_icon, cfg);
            else if (k is 's' or 'S')
            {
                cfg.SetIconRoi(_icon);
                cfg.SetDigitRoi(_digit);
                cfg.Save();
                Console.WriteLine($"已保存 icon={_icon} digit={_digit}");
            }
        }
        Cv2.SetMouseCallback(win, null);
        Cv2.DestroyWindow(win);
        _frame.Dispose();
        _frame = new Mat();
    }

    private static void OnMouse(MouseEventTypes e, int x, int y, MouseEventFlags flags, IntPtr userdata)
    {
        switch (e)
        {
            case MouseEventTypes.LButtonDown:
                _dragStart = new Point(x, y);
                _dragRect = new Rect(x, y, 0, 0);
                _dragging = true;
                break;
            case MouseEventTypes.MouseMove when _dragging:
                _dragRect = RectFrom(_dragStart, new Point(x, y));
                break;
            case MouseEventTypes.LButtonUp when _dragging:
                _dragRect = RectFrom(_dragStart, new Point(x, y));
                _dragging = false;
                if (_dragRect.Width > 3 && _dragRect.Height > 3)
                { if (_edit == 0) _icon = _dragRect; else _digit = _dragRect; }
                break;
        }
    }

    private static Rect RectFrom(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
}
