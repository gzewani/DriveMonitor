using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DiskInfo
{
    // Отрисовка окна через UpdateLayeredWindow.
    // WinForms Opacity/TransparencyKey дают только равномерную прозрачность
    // или жёсткие углы Region, поэтому пиксели готовим вручную.
    sealed class LayeredSurface : IDisposable
    {
        const int ULW_ALPHA = 0x00000002;
        const byte AC_SRC_OVER = 0x00;
        const byte AC_SRC_ALPHA = 0x01;
        const uint DIB_RGB_COLORS = 0;

        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;      // отрицательная — сверху вниз, строки совпадают с битмапом
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pptDst, ref Size psize,
            IntPtr hdcSrc, ref Point pptSrc, IntPtr crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr ho);

        [DllImport("gdi32.dll", EntryPoint = "CreateDIBSection")]
        static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);

        IntPtr _dib;
        IntPtr _dibBits;
        IntPtr _memDc;
        IntPtr _oldObj;
        int _width;
        int _height;

        public void Present(IntPtr hwnd, Bitmap argb, int opacityPercent)
        {
            if (hwnd == IntPtr.Zero || argb == null) return;
            int w = argb.Width;
            int h = argb.Height;
            if (w <= 0 || h <= 0) return;

            RECT r;
            if (!GetWindowRect(hwnd, out r)) return;

            EnsureDib(w, h);
            if (_dibBits == IntPtr.Zero || _memDc == IntPtr.Zero) return;

            WritePremultiplied(argb);

            IntPtr screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return;
            try
            {
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * opacityPercent / 100.0))),
                    AlphaFormat = AC_SRC_ALPHA
                };
                Point dst = new Point(r.Left, r.Top);
                Size size = new Size(r.Right - r.Left, r.Bottom - r.Top);
                Point src = new Point(0, 0);
                UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, _memDc, ref src, IntPtr.Zero, ref blend, ULW_ALPHA);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        void EnsureDib(int w, int h)
        {
            if (_dib != IntPtr.Zero && _width == w && _height == h) return;
            CleanupDib();

            var bih = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                biWidth = w,
                biHeight = -h,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0,
                biSizeImage = 0,
                biXPelsPerMeter = 0,
                biYPelsPerMeter = 0,
                biClrUsed = 0,
                biClrImportant = 0
            };

            IntPtr screenDc = GetDC(IntPtr.Zero);
            try
            {
                _memDc = CreateCompatibleDC(screenDc);
                _dib = CreateDIBSection(screenDc, ref bih, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }

            if (_dib == IntPtr.Zero || _dibBits == IntPtr.Zero || _memDc == IntPtr.Zero)
            {
                CleanupDib();
                return;
            }

            _oldObj = SelectObject(_memDc, _dib);
            _width = w;
            _height = h;
        }

        // AC_SRC_ALPHA ожидает премльтиплицированный alpha, а GDI+ хранит прямой
        void WritePremultiplied(Bitmap argb)
        {
            BitmapData data = argb.LockBits(new Rectangle(0, 0, argb.Width, argb.Height),
                ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                int stride = data.Stride;
                int bytes = Math.Abs(stride) * argb.Height;
                byte[] buffer = new byte[bytes];
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buffer, 0, bytes);

                for (int i = 0; i + 3 < bytes; i += 4)
                {
                    byte a = buffer[i + 3];
                    if (a == 255) continue;
                    buffer[i] = (byte)((buffer[i] * a + 127) / 255);
                    buffer[i + 1] = (byte)((buffer[i + 1] * a + 127) / 255);
                    buffer[i + 2] = (byte)((buffer[i + 2] * a + 127) / 255);
                    if (a == 0) { buffer[i] = 0; buffer[i + 1] = 0; buffer[i + 2] = 0; }
                }

                System.Runtime.InteropServices.Marshal.Copy(buffer, 0, _dibBits, bytes);
            }
            finally
            {
                argb.UnlockBits(data);
            }
        }

        void CleanupDib()
        {
            if (_memDc != IntPtr.Zero)
            {
                if (_oldObj != IntPtr.Zero) { SelectObject(_memDc, _oldObj); _oldObj = IntPtr.Zero; }
                DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            if (_dib != IntPtr.Zero) { DeleteObject(_dib); _dib = IntPtr.Zero; }
            _dibBits = IntPtr.Zero;
            _width = 0;
            _height = 0;
        }

        public void Dispose()
        {
            CleanupDib();
        }
    }
}