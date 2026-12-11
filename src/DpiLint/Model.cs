namespace DpiLint;

public enum Severity { Info, Warning, Error }

public sealed record Rule(string Id, Severity Severity, string Title, string Help);

public sealed record Finding(Rule Rule, string File, int Line, int Column, string Message);

/// <summary>The screen the checks assume: physical resolution and Windows display scale.</summary>
public sealed record Target(int Width, int Height, int ScalePercent)
{
    /// <summary>Height of the Windows taskbar in DIPs.</summary>
    public const double TaskbarDip = 48;

    public double LogicalWidth => Width * 100.0 / ScalePercent;

    /// <summary>Work area height in DIPs: the screen minus the taskbar.</summary>
    public double LogicalHeight => Height * 100.0 / ScalePercent - TaskbarDip;

    public override string ToString() => $"{Width}x{Height} @ {ScalePercent}%";

    public static Target Parse(string text)
    {
        // 1920x1080@200 or 1920x1080@200%
        var m = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(\d+)\s*[xX]\s*(\d+)\s*@\s*(\d+)\s*%?$");
        if (!m.Success)
            throw new FormatException($"'{text}' is not a target like 1920x1080@200%.");
        int scale = int.Parse(m.Groups[3].Value);
        if (scale < 100 || scale > 500)
            throw new FormatException("The scale must be between 100% and 500%.");
        return new Target(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), scale);
    }

    public static readonly Target Default = new(1920, 1080, 200);
}

public static class Rules
{
    public static readonly Rule WinFormsNotPerMonitor = new("DPI001", Severity.Warning,
        "WinForms app is not per-monitor DPI aware",
        "Windows bitmap-stretches the app on any monitor whose scale differs from the primary one, so it looks blurry. " +
        "Set <ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode> in the project (.NET 6+), call " +
        "Application.SetHighDpiMode(HighDpiMode.PerMonitorV2), or declare PerMonitorV2 in app.manifest.");

    public static readonly Rule ManifestSystemAware = new("DPI002", Severity.Warning,
        "Manifest declares system DPI awareness only",
        "<dpiAware>true</dpiAware> alone makes the app system-DPI aware: it is sharp on the primary monitor and blurry " +
        "on the others. Add <dpiAwareness>PerMonitorV2, PerMonitor</dpiAwareness> next to it.");

    public static readonly Rule ManifestUnaware = new("DPI003", Severity.Warning,
        "Manifest turns DPI awareness off",
        "A DPI-unaware app is drawn at 96 DPI and stretched, so it is blurry at every scale above 100%. " +
        "Declare <dpiAwareness>PerMonitorV2, PerMonitor</dpiAwareness> instead.");

    public static readonly Rule WpfFrameworkNotPerMonitor = new("DPI004", Severity.Warning,
        "WPF on .NET Framework without per-monitor awareness",
        "WPF on .NET Framework is only system-DPI aware unless app.manifest opts in, so windows blur when moved to a " +
        "monitor with another scale. Declare <dpiAwareness>PerMonitorV2, PerMonitor</dpiAwareness> in app.manifest.");

    public static readonly Rule MinSizeTooLarge = new("DPI010", Severity.Error,
        "Window minimum size does not fit the screen",
        "WPF sizes are device-independent: at 200% a 1080p screen is only 960x540 DIPs, minus the taskbar. A window whose " +
        "MinWidth/MinHeight is larger cannot fit on screen, and its title bar or buttons end up hidden. Lower the minimum " +
        "or derive it from SystemParameters.WorkArea.");

    public static readonly Rule SizeTooLarge = new("DPI011", Severity.Warning,
        "Window opens larger than the screen",
        "The window's default Width/Height is larger than the work area at the target scale, so it opens partly " +
        "off-screen. Clamp the size to SystemParameters.WorkArea when the window opens.");

    public static readonly Rule GlassFrameCaptionButtons = new("DPI020", Severity.Warning,
        "Native caption buttons can show through a custom title bar",
        "With WindowChrome.GlassFrameThickness = -1 the DWM frame is extended over the whole window, and Windows may " +
        "draw its own minimize/maximize/close buttons over your custom title bar, which is most visible at high scales. " +
        "Remove WS_SYSMENU from the window style (GetWindowLong/SetWindowLong in OnSourceInitialized) when you draw " +
        "your own buttons.");

    public static readonly Rule WinFormsScreenInWpf = new("DPI030", Severity.Warning,
        "System.Windows.Forms.Screen used in WPF",
        "Screen.Bounds and Screen.WorkingArea are in physical pixels, while WPF's Left/Top/Width/Height are in DIPs. " +
        "Mixing them puts windows in the wrong place and size at any scale above 100%. Use SystemParameters.WorkArea, " +
        "or convert with PresentationSource.CompositionTarget.TransformFromDevice.");

    public static readonly Rule SystemDpiQuery = new("DPI031", Severity.Info,
        "Reads the system DPI",
        "GetDeviceCaps(LOGPIXELSX/Y) returns the DPI of the primary monitor at logon, not the monitor the window is " +
        "on. Use GetDpiForWindow, VisualTreeHelper.GetDpi (WPF) or Control.DeviceDpi (WinForms).");

    public static readonly Rule Hardcoded96 = new("DPI033", Severity.Info,
        "Hard-coded 96 DPI math",
        "Multiplying or dividing by 96 assumes a fixed DPI. Take the scale from VisualTreeHelper.GetDpi(visual) " +
        "(WPF), Control.DeviceDpi (WinForms) or GetDpiForWindow, which follow the monitor the window is on.");

    public static readonly Rule AutoScaleNone = new("DPI041", Severity.Warning,
        "WinForms form does not scale",
        "AutoScaleMode.None leaves every control at its designer pixel size, so the form is tiny at high scales and " +
        "text gets clipped. Use AutoScaleMode.Font (or Dpi).");

    public static readonly Rule CursorPixelsInWpf = new("DPI061", Severity.Warning,
        "Physical cursor position used in WPF",
        "GetCursorPos and System.Windows.Forms.Cursor.Position return physical pixels; WPF positions are DIPs. " +
        "Use Mouse.GetPosition / PointFromScreen, or convert with TransformFromDevice.");

    public static readonly IReadOnlyList<Rule> All =
    [
        WinFormsNotPerMonitor, ManifestSystemAware, ManifestUnaware, WpfFrameworkNotPerMonitor,
        MinSizeTooLarge, SizeTooLarge, GlassFrameCaptionButtons, WinFormsScreenInWpf, SystemDpiQuery,
        Hardcoded96, AutoScaleNone, CursorPixelsInWpf,
    ];
}
