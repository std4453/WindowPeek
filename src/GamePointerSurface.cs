using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class GamePointerSurface : Form
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
        [DllImport("user32")] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
        [DllImport("user32")] private static extern int GetMessageTime();
        [DllImport("user32")] private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint header);
        [DllImport("user32")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("Magnification.dll")] private static extern bool MagInitialize();
        [DllImport("Magnification.dll")] private static extern bool MagUninitialize();
        [DllImport("Magnification.dll")] private static extern bool MagShowSystemCursor(bool show);
        [DllImport("user32")] private static extern bool GetClipCursor(out Native.Rect rect);
        [DllImport("user32")] private static extern bool ClipCursor(ref Native.Rect rect);
        [DllImport("user32", EntryPoint="ClipCursor")] private static extern bool FreeClip(IntPtr unused);
        [DllImport("user32")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        private delegate IntPtr MouseProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32")] private static extern IntPtr SetWindowsHookExW(int type, MouseProc callback, IntPtr module, uint thread);
        [DllImport("user32")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr msg, IntPtr data);
        [DllImport("kernel32", CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        private const int ButtonMessage = 0x8027;
        private const int CursorFrameMessage = 0x8028;
        private bool cursorFramePending;
        private readonly MouseProc observe, observeKeys;
        private IntPtr keyboardHook, keyboardTarget, keyboardFront;
        private uint keyboardPid;
        private bool keyExitPending;
        private readonly bool[] heldKeys = new bool[256], desktopKeys = new bool[256];
        private readonly int[] keyDetails = new int[256];
        private readonly bool[] systemKeys = new bool[256];
        [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
        private bool returningCursor, requireEntryMotion, entryMotionSeen;
        private long returnDx, returnDy;
        private Point? returnAbsolute, returnPrevious;
        private int returnCorrections, consecutiveProjectionReturns;
        private long lastProjectionReturnTime;
        private Point lastProjectionReturn;
        // About one display frame. Secondary matches cannot extend this window.
        private static readonly long ReturnBurstTicks=Stopwatch.Frequency/60;
        private int returnStarted;
        private Point desktopAnchor, returnNative, returnProjection, returnMapped;
        private int cursorFrames, lateFrames;
        private long oldestReport, maxWait;
        private readonly Func<IntPtr> foreground;
        private readonly Func<Point,bool> placeCursor;
        private readonly Func<Point> readCursor;
        private readonly Timer frameTick = new Timer { Interval = 12 };
        private readonly IntPtr packet = Marshal.AllocHGlobal(128);
        private readonly Native.EventProc cursorChanged;
        private IntPtr cursorHook, cursorSource;
        private readonly CursorArrow arrow = new CursorArrow();
        private readonly ForegroundDesktop foregroundDesktop = new ForegroundDesktop();
        private int foregroundReleaseTime;
        private bool finishingClick,foregroundPressQueued;
        internal bool ForegroundInteraction { get { return foregroundDesktop.Open; } }
        internal bool ForegroundButton(Point local,bool down)
        {
            Point mapped;
            if (foregroundDesktop.Open && MappedPointer.Map(new Rectangle(Point.Empty,picture.Size),game.Size,GameHotspot(local),out mapped))
            {
                mapped.Offset(game.Location);
                if (down)
                {
                    Rectangle? bounds=readClip();
                    if (bounds.HasValue && bounds.Value.Contains(game)) MoveOwnedPoint(mapped,bounds.Value);
                    dragWrites=dragReadbackChanges=0;
                }
                else if (ownsPoint && !MoveOwnedPoint(mapped,savedBounds)) ReleaseOwnedPoint();
                bool exact=ownsPoint && readClip()==ownedBounds && readCursor()==mapped;
                if (foregroundDesktop.Button(mapped,down,exact))
                {
                    if (InputTrace.Enabled) InputTrace.Write("foreground drag "+(down ? "down" : "up")+" local="+local+" mapped="+mapped+
                        " readback="+readCursor()+" constrained="+exact+" moves="+dragWrites+" divergentReadbacks="+dragReadbackChanges);
                    return true;
                }
            }
            if (Failed!=null) Failed("映射位置没有命中游戏，或 Windows 未接受鼠标输入。",false);
            return false;
        }
        internal void FinishAfterButtonUp()
        {
            finishingClick=true;
            foregroundReleaseTime=Environment.TickCount;
        }
        // Keep the native hotspot at the current projection while a foreground
        // game is dragging, and briefly at the desktop hotspot on handoff.
        private readonly Func<Rectangle,bool> writeClip;
        private Rectangle savedBounds,ownedBounds;
        private bool ownsPoint,desktopGuard;
        private const int HandoffMilliseconds=64;
        private int dragWrites,dragReadbackChanges;

        private static Point Limit(Point p,Rectangle r)
        {
            return new Point(Math.Max(r.Left,Math.Min(p.X,r.Right-1)),Math.Max(r.Top,Math.Min(p.Y,r.Bottom-1)));
        }

        private bool MoveOwnedPoint(Point p,Rectangle expected)
        {
            Rectangle? current=readClip();
            if (writeClip==null || current!= (ownsPoint ? ownedBounds : expected))
            {
                if (current.HasValue) ownsPoint=false;
                return false;
            }
            if (expected.IsEmpty || !expected.Contains(p)) return false;
            if (ownsPoint && ownedBounds.Location==p) return true;
            Rectangle next=new Rectangle(p,new Size(1,1));
            if (!writeClip(next)) return false;
            if (!ownsPoint) savedBounds=expected;
            ownsPoint=true;
            ownedBounds=next;
            Rectangle? actual=readClip();
            if (actual.HasValue && actual.Value.Location==p && actual.Value.Width<=1 && actual.Value.Height<=1)
                ownedBounds=actual.Value;
            return true;
        }
        private void ReleaseOwnedPoint()
        {
            if (!ownsPoint) return;
            Rectangle? current=readClip();
            if (current.HasValue && (current!=ownedBounds || writeClip(savedBounds))) ownsPoint=false;
        }
        private static bool SetSystemClip(Rectangle r)
        {
            if (r==SystemInformation.VirtualScreen) return FreeClip(IntPtr.Zero);
            var clip=new Native.Rect {Left=r.Left,Top=r.Top,Right=r.Right,Bottom=r.Bottom};
            return ClipCursor(ref clip);
        }
        private bool DraggingGame { get { return foregroundDesktop.Pressed || foregroundPressQueued; } }
        private Point GameHotspot(Point p)
        {
            return DraggingGame ? Limit(p,new Rectangle(Point.Empty,picture.Size)) : p;
        }
        private Rectangle picture, game;
        private readonly Func<bool,bool> showCursor;
        private bool magInitialized, cursorHidden;
        private Point? releaseSample;
        internal string StartError { get; private set; }
        private long lastDraw;
        private Point logical, sampledNative, rendered, downSample;
        private bool renderedGrab, relativePending, projectionDirty;
        private Point? previousProjection;
        private Point nativeAtReport, cameraNative;
        private long rawX, rawY;
        private double desktopGain=1;
        private int relativeReports, absoluteReports, fallbackFrames, projectionEpoch;
        private Rectangle primaryDesktop, virtualDesktop;
        private int awaySince;
        private bool awayFromCenter;
        private IntPtr prior, hook, target;
        private Rectangle? previousClip;
        private readonly Func<Rectangle?> readClip;
        private int generation, stillSince, centerReturns, lastCenterReturn;
        private bool escape, fallbackKey, registered, settled, painted, outsideClick, grabMode;
        internal bool Active { get; private set; }
        internal bool Paused { get; private set; }
        internal bool Armed { get { return hook != IntPtr.Zero; } }
        internal bool TryResumeAt(Rectangle frame,out Point point)
        {
            CheckCursorReturn();
            Point screen=readCursor();
            point=new Point(screen.X-frame.X,screen.Y-frame.Y);
            return !outsideClick && frame.Contains(screen) && (!returningCursor || !requireEntryMotion || entryMotionSeen);
        }
        internal bool GrabMode { get { return grabMode; } }
        internal bool MovedBackInside { get { return Paused && returningCursor && entryMotionSeen; } }
        internal string ExitKey { get { return keyboardHook!=IntPtr.Zero || escape ? "Esc" : "Ctrl+Alt+Q"; } }
        internal event Action<Point> Moved, Down, Up;
        internal event Action Suspended, DesktopEntered;
        internal event Action<Point> OpeningReleased;
        internal bool AwaitOpeningRelease { get; set; }
        private Point openingRelease;
        internal event Action<string> Cancelled;
        internal event Action<string,bool> Failed;

        internal GamePointerSurface(Func<IntPtr> foreground = null, Func<Point,bool> placeCursor = null, Func<Point> readCursor = null, Func<bool,bool> showCursor = null, Func<Rectangle?> readClip = null, Func<Rectangle,bool> writeClip = null)
        {
            this.foreground = foreground ?? Native.GetForegroundWindow;
            this.placeCursor = placeCursor ?? (p => SetCursorPos(p.X,p.Y));
            this.readCursor = readCursor ?? (() => Cursor.Position);
            this.readClip = readClip ?? ReadSystemClip;
            this.writeClip = writeClip ?? (readClip==null ? (Func<Rectangle,bool>)SetSystemClip : null);
            this.showCursor = showCursor ?? SetSystemCursorVisible;
            observe = ObserveButtons;
            observeKeys = ObserveKeys;
            cursorChanged=delegate(IntPtr eventHook,uint kind,IntPtr hwnd,int objectId,int child,uint tid,uint stamp)
            {
                if (eventHook!=cursorHook || objectId!=-9 || cursorSource==IntPtr.Zero) return; // OBJID_CURSOR
                if (arrow.ObserveGame(cursorSource,Active && !grabMode) && Active && !grabMode)
                    arrow.Display(LogicalScreen(),cursorSource);
            };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Opacity = 1.0 / 255;
            frameTick.Tick += delegate { if (Active) Flush(); else CheckCursorReturn(); };
        }

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= Native.NoActivateStyle | Native.ToolWindowStyle | 0x80000; return p; }
        }

        // The observer exists only between an explicit arm and exit. Outside clicks are never consumed.
        internal bool Arm(Rectangle frame)
        {
            if (Armed) return true;
            EndCursorReturn("armed");
            picture = frame;
            escape = RegisterHotKey(Handle, 1, 0x4000, 0x1B);
            fallbackKey = !escape && RegisterHotKey(Handle, 2, 0x4003, 0x51);
            if (!escape && !fallbackKey) return false;
            hook = SetWindowsHookExW(14, observe, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) { Stop(); return false; }
            outsideClick = false;
            Paused = false;
            return true;
        }

        internal bool StartKeyboard(IntPtr source, IntPtr recipient)
        {
            if (keyboardHook!=IntPtr.Zero) return true;
            keyboardFront=foreground();
            if (keyboardFront==IntPtr.Zero || keyboardFront==source || recipient==IntPtr.Zero) return false;
            Native.GetWindowThreadProcessId(recipient,out keyboardPid);
            keyboardTarget=recipient;
            for (int i=0;i<256;i++) desktopKeys[i]=(GetAsyncKeyState(i)&0x8000)!=0;
            keyExitPending=false;
            keyboardHook=SetWindowsHookExW(13,observeKeys,GetModuleHandle(null),0);
            return keyboardHook!=IntPtr.Zero;
        }

        private IntPtr ObserveKeys(int code, IntPtr message, IntPtr data)
        {
            if (code==0 && foregroundDesktop.Open)
            {
                if (foreground()==target && Marshal.ReadInt32(data)==0x1B)
                {
                    if (message.ToInt32()==0x101 || message.ToInt32()==0x105) QueueKeyExit(-2);
                    return new IntPtr(1);
                }
                return CallNextHookEx(keyboardHook,code,message,data);
            }
            if (code==0 && RouteKey(message.ToInt32(),Marshal.ReadInt32(data),
                Marshal.ReadInt32(data,4),Marshal.ReadInt32(data,8))) return new IntPtr(1);
            return CallNextHookEx(keyboardHook,code,message,data);
        }

        private static int MessageKey(int vk)
        {
            if (vk==0xa0 || vk==0xa1) return 0x10;
            if (vk==0xa2 || vk==0xa3) return 0x11;
            if (vk==0xa4 || vk==0xa5) return 0x12;
            return vk;
        }

        internal bool RouteKey(int message,int vk,int scan,int flags)
        {
            if (keyboardHook==IntPtr.Zero || vk<0 || vk>=256 || message<0x100 || message>0x105 ||
                outsideClick || foreground()!=keyboardFront || (!Active && !picture.Contains(readCursor()))) return false;
            bool up=message==0x101 || message==0x105;
            if (desktopKeys[vk]) { if (up) desktopKeys[vk]=false; return false; }
            if (vk==0x1b || keyExitPending)
            {
                if (!keyExitPending && !up) QueueKeyExit(-2);
                return true;
            }
            if (up && !heldKeys[vk]) return false;
            bool alt=heldKeys[0xa4] || heldKeys[0xa5] || heldKeys[0x12] || (flags&0x20)!=0;
            bool system=message>=0x104 || alt || (MessageKey(vk)==0x12 && !heldKeys[0xa2] && !heldKeys[0xa3]);
            int detail=1 | ((scan&255)<<16) | ((flags&1)<<24) | (alt ? 1<<29 : 0);
            int state=detail | (heldKeys[vk] ? 1<<30 : 0) | (up ? int.MinValue : 0);
            uint pid;
            if (Native.GetWindowThreadProcessId(keyboardTarget,out pid)==0 || pid!=keyboardPid)
            {
                QueueKeyExit(-3);
                return true;
            }
            if (!Native.PostMessage(keyboardTarget,(uint)((system ? 0x104 : 0x100)+(up ? 1 : 0)),
                new IntPtr(MessageKey(vk)),new IntPtr(state)))
            {
                QueueKeyExit(Marshal.GetLastWin32Error()==5 ? -4 : -3);
                return true;
            }
            heldKeys[vk]=!up;
            keyDetails[vk]=detail;
            systemKeys[vk]=system;
            return true;
        }

        private void QueueKeyExit(int reason)
        {
            keyExitPending=true;
            Native.PostMessage(Handle,ButtonMessage,new IntPtr(reason),new IntPtr(generation));
        }

        internal void StopKeyboard()
        {
            if (keyboardHook==IntPtr.Zero) return;
            UnhookWindowsHookEx(keyboardHook);
            keyboardHook=IntPtr.Zero;
            uint pid;
            bool valid=Native.GetWindowThreadProcessId(keyboardTarget,out pid)!=0 && pid==keyboardPid;
            for (int vk=0;vk<heldKeys.Length;vk++)
            {
                if (!heldKeys[vk]) continue;
                heldKeys[vk]=false;
                int detail=keyDetails[vk];
                if (valid) Native.PostMessage(keyboardTarget,systemKeys[vk] ? 0x105u : 0x101u,
                    new IntPtr(MessageKey(vk)),new IntPtr(detail | unchecked((int)0xc0000000)));
            }
            keyboardTarget=IntPtr.Zero;
        }

        private IntPtr ObserveButtons(int code, IntPtr msg, IntPtr data)
        {
            int id = unchecked((int)msg.ToInt64());
            if (code >= 0 && Armed && id >= 0x201 && id <= 0x20e)
            {
                if (foregroundDesktop.Open && Marshal.ReadIntPtr(data,IntPtr.Size==8 ? 24 : 20)==new IntPtr(ForegroundDesktop.InputTag))
                    return CallNextHookEx(hook,code,msg,data);
                Point p = (Point)Marshal.PtrToStructure(data, typeof(Point));
                if (RouteButton(id, p)) return new IntPtr(1);
            }
            return CallNextHookEx(hook,code,msg,data);
        }

        internal bool RouteButton(int id, Point p)
        {
            if (id==0x202 && AwaitOpeningRelease)
            {
                openingRelease = p;
                Native.PostMessage(Handle,ButtonMessage,new IntPtr(-1),new IntPtr(generation));
                return false; // The original press belonged to the desktop toolbar.
            }
            bool down = id == 0x201 || id == 0x204 || id == 0x207 || id == 0x20b;
            if (!Active || (foregroundDesktop.Open && !foregroundDesktop.ActivationRequested) || foreground() != prior || (!grabMode && !game.Contains(p) && !picture.Contains(p)))
            {
                if (down && (Active || !picture.Contains(p)) && !outsideClick)
                {
                    outsideClick = true; // Prevent re-entry before the queued cleanup runs.
                    Native.PostMessage(Handle,ButtonMessage,new IntPtr(0),new IntPtr(generation));
                }
                return false;
            }
            if (foregroundDesktop.Open && grabMode) return false;
            if (foregroundDesktop.Open && finishingClick) return id==0x201 || id==0x202;
            // No game calls in the mouse hook. Use the UI message loop for ordered delivery.
            if (id == 0x201 || id == 0x202)
            {
                if (releaseSample.HasValue) return true;
                Point sample=!grabMode && relativePending ? RelativePoint(false) : logical;
                if (!Native.PostMessage(Handle,ButtonMessage,new IntPtr(id),new IntPtr(generation))) return false;
                if (id==0x201)
                {
                    downSample=sample;
                    foregroundPressQueued=foregroundDesktop.Open;
                }
                else releaseSample=sample;
            }
            else if (id==0x205) Native.PostMessage(Handle,ButtonMessage,new IntPtr(id),new IntPtr(generation));
            return true;
        }

        internal void DispatchButton(int id)
        {
            if (id==-2) { Cancel("Esc 已退出游戏操作"); return; }
            if (id==-3 || id==-4) { if (Failed!=null) Failed(id==-4 ? "Windows 拒绝键盘输入（错误 5）。" : "目标窗口未接收键盘消息。",id==-4); return; }
            if (id == -1 && AwaitOpeningRelease)
            {
                if (OpeningReleased!=null) OpeningReleased(openingRelease);
                return;
            }
            if (id == 0 && outsideClick) { Cancel("已在其他窗口点击，操作结束"); return; }
            if (!Active) return;
            if (foreground() != prior) { Cancel("已切换窗口"); return; }
            if (id == 0x205) { Cancel("单次操作已取消"); return; }
            if (Active && id == 0x201 && Down != null)
            {
                if (!Inside(downSample)) { logical=downSample; LeavePicture(readCursor()); return; }
                if (foregroundPressQueued)
                {
                    // Send the recorded press at its own hotspot, without rewinding logical
                    // motion that arrived between the hook and this UI message.
                    foregroundPressQueued=false;
                    Down(downSample);
                    if (Active && !grabMode && logical!=downSample) projectionDirty=true;
                    return;
                }
                if (!grabMode)
                {
                    ClearRelative();
                    logical=downSample;
                    if (!Project(logical)) return;
                }
                Down(downSample);
            }
            if (Active && id==0x202 && releaseSample.HasValue)
            {
                // Keep the release snapshot until the target acknowledges button-up.
                // Its window procedure can pump input while the release is in progress.
                int releasingGeneration=generation;
                try
                {
                    Point endpoint=releaseSample.Value;
                    bool needsProjection=projectionDirty || logical!=endpoint;
                    ClearRelative();
                    logical=endpoint;
                    if (!Inside(endpoint) && !DraggingGame) { LeavePicture(readCursor()); return; }
                    if (!grabMode && needsProjection && !Project(endpoint)) return;
                    if (Up!=null) Up(endpoint);
                }
                finally { if (generation==releasingGeneration) releaseSample=null; }
            }
        }

        [DllImport("dwmapi")] private static extern int DwmFlush();

        private bool HandoffForegroundCursor()
        {
            // Desktop setup can take several presents. Sample the hotspot again while
            // it still belongs to the desktop and prepare its visible replacement.
            Point screen=readCursor();
            logical=new Point(screen.X-picture.X,screen.Y-picture.Y);
            if (outsideClick || !Inside(logical)) return false;
            try { arrow.Display(screen,target); }
            catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("无法显示小窗指针。"); }
            if (DwmFlush()<0) throw new InvalidOperationException("桌面图像尚未准备好。");
            Point current=readCursor();
            logical=new Point(current.X-picture.X,current.Y-picture.Y);
            if (outsideClick || !Inside(logical)) return false;
            if (current!=screen) arrow.MoveTo(current);
            if (!showCursor(false))
                throw new InvalidOperationException("无法切换游戏指针。");
            cursorHidden=true;
            return true;
        }

        private bool SetSystemCursorVisible(bool visible)
        {
            if (!magInitialized) magInitialized = MagInitialize();
            return magInitialized && MagShowSystemCursor(visible);
        }

        private static Rectangle? ReadSystemClip()
        {
            Native.Rect clip;
            if (!GetClipCursor(out clip) || clip.Right<clip.Left || clip.Bottom<clip.Top) return null;
            return Rectangle.FromLTRB(clip.Left,clip.Top,clip.Right,clip.Bottom);
        }

        internal void ObserveGameCursor(IntPtr game) { arrow.ObserveGame(game,false); }

        internal void TrackCursor(IntPtr source)
        {
            EndCursorReturn("target changed");
            if (cursorHook!=IntPtr.Zero) { Native.UnhookWinEvent(cursorHook); cursorHook=IntPtr.Zero; }
            arrow.Reset();
            cursorSource=source;
            if (source==IntPtr.Zero) return;
            uint pid;
            uint tid=Native.GetWindowThreadProcessId(source,out pid);
            if (tid!=0) cursorHook=Native.SetWinEventHook(0x800C,0x800C,IntPtr.Zero,cursorChanged,pid,tid,0);
        }

        internal void SnapshotClip()
        {
            if (desktopGuard) EndCursorReturn("resumed");
            previousClip=readClip();
        }

        internal bool Start(Rectangle frame, IntPtr source, Point point, int dpi, Func<bool> beginTarget, IntPtr preview = default(IntPtr), IntPtr toolbar = default(IntPtr))
        {
            StartError = "未能对齐系统鼠标与游戏坐标，已取消操作。";
            Native.Rect rect;
            if (outsideClick || !Arm(frame) || !new Rectangle(Point.Empty,frame.Size).Contains(point) ||
                !Native.GetClientRect(source,out rect) || rect.Right <= 0 || rect.Bottom <= 0) return false;
            prior = foreground();
            if (prior == IntPtr.Zero || prior == source) return false;
            EndCursorReturn("resumed");
            target = source;
            var origin = Point.Empty;
            Native.MapWindowPoints(source,IntPtr.Zero,ref origin,1);
            game = new Rectangle(origin.X,origin.Y,rect.Right,rect.Bottom);
            picture = frame;
            logical = point;
            awayFromCenter = false;
            ClearRelative();
            desktopGain=1;
            previousProjection=null;
            projectionDirty=false;
            relativeReports=absoluteReports=fallbackFrames=cursorFrames=lateFrames=0;
            oldestReport=maxWait=lastDraw=0;
            primaryDesktop=Screen.PrimaryScreen.Bounds;
            virtualDesktop=SystemInformation.VirtualScreen;
            releaseSample = null;
            var raw = new Device { Page = 1, Usage = 2, Flags = 0x100, Window = Handle };
            registered = RegisterRawInputDevices(ref raw,1,(uint)Marshal.SizeOf(typeof(Device)));
            if (!registered) return false;
            generation++;
            Active = true;
            Paused = false;
            grabMode = Confined();
            settled = painted = false;
            centerReturns = 0;
            if (preview!=IntPtr.Zero)
            {
                if (!magInitialized) magInitialized=MagInitialize();
                if (!magInitialized) { StartError="无法初始化实时桌面。"; Suspend(false); return false; }
                try
                {
                    if (!foregroundDesktop.Begin(source,preview,toolbar,arrow.Handle,frame,game,HandoffForegroundCursor))
                    {
                        StartError=null; // Still armed, and the desktop owns the pointer.
                        Suspend(false,true);
                        InputTrace.Write("foreground entry paused before activation");
                        return false;
                    }
                }
                catch (InvalidOperationException ex) { StartError=ex.Message; Suspend(cursorHidden); return false; }
                prior=source;
                InputTrace.Write("前台输入已建立");
                keyboardHook=SetWindowsHookExW(13,observeKeys,GetModuleHandle(null),0);
                if (keyboardHook==IntPtr.Zero) { StartError="无法启用游戏退出键。"; Suspend(true); return false; }
            }
            else
            {
                if (!showCursor(false)) { StartError="Windows 未能隐藏投影位置的系统指针，鼠标操作已取消。"; Suspend(true); return false; }
                cursorHidden=true;
                if (!beginTarget() || !Active || foreground()!=prior || !StartKeyboard(source,source)) return false;
            }
            grabMode = Confined();
            if (grabMode) arrow.Conceal();
            else if (preview==IntPtr.Zero) try { arrow.Display(LogicalScreen(),source); }
            catch (System.ComponentModel.Win32Exception) { StartError="无法显示小窗指针。"; Suspend(true); return false; }
            Point mapped;
            MappedPointer.Map(new Rectangle(Point.Empty,frame.Size),game.Size,logical,out mapped);
            mapped.Offset(game.Location);
            if (!grabMode && !placeCursor(mapped)) { Suspend(true); return false; }
            Point readback=readCursor();
            if (!grabMode && readback!=mapped)
            {
                Rectangle? clip=readClip();
                grabMode=Confined() || NearGameCenter(readback);
                if (!grabMode && (!virtualDesktop.Contains(mapped) || (clip.HasValue && !clip.Value.Contains(mapped))))
                { Suspend(true); return false; }
            }
            // A delayed readback of the opening button cannot change our starting point.
            cameraNative=sampledNative=grabMode ? readback : mapped;
            projectionEpoch=Environment.TickCount;
            if (grabMode) LockToCenter("entry");
            if (InputTrace.Enabled) InputTrace.Write("start frame="+picture+" source="+game+" local="+logical+" native="+sampledNative+" grab="+grabMode);
            frameTick.Start();
            return true;
        }

        private bool NearGameCenter(Point p)
        {
            return Math.Abs(p.X-game.Left-game.Width/2) <= 3 && Math.Abs(p.Y-game.Top-game.Height/2) <= 3;
        }
        private bool Confined()
        {
            Rectangle? clip = readClip();
            if (ownsPoint && clip==ownedBounds) return false;
            if (foregroundDesktop.Open && clip.HasValue)
            {
                Rectangle r=clip.Value;
                if (r.Width<=8 && r.Height<=8 && NearGameCenter(new Point(r.Left+r.Width/2,r.Top+r.Height/2))) return true;
            }
            return clip.HasValue && clip.Value.IntersectsWith(game) &&
                (clip.Value.Width <= 4 || clip.Value.Height <= 4);
        }
        private Point LogicalScreen() { return new Point(picture.Left+logical.X,picture.Top+logical.Y); }
        private void Cancel(string reason) { if (Armed && Cancelled != null) Cancelled(reason); }

        private void LockToCenter(string reason)
        {
            grabMode = true;
            ClearRelative();
            awayFromCenter = false;
            logical = new Point(picture.Width/2,picture.Height/2);
            arrow.Conceal();
            if (InputTrace.Enabled) InputTrace.Write("camera lock reason="+reason+" local="+logical+" native="+readCursor()+" clip="+readClip());
        }

        private Point LocalAfterMotion(Point native)
        {
            Point desktop = LogicalScreen();
            Point baseline = sampledNative;
            // Absolute desktop input can put the real pointer back at the PiP after a projection.
            // Only switch references for a clear discontinuity. Ordinary motion uses Windows' accelerated delta.
            long projectedDistance = Distance(native,sampledNative);
            long desktopDistance = Distance(native,desktop);
            if (projectedDistance>96 && desktopDistance*3<projectedDistance)
                baseline=desktop;
            return new Point(logical.X + native.X - baseline.X,logical.Y + native.Y - baseline.Y);
        }

        private static long Distance(Point a,Point b)
        {
            return Math.Max(Math.Abs((long)a.X-b.X),Math.Abs((long)a.Y-b.Y));
        }

        private void ClearRelative()
        {
            relativePending=false;
            rawX=rawY=0;
        }

        private static bool Consistent(int pixels,long counts)
        {
            return pixels==0 || (Math.Sign(pixels)==Math.Sign(counts) &&
                Math.Abs((long)pixels)<=Math.Abs(counts)*12+2);
        }

        private Point RelativePoint(bool commit)
        {
            // Use Windows' accelerated displacement if it agrees with this batch of device reports.
            // An old warp in the opposite direction, or hundreds of pixels from a tiny report, is not physical motion.
            Point candidate=LocalAfterMotion(nativeAtReport);
            int mx=candidate.X-logical.X, my=candidate.Y-logical.Y;
            if (nativeAtReport!=previousProjection && Consistent(mx,rawX) && Consistent(my,rawY))
            {
                long counts=Math.Max(Math.Abs(rawX),Math.Abs(rawY));
                int pixels=Math.Max(Math.Abs(mx),Math.Abs(my));
                if (commit && counts>=3 && pixels>0)
                    desktopGain=Math.Min(12,Math.Max(0.125,pixels/(double)counts));
                return candidate;
            }
            if (commit) fallbackFrames++;
            return new Point(logical.X+(int)Math.Round(rawX*desktopGain),logical.Y+(int)Math.Round(rawY*desktopGain));
        }

        internal static Point AbsolutePosition(Rectangle desktop,int x,int y)
        {
            return new Point(desktop.Left+(int)((long)Math.Max(0,Math.Min(65535,x))*desktop.Width/65536),
                desktop.Top+(int)((long)Math.Max(0,Math.Min(65535,y))*desktop.Height/65536));
        }

        private bool Project(Point point, Point? observed = null)
        {
            Point mapped;
            if (!MappedPointer.Map(new Rectangle(Point.Empty,picture.Size),game.Size,GameHotspot(point),out mapped)) return false;
            mapped.Offset(game.Location);
            bool constrained=false;
            if (foregroundDesktop.Pressed)
            {
                dragWrites++;
                Point native=observed ?? readCursor();
                if (native!=sampledNative) dragReadbackChanges++;
                if (ownsPoint) constrained=MoveOwnedPoint(mapped,savedBounds);
            }
            if (!constrained && (observed ?? readCursor())!=mapped && !placeCursor(mapped))
            {
                if (Failed!=null) Failed("Windows 未能更新游戏指针，操作已结束。",false);
                return false;
            }
            if (sampledNative!=mapped) previousProjection=sampledNative;
            sampledNative=cameraNative=mapped;
            projectionDirty=false;
            return true;
        }

        internal void HandleSample(int flags,int buttons,int dx,int dy)
        {
            bool absolute=(flags & 1)!=0;
            if (Active && foregroundDesktop.Open && foreground()!=prior) { Cancel("已切换窗口"); return; }
            if (!Active || finishingClick || releaseSample.HasValue || (!absolute && dx==0 && dy==0)) return;
            long now=Stopwatch.GetTimestamp();
            if (oldestReport==0) oldestReport=now;
            Point native=readCursor();
            if (absolute) absoluteReports++; else relativeReports++;
            bool wasGrab=grabMode;
            if (!ownsPoint || readClip()!=ownedBounds) ObserveCamera(native,dx,dy,!absolute);
            if (!grabMode && !wasGrab)
            {
                if (absolute)
                {
                    ClearRelative();
                    projectionDirty=true;
                    Point desktop=AbsolutePosition((flags & 2)!=0 ? virtualDesktop : primaryDesktop,dx,dy);
                    if (!picture.Contains(desktop) && (desktop==sampledNative || desktop==previousProjection))
                        return; // Some absolute devices echo the programmatic warp itself.
                    logical=new Point(desktop.X-picture.Left,desktop.Y-picture.Top);
                    // The desktop position is the device input. The system pointer may already be over the game.
                    if (!Inside(logical) && !DraggingGame) { LeavePicture(native); return; }
                }
                else if (foregroundDesktop.Open)
                {
                    // The real hotspot is continuously warped into the game. Its
                    // readback is not a desktop delta. Integrate each device packet once.
                    logical.Offset(dx,dy);
                    projectionDirty=true;
                    if (!Inside(logical) && !DraggingGame) { LeavePicture(native); return; }
                }
                else
                {
                    rawX+=dx; rawY+=dy;
                    nativeAtReport=native;
                    relativePending=true;
                    Point next=RelativePoint(false);
                    if (native.X<=game.Left && dx<0 && next.X<=0) next.X=-1;
                    if (native.X>=game.Right-1 && dx>0 && next.X>=picture.Width-1) next.X=picture.Width;
                    if (native.Y<=game.Top && dy<0 && next.Y<=0) next.Y=-1;
                    if (native.Y>=game.Bottom-1 && dy>0 && next.Y>=picture.Height-1) next.Y=picture.Height;
                    if (!Inside(next)) { logical=next; ClearRelative(); LeavePicture(native); return; }
                }
            }
            if (foregroundDesktop.Open && !grabMode)
            {
                // A burst of device reports shares one pending UI frame. Button dispatch
                // retains its own snapshots independently of this visual update.
                if (!cursorFramePending)
                {
                    cursorFramePending=Native.PostMessage(Handle,CursorFrameMessage,IntPtr.Zero,new IntPtr(generation));
                    if (!cursorFramePending) FlushFrame(native);
                }
            }
            else if (now-lastDraw>=Stopwatch.Frequency/144) FlushFrame(native);
        }

        private bool Inside(Point p) { return p.X>=0 && p.Y>=0 && p.X<picture.Width && p.Y<picture.Height; }

        private void LeavePicture(Point native)
        {
            if (InputTrace.Enabled) InputTrace.Write("menu exit local="+logical+" native="+native+" frame="+picture);
            if (Suspended!=null) Suspended();
        }

        private void ObserveCamera(Point native,int dx,int dy,bool relativePacket)
        {
            bool centered = NearGameCenter(native);
            int tick = Environment.TickCount;
            if (grabMode)
            {
                // A camera turn has no desktop hotspot and cannot cross the preview's edge.
                if (centered || native==cameraNative && !awayFromCenter) awayFromCenter=false;
                else if (!awayFromCenter) { awayFromCenter=true; awaySince=tick; }
                else if (native!=cameraNative && unchecked(tick-awaySince)>=160 && !Confined())
                {
                    grabMode=false;
                    projectionDirty=true;
                    sampledNative=native;
                    previousProjection=null;
                    logical=new Point(ScalePixel(native.X-game.Left,picture.Width,game.Width),
                        ScalePixel(native.Y-game.Top,picture.Height,game.Height));
                    settled=awayFromCenter=false;
                    centerReturns=0;
                    arrow.Display(LogicalScreen(),target);
                    if (InputTrace.Enabled) InputTrace.Write("camera released native="+native+" local="+logical);
                }
                cameraNative=native;
                return;
            }

            int mx=native.X-cameraNative.X, my=native.Y-cameraNative.Y;
            // Some games recenter and apply the next small mouse packet before our sampler runs.
            bool nearCenter = Math.Abs(native.X-game.Left-game.Width/2)<=24 && Math.Abs(native.Y-game.Top-game.Height/2)<=24;
            bool jumped = Math.Abs(mx)>Math.Max(64,Math.Abs((long)dx)*8) ||
                Math.Abs(my)>Math.Max(64,Math.Abs((long)dy)*8);
            if (relativePacket && native!=previousProjection && nearCenter && jumped && Distance(native,LogicalScreen())>=Distance(native,cameraNative)/3) LockToCenter("recenter jump");
            else if (relativePacket && centered)
            {
                if (!NearGameCenter(cameraNative))
                {
                    centerReturns = unchecked(tick-lastCenterReturn)<=150 ? centerReturns+1 : 1;
                    lastCenterReturn=tick;
                    if (centerReturns>=3) LockToCenter("recenter");
                }
                if (relativePacket && (dx!=0 || dy!=0) && mx==0 && my==0)
                {
                    if (!settled) { settled=true; stillSince=tick; }
                    else if (unchecked(tick-stillSince)>35) LockToCenter("pinned");
                }
            }
            if (!centered || mx!=0 || my!=0) settled=false;
            cameraNative=native;
        }

        private static int ScalePixel(int coordinate,int destination,int source)
        {
            return Math.Max(0,Math.Min(destination-1,(int)Math.Round(coordinate*(double)destination/source)));
        }

        internal void Flush()
        {
            FlushFrame(null);
            if (Active && foregroundDesktop.ActivationRequested && !foregroundDesktop.RefreshDuringInput()) Cancel("桌面显示层已失效");
        }

        private void FlushFrame(Point? observed)
        {
            if (!Active) return;
            if (foreground()!=prior) { Cancel("已切换窗口"); return; }
            if (finishingClick)
            {
                if (unchecked(Environment.TickCount-foregroundReleaseTime)>=110) Cancel("前台点击结束");
                return;
            }
            if (releaseSample.HasValue) return;
            if (!grabMode && Confined()) LockToCenter("clip");
            // A paint tick is an output boundary. Never integrate GetCursorPos into the PiP without a report.
            if (!grabMode && relativePending)
            {
                logical=RelativePoint(true);
                projectionDirty=true;
                ClearRelative();
                if (!Inside(logical)) { LeavePicture(nativeAtReport); return; }
            }
            if (oldestReport!=0)
            {
                long wait=Stopwatch.GetTimestamp()-oldestReport;
                maxWait=Math.Max(maxWait,wait);
                if (wait>Stopwatch.Frequency/60) lateFrames++;
                oldestReport=0;
                lastDraw=Stopwatch.GetTimestamp();
            }
            if (!grabMode)
            {
                if (!painted || rendered!=logical || renderedGrab) arrow.MoveTo(LogicalScreen());
                if (projectionDirty && !foregroundPressQueued && !Project(logical,observed)) return;
            }
            if (!painted || rendered!=logical || renderedGrab!=grabMode)
            {
                cursorFrames++;
                painted=true;
                renderedGrab=grabMode;
                rendered=logical;
                if (Moved!=null) Moved(logical);
            }
        }

        private void ReadMouse(IntPtr input)
        {
            uint bytes = 128, header = (uint)(8+IntPtr.Size*2);
            uint read = GetRawInputData(input,0x10000003,packet,ref bytes,header);
            if (read == UInt32.MaxValue || read < header+24 || Marshal.ReadInt32(packet) != 0) return;
            IntPtr mouse = IntPtr.Add(packet,(int)header);
            int flags=Marshal.ReadInt16(mouse);
            int buttons=Marshal.ReadInt16(mouse,4);
            int x=Marshal.ReadInt32(mouse,12), y=Marshal.ReadInt32(mouse,16);
            if (Marshal.ReadInt32(mouse,20)==ForegroundDesktop.InputTag) return;
            if (Active) HandleSample(flags,buttons,x,y);
            else ObserveReturnMotion(flags,buttons,x,y,GetMessageTime());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            if (m.Msg == CursorFrameMessage)
            {
                if (cursorFramePending && m.LParam.ToInt32()==generation)
                {
                    cursorFramePending=false;
                    FlushFrame(null);
                }
                return;
            }
            if (m.Msg == ButtonMessage)
            {
                int button = m.WParam.ToInt32();
                if (Armed && (m.LParam.ToInt32()==generation || (button==0 && outsideClick))) DispatchButton(button);
                return;
            }
            if (Armed && m.Msg == 0x312 && (m.WParam.ToInt32()==1 && escape || m.WParam.ToInt32()==2 && fallbackKey && keyboardHook==IntPtr.Zero)) { Cancel("快捷键已退出游戏操作"); return; }
            if (m.Msg==0xff && (Active || returningCursor) &&
                unchecked(GetMessageTime()-(Active ? projectionEpoch : returnStarted))>=0) ReadMouse(m.LParam);
            base.WndProc(ref m);
        }

        private void UnregisterMouse()
        {
            if (!registered) return;
            var raw = new Device { Page = 1, Usage = 2, Flags = 1 };
            registered = !RegisterRawInputDevices(ref raw,1,(uint)Marshal.SizeOf(typeof(Device)));
            InputTrace.Write("raw input unregistered="+!registered);
        }

        private void EndCursorReturn(string reason)
        {
            if (!returningCursor) return;
            foregroundDesktop.FinishTaskbarReturn(reason=="settled");
            ReleaseOwnedPoint();desktopGuard=false;
            returningCursor=false;
            frameTick.Stop();
            UnregisterMouse();
            if (InputTrace.Enabled) InputTrace.Write("cursor return ended="+reason+" corrections="+returnCorrections+" desktop="+desktopAnchor+" native="+readCursor());
        }

        // The raw device stream corroborates fast desktop travel during the short return.
        // No buttons are consumed and it never drives the game after projection stops.
        internal void ObserveReturnMotion(int flags,int buttons,int dx,int dy,int? messageTime=null)
        {
            if (!returningCursor) return;
            if ((buttons & 0x155)!=0) { EndCursorReturn("desktop button"); return; }
            if (desktopGuard && foreground()==prior && unchecked(Environment.TickCount-returnStarted)<HandoffMilliseconds)
            {
                if (messageTime.HasValue && unchecked(messageTime.Value-returnStarted)<0) return;
                Point next=(flags&1)!=0 ? AbsolutePosition((flags&2)!=0 ? virtualDesktop : primaryDesktop,dx,dy) :
                    new Point(desktopAnchor.X+dx,desktopAnchor.Y+dy);
                next=Limit(next,savedBounds);
                if (MoveOwnedPoint(next,savedBounds))
                {
                    desktopAnchor=next;
                    if (Paused && requireEntryMotion && picture.Contains(next) && (dx!=0 || dy!=0))
                    {
                        entryMotionSeen=true;
                        if (DesktopEntered!=null) DesktopEntered();
                    }
                    return;
                }
                ReleaseOwnedPoint();desktopGuard=false;
            }
            if ((flags&1)!=0)
                returnAbsolute=AbsolutePosition((flags&2)!=0 ? virtualDesktop : primaryDesktop,dx,dy);
            else { returnDx+=dx; returnDy+=dy; }
            CheckCursorReturn((flags&1)==0 && (dx!=0 || dy!=0),messageTime);
            if (returningCursor && Paused && requireEntryMotion && entryMotionSeen && DesktopEntered!=null) DesktopEntered();
        }

        private static double SegmentDistance(Point p,Point from,Point to)
        {
            double x=(double)to.X-from.X, y=(double)to.Y-from.Y;
            double length=x*x+y*y;
            if (length==0) return Distance(p,from);
            double t=Math.Max(0,Math.Min(1,((p.X-from.X)*x+(p.Y-from.Y)*y)/length));
            return Math.Max(Math.Abs(p.X-from.X-t*x),Math.Abs(p.Y-from.Y-t*y));
        }

        private static bool MatchesRemoteAxis(int pixels,long counts,int coordinate,int start,int end)
        {
            if (!Consistent(pixels,counts)) return false;
            // Hitting a desktop edge can discard outward motion on that axis.
            if ((coordinate==start && counts<0) || (coordinate==end-1 && counts>0)) return true;
            if (pixels==0) return Math.Abs(counts)<=2;
            return Math.Abs(counts)<=8*(Math.Abs((long)pixels)+2);
        }

        internal void CheckCursorReturn() { CheckCursorReturn(false); }

        private void CheckCursorReturn(bool relativeReport,int? messageTime=null)
        {
            if (!returningCursor) return;
            if (outsideClick || foreground()!=prior || unchecked(Environment.TickCount-returnStarted)>350)
            {
                EndCursorReturn(outsideClick ? "desktop click" : foreground()!=prior ? "foreground changed" : "settled");
                return;
            }
            if (desktopGuard)
            {
                if (unchecked(Environment.TickCount-returnStarted)<HandoffMilliseconds && readClip()==ownedBounds) return;
                ReleaseOwnedPoint();desktopGuard=false;
            }
            Point p=readCursor();
            if (p==desktopAnchor) return;
            long jump=Distance(p,desktopAnchor);
            // With more physical motion the returned position can land anywhere between
            // the last device sample and the clipped full-size game edge, or at a prior frame.
            double error=Math.Min(Distance(p,returnNative),Distance(p,returnMapped));
            if (requireEntryMotion && Distance(returnNative,returnMapped)<Distance(desktopAnchor,returnMapped)/2)
                error=SegmentDistance(p,returnNative,returnMapped);
            error=Math.Min(error,Distance(p,returnProjection));
            if (returnPrevious.HasValue) error=Math.Min(error,Distance(p,returnPrevious.Value));
            bool knownWarp=jump>12 && error<=Math.Min(256,jump/4);
            bool hardwareMove=returnAbsolute==p || (Consistent(p.X-desktopAnchor.X,returnDx) &&
                Consistent(p.Y-desktopAnchor.Y,returnDy));
            // A batch of queued motion can keep reporting the remote pointer after a warp.
            // Extend only an established remote sequence, never the first-match radius.
            long now=Stopwatch.GetTimestamp();
            bool recentRemote=!knownWarp && !hardwareMove && requireEntryMotion && Paused &&
                !picture.Contains(p) && consecutiveProjectionReturns>0 && now-lastProjectionReturnTime<=ReturnBurstTicks;
            long step=Distance(p,lastProjectionReturn);
            bool followingBurst=recentRemote && jump>1024 && consecutiveProjectionReturns>=2 && step<=Math.Min(256,jump/8);

            // On the axis of the apparent desktop jump, the measured device motion can
            // actually point the other way. Check both components against the last remote
            // sample; distance or a missing desktop match alone cannot authorize this warp.
            int sx=p.X-lastProjectionReturn.X, sy=p.Y-lastProjectionReturn.Y;
            int ax=p.X-desktopAnchor.X, ay=p.Y-desktopAnchor.Y;
            bool xDominant=Math.Abs(ax)>=Math.Abs(ay);
            int remoteAxis=xDominant ? sx : sy, desktopAxis=xDominant ? ax : ay;
            bool opposed=recentRemote && jump>256 && step*2<jump && Math.Abs(remoteAxis)>12 &&
                Math.Sign(remoteAxis)!=Math.Sign(desktopAxis);
            if ((followingBurst || opposed) && !relativeReport && !returnAbsolute.HasValue)
                return; // A position poll can precede the corresponding device report.
            bool remoteMotion=opposed && relativeReport &&
                MatchesRemoteAxis(sx,returnDx,p.X,virtualDesktop.Left,virtualDesktop.Right) &&
                MatchesRemoteAxis(sy,returnDy,p.Y,virtualDesktop.Top,virtualDesktop.Bottom);
            bool correctFollowup=(followingBurst && relativeReport) || remoteMotion;
            if (requireEntryMotion && Paused && picture.Contains(p) && !entryMotionSeen && !knownWarp && !hardwareMove)
                return; // WM_MOUSEMOVE can precede WM_INPUT. Retain the outside anchor until the report arrives.
            if ((knownWarp && !hardwareMove) || correctFollowup)
            {
                bool restored=placeCursor(desktopAnchor);
                if (restored)
                {
                    returnCorrections++;
                    if (knownWarp)
                    {
                        consecutiveProjectionReturns=now-lastProjectionReturnTime<=ReturnBurstTicks ? consecutiveProjectionReturns+1 : 1;
                        lastProjectionReturn=p;
                        lastProjectionReturnTime=now;
                    }
                }
                if (InputTrace.Enabled) InputTrace.Write("cursor return corrected="+restored+" ageMs="+unchecked(Environment.TickCount-returnStarted)+
                    " from="+p+" desktop="+desktopAnchor+" followup="+correctFollowup+" remoteMotion="+remoteMotion+" raw=("+returnDx+","+returnDy+")");
            }
            else
            {
                if (jump>256 && InputTrace.Enabled) InputTrace.Write("cursor return desktop jump="+jump+" distanceToProjection="+(int)error+
                    " deviceMatch="+hardwareMove+" from="+desktopAnchor+" to="+p+" relativeReport="+relativeReport+
                    " raw=("+returnDx+","+returnDy+") lastRemote="+(consecutiveProjectionReturns>0 ? lastProjectionReturn.ToString() : "none")+
                    " packetAgeMs="+(messageTime.HasValue ? unchecked(Environment.TickCount-messageTime.Value).ToString() : "none"));
                consecutiveProjectionReturns=0;
                desktopAnchor=p;
                if (requireEntryMotion && Paused) entryMotionSeen=picture.Contains(p) && hardwareMove;
            }
            returnDx=returnDy=0;
            returnAbsolute=null;
        }

        internal void Suspend(bool restorePointer,bool keepDesktopForResume=false)
        {
            StopKeyboard();
            cursorFramePending=finishingClick=foregroundPressQueued=false;
            bool wasActive=Active;
            Active=false;
            frameTick.Stop();
            bool foregroundSession=foregroundDesktop.Open;
            Point desktop=Limit(LogicalScreen(),virtualDesktop);
            bool arrowPresented=false;
            if (foregroundSession)
            {
                if (restorePointer && cursorHidden && !grabMode) arrow.MoveTo(desktop);
                ReleaseOwnedPoint();
                prior=foregroundDesktop.Previous;
                arrowPresented=foregroundDesktop.End(keepDesktopForResume) && cursorHidden && !grabMode;
                InputTrace.Write("前台输入已结束 · 原前台恢复="+(foreground()==prior));
            }
            releaseSample=null;
            ClearRelative();
            Paused = Armed;
            generation++;
            frameTick.Stop();
            if (wasActive && foreground()==prior && foreground()!=target)
            {
                Rectangle? now = readClip();
                if (writeClip!=null && previousClip.HasValue && now.HasValue && now!=previousClip &&
                    (!foregroundSession || grabMode))
                    writeClip(previousClip.Value);
                if (restorePointer)
                {
                    returnNative=readCursor();
                    returnProjection=sampledNative;
                    returnPrevious=previousProjection;
                    Point edge=new Point(Math.Max(0,Math.Min(picture.Width-1,logical.X)),Math.Max(0,Math.Min(picture.Height-1,logical.Y)));
                    MappedPointer.Map(new Rectangle(Point.Empty,picture.Size),game.Size,edge,out returnMapped);
                    returnMapped.Offset(game.Location);
                    desktopAnchor=desktop;
                    returnStarted=Environment.TickCount;
                    returnDx=returnDy=returnCorrections=consecutiveProjectionReturns=0;
                    returnAbsolute=null;
                    requireEntryMotion=!Inside(logical);
                    entryMotionSeen=false;
                    returningCursor=true;
                    if (foregroundSession && !grabMode && !arrowPresented)
                    {
                        arrow.MoveTo(desktop);
                        DwmFlush(); // Commit the visible arrow before positioning and revealing the hardware cursor.
                    }
                    desktopGuard=foregroundSession && previousClip.HasValue && MoveOwnedPoint(desktop,previousClip.Value);
                    bool placed=desktopGuard || placeCursor(desktop);
                    if (InputTrace.Enabled) InputTrace.Write("cursor return begin placed="+placed+" guarded="+desktopGuard+" native="+returnNative+" mapped="+returnMapped+" desktop="+desktop);
                    frameTick.Start();
                }
            }
            if (!returningCursor) UnregisterMouse();
            // Reveal the hardware cursor only after its desktop hotspot has been restored.
            if (cursorHidden && showCursor(true)) cursorHidden = false;
            arrow.Conceal();
            if (wasActive && InputTrace.Enabled) InputTrace.Write("suspend grab="+grabMode+" local="+logical+" native="+readCursor()+" hidden="+cursorHidden+" clip="+readClip()+" relativeReports="+relativeReports+" absoluteReports="+absoluteReports+" fallbackFrames="+fallbackFrames+" cursorFrames="+cursorFrames+" lateFrames="+lateFrames+" maxInputWaitMs="+(maxWait*1000/Stopwatch.Frequency));
            previousClip = null;
        }

        internal void Stop()
        {
            if (Active) Suspend(true);
            else EndCursorReturn("stopped");
            foregroundDesktop.Dispose();
            if (!returningCursor) { frameTick.Stop(); UnregisterMouse(); }
            if (cursorHidden && showCursor(true)) cursorHidden=false;
            releaseSample = null;
            AwaitOpeningRelease = false;
            if (hook != IntPtr.Zero) { bool removed=UnhookWindowsHookEx(hook); hook=IntPtr.Zero; InputTrace.Write("mouse hook removed="+removed); }
            if (escape) { escape=!UnregisterHotKey(Handle,1); InputTrace.Write("Esc unregistered="+!escape); }
            if (fallbackKey) { fallbackKey=!UnregisterHotKey(Handle,2); InputTrace.Write("backup exit key unregistered="+!fallbackKey); }
            Paused = outsideClick = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                Stop();
                EndCursorReturn("disposed");
                ReleaseOwnedPoint();
                TrackCursor(IntPtr.Zero);
                if (magInitialized) { MagUninitialize(); magInitialized = false; }
                frameTick.Dispose(); arrow.Dispose(); Marshal.FreeHGlobal(packet);
            }
            base.Dispose(disposing);
        }
        private sealed class CursorArrow : Form
        {
            internal CursorArrow() { FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; }
            protected override CreateParams CreateParams
            {
                get { var p = base.CreateParams; p.ExStyle |= 0x80020 | Native.NoActivateStyle | Native.ToolWindowStyle; return p; }
            }
            private CursorShape shape;
            private IntPtr shapeHandle;
            private bool sampled,dirty;

            private bool SelectShape(IntPtr handle,string origin)
            {
                if (handle==IntPtr.Zero) return false;
                if (shape!=null && shapeHandle==handle) return true;
                var replacement=CursorShape.Capture(handle);
                if (replacement==null) return false;
                if (shape!=null) shape.Dispose();
                shape=replacement; shapeHandle=handle; dirty=true;
                if (InputTrace.Enabled) InputTrace.Write("cursor="+origin+" size="+shape.Image.Size+" hotspot="+shape.Hotspot);
                return true;
            }

            internal bool ObserveGame(IntPtr game,bool gameEvent)
            {
                IntPtr handle=CursorShape.VisibleGameCursor(game,gameEvent);
                if (!SelectShape(handle,gameEvent ? "game cursor event" : "game foreground")) return false;
                sampled=true;
                return dirty;
            }

            internal void Display(Point tip,IntPtr game)
            {
                if (!sampled && !SelectShape(CursorShape.ClassCursor(game),"window class") &&
                    !SelectShape(CursorShape.LoadCursorW(IntPtr.Zero,new IntPtr(32512)),"Windows arrow"))
                    throw new System.ComponentModel.Win32Exception();
                Point origin=new Point(tip.X-shape.Hotspot.X,tip.Y-shape.Hotspot.Y);
                if (dirty) { Native.PaintLayer(Handle,shape.Image,origin,255); dirty=false; }
                Native.SetWindowPos(Handle,Native.Topmost,origin.X,origin.Y,shape.Image.Width,shape.Image.Height,Native.NoActivate | Native.Show);
            }

            internal void MoveTo(Point tip)
            {
                if (shape!=null)
                    Native.SetWindowPos(Handle,IntPtr.Zero,tip.X-shape.Hotspot.X,tip.Y-shape.Hotspot.Y,0,0,Native.NoActivate | 5);
            }

            internal void Reset()
            {
                if (shape!=null) { shape.Dispose(); shape=null; }
                sampled=false; dirty=false; shapeHandle=IntPtr.Zero;
            }

            protected override void Dispose(bool disposing) { if (disposing) Reset(); base.Dispose(disposing); }
            internal void Conceal() { if (IsHandleCreated && Native.IsWindowVisible(Handle)) Native.SetWindowPos(Handle,IntPtr.Zero,0,0,0,0,Native.NoActivate | Native.Hide | 7); }
        }
    }
}
