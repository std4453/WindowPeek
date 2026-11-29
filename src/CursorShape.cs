using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WindowPeek
{
    internal sealed class CursorShape : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo { public int Icon,HotX,HotY; public IntPtr Mask,Color; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo { public int Type,Width,Height,WidthBytes; public ushort Planes,Bits; public IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo { public int Size,Flags; public IntPtr Cursor; public Point Position; }
        [DllImport("user32")] private static extern bool GetIconInfo(IntPtr cursor,out IconInfo info);
        [DllImport("user32")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32")] private static extern IntPtr WindowFromPoint(Point position);
        [DllImport("user32",EntryPoint="GetClassLongPtrW")] private static extern IntPtr ClassPtr(IntPtr hwnd,int index);
        [DllImport("user32",EntryPoint="GetClassLongW")] private static extern uint Class32(IntPtr hwnd,int index);
        [DllImport("user32")] internal static extern IntPtr LoadCursorW(IntPtr instance,IntPtr name);
        [DllImport("user32")] private static extern bool DrawIconEx(IntPtr dc,int x,int y,IntPtr cursor,int w,int h,uint frame,IntPtr brush,uint flags);
        [DllImport("gdi32")] private static extern int GetObjectW(IntPtr obj,int size,out BitmapInfo info);
        [DllImport("gdi32")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32")] private static extern bool PatBlt(IntPtr dc,int x,int y,int w,int h,uint rasterOp);

        internal readonly Bitmap Image;
        internal readonly Point Hotspot;
        private CursorShape(Bitmap bitmap,Point point) { Image=bitmap; Hotspot=point; }
        public void Dispose() { Image.Dispose(); }

        internal static IntPtr ClassCursor(IntPtr hwnd)
        {
            return IntPtr.Size==8 ? ClassPtr(hwnd,-12) : new IntPtr(unchecked((int)Class32(hwnd,-12)));
        }

        internal static IntPtr VisibleGameCursor(IntPtr game,bool gameEvent)
        {
            if (game==IntPtr.Zero || (!gameEvent && Native.GetForegroundWindow()!=game)) return IntPtr.Zero;
            var info=new CursorInfo { Size=Marshal.SizeOf(typeof(CursorInfo)) };
            if (!GetCursorInfo(ref info) || (!gameEvent && (info.Flags & 1)==0) || (info.Flags & 2)!=0) return IntPtr.Zero;
            IntPtr hit=WindowFromPoint(info.Position);
            if (hit!=game && !Native.IsChild(game,hit)) return IntPtr.Zero;
            return info.Cursor;
        }

        internal static CursorShape Capture(IntPtr cursor)
        {
            IconInfo icon;
            if (cursor==IntPtr.Zero || !GetIconInfo(cursor,out icon)) return null;
            try
            {
                BitmapInfo mask;
                if (GetObjectW(icon.Mask,Marshal.SizeOf(typeof(BitmapInfo)),out mask)==0) return null;
                int w=mask.Width,h=icon.Color==IntPtr.Zero ? mask.Height/2 : mask.Height;
                if (w<1 || h<1 || w>1024 || h>1024) return null;
                // Recover premultiplied color and alpha for both modern ARGB and legacy AND/XOR cursors.
                // A screen-inverting pixel cannot invert the DWM thumbnail, so it is represented as opaque.
                byte[] black=Render(cursor,w,h,0x00000042), white=Render(cursor,w,h,0x00FF0062);
                if (black==null || white==null) return null;
                for(int i=0;i<black.Length;i+=4)
                {
                    int difference=Math.Max(white[i]-black[i],Math.Max(white[i+1]-black[i+1],white[i+2]-black[i+2]));
                    black[i+3]=(byte)(255-Math.Max(0,difference));
                }
                var bitmap=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
                var data=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bitmap.PixelFormat);
                try { Marshal.Copy(black,0,data.Scan0,black.Length); }
                finally { bitmap.UnlockBits(data); }
                return new CursorShape(bitmap,new Point(icon.HotX,icon.HotY));
            }
            finally
            {
                if (icon.Color!=IntPtr.Zero) DeleteObject(icon.Color);
                if (icon.Mask!=IntPtr.Zero) DeleteObject(icon.Mask);
            }
        }

        private static byte[] Render(IntPtr cursor,int w,int h,uint background)
        {
            using(var raster=new Bitmap(w,h,PixelFormat.Format32bppRgb))
            {
                using(var graphics=Graphics.FromImage(raster))
                {
                    IntPtr dc=graphics.GetHdc();
                    try
                    {
                        if (!PatBlt(dc,0,0,w,h,background) || !DrawIconEx(dc,0,0,cursor,w,h,0,IntPtr.Zero,3)) return null;
                    }
                    finally { graphics.ReleaseHdc(dc); }
                }
                var bytes=new byte[w*h*4];
                var data=raster.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,raster.PixelFormat);
                try { Marshal.Copy(data.Scan0,bytes,0,bytes.Length); }
                finally { raster.UnlockBits(data); }
                return bytes;
            }
        }
    }
}
