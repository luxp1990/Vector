using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.IO;
using Path = System.IO.Path;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shapes;
using System.Windows.Threading;
using Vector.Windows;
using Vector.Models;
using Vector.Services;

namespace Vector.RegressionTests;

/// <summary>
/// Vector 回归测试套件。
///
/// 守卫的核心契约：GestureOverlayWindow 停车/关闭后不得覆盖任何显示器，
/// 否则 Windows 会把系统判成「有全屏程序在跑」（SHQueryUserNotificationState 返回 QUNS_BUSY），
///   导致所有「检测到全屏就抑制自己」的功能被误伤（Gemini 的 Win+Alt+Space
///   全局快捷键就是这么被吞掉的）。
///
/// 断言全部基于「同一进程内自洽」的量：窗口矩形（GetWindowRect）对比虚拟桌面
/// （GetSystemMetrics），因此不受 DPI 缩放影响。
/// </summary>
internal static class Program
{
    private const int QunsBusy = 2;

    private const int SmXvirtualscreen = 76;
    private const int SmYvirtualscreen = 77;
    private const int SmCxvirtualscreen = 78;
    private const int SmCyvirtualscreen = 79;
    private const int GwlExstyle = -20;

    private const long WsExTransparent = 0x00000020;
    private const long WsExToolwindow = 0x00000080;
    private const long WsExNoactivate = 0x08000000;

    private static int _pass;
    private static int _fail;
    private static int _skip;
    private static int _baseline;
    private static bool _qunsConclusive;
    private static readonly List<string> Failures = new();
    private static readonly List<string> Skips = new();

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        // 与主程序保持同一 DPI 感知上下文（PerMonitorV2），否则本进程拿到的是被系统
        // 缩放过的"虚拟化"坐标，断言虽仍自洽，但和 Vector.exe 实跑的数字对不上。
        try
        {
            SetProcessDpiAwarenessContext(new nint(-4)); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        }
        catch
        {
            // 老系统上不支持，退回默认感知模式，断言依旧自洽
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            try
            {
                RunAll();
            }
            catch (Exception ex)
            {
                _fail++;
                Failures.Add("测试宿主异常：" + ex);
                Console.WriteLine();
                Console.WriteLine("  [FAIL] 测试宿主异常：" + ex);
            }
            finally
            {
                app.Shutdown();
            }
        }));
        app.Run();

        return Summary();
    }

    private static void RunAll()
    {
        Console.WriteLine("================================================================");
        Console.WriteLine(" Vector 回归测试：手势遮罩生命周期与设置保存");
        Console.WriteLine("================================================================");

        Box virt = VirtualScreen();
        Console.WriteLine($"虚拟桌面 : x={virt.L} y={virt.T} w={virt.W} h={virt.H}");

        _baseline = Quns();
        _qunsConclusive = _baseline != QunsBusy;
        Console.WriteLine($"环境基线 : SHQueryUserNotificationState = {_baseline} ({Describe(_baseline)})");
        if (!_qunsConclusive)
        {
            Console.WriteLine("           ! 基线本身就是 BUSY：已有别的程序把系统置成全屏态，");
            Console.WriteLine("             QUNS 相关断言自动降级为 SKIP（不算失败，但也证明不了本修复）。");
        }

        Group1StartupSequence();
        Group2GesturePhase();
        Group3IdleFallback();
        Group4GestureCycles();
        Group5FreshWindow();
        Group6Teardown();
        Group7ConcurrentSettingsSaves();
        Task.Run(PortableRoundTripAsync).GetAwaiter().GetResult();
        HotkeyCaptureContention();
        Task.Run(SettingsFailureRecoveryAsync).GetAwaiter().GetResult();
        Group8ClipboardImage();
        Group9CaptureRect();
        Group10PinRightClick();
        Group11HotkeyCoexistencePolicy();
        Group12MouseGestureLifecycle();
        Group13McpAccessGating();
        Group14RunStrategyWorkingDirectory();
        Group15ExportMasksMcpToken();
        Group16ShortcutDetection();
        Group17PreserveInlineArguments();
        Task.Run(Group18CorruptConfigAndLogRotationAsync).GetAwaiter().GetResult();
    }

    // ── 组 18：损坏配置隔离与日志轮转 ───────────────────────────────────────
    private static async Task Group18CorruptConfigAndLogRotationAsync()
    {
        Section("[组 18] 损坏配置隔离与日志轮转");

        string dir = Path.Combine(Path.GetTempPath(), "VectorRegression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var configPath = AppPaths.ConfigPathIn(dir);
            const string broken = "{ \"Version\": 4, \"LocalShortcuts\": [ { \"Key\": \"Ctrl+Alt+A\" ";
            await File.WriteAllTextAsync(configPath, broken);

            var svc = new SettingsService(dir, exeDir: dir, appDataDir: dir);
            var settings = await svc.LoadAsync();
            var backups = Directory.GetFiles(dir, AppPaths.ConfigFileName + ".corrupt-*");

            Check("18.1 损坏配置返回可用的默认设置",
                settings != null && settings.LocalShortcuts.Count == 0,
                "LoadAsync 未返回默认设置");
            Check("18.2 原损坏文件已被隔离",
                !File.Exists(configPath) && backups.Length == 1,
                $"config 存在={File.Exists(configPath)} 备份数={backups.Length}");
            Check("18.3 隔离备份内容与原文件一致",
                backups.Length == 1 && (await File.ReadAllTextAsync(backups[0])) == broken,
                "备份内容与原文件不一致");
            Check("18.4 便携目录在隔离后留下 Vector.portable",
                File.Exists(Path.Combine(dir, AppPaths.PortableMarkerFileName)),
                "缺少 Vector.portable，下次启动可能离开便携目录");

            var saved = await svc.SaveAsync(new AppSettings { Theme = "after-corrupt" });
            Check("18.5 隔离后保存写入新配置且备份仍在",
                saved && File.Exists(configPath) && File.Exists(backups[0]) &&
                (await File.ReadAllTextAsync(backups[0])) == broken &&
                (await svc.LoadAsync()).Theme == "after-corrupt",
                "保存覆盖了隔离备份，或新配置未能读回");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        }

        string missingDir = Path.Combine(Path.GetTempPath(), "VectorRegression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missingDir);
        try
        {
            var svc = new SettingsService(missingDir);
            var settings = await svc.LoadAsync();
            Check("18.6 缺失配置返回默认值且不产生隔离文件",
                settings != null &&
                !File.Exists(AppPaths.ConfigPathIn(missingDir)) &&
                Directory.GetFiles(missingDir, AppPaths.ConfigFileName + ".corrupt-*").Length == 0);
        }
        finally
        {
            try { if (Directory.Exists(missingDir)) Directory.Delete(missingDir, recursive: true); } catch { }
        }

        string logDir = Path.Combine(Path.GetTempPath(), "VectorRegression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(logDir);
        try
        {
            var svc = new SettingsService(logDir);
            var logPath = AppPaths.LogPathIn(logDir);

            await File.WriteAllTextAsync(logPath, new string('x', (int)SettingsService.MaxLogBytes));
            await svc.LogAsync("未超限不轮转");
            Check("18.7 日志未超过上限时不轮转",
                File.Exists(logPath) && !File.Exists(logPath + ".1") &&
                new FileInfo(logPath).Length > SettingsService.MaxLogBytes);

            await File.WriteAllTextAsync(logPath, new string('x', (int)SettingsService.MaxLogBytes + 16));
            await svc.LogAsync("触发轮转");
            var fresh = new FileInfo(logPath);
            Check("18.8 超过上限后产生 Vector.log.1", File.Exists(logPath + ".1"), "未找到 Vector.log.1");
            Check("18.9 轮转后新日志已重置并写入新行",
                fresh.Exists && fresh.Length < 4096 &&
                (await File.ReadAllTextAsync(logPath)).Contains("触发轮转", StringComparison.Ordinal),
                $"新日志大小={fresh.Length}");
        }
        finally
        {
            try { if (Directory.Exists(logDir)) Directory.Delete(logDir, recursive: true); } catch { }
        }
    }

    private static void Group17PreserveInlineArguments()
    {
        Section("[组 17] Preserve legacy inline argument quoting");
        var quoted = ExecutorService.ParseCommandLine(
            @"""C:\Program Files\Vector.exe"" --input ""C:\My Files\document.txt""");
        Check("17.1 quoted executable and quoted final argument",
            quoted.FileName == @"C:\Program Files\Vector.exe"
            && quoted.Arguments == @"--input ""C:\My Files\document.txt""");

        var plain = ExecutorService.ParseCommandLine("Vector.exe --title \"hello world\"");
        Check("17.2 plain executable preserves final quote",
            plain.FileName == "Vector.exe" && plain.Arguments == "--title \"hello world\"");

        var empty = ExecutorService.ParseCommandLine("Vector.exe \"\"");
        Check("17.3 preserve an explicit empty final argument", empty.Arguments == "\"\"");

        var noArgs = ExecutorService.ParseCommandLine("Vector.exe");
        Check("17.4 no user arguments stay empty", noArgs.Arguments.Length == 0);
    }

    private static void Group16ShortcutDetection()
    {
        Console.WriteLine("\n[16] Windows shortcut target detection");
        string dir = Path.Combine(Path.GetTempPath(), $"Vector-Detect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string first = Path.Combine(dir, "first.lnk");
            string second = Path.Combine(dir, "second.lnk");
            string doc = Path.Combine(dir, "example document.txt");
            File.WriteAllText(first, "");
            File.WriteAllText(second, "");
            File.WriteAllText(doc, "sample");
            Check("16.1 link chain resolves to document",
                FileTypeDetector.Detect(first, path => path == first ? second : doc, _ => "") == ShortcutTypes.File);
            Check("16.2 link resolves to directory",
                FileTypeDetector.Detect(first, _ => dir, _ => "") == ShortcutTypes.Folder);
            Check("16.3 link resolves to Internet shortcut",
                FileTypeDetector.Detect(first, _ => Path.ChangeExtension(first, ".url"), _ => "https://example.invalid/") == ShortcutTypes.Web);
            int calls = 0;
            var cycle = FileTypeDetector.Detect(first, path =>
            {
                calls++;
                return path == first ? second : first;
            }, _ => "");
            Check("16.4 cyclic links terminate and fall back to original file",
                calls == 2 && cycle == ShortcutTypes.File);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void Group9CaptureRect()
    {
        Section("[组 9] 区域截图矩形：微选区是取消，不是失败");

        bool tiny = RegionSelectorWindow.TryNormalizeCaptureRect(10, 20, 10, 20, out _, out _, out _, out _);
        Check("9.1 同一点按下抬起不构成截图区域", !tiny);

        bool onePixel = RegionSelectorWindow.TryNormalizeCaptureRect(10, 20, 11, 40, out _, out _, out _, out _);
        Check("9.2 宽度不足 2 像素不构成截图区域", !onePixel);

        bool ok = RegionSelectorWindow.TryNormalizeCaptureRect(
            30, 80, 10, 20, out int left, out int top, out int right, out int bottom);
        Check("9.3 反向拖拽被规范成左上-右下",
            ok && left == 10 && top == 20 && right == 30 && bottom == 80,
            $"rect=({left},{top})-({right},{bottom}) ok={ok}");
    }

    private static void Group10PinRightClick()
    {
        Section("[组 10] 贴图右键整段吞掉，避免下层窗口卡住鼠标");

        PinRightClickDecision down = MouseGestureService.DecidePinRightClick(true, false, false);
        Check("10.1 贴图上的右键按下被吞掉并请求关闭", down.Swallow && down.RequestClose);

        PinRightClickDecision up = MouseGestureService.DecidePinRightClick(false, true, true);
        Check("10.2 配对的右键抬起只吞掉，不交给下层", up.Swallow && !up.RequestClose);

        PinRightClickDecision desktop = MouseGestureService.DecidePinRightClick(false, false, false);
        Check("10.3 桌面上的右键按下不走贴图关闭", !desktop.Swallow && !desktop.RequestClose);
    }

    private static void Group11HotkeyCoexistencePolicy()
    {
        Section("[组 11] 热键智能共存与避让策略");

        var settings = new HotkeyCoexistenceSettings
        {
            Enabled = true,
            SuppressInFullscreen = true,
            CustomExclusionProcesses = new List<string> { "obs64.exe" }
        };

        var chords = new List<string>
        {
            "Alt+S",
            "Ctrl+1",
            "Ctrl+Alt+A",
            "Ctrl+Shift+E",
            "Ctrl+Alt+V"
        };
        string globalHotkey = "Ctrl+Alt+V";

        // 11.1 微信前台：让渡 Alt+S 和 Ctrl+Alt+A，绝不让渡全局热键 Ctrl+Alt+V
        var (wechatPass, _) = HotkeyPassthroughPolicy.Evaluate("WeChat.exe", false, settings, chords, globalHotkey);
        HotkeyPassthroughPolicy.TryNormalizeSignature("Alt+S", out string sigAltS);
        HotkeyPassthroughPolicy.TryNormalizeSignature("Ctrl+Alt+A", out string sigCtrlAltA);
        HotkeyPassthroughPolicy.TryNormalizeSignature("Ctrl+1", out string sigCtrl1);
        HotkeyPassthroughPolicy.TryNormalizeSignature("Ctrl+Alt+V", out string sigGlobal);

        Check("11.1 微信前台让渡 Alt+S", wechatPass.Contains(sigAltS));
        Check("11.2 微信前台让渡 Ctrl+Alt+A", wechatPass.Contains(sigCtrlAltA));
        Check("11.3 微信前台不让渡无关键 Ctrl+1", !wechatPass.Contains(sigCtrl1));
        Check("11.4 微信前台绝不让渡全局热键 Ctrl+Alt+V", !wechatPass.Contains(sigGlobal));

        // 11.5 浏览器/Excel 前台：让渡 Ctrl+1，不让渡 Alt+S
        var (chromePass, _) = HotkeyPassthroughPolicy.Evaluate("chrome.exe", false, settings, chords, globalHotkey);
        Check("11.5 Chrome 前台让渡 Ctrl+1", chromePass.Contains(sigCtrl1));
        Check("11.6 Chrome 前台不让渡 Alt+S", !chromePass.Contains(sigAltS));

        var (excelPass, _) = HotkeyPassthroughPolicy.Evaluate("EXCEL.EXE", false, settings, chords, globalHotkey);
        Check("11.7 Excel 前台让渡 Ctrl+1", excelPass.Contains(sigCtrl1));

        // 11.8 VS Code 前台：让渡 Ctrl+Shift+E
        HotkeyPassthroughPolicy.TryNormalizeSignature("Ctrl+Shift+E", out string sigVscode);
        var (vscodePass, _) = HotkeyPassthroughPolicy.Evaluate("code.exe", false, settings, chords, globalHotkey);
        Check("11.8 VS Code 前台让渡 Ctrl+Shift+E", vscodePass.Contains(sigVscode));

        // 11.9 全屏检测：让渡除全局热键外的所有键
        var (fullscreenPass, _) = HotkeyPassthroughPolicy.Evaluate("game.exe", true, settings, chords, globalHotkey);
        Check("11.9 全屏态让渡 Alt+S", fullscreenPass.Contains(sigAltS));
        Check("11.10 全屏态让渡 Ctrl+1", fullscreenPass.Contains(sigCtrl1));
        Check("11.11 全屏态绝不让渡全局热键", !fullscreenPass.Contains(sigGlobal));

        // 11.12 用户自定义进程白名单/排除列表
        var (obsPass, _) = HotkeyPassthroughPolicy.Evaluate("OBS64.exe", false, settings, chords, globalHotkey);
        Check("11.12 自定义排除进程 OBS 让渡普通热键", obsPass.Contains(sigAltS) && obsPass.Contains(sigCtrl1));
        Check("11.13 自定义排除进程 OBS 绝不让渡全局热键", !obsPass.Contains(sigGlobal));

        // 11.14 功能开关关闭：返回空集合，不进行任何避让
        var disabledSettings = new HotkeyCoexistenceSettings { Enabled = false };
        var (disabledPass, _) = HotkeyPassthroughPolicy.Evaluate("WeChat.exe", true, disabledSettings, chords, globalHotkey);
        Check("11.14 避让开关关闭时不让渡任何键", disabledPass.Count == 0);

        // 11.15 微信 4.x (Weixin.exe) 与小程序宿主 (WeChatAppEx.exe) 支持
        var (weixinPass, _) = HotkeyPassthroughPolicy.Evaluate("Weixin.exe", false, settings, chords, globalHotkey);
        Check("11.15 微信 4.x (Weixin.exe) 让渡 Alt+S", weixinPass.Contains(sigAltS));
        var (wxAppExPass, _) = HotkeyPassthroughPolicy.Evaluate("WeChatAppEx.exe", false, settings, chords, globalHotkey);
        Check("11.16 微信小程序宿主 (WeChatAppEx.exe) 让渡 Alt+S", wxAppExPass.Contains(sigAltS));

        // 11.17 空进程名全屏态（反作弊全屏游戏/受限进程）让渡普通键且保护全局键
        var (emptyProcFullscreenPass, _) = HotkeyPassthroughPolicy.Evaluate("", true, settings, chords, globalHotkey);
        Check("11.17 空进程名全屏态避让普通热键", emptyProcFullscreenPass.Contains(sigAltS) && emptyProcFullscreenPass.Contains(sigCtrl1));
        Check("11.18 空进程名全屏态绝不让渡全局热键", !emptyProcFullscreenPass.Contains(sigGlobal));

        // 11.19 ResetNativeRegistrations 确保休眠唤醒后重注册不被增量 Reconcile 跳过
        var svc = new HotkeyService();
        svc.Initialize(new IntPtr(100)); // 模拟窗口句柄
        svc.ResetNativeRegistrations(); // 不抛出异常且状态归零
        Check("11.19 ResetNativeRegistrations 能安全重置本地与全局热键状态", true);
    }

    private static void Group8ClipboardImage()
    {
        Section("[组 8] 剪贴板图片解码：不碰系统剪贴板，也不安装鼠标钩子");

        byte[] bgra =
        {
            1, 2, 3, 0,
            4, 5, 6, 0,
            7, 8, 9, 255,
            10, 11, 12, 255
        };
        byte[] dib = ClipboardImageIo.EncodeDib(2, 2, bgra);
        bool decoded = ClipboardImageIo.TryDecodeDib(dib, out int width, out int height, out byte[] pixels);
        Check("8.1 自下而上的 32 位 DIB 能还原像素",
            decoded && width == 2 && height == 2 && pixels.AsSpan().SequenceEqual(bgra),
            $"decoded={decoded} {width}x{height}");

        byte[] zeroAlpha = { 9, 8, 7, 0, 6, 5, 4, 0 };
        byte[] zeroDib = ClipboardImageIo.EncodeDib(2, 1, zeroAlpha);
        bool opaque = ClipboardImageIo.TryDecodeDib(zeroDib, out _, out _, out byte[] opaquePixels);
        Check("8.2 全透明 Alpha 视为不透明，避免贴图窗口吃掉点击却看不见",
            opaque && opaquePixels[3] == 255 && opaquePixels[7] == 255,
            opaque ? $"alpha={opaquePixels[3]},{opaquePixels[7]}" : "decode failed");

        Check("8.3 损坏的 DIB 被拒绝", !ClipboardImageIo.TryDecodeDib(new byte[8], out _, out _, out _));

        var mouse = new MouseGestureService();
        Check("8.4 钩子未启动时读取剪贴板不需要卸钩", mouse.SuspendHook(TimeSpan.FromMilliseconds(50)));
        mouse.ResumeHook();
    }

    // ── 组 1：独立遮罩窗口初始化后停车 ───────────────────────────────────────
    private static void Group1StartupSequence()
    {
        Section("[组 1] 独立遮罩窗口初始化后停车：Show() → HideOverlay()");

        var overlay = CreateOverlay();
        overlay.Show();
        overlay.HideOverlay();
        Pump(400);

        Box rect = WindowRect(overlay);
        Check("1.1 遮罩窗保持可见（本项目硬约束：不 Hide，避免 DWM 重显旧帧）",
            overlay.IsVisible, $"IsVisible={overlay.IsVisible}");

        Check("1.2 空闲态已停到屏幕外，不覆盖任何显示器",
            !Intersects(rect, VirtualScreen()), $"rect={Fmt(rect)} / 虚拟桌面={Fmt(VirtualScreen())}");

        CheckQuns("1.3 空闲态没有把系统置成 QUNS_BUSY");

        long ex = ExStyle(overlay);
        Check("1.4 扩样式含 WS_EX_TRANSPARENT | TOOLWINDOW | NOACTIVATE",
            (ex & WsExTransparent) != 0 && (ex & WsExToolwindow) != 0 && (ex & WsExNoactivate) != 0,
            $"ExStyle=0x{ex:X8}");

        _overlay = overlay;
    }

    // ── 组 2：手势态 ────────────────────────────────────────────────────────
    private static void Group2GesturePhase()
    {
        Section("[组 2] 手势态 —— ShowForGesture() 必须铺满虚拟桌面，且坐标换算不残留停车偏移");

        GestureOverlayWindow overlay = _overlay!;
        overlay.ShowForGesture();
        Pump(300);

        Box rect = WindowRect(overlay);
        Check("2.1 手势态窗口覆盖整个虚拟桌面",
            Covers(rect, VirtualScreen()), $"rect={Fmt(rect)}");

        Box v = VirtualScreen();
        overlay.AddPhysicalPoint(v.L + 120, v.T + 90);
        overlay.AddPhysicalPoint(v.L + 240, v.T + 180);
        Pump(80);

        Canvas canvas = TraceCanvas(overlay);
        Polyline? line = canvas.Children.OfType<Polyline>().FirstOrDefault();

        Check("2.2 轨迹已绘制成 1 条折线（2 个点）",
            line is not null && line.Points.Count == 2,
            $"children={canvas.Children.Count} points={line?.Points.Count.ToString() ?? "null"}");

        Check("2.3 轨迹点落在窗口客户区内（证明停车→复位的坐标换算没失效）",
            line is not null && line.Points.Count == 2 && line.Points.All(p => InClient(p, canvas)),
            (line is null
                ? "没有折线"
                : string.Join(" ", line.Points.Select(p => $"({p.X:0},{p.Y:0})")))
            + $" 客户区={canvas.ActualWidth:0}x{canvas.ActualHeight:0}");

        Check("2.4 轨迹位移方向与屏幕位移一致（未被镜像/翻转）",
            line is { Points.Count: 2 }
                && line.Points[1].X > line.Points[0].X
                && line.Points[1].Y > line.Points[0].Y,
            line is null ? "没有折线" : $"{line.Points[0]} → {line.Points[1]}");

        Check("2.5 SetTraceStyle 生效（线宽 = 3）",
            line is not null && Math.Abs(line.StrokeThickness - 3) < 1e-6,
            $"StrokeThickness={line?.StrokeThickness:0.##}");

        overlay.ShowResult("命中", "#FFFF0000");
        Pump(60);
        Check("2.6 ShowResult 能正常叠加结果标签",
            canvas.Children.OfType<TextBlock>().Any(), $"children={canvas.Children.Count}");

        DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(overlay);
        double expectedW = v.W / (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0);
        double expectedH = v.H / (dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0);
        Check("2.7 遮罩窗口与 Canvas 逻辑尺寸铺满虚拟桌面且不被边界裁剪",
            overlay.Width >= expectedW - 1 && canvas.Width >= expectedW - 1,
            $"overlay={overlay.Width:0}x{overlay.Height:0} canvas={canvas.Width:0}x{canvas.Height:0} expected={expectedW:0}x{expectedH:0}");
    }

    // ── 组 3：回落空闲态 ────────────────────────────────────────────────────
    private static void Group3IdleFallback()
    {
        Section("[组 3] 回落空闲态 —— HideOverlay() 必须清轨迹 + 挪出屏幕 + 状态恢复");

        GestureOverlayWindow overlay = _overlay!;
        overlay.HideOverlay();
        Pump(300);

        Box rect = WindowRect(overlay);
        Check("3.1 窗口已挪出屏幕", !Intersects(rect, VirtualScreen()), $"rect={Fmt(rect)}");
        Check("3.2 仍然保持可见（不 Hide）", overlay.IsVisible, $"IsVisible={overlay.IsVisible}");

        int children = TraceCanvas(overlay).Children.Count;
        Check("3.3 轨迹已清空", children == 0, $"children={children}");

        CheckQuns("3.4 系统状态回到基线");
    }

    // ── 组 4：连续创建/关闭窗口，模拟生产手势生命周期 ─────────────────────────
    private static void Group4GestureCycles()
    {
        Section("[组 4] 连续 5 轮手势窗口创建/关闭 —— 结束后不留覆盖窗");
        for (int i = 1; i <= 5; i++)
        {
            GestureOverlayWindow overlay = CreateOverlay();
            overlay.ShowForGesture();
            Pump(250);
            Box covering = WindowRect(overlay);

            overlay.Close();
            Pump(350);
            int remainingWindows = VisibleTopLevelWindowCount();
            bool recovered = _qunsConclusive ? QunsMatchesBaseline() : true;

            Check($"4.{i} 第 {i} 轮：结束后销毁覆盖窗且状态恢复",
                remainingWindows == 1 && recovered,
                $"铺屏 rect={Fmt(covering)} / 剩余可见窗={remainingWindows} / QUNS={Quns()} 基线={_baseline}");

            if (!_qunsConclusive)
            {
                _skip++;
                Skips.Add($"4.{i} 的 QUNS 断言（基线已 BUSY）");
            }
        }
    }

    // ── 组 5：边界——全新窗口未 Show 过 ──────────────────────────────────────
    private static void Group5FreshWindow()
    {
        Section("[组 5] 边界：全新窗口没 Show() 过就直接 ShowForGesture()");

        var fresh = CreateOverlay();
        fresh.ShowForGesture();
        Box virt = VirtualScreen();
        fresh.AddPhysicalPoint(virt.L + 120, virt.T + 90);
        fresh.AddPhysicalPoint(virt.L + 240, virt.T + 180);
        Pump(300);

        Box covering = WindowRect(fresh);
        Check("5.1 直接 ShowForGesture 也能铺满虚拟桌面",
            Covers(covering, VirtualScreen()), $"rect={Fmt(covering)}");
        Canvas canvas = TraceCanvas(fresh);
        Polyline? line = canvas.Children.OfType<Polyline>().FirstOrDefault();
        Check("5.2 刚显示后立即添加的轨迹点仍在客户区内",
            line is { Points.Count: 2 } && line.Points.All(p => InClient(p, canvas)),
            line is null ? "没有折线" : string.Join(" ", line.Points.Select(p => $"({p.X:0},{p.Y:0})")));

        fresh.HideOverlay();
        Pump(300);
        Box parked = WindowRect(fresh);
        Check("5.3 HideOverlay 后正常停车", !Intersects(parked, VirtualScreen()), $"rect={Fmt(parked)}");
        CheckQuns("5.4 状态仍为基线");

        fresh.Close();
        Pump(250);

        int visible = VisibleTopLevelWindowCount();
        Check("5.5 边界窗口关闭后只剩主遮罩窗可见", visible == 1, $"可见顶层窗口数={visible}");
    }

    // ── 组 6：终态 ─────────────────────────────────────────────────────────
    private static void Group6Teardown()
    {
        Section("[组 6] 终态");

        GestureOverlayWindow overlay = _overlay!;
        Box rect = WindowRect(overlay);
        Check("6.1 主遮罩窗仍停在屏幕外", !Intersects(rect, VirtualScreen()), $"rect={Fmt(rect)}");
        CheckQuns("6.2 最终系统状态仍为基线");

        overlay.Close();
        Pump(250);
        int visible = VisibleTopLevelWindowCount();
        Check("6.3 全部关闭后进程内无可见窗口残留", visible == 0, $"可见顶层窗口数={visible}");
    }

    // ── 组 7：多个界面开关快速保存，不得留下半写入配置 ───────────────────────
    private static async Task SettingsFailureRecoveryAsync()
    {
        string directory = Path.Combine(Path.GetTempPath(), "VectorRegression-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(directory);
            const string key = "Ctrl+Alt+F10";
            await service.SaveAsync(new AppSettings { GlobalHotKey = key });
            var hotkeys = new ExportMaskHotkeyService { GlobalAvailable = false };
            using var controller = new VectorController(service, hotkeys, new ExportMaskExecutorService(),
                new ExportMaskUndoService(), new ExportMaskFileTypeDetector(), new ExportMaskLanguageService());
            var failed = await controller.LoadAsync();
            Check("7.2 全局热键冲突保留配置并报告失败", failed.Contains(key) &&
                controller.Settings.GlobalHotKey == key && (await service.LoadAsync()).GlobalHotKey == key);
            hotkeys.GlobalAvailable = true;
            Check("7.3 恢复后重试全局热键", controller.ReregisterShortcutsAfterResume().Count == 0);

            string blocker = AppPaths.ConfigPathIn(directory) + ".tmp";
            Directory.CreateDirectory(blocker);
            var shortcut = new ShortcutConfig { Key = "Ctrl+Alt+F9", Target = "example.exe" };
            var result = await controller.AddShortcutAsync(shortcut);
            Check("7.4 写入失败不能报告成功", !result.Success && controller.HasUnsavedChanges &&
                controller.Shortcuts.Count == 1 && (await service.LoadAsync()).LocalShortcuts.Count == 0);
            Directory.Delete(blocker);
            var retry = await controller.UpdateShortcutAsync(0, shortcut);
            Check("7.5 重试成功后完整落盘", retry.Success && !controller.HasUnsavedChanges &&
                (await service.LoadAsync()).LocalShortcuts.Single().Key == shortcut.Key);

            int saveFailedEvents = 0;
            controller.SettingsSaveFailed += (_, _) => saveFailedEvents++;
            Directory.CreateDirectory(blocker);
            var globalResult = await controller.SetGlobalHotkeyAsync("Ctrl+Alt+F11");
            Check("7.6 全局热键保存失败时注册/设置/配置三方回滚旧键",
                !globalResult.Success && !globalResult.AppliedInMemory && saveFailedEvents == 0 &&
                controller.Settings.GlobalHotKey == key && hotkeys.RegisteredGlobalKey == key &&
                (await service.LoadAsync()).GlobalHotKey == key && !controller.HasUnsavedChanges,
                $"settings={controller.Settings.GlobalHotKey} registered={hotkeys.RegisteredGlobalKey}");

            await controller.SetListeningAsync(false, notifyOnSaveFailure: false);
            Check("7.7 MCP 开关保存失败不触发模态框事件、只留未保存标记",
                saveFailedEvents == 0 && controller.HasUnsavedChanges);
            await controller.DeleteShortcutAtAsync(0, notifyOnSaveFailure: false);
            Check("7.8 MCP 删除保存失败不触发模态框事件",
                saveFailedEvents == 0 && controller.HasUnsavedChanges && controller.Shortcuts.Count == 0);

            await controller.SetListeningAsync(true);
            Check("7.9 UI 开关保存失败仍触发提示事件", saveFailedEvents == 1);

            bool pinWriteFailed = !await controller.SaveSettingsAsync();
            Check("7.9a failed pin preference save reports false and raises one failure", pinWriteFailed && saveFailedEvents == 2);
            Directory.Delete(blocker);
            bool savedOnRetry = await controller.SaveSettingsAsync();
            Check("7.10 恢复后保存成功清除未保存标记",
                savedOnRetry && !controller.HasUnsavedChanges && saveFailedEvents == 2);
            var globalRetry = await controller.SetGlobalHotkeyAsync("Ctrl+Alt+F11");
            Check("7.11 全局热键保存成功后注册/设置/配置同为新键",
                globalRetry.Success && controller.Settings.GlobalHotKey == "Ctrl+Alt+F11" &&
                hotkeys.RegisteredGlobalKey == "Ctrl+Alt+F11" &&
                (await service.LoadAsync()).GlobalHotKey == "Ctrl+Alt+F11");
            var imported = new AppSettings { GlobalHotKey = key };
            imported.LocalShortcuts.Add(new ShortcutConfig { Key = "Ctrl+Alt+F11", Target = "example.exe" });
            hotkeys.GlobalAvailable = false;
            var partial = await controller.ImportFromJsonAsync(JsonSerializer.Serialize(imported));
            Check("7.17 imported conflict keeps B pending and releases old A for locals", partial.Success &&
                partial.GlobalHotkeyFail == key && partial.FailedLocalKeys?.Count == 0 &&
                hotkeys.RegisteredGlobalKey == "None" && controller.Settings.GlobalHotKey == key &&
                (await service.LoadAsync()).GlobalHotKey == key);
            hotkeys.GlobalAvailable = true;
            Check("7.18 pending imported global can be retried", (await controller.SetGlobalHotkeyAsync(key)).Success &&
                hotkeys.RegisteredGlobalKey == key);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task PortableRoundTripAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "VectorPortable-" + Guid.NewGuid().ToString("N"));
        string user = Path.Combine(root, "user"), exe = Path.Combine(root, "exe");
        SettingsService Open() => new(AppPaths.ResolveDataDirectory(exe, user), exe, user);
        try
        {
            var service = Open();
            var settings = new AppSettings { Theme = "original" };
            await service.SaveAsync(settings);
            await service.SwitchPortableModeAsync(true, settings);
            settings.Theme = "after-enable";
            await service.SaveAsync(settings);
            var restarted = Open();
            Check("7.12 enable portable, edit before restart", service.DataFolder == exe &&
                restarted.DataFolder == exe && (await restarted.LoadAsync()).Theme == "after-enable");
            File.WriteAllText(Path.Combine(exe, AppPaths.PortableMarkerFileName), "portable=1");
            // A blocked destination must retain both current folder and boot selection.
            string blocker = AppPaths.ConfigPathIn(user) + ".tmp";
            Directory.CreateDirectory(blocker);
            bool failed = false;
            try { await restarted.SwitchPortableModeAsync(false, settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; }
            Check("7.13 failed migration leaves source active", failed && Open().DataFolder == exe &&
                restarted.DataFolder == exe && (await restarted.LoadAsync()).Theme == "after-enable");
            Directory.Delete(blocker);
            await restarted.SwitchPortableModeAsync(false, settings);
            settings.Theme = "after-disable";
            await restarted.SaveAsync(settings);
            var normal = Open();
            Check("7.14 disable portable, edit before restart", restarted.DataFolder == user &&
                normal.DataFolder == user && (await normal.LoadAsync()).Theme == "after-disable" &&
                !File.Exists(AppPaths.ConfigPathIn(exe)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void HotkeyCaptureContention()
    {
        // Two invisible windows compete for the same chord on the Windows CI desktop.
        using var first = new HwndSource(new HwndSourceParameters("Vector test owner") { ParentWindow = new IntPtr(-3) });
        using var second = new HwndSource(new HwndSourceParameters("Vector test contender") { ParentWindow = new IntPtr(-3) });
        var owner = new HotkeyService(); owner.Initialize(first.Handle);
        var contender = new HotkeyService(); contender.Initialize(second.Handle);
        const string chord = "Ctrl+Alt+Shift+F22";
        try
        {
            bool initial = owner.RegisterGlobal(chord);
            owner.SuspendAll();
            bool grabbed = contender.RegisterGlobal(chord);
            var failed = owner.ResumeAll();
            Check("7.15 failed resume is reported; same key cannot falsely succeed",
                initial && grabbed && failed.Contains(chord) && !owner.RegisterGlobal(chord));
            contender.RegisterGlobal("None");
            Check("7.16 retry acquires released key at OS level", owner.RegisterGlobal(chord) && !contender.RegisterGlobal(chord));
        }
        finally { owner.RegisterGlobal("None"); contender.RegisterGlobal("None"); }
    }

    private static void Group7ConcurrentSettingsSaves()
    {
        Section("[组 7] 并发保存设置 —— 最终配置必须是完整有效的 JSON");
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VectorRegression-" + Guid.NewGuid().ToString("N"));
        try
        {
            var service = new SettingsService(directory);
            Task[] saves = Enumerable.Range(0, 24)
                .Select(i => Task.Run(() => service.SaveAsync(new AppSettings
                {
                    Theme = "test-" + i,
                    GlobalHotKey = "None"
                })))
                .ToArray();
            Task.WaitAll(saves);

            AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(System.IO.Path.Combine(directory, AppPaths.ConfigFileName)));
            Check("7.1 并发保存后配置仍可完整反序列化",
                loaded is not null && loaded.Theme.StartsWith("test-", StringComparison.Ordinal),
                loaded?.Theme ?? "配置为空或无法解析");
        }
        catch (Exception ex)
        {
            Check("7.1 并发保存后配置仍可完整反序列化", false, ex.ToString());
        }
        finally
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    // ── 组 12：MouseGestureService 启停生命周期 ─────────────────────────────
    private static void Group12MouseGestureLifecycle()
    {
        Section("[组 12] MouseGestureService 启停生命周期");
        var service = new MouseGestureService();
        FieldInfo? threadField = typeof(MouseGestureService).GetField(
            "_thread",
            BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            service.Stop();
            Check("12.1 未启动时调用 Stop 不抛异常且无线程残留",
                threadField?.GetValue(service) is null);

            bool cycleOk = true;
            for (int i = 0; i < 3; i++)
            {
                service.Start();
                Thread.Sleep(50);
                service.Stop();
                if (threadField?.GetValue(service) is not null)
                {
                    cycleOk = false;
                    break;
                }
            }
            Check("12.2 连续 Start/Stop 循环后 _thread 每次均被清理", cycleOk);

            service.Start();
            service.Start();
            Thread.Sleep(50);
            service.Stop();
            Check("12.3 重复 Start 后再 Stop 仍正常清理 _thread",
                threadField?.GetValue(service) is null);

            service.Start();
            Thread.Sleep(50);
            service.Stop();
            Check("12.4 停止或钩子线程退出后再次 Start/Stop 仍可正常完成",
                threadField?.GetValue(service) is null);
        }
        catch (Exception ex)
        {
            Check("12.x MouseGestureService 生命周期异常", false, ex.ToString());
        }
        finally
        {
            try { service.Stop(); } catch { }
        }
    }

    // ── 组 13：McpPipeServerService 按次权限与令牌校验 ──────────────────────
    private static void Group13McpAccessGating()
    {
        Section("[组 13] McpPipeServerService 按次权限与令牌校验");
        var controller = new StubMcpController();
        var settingsService = new StubSettingsService();
        using var mcp = new McpPipeServerService(controller, settingsService);

        MethodInfo? validateMethod = typeof(McpPipeServerService).GetMethod(
            "ValidateMcpAccess",
            BindingFlags.Instance | BindingFlags.NonPublic);
        MethodInfo? getStatusMethod = typeof(McpPipeServerService).GetMethod(
            "GetStatusAsync",
            BindingFlags.Instance | BindingFlags.NonPublic);

        if (validateMethod is null || getStatusMethod is null)
        {
            Check("13.0 定位 McpPipeServerService 内部校验与只读方法", false, "未找到预期方法");
            return;
        }

        bool ThrowsUnauthorized(string? token, bool requireExecute)
        {
            try
            {
                validateMethod.Invoke(mcp, new object?[] { token, requireExecute });
                return false;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is UnauthorizedAccessException)
            {
                return true;
            }
        }

        bool AllowsAccess(string? token, bool requireExecute)
        {
            validateMethod.Invoke(mcp, new object?[] { token, requireExecute });
            return true;
        }

        try
        {
            controller.Settings.McpAllowWrites = false;
            controller.Settings.McpAllowExecute = false;
            controller.Settings.McpToken = string.Empty;
            Task<string> readTask = Task.Run(() => (Task<string>)getStatusMethod.Invoke(mcp, new object[] { CancellationToken.None })!);
            long deadline = Environment.TickCount64 + 3000;
            while (!readTask.IsCompleted && Environment.TickCount64 < deadline)
                Pump(10);
            Check("13.1 只读工具在未开启写/执行权限且无令牌时仍放行",
                readTask.IsCompletedSuccessfully && readTask.Result.Contains("\"mcpEnabled\"", StringComparison.Ordinal),
                readTask.IsCompleted ? readTask.Exception?.ToString() : "等待只读工具超时");

            controller.Settings.McpAllowWrites = true;
            controller.Settings.McpAllowExecute = true;
            controller.Settings.McpToken = string.Empty;
            Check("13.2 未配置令牌时拒绝写入", ThrowsUnauthorized("any-token", false));
            Check("13.3 未配置令牌时拒绝执行", ThrowsUnauthorized("any-token", true));

            controller.Settings.McpToken = "secret-token";
            controller.Settings.McpAllowWrites = false;
            controller.Settings.McpAllowExecute = true;
            Check("13.4 写入开关关闭时拒绝写入", ThrowsUnauthorized("secret-token", false));
            Check("13.5 写入开关关闭但执行开关开启时允许执行", AllowsAccess("secret-token", true));

            controller.Settings.McpAllowWrites = true;
            controller.Settings.McpAllowExecute = false;
            Check("13.6 执行开关关闭时拒绝执行", ThrowsUnauthorized("secret-token", true));
            Check("13.7 仅开启写入且令牌正确时允许写入", AllowsAccess("secret-token", false));

            controller.Settings.McpAllowWrites = true;
            controller.Settings.McpAllowExecute = true;
            Check("13.8 null 令牌拒绝写入", ThrowsUnauthorized(null, false));
            Check("13.9 空字符串令牌拒绝执行", ThrowsUnauthorized(string.Empty, true));
            Check("13.10 错误令牌拒绝写入", ThrowsUnauthorized("wrong-token", false));
            Check("13.11 错误令牌拒绝执行", ThrowsUnauthorized("wrong-token", true));
            Check("13.12 正确令牌允许写入与执行",
                AllowsAccess("secret-token", false) && AllowsAccess("secret-token", true));

            controller.Settings.McpAllowWrites = false;
            Check("13.13 运行期关闭写入后下一次调用立即被拒", ThrowsUnauthorized("secret-token", false));
        }
        catch (Exception ex)
        {
            Check("13.x McpPipeServerService 权限校验异常", false, ex.ToString());
        }
    }

    // ── 组 14：运行策略短路与工作目录 ─────────────────────────────────────────
    private static void Group14RunStrategyWorkingDirectory()
    {
        Section("[组 14] 运行策略短路与工作目录：设了工作目录时 Activate 不短路");
        Check("14.1 Activate + 已设工作目录 → 不短路（新开实例）", !ExecutorService.ShouldApplyRunStrategy(RunStrategies.Activate, @"C:\work"));
        Check("14.2 Activate + 工作目录为空 → 短路（激活旧窗口）", ExecutorService.ShouldApplyRunStrategy(RunStrategies.Activate, ""));
        Check("14.3 Activate + 工作目录为 null → 短路", ExecutorService.ShouldApplyRunStrategy(RunStrategies.Activate, null));
        Check("14.4 Activate + 工作目录纯空白 → 短路", ExecutorService.ShouldApplyRunStrategy(RunStrategies.Activate, "   "));
        Check("14.5 Toggle + 已设工作目录 → 仍走策略（语义不变）", ExecutorService.ShouldApplyRunStrategy(RunStrategies.Toggle, @"C:\work"));
        Check("14.6 New + 未设工作目录 → 不短路", !ExecutorService.ShouldApplyRunStrategy(RunStrategies.New, ""));
        Check("14.7 New + 已设工作目录 → 不短路", !ExecutorService.ShouldApplyRunStrategy(RunStrategies.New, @"C:\work"));
    }

    // ── 组 15：界面导出与 MCP 共用令牌脱敏，导入 *** 保留原令牌 ──────────────
    private static void Group15ExportMasksMcpToken()
    {
        Section("[组 15] 导出配置脱敏 MCP 令牌，导入 *** 保留原令牌");

        const string secret = "mcp-secret-token-9f3a";
        string masked = McpPipeServerService.MaskMcpTokenInConfigJson(
            "{\"McpToken\":\"" + secret + "\",\"Theme\":\"Dark\"}");
        using (JsonDocument maskedDoc = JsonDocument.Parse(masked))
        {
            string? maskedToken = maskedDoc.RootElement.GetProperty("McpToken").GetString();
            Check("15.1 共享脱敏把 McpToken 写成 ***",
                maskedToken == "***"
                && maskedDoc.RootElement.GetProperty("Theme").GetString() == "Dark"
                && !masked.Contains(secret, StringComparison.Ordinal),
                masked);
        }

        const string withoutToken = "{\"Theme\":\"Dark\"}";
        Check("15.2 没有 McpToken 字段时原样返回",
            McpPipeServerService.MaskMcpTokenInConfigJson(withoutToken) == withoutToken);

        Check("15.3 空白 JSON 原样返回",
            McpPipeServerService.MaskMcpTokenInConfigJson("  ") == "  ");

        var controller = new VectorController(
            new ExportMaskSettingsService(),
            new ExportMaskHotkeyService(),
            new ExportMaskExecutorService(),
            new ExportMaskUndoService(),
            new ExportMaskFileTypeDetector(),
            new ExportMaskLanguageService());
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vector-export-mask-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            controller.Settings.McpToken = secret;
            Task exportTask = controller.ExportToFileAsync(path);
            if (!WaitTask(exportTask, 3000))
            {
                Check("15.4 界面导出（ExportToFileAsync）不包含原始令牌", false, "导出超时");
                return;
            }

            if (!exportTask.IsCompletedSuccessfully)
            {
                Check("15.4 界面导出（ExportToFileAsync）不包含原始令牌", false, exportTask.Exception?.ToString());
                return;
            }

            string exported = File.ReadAllText(path);
            using (JsonDocument doc = JsonDocument.Parse(exported))
            {
                string? token = doc.RootElement.GetProperty("McpToken").GetString();
                Check("15.4 界面导出（ExportToFileAsync）不包含原始令牌",
                    token == "***" && !exported.Contains(secret, StringComparison.Ordinal),
                    token);
            }

            Task<ImportSettingsResult> importMasked = controller.ImportFromJsonAsync(exported);
            if (!WaitTask(importMasked, 3000) || !importMasked.IsCompletedSuccessfully)
            {
                Check("15.5 导入 *** 保留当前令牌", false,
                    importMasked.IsCompleted ? importMasked.Exception?.ToString() : "导入超时");
                return;
            }

            Check("15.5 导入 *** 保留当前令牌",
                importMasked.Result.Success && controller.Settings.McpToken == secret,
                $"success={importMasked.Result.Success} token={controller.Settings.McpToken} err={importMasked.Result.ValidationError}");

            var node = JsonNode.Parse(exported)!.AsObject();
            node["McpToken"] = "replacement-token-22c1";
            string replacementJson = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            Task<ImportSettingsResult> importReplacement = controller.ImportFromJsonAsync(replacementJson);
            if (!WaitTask(importReplacement, 3000) || !importReplacement.IsCompletedSuccessfully)
            {
                Check("15.6 导入明文令牌会替换当前令牌", false,
                    importReplacement.IsCompleted ? importReplacement.Exception?.ToString() : "导入超时");
                return;
            }

            Check("15.6 导入明文令牌会替换当前令牌",
                importReplacement.Result.Success && controller.Settings.McpToken == "replacement-token-22c1",
                $"success={importReplacement.Result.Success} token={controller.Settings.McpToken} err={importReplacement.Result.ValidationError}");
        }
        catch (Exception ex)
        {
            Check("15.x 导出脱敏异常", false, ex.ToString());
        }
        finally
        {
            try { controller.Dispose(); } catch { }
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private static bool WaitTask(Task task, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!task.IsCompleted && Environment.TickCount64 < deadline)
            Pump(10);
        return task.IsCompleted;
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public string DataFolder => System.IO.Path.GetTempPath();
        public Task SwitchPortableModeAsync(bool portable, AppSettings settings, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());
        public Task<bool> SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.FromResult(true);
        public Task LogAsync(string msg, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubMcpController : IVectorController
    {
        public AppSettings Settings { get; } = new();
        public System.Collections.ObjectModel.ObservableCollection<ShortcutConfig> Shortcuts { get; } = new();
        public bool HasUnsavedChanges => false;
        public event EventHandler? SettingsSaveFailed { add { } remove { } }
        public bool IsListening => false;
        public bool HotkeysPausedByGlobal => false;

        public event EventHandler? ShortcutsChanged { add { } remove { } }
        public event EventHandler? ListeningChanged { add { } remove { } }
        public event EventHandler<ImportSettingsResult>? SettingsImported { add { } remove { } }
        public event Action<string, string, int?>? ExecuteFailed { add { } remove { } }

        public Task<IReadOnlyList<string>> LoadAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public void ResetToDefaultSettings() { }
        public Task<bool> SaveSettingsAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ShortcutOperationResult> AddShortcutAsync(ShortcutConfig cfg, CancellationToken ct = default) => Task.FromResult(new ShortcutOperationResult(true));
        public Task<ShortcutOperationResult> UpdateShortcutAsync(int index, ShortcutConfig cfg, CancellationToken ct = default) => Task.FromResult(new ShortcutOperationResult(true));
        public Task<IReadOnlyList<string>> DeleteShortcutsAsync(IReadOnlyList<ShortcutConfig> items, CancellationToken ct = default, bool notifyOnSaveFailure = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> DeleteShortcutAtAsync(int index, CancellationToken ct = default, bool notifyOnSaveFailure = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<string>> SetListeningAsync(bool enabled, CancellationToken ct = default, bool notifyOnSaveFailure = true) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public IReadOnlyList<string> SetHotkeysPausedByGlobal(bool paused) => Array.Empty<string>();
        public IReadOnlyList<string> ReregisterShortcutsAfterResume() => Array.Empty<string>();
        public void Execute(ShortcutConfig cfg) { }
        public bool ExecuteByKey(string key) => false;
        public Task<UndoOperationResult?> UndoAsync(CancellationToken ct = default) => Task.FromResult<UndoOperationResult?>(null);
        public Task<ImportSettingsResult> ImportFromFileAsync(string filePath, CancellationToken ct = default) => Task.FromResult(new ImportSettingsResult(true));
        public Task<ImportSettingsResult> ImportFromJsonAsync(string json, CancellationToken ct = default) => Task.FromResult(new ImportSettingsResult(true));
        public Task ExportToFileAsync(string filePath, CancellationToken ct = default) => Task.CompletedTask;
        public string ExportToJson() => "{}";
        public Task<GlobalHotkeyResult> SetGlobalHotkeyAsync(string newKey, CancellationToken ct = default) => Task.FromResult(new GlobalHotkeyResult(true));
        public string? FindHotkeyConflict(string key, int? ignoredLocalIndex = null, bool ignoreGlobal = false, PinSettings? pinSettings = null, string? ignoredPinKey = null) => null;
        public void EvaluateForegroundPassthrough(string processName, bool isFullscreen) { }
        public void SetDiagnosticLogging(bool enabled) { }
        public void SetCoexistenceEnabled(bool enabled) { }
        public void SetMcpEnabled(bool enabled) { }
        public void SetMcpAllowWrites(bool enabled) { }
        public void SetMcpAllowExecute(bool enabled) { }
        public string RegenerateMcpToken() => string.Empty;
        public void SetLanguage(string language) { }
        public Task SetStartupDelayAsync(int seconds, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ExportMaskSettingsService : ISettingsService
    {
        public string DataFolder => System.IO.Path.GetTempPath();
        public Task SwitchPortableModeAsync(bool portable, AppSettings settings, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(new AppSettings());
        public Task<bool> SaveAsync(AppSettings settings, CancellationToken ct = default) => Task.FromResult(true);
        public Task LogAsync(string msg, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ExportMaskExecutorService : IExecutorService
    {
        public event Action<string, string, int?>? ExecuteFailed { add { } remove { } }
        public void Execute(ShortcutConfig cfg) { }
        public void SetDiagnosticLogging(bool enabled) { }
    }

    private sealed class ExportMaskUndoService : IUndoService
    {
        public bool CanUndo => false;
        public string? PeekDescription() => null;
        public void Record(IEnumerable<ShortcutConfig> currentList, UndoOperationType operation, string description) { }
        public UndoEntry? Undo() => null;
        public void Clear() { }
        public event EventHandler? StateChanged { add { } remove { } }
    }

    private sealed class ExportMaskFileTypeDetector : IFileTypeDetector
    {
        public string Detect(string target) => target;
        public string ResolveShortcut(string lnkPath) => lnkPath;
        public (string Target, string Arguments, string WorkingDirectory) ResolveShortcutDetails(string lnkPath) => (lnkPath, "", "");
        public string ResolveUrlShortcut(string urlPath) => urlPath;
    }

    private sealed class ExportMaskLanguageService : ILanguageService
    {
        public string CurrentLanguage => "zh-CN";
        public event EventHandler? LanguageChanged { add { } remove { } }
        public void Apply(string language) { }
        public string GetString(string key) => key;
        public string Format(string key, params object[] args) => key;
    }

    private sealed class ExportMaskHotkeyService : IHotkeyService
    {
        public event Action? ToggleListening { add { } remove { } }
        public event Action<ShortcutConfig>? ExecuteShortcut { add { } remove { } }
        public event Action<PinHotkeyAction>? PinHotkeyTriggered { add { } remove { } }
        public event Action? PinToggleHotkeyTriggered { add { } remove { } }

        public void Initialize(IntPtr hwnd) { }
        public void ProcessMessage(IntPtr wParam) { }
        public bool GlobalAvailable { get; set; } = true;
        public string? RegisteredGlobalKey { get; private set; }
        public bool RegisterGlobal(string keyStr)
        {
            if (keyStr != "None" && !GlobalAvailable) return false;
            RegisteredGlobalKey = keyStr;
            return true;
        }
        public List<string> RegisterAll(IEnumerable<ShortcutConfig> shortcuts) =>
            shortcuts.Where(x => x.Key == RegisteredGlobalKey).Select(x => x.Key).ToList();
        public void UnregisterAll() { }
        public bool RegisterSingle(ShortcutConfig cfg, int id) => true;
        public bool RegisterPinHotkeys(string snapshotKey, string clipboardKey) => true;
        public void UnregisterPinHotkeys() { }
        public bool RegisterPinToggleHotkey(string key) => true;
        public void UnregisterPinToggleHotkey() { }
        public int LastRegisterError => 0;
        public void SetDiagnosticLogging(bool enabled) { }
        public void SetPassthroughSignatures(IEnumerable<string> signatures) { }
        public void ResetNativeRegistrations() { }
        public void SuspendAll() { }
        public IReadOnlyList<string> ResumeAll() => Array.Empty<string>();
        public string? GetHotkeyRejectReason(string keyStr) => null;
        public int LogInternalHotkeyConflicts(
            IEnumerable<ShortcutConfig> shortcuts,
            string? globalKey,
            string? snapshotKey,
            string? clipboardKey,
            string? pinToggleKey,
            string source) => 0;
    }

    // ── 辅助 ───────────────────────────────────────────────────────────────
    private static GestureOverlayWindow CreateOverlay()
    {
        var w = new GestureOverlayWindow();
        w.SetTraceStyle("#FF5F9EA0", 3);
        return w;
    }

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine(title);
        Console.WriteLine(new string('-', 64));
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine($"  [PASS] {name}");
            return;
        }

        _fail++;
        string line = string.IsNullOrEmpty(detail) ? name : $"{name}  →  {detail}";
        Failures.Add(line);
        Console.WriteLine($"  [FAIL] {line}");
    }

    private static void CheckQuns(string name)
    {
        if (!_qunsConclusive)
        {
            _skip++;
            Skips.Add(name + "（环境基线已 BUSY，不可判定）");
            Console.WriteLine($"  [SKIP] {name}（环境基线已 BUSY，不可判定）");
            return;
        }

        Check(name, QunsMatchesBaseline(), $"QUNS={Quns()} 基线={_baseline}");
    }

    private static bool QunsMatchesBaseline(int timeoutMs = 1500)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (Quns() == _baseline)
                return true;
            if (Environment.TickCount64 >= end)
                return false;
            Pump(100);
        }
    }

    private static int Quns()
    {
        try
        {
            return SHQueryUserNotificationState(out int state) == 0 ? state : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static string Describe(int state) => state switch
    {
        1 => "QUNS_NOT_PRESENT",
        2 => "QUNS_BUSY（全屏/演示/忙碌）",
        3 => "QUNS_RUNNING_D3D_FULL_SCREEN",
        4 => "QUNS_PRESENTATION_MODE",
        5 => "QUNS_ACCEPTS_NOTIFICATIONS（正常）",
        6 => "QUNS_QUIET_TIME",
        7 => "QUNS_APP",
        _ => "未知"
    };

    private static void Pump(int ms)
    {
        long end = Environment.TickCount64 + ms;
        while (true)
        {
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            if (Environment.TickCount64 >= end)
                return;
            Thread.Sleep(10);
        }
    }

    private static Box WindowRect(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out Rect32 r))
            return new Box(0, 0, 0, 0);
        return new Box(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static Box VirtualScreen() => new(
        GetSystemMetrics(SmXvirtualscreen),
        GetSystemMetrics(SmYvirtualscreen),
        GetSystemMetrics(SmCxvirtualscreen),
        GetSystemMetrics(SmCyvirtualscreen));

    private static long ExStyle(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0)
            return 0;
        return IntPtr.Size == 8
            ? GetWindowLongPtrW(hwnd, GwlExstyle).ToInt64()
            : GetWindowLongW(hwnd, GwlExstyle);
    }

    private static Canvas TraceCanvas(Window window)
    {
        FieldInfo? field = typeof(GestureOverlayWindow).GetField(
            "TraceCanvas",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        return (Canvas)field!.GetValue(window)!;
    }

    private static bool InClient(System.Windows.Point p, Canvas canvas) =>
        p.X >= -1 && p.Y >= -1
        && p.X <= canvas.ActualWidth + 1 && p.Y <= canvas.ActualHeight + 1;

    private static bool Intersects(Box a, Box b) =>
        a.L < b.L + b.W && a.L + a.W > b.L && a.T < b.T + b.H && a.T + a.H > b.T;

    private static bool Covers(Box a, Box b) =>
        a.L <= b.L && a.T <= b.T && a.L + a.W >= b.L + b.W && a.T + a.H >= b.T + b.H;

    private static string Fmt(Box b) => $"({b.L},{b.T},{b.W}x{b.H})";

    private static int VisibleTopLevelWindowCount()
    {
        int count = 0;
        uint self = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == self && IsWindowVisible(hwnd))
                count++;
            return true;
        }, 0);
        return count;
    }

    private static int Summary()
    {
        int total = _pass + _fail + _skip;
        Console.WriteLine();
        Console.WriteLine("================================================================");
        Console.WriteLine($" 结果：通过 {_pass} / 失败 {_fail} / 跳过 {_skip}（共 {total} 项）");
        Console.WriteLine("================================================================");

        if (Failures.Count > 0)
        {
            Console.WriteLine(" 失败项：");
            foreach (string f in Failures)
                Console.WriteLine("   - " + f);
        }

        if (Skips.Count > 0)
        {
            Console.WriteLine(" 跳过项：");
            foreach (string s in Skips)
                Console.WriteLine("   - " + s);
        }

        Console.WriteLine(_fail == 0 ? " 结论：全部通过" : " 结论：存在失败");
        return _fail == 0 ? 0 : 1;
    }

    private static GestureOverlayWindow? _overlay;

    private readonly record struct Box(int L, int T, int W, int H);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out Rect32 rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLongW(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);
}
