using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sheaf.Platform;

internal static partial class Native
{
    public const int AnyProcess = -1;
    public const int WM_NCCALCSIZE = 0x0083;
    public const int WM_NCHITTEST = 0x0084;
    public const int HTTRANSPARENT = -1, HTCLIENT = 1, HTCAPTION = 2;
    public const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    const int WM_SETREDRAW = 0x000B;
    const uint RDW_INVALIDATE = 0x0001, RDW_ERASE = 0x0004, RDW_ALLCHILDREN = 0x0080, RDW_UPDATENOW = 0x0100, RDW_FRAME = 0x0400;
    const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;

    [StructLayout(LayoutKind.Sequential)]
    public struct Margins(int left, int right, int top, int bottom)
    {
        public int Left = left, Right = right, Top = top, Bottom = bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NcCalcSizeParams
    {
        public Rect Proposed, Before, Client;
        public IntPtr Position;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo
    {
        public int IsIcon, HotspotX, HotspotY;
        public IntPtr Mask, Color;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(IntPtr icon, out IconInfo info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr CreateIconIndirect(ref IconInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr icon);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr handle);

    /// <summary>A mouse pointer drawn by the app, with its hot spot where it points.</summary>
    public static Cursor CursorFrom(Bitmap picture, Point hotspot)
    {
        IntPtr icon = picture.GetHicon();
        try
        {
            if (!GetIconInfo(icon, out IconInfo info)) return Cursors.Cross;
            info.IsIcon = 0;
            info.HotspotX = hotspot.X;
            info.HotspotY = hotspot.Y;
            IntPtr cursor = CreateIconIndirect(ref info);
            DeleteObject(info.Mask);
            DeleteObject(info.Color);
            return cursor == IntPtr.Zero ? Cursors.Cross : new Cursor(cursor);
        }
        finally { DestroyIcon(icon); }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(int processId);

    [StructLayout(LayoutKind.Sequential)]
    struct PointerPenInfo
    {
        public uint PointerType, PointerId, FrameId, PointerFlags;
        public IntPtr SourceDevice, Target;
        public int PixelX, PixelY, HimetricX, HimetricY, PixelRawX, PixelRawY, HimetricRawX, HimetricRawY;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public int ButtonChange;
        public uint PenFlags, PenMask, Pressure, Rotation;
        public int TiltX, TiltY;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPointerType(uint pointerId, out uint pointerType);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetPointerPenInfo(uint pointerId, out PointerPenInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowFeedbackSetting(IntPtr window, int feedback, uint flags, uint size, ref int value);

    /// <summary>
    /// Stops Windows' pen gestures over a drawing surface: no right-click after holding the pen still, no ripple on a
    /// tap, no flicks. They delay strokes and turn a pause in writing into a menu.
    /// </summary>
    public static void QuietPen(IntPtr window)
    {
        // Barrel, tap, double-tap, press-and-hold and right-tap feedback for pens.
        for (int feedback = 2; feedback <= 6; feedback++)
        {
            int off = 0;
            try { SetWindowFeedbackSetting(window, feedback, 0, sizeof(int), ref off); }
            catch (EntryPointNotFoundException) { return; }
        }
    }

    /// <summary>The answer to WM_TABLET_QUERYSYSTEMGESTURESTATUS that turns off press-and-hold, tap feedback and flicks.</summary>
    public const int NoPenGestures = 0x00000001 | 0x00000008 | 0x00000010 | 0x00010000;

    public enum PointerKind { Other, Touch, Pen, Mouse }

    /// <summary>
    /// What a pointer is and, for a pen, how hard it presses (0 to 1, or null when it doesn't say) and whether its
    /// eraser end is down or its barrel button held.
    /// </summary>
    public readonly record struct PointerState(PointerKind Kind, float? Pressure = null, bool Eraser = false, bool Barrel = false);

    public static PointerState Pointer(uint pointerId)
    {
        const uint Touch = 2, Pen = 3, Mouse = 4, PressureReported = 1, BarrelFlag = 1, InvertedFlag = 2, EraserFlag = 4;
        if (!GetPointerType(pointerId, out uint type)) return new(PointerKind.Other);
        if (type == Touch) return new(PointerKind.Touch);
        if (type == Mouse) return new(PointerKind.Mouse);
        if (type != Pen || !GetPointerPenInfo(pointerId, out PointerPenInfo info)) return new(PointerKind.Other);
        float? pressure = (info.PenMask & PressureReported) == 0 ? null : Math.Clamp(info.Pressure / 1024f, 0, 1);
        return new(PointerKind.Pen, pressure, (info.PenFlags & (InvertedFlag | EraserFlag)) != 0, (info.PenFlags & BarrelFlag) != 0);
    }

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RedrawWindow(IntPtr window, IntPtr updateRect, IntPtr updateRegion, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("uxtheme.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowTheme(IntPtr window, string? appName, string? idList);

    [LibraryImport("dwmapi.dll")]
    public static partial int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);

    /// <summary>Waits for the desktop compositor's next frame: what animations pace themselves on.</summary>
    [LibraryImport("dwmapi.dll")]
    public static partial int DwmFlush();

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDCW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateDC(string driver, string? device, string? output, IntPtr mode);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(IntPtr dc, int index);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr dc);

    /// <summary>
    /// Milliseconds between refreshes of a screen (5 on a 200 Hz monitor), or null when Windows won't say.
    /// </summary>
    public static double? RefreshPeriodMs(Screen screen)
    {
        const int VRefresh = 116;
        IntPtr dc = CreateDC(screen.DeviceName, null, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        int hertz = GetDeviceCaps(dc, VRefresh);
        DeleteDC(dc);
        // 0 and 1 mean the hardware's default, which isn't told.
        return hertz is >= 20 and <= 500 ? 1000.0 / hertz : null;
    }

    /// <summary>Makes sleeps and timers precise to a millisecond until <see cref="TimeEndPeriod"/>.</summary>
    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    public static partial uint TimeBeginPeriod(uint milliseconds);

    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    public static partial uint TimeEndPeriod(uint milliseconds);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Dark or light caption for a window that keeps the standard title bar (dialogs).</summary>
    public static void SetDarkTitleBar(IntPtr window, bool dark)
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        int value = dark ? 1 : 0;
        DwmSetWindowAttribute(window, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>Windows' "Show animations in Windows" setting.</summary>
    public static bool AnimationsEnabled => !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool on, 0) || on;

    /// <summary>The invisible sizing border Windows keeps around a resizable window, in device pixels.</summary>
    public static int ResizeBorder(int dpi) => GetSystemMetricsForDpi(SM_CXSIZEFRAME, (uint)dpi) + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, (uint)dpi);

    public static void SetScrollbarTheme(IntPtr window, bool dark) => SetWindowTheme(window, dark ? "DarkMode_Explorer" : "Explorer", null);

    /// <summary>Pauses drawing of a control and its children until <see cref="ResumeDrawing"/>, so a tab switch paints once.</summary>
    public static void PauseDrawing(Control control) => SendMessage(control.Handle, WM_SETREDRAW, 0, 0);

    /// <summary>
    /// Lets a paused control draw again without painting it now (it is hidden). Turning drawing back on also
    /// shows a window, so it is hidden again: left showing, it would sit unlaid-out over its neighbours.
    /// </summary>
    public static void EnableDrawing(Control control)
    {
        SendMessage(control.Handle, WM_SETREDRAW, 1, 0);
        if (!control.Visible) ShowWindow(control.Handle, 0);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr window, int command);

    public static void ResumeDrawing(Control control)
    {
        SendMessage(control.Handle, WM_SETREDRAW, 1, 0);
        RedrawWindow(control.Handle, 0, 0, RDW_INVALIDATE | RDW_ERASE | RDW_FRAME | RDW_ALLCHILDREN | RDW_UPDATENOW);
    }

    public static void OpenWithShell(string path) =>
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();

    public static void ShowInExplorer(string path)
    {
        if (Directory.Exists(path)) OpenWithShell(path);
        else Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
    }
}
