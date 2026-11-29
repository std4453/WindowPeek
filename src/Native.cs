using System;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowPeek
{
    internal static partial class Native
    {
        internal const uint ForegroundEvent = 3;
        internal const int NoActivateStyle = 0x08000000;
        internal const int ToolWindowStyle = 0x80;
        internal const uint NoActivate = 0x0010;
        internal const uint Show = 0x0040;
        internal const uint Hide = 0x0080;
        internal static readonly IntPtr Topmost = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PixelSize { public int Width, Height; }

        // dwmapi.h uses one-byte packing. Native BOOL fields occupy four bytes.
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        internal struct ThumbnailProperties
        {
            public uint Flags;
            public Rect Destination, Source;
            public byte Opacity;
            public int Visible, ClientAreaOnly;
        }

        internal delegate bool EnumProc(IntPtr hwnd, IntPtr data);
        internal delegate void EventProc(IntPtr hook, uint kind, IntPtr hwnd, int objectId,
            int childId, uint threadId, uint time);

        [DllImport("user32")] internal static extern bool EnumWindows(EnumProc callback, IntPtr data);
        [DllImport("user32")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32")] internal static extern IntPtr GetShellWindow();
        [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32", CharSet = CharSet.Unicode)]
        internal static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int capacity);
        [DllImport("user32")] internal static extern IntPtr SetWinEventHook(uint first, uint last,
            IntPtr module, EventProc callback, uint pid, uint tid, uint flags);
        [DllImport("user32")] internal static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr hwnd,
            IntPtr order, int x, int y, int width, int height, uint flags);

        [DllImport("dwmapi")] internal static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
        [DllImport("dwmapi")] internal static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
        [DllImport("dwmapi")] internal static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out PixelSize size);
        [DllImport("dwmapi")] internal static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
        [DllImport("dwmapi")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, int size);

        internal static bool IsCloaked(IntPtr hwnd)
        {
            int cloaked;
            return DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0;
        }
    }
}
