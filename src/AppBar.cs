using System.Runtime.InteropServices;

namespace CountdownWidget;

/// <summary>
/// Windows "application desktop toolbar": reserves a strip of the screen edge, like the taskbar does,
/// so maximized windows stop at it instead of covering it.
/// </summary>
internal sealed class AppBar
{
    const uint ABM_NEW = 0, ABM_REMOVE = 1, ABM_QUERYPOS = 2, ABM_SETPOS = 3;
    const uint ABE_RIGHT = 2;
    public const int ABN_POSCHANGED = 1, ABN_FULLSCREENAPP = 2;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA
    {
        public uint cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam;
    }

    [DllImport("shell32.dll")] static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);

    public static readonly uint CallbackMessage = RegisterWindowMessage("CountdownWidget.AppBar");
    /// <summary>Broadcast when Explorer (re)starts. Appbar registrations die with the shell, so we must register again.</summary>
    public static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    IntPtr hwnd;
    public bool Registered { get; private set; }

    static APPBARDATA Data(IntPtr h) => new() { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = h };

    public bool Register(IntPtr handle)
    {
        hwnd = handle;
        var d = Data(handle);
        d.uCallbackMessage = CallbackMessage;
        Registered = SHAppBarMessage(ABM_NEW, ref d) != UIntPtr.Zero;
        return Registered;
    }

    /// <summary>Claims a strip <paramref name="widthPx"/> wide on the right edge of the monitor. Returns the rectangle Windows approved.</summary>
    public Rectangle PlaceRight(Rectangle monitor, int widthPx)
    {
        var d = Data(hwnd);
        d.uEdge = ABE_RIGHT;
        d.rc = new RECT { Left = monitor.Right - widthPx, Top = monitor.Top, Right = monitor.Right, Bottom = monitor.Bottom };
        SHAppBarMessage(ABM_QUERYPOS, ref d);          // the shell trims it to avoid the taskbar and other bars
        d.rc.Left = d.rc.Right - widthPx;              // only the far edge may move; keep our width
        SHAppBarMessage(ABM_SETPOS, ref d);            // commit: this is what shrinks everyone else's work area
        return Rectangle.FromLTRB(d.rc.Left, d.rc.Top, d.rc.Right, d.rc.Bottom);
    }

    public void Remove()
    {
        if (!Registered) return;
        var d = Data(hwnd);
        SHAppBarMessage(ABM_REMOVE, ref d);
        Registered = false;
    }
}
