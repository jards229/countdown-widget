using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CountdownWidget;

internal static class Native
{
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int HTCAPTION = 2;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    const int ULW_ALPHA = 2;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);

    /// <summary>
    /// A 32-bit premultiplied-alpha bitmap that GDI+ draws into and Windows composites per pixel.
    /// Pixels with alpha 0 are click-through; alpha 1 is invisible but still catches the mouse.
    /// </summary>
    public sealed class Surface : IDisposable
    {
        readonly IntPtr hdc, hbmp, oldBmp;
        public Bitmap Bmp { get; }
        public int Width { get; }
        public int Height { get; }

        public Surface(int w, int h)
        {
            Width = w; Height = h;
            hdc = CreateCompatibleDC(IntPtr.Zero);
            var bi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // negative = top-down
                biPlanes = 1, biBitCount = 32, biCompression = 0
            };
            hbmp = CreateDIBSection(hdc, ref bi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hbmp == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed");
            oldBmp = SelectObject(hdc, hbmp);
            Bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
        }

        public void Push(IntPtr hwnd, int screenX, int screenY)
        {
            var dst = new POINT { X = screenX, Y = screenY };
            var size = new SIZE { CX = Width, CY = Height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0 /*AC_SRC_OVER*/, SourceConstantAlpha = 255, AlphaFormat = 1 /*AC_SRC_ALPHA*/ };
            UpdateLayeredWindow(hwnd, IntPtr.Zero, ref dst, ref size, hdc, ref src, 0, ref blend, ULW_ALPHA);
        }

        public void Dispose()
        {
            Bmp.Dispose();
            SelectObject(hdc, oldBmp);
            DeleteObject(hbmp);
            DeleteDC(hdc);
        }
    }
}
