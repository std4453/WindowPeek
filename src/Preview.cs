using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class Preview : Form
    {
        [Flags] private enum Edge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }
        private IntPtr thumbnail, source;
        private HoverBar bar;
        private MappedPointer pointer;
        private GamePointerSurface gameInput;
        private string sizeKey;
        private int savedWidth;
        private bool sizeChanged;
        private readonly ToolTip tips = new ToolTip { ShowAlways = true, InitialDelay = 450 };
        private Rectangle frame, content, dragStart;
        private Size lastSourceSize;
        private bool targetHigher, gameMode, foregroundMode, inputBound;
        internal bool ForegroundInteraction { get { return gameInput!=null && gameInput.ForegroundInteraction; } }
        private Point pressScreen;
        private bool displayed, customFrame, armed, dragging, pendingClick, pressed;
        private Edge dragEdge;
        private PipAction pressedAction, hot;
        internal event Action StopRequested, ReturnRequested;
        internal event Action<string,bool> InputProblem;
        internal bool TargetHigher { get { return targetHigher; } }
        internal const string ElevationHint = "目标窗口权限较高，可以继续预览。要在小窗中操作，请从托盘选择「以管理员身份重新启动」。";
        private void ReportProblem(string reason,bool permissionDenied=false)
        {
            InputTrace.Write(reason);
            if (InputProblem!=null) InputProblem(reason,permissionDenied);
        }
        internal Preview() : this(null) { }

        internal Preview(GamePointerSurface input)
        {
            gameInput = input;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Text = "WindowPeek 画中画";
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var config = base.CreateParams;
                config.Style |= 0x00040000 | 0x00C00000; // WS_THICKFRAME | WS_CAPTION for DWM shadow and rounding
                config.ExStyle |= Native.NoActivateStyle | Native.ToolWindowStyle;
                return config;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; // DWMWCP_ROUND on Windows 11
            Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
            var margins = new Native.Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
            Native.DwmExtendFrameIntoClientArea(Handle, ref margins);
        }

        protected override void WndProc(ref Message message)
        {
            // Keep the DWM frame, but use its whole client area for content.
            if (message.Msg == 0x83) { message.Result = IntPtr.Zero; return; } // WM_NCCALCSIZE
            if (message.Msg == 0x84) { message.Result = new IntPtr(1); return; } // HTCLIENT
            if (message.Msg == 0x21) { message.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            // WinForms' normal mouse-down processing can call Focus() even on a no-activate host.
            if (message.Msg == 0x201 || message.Msg == 0x202 || message.Msg == 0x204 || message.Msg == 0x205)
            {
                int packed = unchecked((int)message.LParam.ToInt64());
                var button = message.Msg == 0x201 || message.Msg == 0x202 ? MouseButtons.Left : MouseButtons.Right;
                var args = new MouseEventArgs(button, 1, (short)packed, (short)(packed >> 16), 0);
                if (message.Msg == 0x201 || message.Msg == 0x204) OnMouseDown(args);
                else OnMouseUp(args);
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }

        private int Dpi { get { return Math.Max(96, (int)Native.GetDpiForWindow(Handle)); } }
        private int Px(int dip) { return HoverBar.Px(dip, Dpi); }

        internal void Attach(IntPtr hwnd, string processName = null, InputMode? sessionMode = null)
        {
            Detach();
            InputMode mode = sessionMode ?? GameCompatibility.ReadMode(processName);
            foregroundMode = mode==InputMode.ForegroundGame;
            gameMode = mode!=InputMode.Standard;
            // Set uniform opacity before the first preview frame. On entry only hit testing changes.
            if (foregroundMode && (!Native.SetExtendedStyleFlag(Handle,Native.LayeredStyle,true) ||
                !Native.SetLayeredWindowAttributes(Handle,0,255,2)))
                throw new COMException("无法准备画中画窗口。");
            CheckDwm(Native.DwmRegisterThumbnail(Handle, hwnd, out thumbnail));
            source = hwnd;
            sizeKey = processName;
            savedWidth = PreviewSizes.Read(sizeKey);
            uint selfPid, sourcePid;
            Native.GetWindowThreadProcessId(Handle, out selfPid);
            Native.GetWindowThreadProcessId(hwnd, out sourcePid);
            int selfLevel = IntegrityLevel.Read(selfPid);
            targetHigher = selfLevel >= 0 && IntegrityLevel.Read(sourcePid) > selfLevel;
            pointer = new MappedPointer(hwnd, gameMode && !foregroundMode);
            pointer.Rejected += delegate(string reason,bool denied) { CancelInteraction(); ReportProblem(reason,denied); };
            if (!inputBound)
            {
                if (gameInput == null) gameInput = new GamePointerSurface();
                inputBound = true;
                gameInput.OpeningReleased += delegate(Point screen) { FinishOpening(PointToClient(screen)); };
                gameInput.Moved += MoveInGame;
                gameInput.Suspended += PauseInteraction;
                gameInput.DesktopEntered += ResumeProjection;
                gameInput.Down += delegate(Point p)
                {
                    if (armed && !pendingClick)
                    {
                        if (foregroundMode) pendingClick = gameInput.ForegroundButton(p,true);
                        else pendingClick = pointer.Press(content,p);
                    }
                };
                gameInput.Up += delegate(Point p) { if (pendingClick) CompleteClick(p); };
                gameInput.Failed += delegate(string reason,bool denied) { CancelInteraction(); ReportProblem(reason,denied); };
                gameInput.Cancelled += delegate(string reason) { CancelInteraction(); InputTrace.Write(reason); };
            }
            if (gameMode) gameInput.TrackCursor(hwnd);
            if (bar == null)
            {
                bar = new HoverBar(Handle);
                bar.PointerLeft += delegate
                {
                    if (displayed && !dragging && !Projecting) RefreshBar(PointToClient(MousePosition));
                };
            }
        }

        private static void CheckDwm(int result)
        {
            if (result < 0) throw new COMException("DWM thumbnail operation failed.", result);
        }

        internal static Rectangle Fit(Rectangle area, int width, int height)
        {
            int margin = Math.Min(20, Math.Min(area.Width, area.Height) / 20);
            double scale = Math.Min(1.0, Math.Min(area.Width * 0.30 / width, area.Height * 0.35 / height));
            int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
            return new Rectangle(area.Right - margin - w, area.Bottom - margin - h, w, h);
        }

        private Size ProportionalSize(double width, Size image, Size limit)
        {
            double aspect = (double)image.Width / image.Height;
            double min = Math.Max(Px(156), Px(90) * aspect);
            double max = Math.Min(limit.Width, limit.Height * aspect);
            width = Math.Min(max, Math.Max(min, width));
            return new Size(Math.Max(1, (int)Math.Round(width)), Math.Max(1, (int)Math.Round(width / aspect)));
        }

        private Rectangle DragBounds(Point delta, Size image)
        {
            if (dragEdge == Edge.None)
                return new Rectangle(dragStart.X + delta.X, dragStart.Y + delta.Y, dragStart.Width, dragStart.Height);
            bool left = (dragEdge & Edge.Left) != 0, top = (dragEdge & Edge.Top) != 0;
            bool horizontal = (dragEdge & (Edge.Left | Edge.Right)) != 0;
            bool vertical = (dragEdge & (Edge.Top | Edge.Bottom)) != 0;
            double ratio = (double)image.Height / image.Width;
            int dx = left ? -delta.X : delta.X, dy = top ? -delta.Y : delta.Y;
            // Project a corner drag onto the picture diagonal and keep the opposite corner fixed.
            double change = !horizontal ? dy / ratio : !vertical ? dx : (dx + dy * ratio) / (1 + ratio * ratio);
            Size size = ProportionalSize(dragStart.Width + change, image, Screen.FromRectangle(dragStart).WorkingArea.Size);
            int x = !horizontal ? dragStart.X + (dragStart.Width - size.Width) / 2 : left ? dragStart.Right - size.Width : dragStart.Left;
            int y = !vertical ? dragStart.Y + (dragStart.Height - size.Height) / 2 : top ? dragStart.Bottom - size.Height : dragStart.Top;
            return new Rectangle(x, y, size.Width, size.Height);
        }

        internal void Present(Rectangle workArea)
        {
            Native.Rect client;
            if (!Native.GetClientRect(source, out client) || client.Right <= 0 || client.Bottom <= 0) { Conceal(); return; }
            var sourceSize = new Size(client.Right, client.Bottom);
            Rectangle bounds = frame;
            if (!customFrame || !Screen.FromRectangle(bounds).Bounds.IntersectsWith(bounds))
            {
                bounds = Fit(workArea, sourceSize.Width, sourceSize.Height);
                Size size = ProportionalSize(savedWidth > 0 ? Px(savedWidth) : bounds.Width, sourceSize, workArea.Size);
                bounds = new Rectangle(bounds.Right - size.Width, bounds.Bottom - size.Height, size.Width, size.Height);
            }
            else if (lastSourceSize != sourceSize)
            {
                bounds.Size = ProportionalSize(bounds.Width, sourceSize, Screen.FromRectangle(bounds).WorkingArea.Size);
            }
            Apply(bounds, sourceSize);
        }

        private void Apply(Rectangle bounds, Size sourceSize)
        {
            lastSourceSize = sourceSize;
            Rectangle dest = new Rectangle(Point.Empty, bounds.Size);
            bool changed = !displayed || frame != bounds;
            if (!displayed || content != dest)
            {
                var props = new Native.ThumbnailProperties { Flags = 0x1D, Opacity = 255, Visible = 1, ClientAreaOnly = 1 };
                props.Destination = new Native.Rect { Left = dest.Left, Top = dest.Top, Right = dest.Right, Bottom = dest.Bottom };
                CheckDwm(Native.DwmUpdateThumbnailProperties(thumbnail, ref props));
                content = dest;
            }
            if (changed)
            {
                uint flags = Native.NoActivate | (displayed ? 0x0204u : Native.Show); // Preserve owner and Z order while moving.
                if (!Native.SetWindowPos(Handle, Native.Topmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, flags))
                    throw new Win32Exception();
                frame = bounds;
                displayed = true;
                if (dragging) bar.Display(frame, Dpi, PipAction.None);
                else RefreshBar(PointToClient(MousePosition));
            }
        }

        private Edge EdgeAt(Point p)
        {
            int grip = Px(6);
            Edge edge = Edge.None;
            if (p.X < grip) edge |= Edge.Left;
            else if (p.X >= frame.Width - grip) edge |= Edge.Right;
            if (p.Y < grip) edge |= Edge.Top;
            else if (p.Y >= frame.Height - grip) edge |= Edge.Bottom;
            return edge;
        }

        private bool Projecting { get { return gameInput != null && gameInput.Active; } }

        private void CommitSize()
        {
            if (!sizeChanged) return;
            sizeChanged = false;
            savedWidth = (int)Math.Round(frame.Width * 96.0 / Dpi);
            if (!PreviewSizes.Save(sizeKey, savedWidth) && !String.IsNullOrEmpty(sizeKey))
                InputTrace.Write("当前画中画尺寸已调整，但未能保存。");
        }

        private void MoveInGame(Point p)
        {
            if (!armed || pointer == null || !content.Contains(p)) return;
            if (!foregroundMode && !pendingClick && !pointer.Move(content,p)) return;
            if (!reportedHint || lastGrab != gameInput.GrabMode)
            {
                reportedHint = true;
                lastGrab = gameInput.GrabMode;
                InputTrace.Write((lastGrab ? "3D 视角 · " : "游戏操作 · 移出暂停，") + gameInput.ExitKey + " 退出");
            }
        }

        private bool paused, endingProjection, reportedHint, lastGrab;

        private void ResumeProjection()
        {
            Point point;
            if (displayed && armed && paused && !endingProjection && gameMode && Control.MouseButtons==MouseButtons.None &&
                gameInput.TryResumeAt(frame,out point) && content.Contains(point)) BeginProjection(point);
        }

        private void PauseInteraction()
        {
            if (!armed || paused) return;
            paused = true;
            if (pendingClick)
            {
                CancelInteraction();
                InputTrace.Write("已离开画中画，按键已释放。");
                return;
            }
            endingProjection=true;
            try
            {
                if (Projecting) gameInput.Suspend(true,foregroundMode);
                else gameInput.StopKeyboard();
                pointer.Leave();
                pointer.End();
                gameInput.CheckCursorReturn();
            }
            finally { endingProjection=false; }
            InputTrace.Write("已暂停 · 移回继续，在外面点击退出");
            if (gameInput.MovedBackInside) ResumeProjection();
        }


        internal void TraceForeground(string phase)
        {
            if (pointer!=null) pointer.TraceForeground(phase);
        }

        internal void RestoreForegroundInput()
        {
            if (!foregroundMode && pointer != null) pointer.RestoreForegroundInput();
        }

        private void CompleteClick(Point endpoint)
        {
            if (foregroundMode)
            {
                if (gameInput.ForegroundButton(endpoint,false)) gameInput.FinishAfterButtonUp();
                return;
            }
            pendingClick = armed = false;
            gameInput.StopKeyboard();
            bool accepted = pointer.Release(content,endpoint);
            if (gameInput != null && gameInput.Armed) gameInput.Stop();
            pointer.Leave();
            pointer.End();
            gameInput.CheckCursorReturn();
            if (accepted) InputTrace.Write(String.Format("点击消息已发送至 ({0}, {1})。", pointer.SourcePoint.X, pointer.SourcePoint.Y));
        }

        private void RefreshBar(Point point)
        {
            if (!displayed || bar == null || Projecting) return;
            if (!new Rectangle(Point.Empty, frame.Size).Contains(point))
            {
                if (armed) PauseInteraction();
                else ClearHover();
                return;
            }
            if (armed)
            {
                hot = PipAction.None;
                tips.SetToolTip(this,null);
                bar.FadeOut();
                Cursor = Cursors.Arrow;
                return;
            }
            var next = HoverBar.Hit(frame.Width, Dpi, point);
            if (next != hot)
            {
                hot = next;
                string tip = hot == PipAction.ClickOnce ? "在小窗里点击一次" :
                    hot == PipAction.Return ? "返回目标窗口" : hot == PipAction.Close ? "停止追踪并选择窗口" : null;
                tips.SetToolTip(this, tip);
            }
            bar.Display(frame, Dpi, hot);
            Edge edge = EdgeAt(point);
            if (hot != PipAction.None) Cursor = Cursors.Hand;
            else if (edge == (Edge.Left | Edge.Top) || edge == (Edge.Right | Edge.Bottom)) Cursor = Cursors.SizeNWSE;
            else if (edge == (Edge.Right | Edge.Top) || edge == (Edge.Left | Edge.Bottom)) Cursor = Cursors.SizeNESW;
            else if ((edge & (Edge.Left | Edge.Right)) != 0) Cursor = Cursors.SizeWE;
            else if (edge != Edge.None) Cursor = Cursors.SizeNS;
            else Cursor = Cursors.Default;
        }

        private void ClearHover()
        {
            if (bar != null) bar.FadeOut();
            hot = PipAction.None;
            tips.SetToolTip(this, null);
            if (pointer != null) pointer.Leave();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (displayed && !dragging && !Projecting) RefreshBar(PointToClient(MousePosition));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!displayed || Projecting || endingProjection) return;
            if (dragging)
            {
                Point now = PointToScreen(e.Location);
                int dx = now.X - pressScreen.X, dy = now.Y - pressScreen.Y;
                Native.Rect src;
                if (Native.GetClientRect(source, out src) && src.Right > 0 && src.Bottom > 0)
                {
                    customFrame = true;
                    Size image = new Size(src.Right, src.Bottom);
                    Rectangle next = DragBounds(new Point(dx, dy), image);
                    if (dragEdge != Edge.None && frame.Size != next.Size) sizeChanged = true;
                    Apply(next, image);
                }
                return;
            }
            Point point=e.Location;
            if (armed && (gameInput.AwaitOpeningRelease || (paused && !gameInput.TryResumeAt(frame,out point)))) return;
            RefreshBar(point);
            if (armed && !pendingClick && pointer != null)
            {
                if (hot != PipAction.None) pointer.Leave();
                else if (gameMode && content.Contains(point) && Control.MouseButtons == MouseButtons.None)
                {
                    BeginProjection(point);
                }
                else if (!gameMode && content.Contains(point))
                {
                    if (paused && !BeginKeyboard()) return;
                    if (paused) InputTrace.Write("单次操作已恢复");
                    paused = false;
                    pointer.Move(content,point);
                }
            }
        }

        private void FinishOpening(Point point)
        {
            if (!armed || !gameInput.AwaitOpeningRelease) return;
            gameInput.AwaitOpeningRelease = false;
            if (content.Contains(point)) BeginProjection(point);
            else PauseInteraction();
        }

        private bool BeginKeyboard()
        {
            if (gameInput.StartKeyboard(source,pointer.KeyboardRecipient())) return true;
            CancelInteraction();
            ReportProblem("无法开启小窗键盘转发，操作已结束。");
            return false;
        }

        private void BeginProjection(Point point)
        {
            paused = reportedHint = false;
            gameInput.SnapshotClip();
            if (!gameInput.Start(frame,source,point,Dpi,pointer.Begin,foregroundMode ? Handle : IntPtr.Zero, foregroundMode ? bar.Handle : IntPtr.Zero))
            {
                if (!armed) return; // The target already reported a more specific input error.
                if (gameInput.Paused && gameInput.StartError==null)
                {
                    paused=true;
                    return;
                }
                CancelInteraction();
                ReportProblem(gameInput.StartError);
                return;
            }
            MoveInGame(point);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!displayed || Projecting) return;
            if (e.Button == MouseButtons.Right && armed) { CancelInteraction(); InputTrace.Write("单次操作已取消"); RefreshBar(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            pressed = true;
            pressedAction = armed ? PipAction.None : HoverBar.Hit(frame.Width, Dpi, e.Location);
            // A toolbar press acknowledges the mode immediately, even if another HWND gets mouse-up.
            if (pressedAction == PipAction.ClickOnce)
            {
                pressed = false;
                if (!armed && targetHigher) { ReportProblem("目标窗口的权限高于 WindowPeek，Windows 阻止了小窗的鼠标和键盘输入。你可以继续观看画面。",true); return; }
                armed = !armed;
                paused = reportedHint = false;
                if (armed && !gameInput.Arm(frame))
                {
                    armed = false;
                    ReportProblem("无法监听鼠标或注册退出快捷键，操作未开始。");
                    return;
                }
                if (!armed) CancelInteraction();
                string prompt = "单次操作已开启 · 移出暂停，" + gameInput.ExitKey + " 退出";
                InputTrace.Write(armed ? prompt : "单次操作已取消");
                RefreshBar(e.Location);
                if (armed && gameMode) gameInput.AwaitOpeningRelease = true;
                else if (armed) BeginKeyboard();
                return;
            }
            bool attempting = pressedAction == PipAction.None && armed && content.Contains(e.Location);
            if (attempting && gameMode)
            {
                CancelInteraction();
                InputTrace.Write("请先将指针移入游戏画面，再点击。");
                return;
            }
            pendingClick = attempting && pointer != null && pointer.Press(content, e.Location);
            if (attempting && !pendingClick)
            {
                pressed = false;
                if (pointer != null) pointer.End();
                if (armed) { CancelInteraction(); InputTrace.Write("未能定位目标窗口。请重新选择窗口。"); }
                return;
            }
            dragging = pressedAction == PipAction.None && !armed;
            dragEdge = EdgeAt(e.Location);
            dragStart = frame;
            pressScreen = PointToScreen(e.Location);
            Capture = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button==MouseButtons.Left && gameInput!=null && gameInput.AwaitOpeningRelease)
            {
                FinishOpening(e.Location);
                return;
            }
            if (!pressed || e.Button != MouseButtons.Left) return;
            PipAction action = pressedAction;
            CommitSize();
            bool click = pendingClick;
            pressed = dragging = pendingClick = false;
            Capture = false;
            if (!displayed) return;
            RefreshBar(e.Location);
            if (click) CompleteClick(e.Location);
            if (action != HoverBar.Hit(frame.Width, Dpi, e.Location)) return;
            if (action == PipAction.Close) { if (StopRequested != null) StopRequested(); return; }
            if (action == PipAction.Return) { if (ReturnRequested != null) ReturnRequested(); return; }
            RefreshBar(e.Location);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && !Projecting)
            {
                CommitSize();
                if (pendingClick && pointer != null)
                {
                    CancelInteraction();
                    InputTrace.Write("鼠标捕获已中断，单次操作已结束。");
                }
                pressed = dragging = pendingClick = false;
            }
        }

        private void CancelInteraction()
        {
            CommitSize();
            armed = paused = false;
            if (gameInput!=null) gameInput.StopKeyboard();
            if (pointer != null) { pointer.Release(); pointer.Leave(); pointer.End(); }
            if (gameInput != null && gameInput.Armed) gameInput.Stop();
            pressed = dragging = armed = pendingClick = false;
            Capture = false;
            ClearHover();
        }

        internal void Conceal()
        {
            if (!displayed) return;
            CancelInteraction();
            if (bar != null) bar.Conceal();
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.Hide | Native.NoActivate | 7);
            displayed = false;
        }

        internal void Detach()
        {
            Conceal();
            if (gameInput!=null) gameInput.TrackCursor(IntPtr.Zero);
            if (pointer != null) { pointer.Dispose(); pointer = null; }
            if (thumbnail != IntPtr.Zero) { Native.DwmUnregisterThumbnail(thumbnail); thumbnail = IntPtr.Zero; }
            if (foregroundMode && IsHandleCreated) Native.SetExtendedStyleFlag(Handle,Native.LayeredStyle,false);
            foregroundMode=false;
            source = IntPtr.Zero;
            customFrame = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Detach();
                if (gameInput != null) gameInput.Dispose();
                if (bar != null) bar.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
