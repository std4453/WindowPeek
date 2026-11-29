using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WindowPeek
{
    internal static partial class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Margins { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, ImageSize;
            public int XPels, YPels;
            public uint Colors, Important;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Blend { public byte Op, Flags, Alpha, Format; }

        internal const int LayeredStyle = 0x80000;
        internal const int TransparentStyle = 0x20;
        [DllImport("user32")] internal static extern int GetWindowLongW(IntPtr hwnd, int index);
        [DllImport("user32")] private static extern int SetWindowLongW(IntPtr hwnd, int index, int value);
        [DllImport("user32")] internal static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint color,byte opacity,uint flags);

        internal static bool SetExtendedStyleFlag(IntPtr hwnd,int flag,bool enabled)
        {
            const int extendedStyle = -20;
            int before = GetWindowLongW(hwnd,extendedStyle);
            int after = enabled ? before | flag : before & ~flag;
            if (after == before) return true;
            SetWindowLongW(hwnd,extendedStyle,after);
            return (GetWindowLongW(hwnd,extendedStyle) & flag) == (after & flag);
        }

        [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int bytes);
        [DllImport("dwmapi")] internal static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
        [DllImport("user32")] internal static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32")] internal static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32")] internal static extern IntPtr ChildWindowFromPointEx(IntPtr parent, Point point, uint skip);
        [DllImport("user32")] internal static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Point point, uint count);
        [DllImport("user32", SetLastError = true)] internal static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr state, IntPtr point);
        [DllImport("user32")] internal static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("gdi32")] private static extern IntPtr CreateCompatibleDC(IntPtr existing);
        [DllImport("gdi32")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
        [DllImport("gdi32")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("kernel32", EntryPoint="RtlMoveMemory")] private static extern void CopyMemory(IntPtr dst, IntPtr src, UIntPtr size);
        [DllImport("user32", SetLastError = true)] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr destDC,
            ref Point dest, ref Size size, IntPtr sourceDC, ref Point origin, uint key, ref Blend blend, uint flags);

        // DWM thumbnails sit above normal GDI painting. Composite the toolbar in an owned alpha window.
        internal static void PaintLayer(IntPtr hwnd, Bitmap image, Point location, byte opacity)
        {
            Size size = image.Size;
            var header = new BitmapHeader { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32 };
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new Win32Exception();
            IntPtr bits, bitmap = CreateDIBSection(dc, ref header, 0, out bits, IntPtr.Zero, 0);
            IntPtr old = IntPtr.Zero;
            try
            {
                if (bitmap == IntPtr.Zero) throw new Win32Exception();
                old = SelectObject(dc, bitmap);
                var data = image.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = size.Width * 4;
                    for (int y = 0; y < size.Height; ++y)
                        CopyMemory(IntPtr.Add(bits, y * rowBytes), IntPtr.Add(data.Scan0, y * data.Stride), (UIntPtr)(uint)rowBytes);
                }
                finally { image.UnlockBits(data); }
                var blend = new Blend { Alpha = opacity, Format = 1 };
                var origin = Point.Empty;
                if (!UpdateLayeredWindow(hwnd, IntPtr.Zero, ref location, ref size, dc, ref origin, 0, ref blend, 2))
                    throw new Win32Exception();
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(dc, old);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                DeleteDC(dc);
            }
        }
    }
}