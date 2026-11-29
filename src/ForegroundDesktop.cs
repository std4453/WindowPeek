using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    // Place the filtered desktop beneath the original PiP. Both pass hit tests to the game.
    internal sealed class ForegroundDesktop : IDisposable
    {
        private const uint MoveOnlyInStack = 0x0213;
        private const int LayerStyle = Native.LayeredStyle | Native.TransparentStyle | 8 | Native.NoActivateStyle | Native.ToolWindowStyle;
        internal const int InputTag = 0x57504B46;
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex,string cls,string title,uint style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr module,IntPtr param);
        [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern bool SetPropW(IntPtr hwnd,string name,IntPtr value);
        [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowW(string name,string title);
        [DllImport("user32")] private static extern bool GetWindowRect(IntPtr hwnd,out Native.Rect rect);
        [DllImport("user32")] private static extern IntPtr GetThreadDesktop(uint tid);
        [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
        [DllImport("user32")] private static extern bool EnumDesktopWindows(IntPtr desktop,Native.EnumProc callback,IntPtr unused);
        [DllImport("user32")] private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd,uint message,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
        [DllImport("Magnification.dll")] private static extern bool MagSetWindowFilterList(IntPtr mag,int mode,int count,IntPtr[] handles);
        [DllImport("Magnification.dll")] private static extern bool MagSetWindowSource(IntPtr mag,Native.Rect source);
        [DllImport("dwmapi")] private static extern int DwmFlush();
        [StructLayout(LayoutKind.Sequential)]
        private struct Mouse { public int X,Y; public uint Data,Flags,Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Input { public uint Type; public Mouse Mouse; }
        [DllImport("user32",SetLastError=true)] private static extern uint SendInput(uint count,Input[] inputs,int size);
        private IntPtr target,previous,preview,cursorWindow,cover,mag;
        private uint targetPid,previousPid;
        private Native.Rect region;
        private List<IntPtr> original;
        private readonly Dictionary<IntPtr,uint> owners=new Dictionary<IntPtr,uint>();
        private bool wasTopmost,previewPassesInput,pressed;
        private TaskbarOrder taskbarOrder;
        internal bool Pressed { get { return pressed; } }
        internal bool Open { get { return target!=IntPtr.Zero; } }
        internal bool ActivationRequested { get; private set; }
        internal IntPtr Previous { get { return previous; } }

        private static uint Owner(IntPtr hwnd) { uint pid; return Native.GetWindowThreadProcessId(hwnd,out pid)!=0 ? pid : 0; }
        private static bool Topmost(IntPtr hwnd) { return (Native.GetWindowLongW(hwnd,-20)&8)!=0; }

        private sealed class TaskbarOrder
        {
            private IntPtr bar,game,desktopApp;
            private uint barPid,gamePid,appPid;
            private Point sample;

            internal static TaskbarOrder Capture(IntPtr game,IntPtr desktopApp)
            {
                IntPtr bar=FindWindowW("Shell_TrayWnd",null);
                Native.Rect r;
                if (bar==IntPtr.Zero || !GetWindowRect(bar,out r)) return null;
                Point sample=new Point(r.Left+(r.Right-r.Left)/2,r.Top+(r.Bottom-r.Top)/2);
                var screen=Screen.PrimaryScreen;
                if (!screen.Bounds.Contains(sample) || screen.WorkingArea.Contains(sample) ||
                    Native.GetAncestor(WindowFromPoint(sample),2)!=bar) return null;
                return new TaskbarOrder { bar=bar,game=game,desktopApp=desktopApp,sample=sample,
                    barPid=Owner(bar),gamePid=Owner(game),appPid=Owner(desktopApp) };
            }

            internal void Restore(string phase)
            {
                if (Native.GetForegroundWindow()!=desktopApp || Owner(desktopApp)!=appPid || Owner(game)!=gamePid ||
                    Owner(bar)!=barPid || FindWindowW("Shell_TrayWnd",null)!=bar || !Native.IsWindowVisible(bar) || Native.IsCloaked(bar)) return;
                Native.Rect r;
                if (!GetWindowRect(bar,out r) || !Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom).Contains(sample) ||
                    Screen.PrimaryScreen.WorkingArea.Contains(sample)) return;
                IntPtr hit=Native.GetAncestor(WindowFromPoint(sample),2);
                // Only lower the game within its ordinary z-order band. Explorer owns the bar and its visibility.
                bool moved=hit==game && !Topmost(game) && !Topmost(bar) && Above(game,bar) &&
                    Native.SetWindowPos(game,bar,0,0,0,0,MoveOnlyInStack);
                if (InputTrace.Enabled) InputTrace.Write("taskbar "+phase+" hit="+(hit==bar?"bar":hit==game?"game":"other")+
                    " gameLowered="+moved+" nativeBarHit="+(Native.GetAncestor(WindowFromPoint(sample),2)==bar));
            }
        }

        internal void FinishTaskbarReturn(bool settled)
        {
            if (settled && taskbarOrder!=null) taskbarOrder.Restore("settled");
            taskbarOrder=null;
        }
        private List<IntPtr> Stack()
        {
            var windows=new List<IntPtr>();
            EnumDesktopWindows(GetThreadDesktop(GetCurrentThreadId()),delegate(IntPtr hwnd,IntPtr unused){
                if (hwnd!=cover && hwnd!=preview && Native.IsWindowVisible(hwnd) && !Native.IsIconic(hwnd) &&
                    (hwnd==target || hwnd==previous || (GetWindow(hwnd,4)==IntPtr.Zero &&
                    (Native.GetWindowLongW(hwnd,-20)&(Native.ToolWindowStyle|Native.NoActivateStyle))==0 && hwnd!=Native.GetShellWindow())) &&
                    !Native.IsCloaked(hwnd)) windows.Add(hwnd);
                return true;
            },IntPtr.Zero);
            return windows;
        }
        private bool RestoreOrder()
        {
            if (original==null || Owner(target)!=targetPid) return false;
            if (Topmost(target)!=wasTopmost && !Native.SetWindowPos(target,wasTopmost?Native.Topmost:new IntPtr(-2),0,0,0,0,MoveOnlyInStack)) return false;
            var live=Stack();
            int index=live.IndexOf(target), below=live.Count, above=-1;
            if (index<0) return false;
            bool passed=false;
            foreach (var hwnd in original)
            {
                if (hwnd==target) { passed=true; continue; }
                int pos=live.IndexOf(hwnd);
                if (pos<0 || !owners.ContainsKey(hwnd) || Owner(hwnd)!=owners[hwnd] || Topmost(hwnd)!=wasTopmost) continue;
                if (passed) below=Math.Min(below,pos); else above=Math.Max(above,pos);
            }
            if (above<index && index<below) return true;
            IntPtr after=above>=0 ? live[above] : (wasTopmost?Native.Topmost:IntPtr.Zero);
            if (above<0 && below>0 && below<live.Count && Topmost(live[below-1])==wasTopmost) after=live[below-1];
            return Native.SetWindowPos(target,after,0,0,0,0,MoveOnlyInStack);
        }

        private static void Require(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
        private static bool Activate(IntPtr hwnd)
        {
            if (Native.GetForegroundWindow()==hwnd) return true;
            if (!Native.SetForegroundWindow(hwnd)) return false;
            if (Native.GetForegroundWindow()!=hwnd) {
                IntPtr result;
                SendMessageTimeoutW(hwnd,0,IntPtr.Zero,IntPtr.Zero,2,200,out result);
            }
            return Native.GetForegroundWindow()==hwnd;
        }
        internal bool Begin(IntPtr game,IntPtr host,IntPtr toolbar,IntPtr arrow,Rectangle frame,Rectangle client,Func<bool> handoffCursor)
        {
            var timing=InputTrace.Enabled ? Stopwatch.StartNew() : null;
            var screen=Screen.PrimaryScreen.Bounds;
            Require(client==screen && screen.Contains(frame),"前台输入需要游戏在主屏以无边框全屏运行，画中画也须位于主屏。");
            previous=Native.GetForegroundWindow(); previousPid=Owner(previous);
            Require(previousPid!=0 && previous!=game,"当前前台已变化，请重新进入画中画。");
            target=game;targetPid=Owner(game);preview=host;cursorWindow=arrow;
            taskbarOrder=TaskbarOrder.Capture(game,previous);
            if (InputTrace.Enabled) InputTrace.Write("foreground entry taskbar exposed="+(taskbarOrder!=null));
            original=Stack();wasTopmost=Topmost(game);
            Require(targetPid!=0 && original.Contains(target),"无法保存游戏窗口顺序。");
            foreach (var hwnd in original) if (Topmost(hwnd)==wasTopmost) owners[hwnd]=Owner(hwnd);
            // Only a paused interaction keeps its hidden Magnifier. Rebuild on display changes.
            if (cover!=IntPtr.Zero && (region.Left!=screen.Left || region.Top!=screen.Top ||
                region.Right!=screen.Right || region.Bottom!=screen.Bottom)) DestroyCover();
            bool reused=cover!=IntPtr.Zero;
            if (!reused)
            {
                cover=CreateWindowExW(LayerStyle,"STATIC","",0x82000000u,screen.X,screen.Y,screen.Width,screen.Height,
                    IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                Require(cover!=IntPtr.Zero && SetPropW(cover,"NonRudeHWND",new IntPtr(1)),"无法准备桌面显示层。");
                mag=CreateWindowExW(0,"Magnifier","",0x50000000,0,0,screen.Width,screen.Height,cover,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            }
            Require(Native.SetLayeredWindowAttributes(cover,0,1,2),"无法准备桌面显示层。");
            var omit=new[]{game,cover,host,toolbar,arrow};
            region=new Native.Rect{Left=screen.Left,Top=screen.Top,Right=screen.Right,Bottom=screen.Bottom};
            Require(mag!=IntPtr.Zero && MagSetWindowFilterList(mag,0,omit.Length,omit) && Refresh(),"无法显示实时桌面。");
            // The preview stays visible above the cover for the entire handoff.
            Require(Native.SetWindowPos(preview,Native.Topmost,0,0,0,0,MoveOnlyInStack) &&
                Native.SetWindowPos(cover,preview,screen.X,screen.Y,screen.Width,screen.Height,
                Native.NoActivate|Native.Show),"无法显示实时桌面。");
            Require(DwmFlush()>=0 && Refresh() && DwmFlush()>=0 && Native.SetLayeredWindowAttributes(cover,0,255,2),"桌面图像尚未准备好。");
            Require(Native.GetForegroundWindow()==previous,"前台已切换，操作已取消。");
            if (!handoffCursor()) return false; // Pointer crossed the edge before the game took focus.
            previewPassesInput=Native.SetExtendedStyleFlag(preview,Native.TransparentStyle,true);
            Require(previewPassesInput,"无法切换画中画鼠标命中方式。");
            Require(Native.GetForegroundWindow()==previous,"前台已切换，操作已取消。");
            ActivationRequested=true;
            Require(Activate(game),"Windows 未允许游戏切到前台，已退出操作。");
            Require(EnsureCoverAboveGame(),"游戏遮住了桌面显示层，已退出操作。");
            if (timing!=null) InputTrace.Write("foreground entry ms="+timing.ElapsedMilliseconds+" reusedCover="+reused);
            return true;
        }

        private bool EnsureCoverAboveGame()
        {
            if (Above(cover,target)) return true;
            bool repaired=Native.SetWindowPos(preview,Native.Topmost,0,0,0,0,MoveOnlyInStack) &&
                    Native.SetWindowPos(cover,preview,0,0,0,0,MoveOnlyInStack) &&
                    Native.SetWindowPos(cursorWindow,Native.Topmost,0,0,0,0,MoveOnlyInStack) && Above(cover,target);
            InputTrace.Write("foreground cover displaced repaired="+repaired);
            return repaired;
        }
        private static bool Above(IntPtr upper,IntPtr lower)
        {
            for (IntPtr h=GetWindow(lower,3); h!=IntPtr.Zero; h=GetWindow(h,3))
                if (h==upper) return true;
            return false;
        }
        private bool Refresh() { return mag!=IntPtr.Zero && MagSetWindowSource(mag,region); }
        internal bool RefreshDuringInput() { return EnsureCoverAboveGame() && Refresh(); }
        internal bool Button(Point position,bool down,bool exactHotspot)
        {
            if (Owner(target)!=targetPid || Native.GetForegroundWindow()!=target) return false;
            IntPtr hit=WindowFromPoint(position);
            if (hit!=target && !Native.IsChild(target,hit)) return false;
            var r=SystemInformation.VirtualScreen;
            if (!r.Contains(position)) return false;
            var packets=new Input[2];
            packets[0].Mouse=new Mouse{X=(int)(((long)(position.X-r.Left)*65536+32768)/r.Width),
                Y=(int)(((long)(position.Y-r.Top)*65536+32768)/r.Height),Flags=0xC001,Extra=new IntPtr(InputTag)};
            packets[1].Mouse=new Mouse{Flags=down?2u:4u,Extra=new IntPtr(InputTag)};
            if (exactHotspot)
            {
                if (SendInput(1,new[]{packets[1]},Marshal.SizeOf(typeof(Input)))!=1) return false;
            }
            else if (SendInput(2,packets,Marshal.SizeOf(typeof(Input)))!=2) return false;
            pressed=down; return true;
        }
        private void DestroyCover()
        {
            if (cover!=IntPtr.Zero) DestroyWindow(cover);
            mag=cover=IntPtr.Zero;
        }

        internal bool End(bool keepForResume)
        {
            if (!Open)
            {
                DestroyCover();
                return false;
            }
            bool presented=false;
            var timing=InputTrace.Enabled ? Stopwatch.StartNew() : null;
            IntPtr front=Native.GetForegroundWindow();
            bool own=Owner(target)==targetPid && front==target;
            if (pressed && own) SendInput(1,new[]{new Input{Mouse=new Mouse{Flags=4,Extra=new IntPtr(InputTag)}}},Marshal.SizeOf(typeof(Input)));
            pressed=false;
            bool restoredOrder=false, refreshed=false, retried=false;
            if (ActivationRequested && Owner(previous)==previousPid)
            {
                if (own) Activate(previous);
                front=Native.GetForegroundWindow();
                if (front==IntPtr.Zero || (front==target && Owner(target)==targetPid))
                {
                    // A foreground change can still be in flight. Keep the cover while it settles.
                    retried=true;
                    DwmFlush();
                    front=Native.GetForegroundWindow();
                    if (front==target && Owner(target)==targetPid) Activate(previous);
                    front=Native.GetForegroundWindow();
                }
                if (front==previous || (front==target && Owner(target)==targetPid))
                    restoredOrder=RestoreOrder();
                if (front==previous && taskbarOrder!=null) taskbarOrder.Restore("restoring");
                if (cover!=IntPtr.Zero)
                {
                    refreshed=Refresh();
                    // Even if the magnifier rejects a refresh, present the z-order change before uncovering it.
                    presented=DwmFlush()>=0;
                }
            }
            if (!keepForResume || (ActivationRequested && !presented) || !Native.SetWindowPos(cover,IntPtr.Zero,0,0,0,0,
                Native.Hide|Native.NoActivate|7)) DestroyCover();
            if (previewPassesInput) Native.SetExtendedStyleFlag(preview,Native.TransparentStyle,false);
            if (!ActivationRequested || front!=previous) taskbarOrder=null;
            if (taskbarOrder!=null) taskbarOrder.Restore("uncovered");
            if (timing!=null) InputTrace.Write("foreground exit ms="+timing.ElapsedMilliseconds+" retainedCover="+(cover!=IntPtr.Zero)
                +" activationRequested="+ActivationRequested+" retried="+retried+" front="+(front==previous?"previous":front==target?"game":front==IntPtr.Zero?"none":"other")
                +" order="+restoredOrder+" refreshed="+refreshed+" presented="+presented);
            ActivationRequested=previewPassesInput=false;original=null;owners.Clear();target=IntPtr.Zero;
            return presented;
        }

        public void Dispose() { End(false); }
    }
}
