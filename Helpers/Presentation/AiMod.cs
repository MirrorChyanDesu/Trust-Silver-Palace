using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wpf.Ui.Controls;
using System.IO;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace TrustSP.Helpers.Presentation;

/// <summary>单个 AI 模型的展示信息。</summary>
public sealed class AiInfo
{
    public string Name { get; }    // 显示名
    public string Icon { get; }    // pack URI（Assets\AiMod 下）
    public string Url { get; }     // 网页对话链接
    public string Region { get; }  // 国内 / 国外
    public string Works { get; }   // 适合做哪些工作
    public string Reason { get; }  // 推荐理由

    public AiInfo(string name, string iconFile, string url, string region, string works, string reason)
    {
        Name = name;
        Icon = $"pack://application:,,,/Assets/AiMod/{iconFile}";
        Url = url;
        Region = region;
        Works = works;
        Reason = reason;
    }
}

/// <summary>JS 脚本页底部 AI 助手区：数据源 + 点击弹窗。</summary>
public static class AiMod
{
    public static IReadOnlyList<AiInfo> Models { get; } = new AiInfo[]
    {
        new("Claude",    "Claude.png",     "https://claude.ai",             "国外",
            "长文写作、代码重构、复杂推理、文档分析",
            "上下文窗口大，代码质量与文风自然度公认第一梯队，适合精细任务"),
        new("GPT",       "GPT.png",        "https://chatgpt.com",           "国外",
            "全能问答、创意写作、数据分析、图像生成",
            "生态最大、多模态与插件最全，综合能力标杆"),
        new("Gemini",    "Gemini.png",     "https://gemini.google.com",     "国外",
            "多模态分析、超长文档、搜索增强问答",
            "Google 生态整合好，多模态强，免费额度大方"),
        new("Grok",      "Grok.png",       "https://grok.com",              "国外",
            "实时热点、社交舆情、犀利点评",
            "接入 X（推特）实时数据，时效性问题独一档"),
        new("GLM",       "Glm.png",        "https://chatglm.cn",            "国内",
            "中文写作、办公文档、日常代码",
            "智谱清言，国内合规稳定，中文语料扎实"),
        new("Kimi",      "Kimi.png",       "https://kimi.moonshot.cn",      "国内",
            "长文档总结、网文分析、资料整理",
            "超长上下文王者，几十万字文档直接丢进去"),
        new("Deepseek",  "deepseek.png",   "https://chat.deepseek.com",     "国内",
            "代码、数学、逻辑推理",
            "R1 推理模型免费，代码与数学能力对标国际一线"),
        new("Qwen",      "Qwen.png",       "https://tongyi.aliyun.com",     "国内",
            "多模态创作、办公提效、中英互译",
            "阿里通义，开源生态繁荣，办公套件整合好"),
        new("豆包",      "doubao.png",     "https://www.doubao.com",        "国内",
            "日常问答、口语陪练、语音交互",
            "字节出品，App 体验好，适合轻度日常使用"),
        new("文心一言",  "wenxin.png",     "https://yiyan.baidu.com",       "国内",
    "中文知识、营销文案、企业合规场景",
    "百度出品，中文知识库深，国内访问稳定"),

    };

    private static ImageSource? _appIcon;

    /// <summary>弹出某 AI 的详情窗口。</summary>
    public static async Task ShowAsync(AiInfo ai)
    {
        var owner = Application.Current.MainWindow;
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = ai.Name,
            Icon = TryLoadAppIcon(),
            Content = BuildContent(ai),
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 420,
            MaxWidth = 560,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            Owner = owner,
            PrimaryButtonText = "打开网页",
            CloseButtonText = "关闭",
        };
        var result = await box.ShowDialogAsync();
        if (result == Wpf.Ui.Controls.MessageBoxResult.Primary)   // ← 全名
            OpenUrl(ai.Url);
    }

    private static UIElement BuildContent(AiInfo ai)
    {
        var root = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };

        // 头部：AI 图标 + 名称 + 地区
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var icon = new Image
        {
            Source = new BitmapImage(new Uri(ai.Icon)),
            Width = 44,
            Height = 44,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        head.Children.Add(icon);

        var name = new TextBlock
        {
            Text = ai.Name,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        head.Children.Add(name);

        var region = new TextBlock
        {
            Text = ai.Region,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Padding = new Thickness(8, 2, 8, 2)
        };
        region.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        region.SetResourceReference(TextBlock.BackgroundProperty, "ControlFillColorDefaultBrush");
        head.Children.Add(region);
        root.Children.Add(head);

        // 对话链接（可点击）
        var link = new Hyperlink(new Run(ai.Url)) { NavigateUri = new Uri(ai.Url) };
        link.Click += (_, _) => OpenUrl(ai.Url);
        link.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x60, 0xA5, 0xFA));
        root.Children.Add(BuildRow("对话链接", new TextBlock(link)));

        // 分隔线
        var sep = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) };
        sep.SetResourceReference(Border.BackgroundProperty, "ControlStrokeColorDefaultBrush");
        root.Children.Add(sep);

        // 三行信息
        root.Children.Add(BuildRow("适用范围", BuildValue(ai.Region)));
        root.Children.Add(BuildRow("适合工作", BuildValue(ai.Works)));
        root.Children.Add(BuildRow("推荐理由", BuildValue(ai.Reason)));
        return root;
    }

    private static StackPanel BuildRow(string label, UIElement value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        var l = new TextBlock
        {
            Text = label,
            FontWeight = FontWeights.SemiBold,
            MinWidth = 72,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 8, 0)
        };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        row.Children.Add(l);
        row.Children.Add(value);
        return row;
    }

    private static TextBlock BuildValue(string text)
    {
        var v = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 380,
            VerticalAlignment = VerticalAlignment.Top
        };
        v.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return v;
    }

    private static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });

    /// <summary>项目 logo（titlelogo.ico），与 UiMessageBox 同款。</summary>
    private static ImageSource? TryLoadAppIcon()
    {
        try
        {
            _appIcon ??= new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.ico"));
            return _appIcon;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>JsApiReference.md 读取 + 复制（pack 嵌入优先，磁盘兜底）。</summary>
public static class ApiDoc
{
    private const string PackUri = "pack://application:,,,/Assets/Docs/JsApiReference.md";
    private static string? _cache;

    public static string? GetText()
    {
        if (_cache != null) return _cache;
        try
        {
            var sri = Application.GetResourceStream(new Uri(PackUri));
            if (sri != null)
                using (var r = new StreamReader(sri.Stream))
                    return _cache = r.ReadToEnd();
        }
        catch { /* 未嵌入 → 走磁盘 */ }
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, "Assets", "Docs", "JsApiReference.md");
            if (File.Exists(p)) return _cache = File.ReadAllText(p);
        }
        catch { }
        return null;
    }

    /// <summary>带重试的剪贴板写入。只走 Win32 版 ClipboardHelper（内部 5 次重试、全程吞异常、不抛 COMException）。
    /// 不再退回 WPF Clipboard.SetText：它底层同样是 OpenClipboard，Win32 失败时它也必然失败，
    /// 却会把 CLIPBRD_E_CANT_OPEN 抛给调试器（「引发的异常」），是纯粹的噪声来源。</summary>
    private static Task<bool> TrySetClipboardAsync(string text)
        => Task.FromResult(ClipboardHelper.SetText(text));

    /// <summary>复制全文到剪贴板；剪贴板被占用时降级为打开查看窗口手动复制。</summary>
    public static async Task CopyToClipboardAsync()
    {
        var t = GetText();
        if (string.IsNullOrEmpty(t))
        {
            await UiMessageBox.InfoAsync("API 文档", "未找到 JsApiReference.md（Assets\\Docs）");
            return;
        }

        if (await TrySetClipboardAsync(t))
        {
            await UiMessageBox.InfoAsync("API 文档已复制",
                "已把 JsApiReference.md 全文复制到剪贴板，粘贴给任意 AI，它就能按你的需求写脚本");
            return;
        }

        await UiMessageBox.InfoAsync("剪贴板被占用",
            "系统剪贴板正被其他程序占用，自动复制失败。\n已打开文档查看窗口：Ctrl+A 全选 → Ctrl+C 手动复制。");
        OpenViewer();
    }

    private static System.Windows.Window? _viewer;

    /// <summary>API 文档查看窗口（纯代码构建，不占新文件）。只读、可全选，右上角带复制按钮。</summary>
    public static void OpenViewer()
    {
        if (_viewer != null && _viewer.IsLoaded) { _viewer.Activate(); return; }
        if (_viewer != null) _viewer = null;   // 已关闭的残留引用，丢弃重建

        var t = GetText();
        if (string.IsNullOrEmpty(t)) return;

        var copyBtn = new System.Windows.Controls.Button
        {
            Content = "📋 复制全文（粘贴给 AI）",
            Padding = new System.Windows.Thickness(12, 6, 12, 6),
            Margin = new System.Windows.Thickness(0, 4, 8, 8),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
        };
        copyBtn.Click += async (_, _) =>
        {
            if (await TrySetClipboardAsync(t)) copyBtn.Content = "✅ 已复制";
            else copyBtn.Content = "❌ 被占用，请手动 Ctrl+C";
        };

        var box = new System.Windows.Controls.TextBox
        {
            Text = t,
            IsReadOnly = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 13,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new System.Windows.Thickness(0),
        };
        var border = new System.Windows.Controls.Border
        {
            Child = box,
            CornerRadius = new System.Windows.CornerRadius(8),
            BorderThickness = new System.Windows.Thickness(1),
            Padding = new System.Windows.Thickness(8),
        };
        border.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        border.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");

        var root = new System.Windows.Controls.DockPanel { Margin = new System.Windows.Thickness(12) };
        System.Windows.Controls.DockPanel.SetDock(copyBtn, System.Windows.Controls.Dock.Top);
        root.Children.Add(copyBtn);
        root.Children.Add(border);

        _viewer = new System.Windows.Window   // 普通 Window：自带系统标题栏，必有 ✕
        {
            Title = "API 文档 · JsApiReference.md（只读，可全选复制）",
            Width = 960,
            Height = 700,
            WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            Owner = System.Windows.Application.Current.MainWindow,
            Content = root,
            Background = System.Windows.Application.Current.TryFindResource("ApplicationBackgroundBrush")
                         as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White,
        };
        _viewer.Closed += (_, _) => _viewer = null;   // 关闭即释放引用
        _viewer.Show();
    }
}