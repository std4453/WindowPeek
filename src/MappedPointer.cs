using System;
using System.Drawing;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class MappedPointer : IDisposable
    {
        private readonly IntPtr source;
        private readonly uint pid, ourPid;
        private readonly Func<IntPtr> foreground;
        private readonly Timer dwell = new Timer { Interval = Math.Max(1, SystemInformation.MouseHoverTime) };
        private IntPtr receiver;
        private Point last;
        private IntPtr downReceiver;
        private Point downPoint;
        internal Point SourcePoint { get; private set; }
        private readonly bool notifyActivation;
        private bool notified, needsHandoff;
        private int observedForeground;
        private IntPtr priorCapture;
        private bool replayActivation;
        private IntPtr previousFront;
        private readonly uint thread;
        [StructLayout(LayoutKind.Sequential)]
        private struct GuiInfo
        {
            public int Size, Flags;
            public IntPtr Active, Focus, Capture, Menu, Move, Caret;
            public Native.Rect CaretRect;
        }
        [DllImport("user32",SetLastError=true)] private static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo state);
        [DllImport("user32")] private static extern IntPtr WindowFromPoint(Point point);
        private delegate void SendResult(IntPtr hwnd, uint msg, IntPtr token, IntPtr result);
        [DllImport("user32", SetLastError=true)] private static extern bool SendMessageCallback(IntPtr hwnd, uint msg,
            IntPtr state, IntPtr position, SendResult callback, IntPtr token);
        private static readonly SendResult MoveDelivered = Delivered;
        private static readonly Dictionary<IntPtr,MappedPointer> tickets = new Dictionary<IntPtr,MappedPointer>();
        private static int serial;
        private IntPtr ticket;
        private bool dirty;

        private static void Delivered(IntPtr hwnd,uint msg,IntPtr token,IntPtr result)
        {
            MappedPointer owner;
            if (!tickets.TryGetValue(token,out owner)) return;
            tickets.Remove(token);
            owner.ticket = IntPtr.Zero;
            if (owner.dirty && owner.notified && owner.Valid(owner.receiver) && owner.foreground()!=owner.source)
                owner.SendLatest();
        }

        private bool SendLatest()
        {
            dirty = true;
            if (ticket!=IntPtr.Zero) return true;
            dirty = false;
            ticket = new IntPtr(++serial);
            tickets.Add(ticket,this);
            IntPtr packed = new IntPtr((last.X & 0xffff) | (last.Y << 16));
            if (SendMessageCallback(receiver,0x0200,IntPtr.Zero,packed,MoveDelivered,ticket)) return true;
            tickets.Remove(ticket);
            ticket=IntPtr.Zero;
            Fail("移动");
            return false;
        }

        private void ForgetMoves()
        {
            dirty=false;
            if (ticket==IntPtr.Zero) return;
            tickets.Remove(ticket);
            ticket=IntPtr.Zero;
        }

        private bool ReadState(out GuiInfo state)
        {
            state = new GuiInfo { Size=Marshal.SizeOf(typeof(GuiInfo)) };
            return GetGUIThreadInfo(thread,ref state);
        }

        internal IntPtr KeyboardRecipient()
        {
            GuiInfo state;
            return ReadState(out state) && Valid(state.Focus) ? state.Focus : source;
        }

        private string Describe(IntPtr hwnd)
        {
            if (hwnd==IntPtr.Zero) return "无";
            if (hwnd==source) return "游戏";
            if (Native.IsChild(source,hwnd)) return "游戏子窗口";
            uint owner;
            Native.GetWindowThreadProcessId(hwnd,out owner);
            if (owner==ourPid) return "WindowPeek";
            return owner==pid ? "同一游戏进程的其他窗口" : "其他窗口";
        }

        private void Record(string phase,GuiInfo state)
        {
            if (!InputTrace.Enabled) return;
            string line = String.Format("{0}：前台={1}，活动={2}，焦点={3}，捕获={4}，指针下={5}。\n",
                phase,Describe(foreground()),Describe(state.Active),Describe(state.Focus),
                Describe(state.Capture),Describe(WindowFromPoint(Cursor.Position)));
            InputTrace.Write(line.TrimEnd()+" flags="+state.Flags);
        }

        internal void TraceForeground(string phase)
        {
            GuiInfo state;
            if (!notifyActivation) return;
            if (foreground()!=source) observedForeground=0;
            if (!InputTrace.Enabled) return;
            if (!ReadState(out state))
            {
                InputTrace.Write(phase+" GetGUIThreadInfo error="+Marshal.GetLastWin32Error());
                return;
            }
            InputTrace.Write(phase+" foreground="+Describe(foreground())+" active="+Describe(state.Active)+
                " focus="+Describe(state.Focus)+" capture="+Describe(state.Capture)+" hit="+Describe(WindowFromPoint(Cursor.Position))+
                " compatibility="+notified+" movePending="+(ticket!=IntPtr.Zero)+" buttonDown="+(downReceiver!=IntPtr.Zero));
        }

        internal void RestoreForegroundInput()
        {
            if (!needsHandoff || foreground()!=source || !Valid(source)) return;
            GuiInfo state;
            if (!ReadState(out state)) return;
            if (observedForeground==0)
            {
                Record("首次切回",state);
                observedForeground = Environment.TickCount;
                if (observedForeground==0) observedForeground=1;
                return;
            }
            if (unchecked(Environment.TickCount-observedForeground)<180) return;
            needsHandoff = false;
            // The background queue can keep its native focus even after the engine handled
            // deactivation. Reconcile the engine only once Windows has made the game foreground.
            if (replayActivation && state.Active==source && foreground()==source)
            {
                uint process;
                uint previousThread=Native.GetWindowThreadProcessId(previousFront,out process);
                bool app=SendNow(source,0x001C,new IntPtr(1),new IntPtr((long)previousThread));
                bool window=foreground()==source && SendNow(source,0x0006,new IntPtr(1),previousFront);
                bool focus=false;
                if (foreground()==source && ReadState(out state) && state.Focus==source)
                    focus=SendNow(source,0x0007,IntPtr.Zero,IntPtr.Zero);
                InputTrace.Write("foreground-only handoff app="+app+" window="+window+" focus="+focus);
                ReadState(out state);
            }
            replayActivation=false;
            Record("切回稳定后",state);
        }
        [DllImport("user32", SetLastError=true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr state, IntPtr point,
            uint flags, uint timeout, out IntPtr result);
        private static bool SendNow(IntPtr hwnd, uint msg, IntPtr state, IntPtr point)
        {
            IntPtr result;
            return SendMessageTimeout(hwnd, msg, state, point, 0x23, 120, out result) != IntPtr.Zero;
        }
        internal event Action<string,bool> Rejected;

        internal MappedPointer(IntPtr hwnd, bool notifyActivation = false, Func<IntPtr> foreground = null)
        {
            source = hwnd;
            this.foreground = foreground ?? Native.GetForegroundWindow;
            this.notifyActivation = notifyActivation;
            thread=Native.GetWindowThreadProcessId(hwnd, out pid);
            using (var process=System.Diagnostics.Process.GetCurrentProcess()) ourPid=(uint)process.Id;
            dwell.Tick += delegate
            {
                dwell.Stop();
                if (Valid(receiver) && !Post(receiver, 0x02A1, 0, last)) Fail("悬停"); // WM_MOUSEHOVER
            };
        }

        internal bool Begin()
        {
            if (notified || !notifyActivation || foreground() == source) return true;
            if (!Valid(source)) { if (Rejected != null) Rejected("目标窗口已经关闭。",false); return false; }
            GuiInfo state;
            observedForeground = 0;
            bool haveState=ReadState(out state);
            priorCapture=haveState ? state.Capture : IntPtr.Zero;
            replayActivation=false;
            previousFront=foreground();
            Record("小窗开始前",state);
            if (!SendNow(source, 0x0006, new IntPtr(1), IntPtr.Zero))
            {
                Fail("激活通知");
                return false;
            }
            notified = needsHandoff = true;
            TraceForeground("WM_ACTIVATE active acknowledged");
            return true;
        }

        internal void End()
        {
            ForgetMoves();
            if (!notified) return;
            notified = false;
            IntPtr front = foreground();
            if (!Valid(source) || front==source || Native.GetAncestor(front,3)==Native.GetAncestor(source,3)) return;
            GuiInfo state;
            if (ReadState(out state) && state.Capture!=priorCapture && Valid(state.Capture))
                SendNow(state.Capture,0x001F,IntPtr.Zero,IntPtr.Zero); // WM_CANCELMODE unwinds a synthetic press capture.
            if (!StillBackground(front)) return;
            bool acknowledged = SendNow(source,0x0006,IntPtr.Zero,front);
            // A background WM_ACTIVATE may have run the target's ordinary focus handler.
            // End that input session before Windows sends its next genuine application activation.
            if (StillBackground(front)) InputTrace.Write("WM_KILLFOCUS acknowledged="+SendNow(source,0x0008,front,IntPtr.Zero)); // WM_KILLFOCUS
            uint process;
            uint otherThread=Native.GetWindowThreadProcessId(front,out process);
            if (StillBackground(front)) InputTrace.Write("WM_ACTIVATEAPP inactive acknowledged="+SendNow(source,0x001C,IntPtr.Zero,new IntPtr((long)otherThread))); // WM_ACTIVATEAPP(FALSE)
            InputTrace.Write("WM_ACTIVATE inactive acknowledged="+acknowledged);
            if (ReadState(out state))
            {
                replayActivation=StillBackground(front) && state.Active==source && Valid(state.Focus);
                previousFront=front;
                Record("小窗结束后",state);
            }
            if (!acknowledged && Rejected!=null) Rejected("游戏未及时确认单次操作结束。",false);
        }

        private bool StillBackground(IntPtr previousFront)
        {
            IntPtr front=foreground();
            return front==previousFront && front!=source && Native.GetAncestor(front,3)!=Native.GetAncestor(source,3);
        }

        internal static bool Map(Rectangle content, Size sourceSize, Point cursor, out Point point)
        {
            point = Point.Empty;
            if (!content.Contains(cursor) || sourceSize.Width < 1 || sourceSize.Height < 1) return false;
            point = new Point((int)((long)(cursor.X - content.X) * sourceSize.Width / content.Width),
                (int)((long)(cursor.Y - content.Y) * sourceSize.Height / content.Height));
            return true;
        }

        private bool Valid(IntPtr hwnd)
        {
            uint current;
            return hwnd != IntPtr.Zero && Native.GetWindowThreadProcessId(source, out current) != 0 && current == pid &&
                (hwnd == source || Native.IsChild(source, hwnd));
        }

        private bool Post(IntPtr hwnd, uint msg, int state, Point point)
        {
            int packed = (point.X & 0xffff) | (point.Y << 16);
            if (notifyActivation)
                return SendNow(hwnd, msg, new IntPtr(state), new IntPtr(packed));
            return Native.PostMessage(hwnd, msg, new IntPtr(state), new IntPtr(packed));
        }

        private void Fail(string stage)
        {
            int code = Marshal.GetLastWin32Error();
            Leave();
            End();
            if (Rejected != null) Rejected(stage + "：" + (code == 5 ? "Windows 拒绝发送输入（错误 5）。目标可能正以更高权限运行。" :
                "鼠标消息发送失败，Windows 错误 " + code + "。"),code==5);
        }

        internal bool Move(Rectangle content, Point cursor)
        {
            Native.Rect rect;
            Point point;
            if (!Valid(source) || !Native.GetClientRect(source, out rect) ||
                !Map(content, new Size(rect.Right, rect.Bottom), cursor, out point))
            {
                Leave();
                return false;
            }
            SourcePoint = point;
            IntPtr dest = source;
            while (true)
            {
                IntPtr child = Native.ChildWindowFromPointEx(dest, point, 7); // Skip invisible, disabled, transparent children.
                if (child == IntPtr.Zero || child == dest || !Native.IsChild(dest, child)) break;
                Native.MapWindowPoints(dest, child, ref point, 1);
                dest = child;
            }
            if (receiver == dest && point == last) return true;
            if (receiver != dest) Leave();
            receiver = dest;
            last = point;
            if (notifyActivation) return SendLatest();
            if (!Post(dest, 0x0200, 0, point)) { Fail("移动"); return false; }
            dwell.Stop();
            dwell.Start();
            return true;
        }

        internal bool Press(Rectangle content, Point cursor)
        {
            if (downReceiver != IntPtr.Zero || !Begin() || !Move(content, cursor) || !Valid(receiver)) return false;
            dwell.Stop();
            if (!Post(receiver, 0x0201, 1, last)) { Fail("按下"); return false; }
            downReceiver = receiver;
            downPoint = last;
            return true;
        }

        internal bool Release(Rectangle content, Point endpoint)
        {
            Native.Rect rect;
            Point point;
            if (Valid(downReceiver) && Native.GetClientRect(source,out rect) &&
                Map(content,new Size(rect.Right,rect.Bottom),endpoint,out point))
            {
                SourcePoint=point;
                if (source!=downReceiver) Native.MapWindowPoints(source,downReceiver,ref point,1);
                downPoint=point;
            }
            return Release();
        }

        internal bool Release()
        {
            IntPtr dest = downReceiver;
            downReceiver = IntPtr.Zero;
            if (!Valid(dest)) return false;
            if (!Post(dest, 0x0202, 0, downPoint)) { Fail("松开"); return false; }
            return true;
        }

        internal void Leave()
        {
            dwell.Stop();
            ForgetMoves();
            IntPtr front = foreground();
            bool realFocus = front == source || Native.GetAncestor(front, 3) == Native.GetAncestor(source, 3);
            if (Valid(receiver) && (!notifyActivation || !realFocus)) Post(receiver, 0x02A3, 0, Point.Empty);
            receiver = IntPtr.Zero;
        }

        public void Dispose() { Release(); Leave(); End(); dwell.Dispose();  }
    }
}