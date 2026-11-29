using System.Runtime.InteropServices;

namespace Sheaf.Platform;

/// <summary>
/// Pen pressure from drawing tablets (XP-Pen, Wacom, Huion, Gaomon) through Wintab, the tablet drivers' own
/// interface, for when the driver's "Windows Ink" option is off and Windows itself reports no pressure. Sheaf opens a
/// system context, so the driver keeps moving the pointer as usual, and reads only how hard the pen presses. With no
/// tablet driver installed (or one for another processor), nothing happens.
/// </summary>
internal static class Wintab
{
    const uint WTI_DEFSYSCTX = 4, WTI_DEVICES = 100, DVC_NPRESSURE = 15;
    const uint CXO_SYSTEM = 0x0001, CXO_MESSAGES = 0x0004;
    const uint PK_STATUS = 0x0002, PK_CURSOR = 0x0020, PK_BUTTONS = 0x0040, PK_NORMAL_PRESSURE = 0x0400;
    const int WT_DEFBASE = 0x7FF0, WT_PACKET = WT_DEFBASE;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct LogContext
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 40)] public string Name;
        public uint Options, Status, Locks, MsgBase, Device, PktRate, PktData, PktMode, MoveMask, BtnDnMask, BtnUpMask;
        public int InOrgX, InOrgY, InOrgZ, InExtX, InExtY, InExtZ, OutOrgX, OutOrgY, OutOrgZ, OutExtX, OutExtY, OutExtZ;
        public uint SensX, SensY, SensZ;
        public int SysMode, SysOrgX, SysOrgY, SysExtX, SysExtY;
        public uint SysSensX, SysSensY;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Axis
    {
        public int Min, Max;
        public uint Units, Resolution;
    }

    // In the order of the bits asked for in PktData: status, cursor, buttons, pressure.
    [StructLayout(LayoutKind.Sequential)]
    struct Packet
    {
        public uint Status, Cursor, Buttons, NormalPressure;
    }

    [DllImport("wintab32.dll", EntryPoint = "WTInfoW", CharSet = CharSet.Unicode)]
    static extern uint InfoContext(uint category, uint index, ref LogContext output);

    [DllImport("wintab32.dll", EntryPoint = "WTInfoW", CharSet = CharSet.Unicode)]
    static extern uint InfoAxis(uint category, uint index, ref Axis output);

    [DllImport("wintab32.dll", EntryPoint = "WTOpenW", CharSet = CharSet.Unicode)]
    static extern IntPtr Open(IntPtr window, ref LogContext context, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("wintab32.dll", EntryPoint = "WTClose")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Close(IntPtr context);

    [DllImport("wintab32.dll", EntryPoint = "WTPacket")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ReadPacket(IntPtr context, uint serial, ref Packet packet);

    [DllImport("wintab32.dll", EntryPoint = "WTOverlap")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Overlap(IntPtr context, [MarshalAs(UnmanagedType.Bool)] bool toTop);

    /// <summary>A window of its own that only receives the tablet's packets.</summary>
    sealed class Listener : NativeWindow
    {
        public Listener() => CreateHandle(new CreateParams { Caption = "Sheaf tablet", Parent = new IntPtr(-3) });

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WT_PACKET && _context != IntPtr.Zero)
            {
                var packet = new Packet();
                if (ReadPacket(m.LParam, (uint)m.WParam.ToInt64(), ref packet))
                {
                    _pressure = _maxPressure > 0 ? Math.Clamp(packet.NormalPressure / (float)_maxPressure, 0, 1) : 0;
                    _at = Environment.TickCount64;
                    if (!Seen && _pressure > 0)
                    {
                        Seen = true;
                        ActivityLog.Write("A drawing tablet's pen pressure is coming through Wintab");
                    }
                }
                return;
            }
            base.WndProc(ref m);
        }
    }

    static Listener? _listener;
    static IntPtr _context;
    static int _maxPressure;
    static float _pressure;
    static long _at;

    /// <summary>A tablet's pen has pressed since Sheaf started.</summary>
    public static bool Seen { get; private set; }

    /// <summary>How hard the tablet's pen presses (0 to 1), from a packet in the last moment; null with no recent packet.</summary>
    public static float? Pressure => _context != IntPtr.Zero && Environment.TickCount64 - _at < 150 ? _pressure : null;

    /// <summary>Opens the tablet's system context, if a tablet driver is installed. Safe to call more than once.</summary>
    public static void Start()
    {
        if (_context != IntPtr.Zero) return;
        try
        {
            var context = new LogContext();
            if (InfoContext(WTI_DEFSYSCTX, 0, ref context) == 0) return;
            var pressure = new Axis();
            if (InfoAxis(WTI_DEVICES, DVC_NPRESSURE, ref pressure) == 0 || pressure.Max <= 0) return;
            _maxPressure = pressure.Max;
            context.Name = "Sheaf";
            context.Options |= CXO_SYSTEM | CXO_MESSAGES;
            context.MsgBase = WT_DEFBASE;
            context.PktData = PK_STATUS | PK_CURSOR | PK_BUTTONS | PK_NORMAL_PRESSURE;
            context.PktMode = 0;
            context.MoveMask = context.PktData;
            _listener ??= new Listener();
            _context = Open(_listener.Handle, ref context, enable: true);
            if (_context != IntPtr.Zero) ActivityLog.Write($"Tablet driver found (Wintab, pressure 0 to {_maxPressure})");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or SEHException)
        {
            // No tablet driver, or one built for another processor: pressure comes from Windows Ink, if at all.
        }
    }

    /// <summary>Puts Sheaf's context first, so the tablet's packets come here while Sheaf is in front.</summary>
    public static void BringToTop()
    {
        if (_context == IntPtr.Zero) return;
        try { Overlap(_context, toTop: true); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException) { }
    }

    public static void Stop()
    {
        if (_context == IntPtr.Zero) return;
        try { Close(_context); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or SEHException) { }
        _context = IntPtr.Zero;
        _listener?.DestroyHandle();
        _listener = null;
    }
}
