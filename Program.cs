using System;
using System.ComponentModel;
using System.Drawing;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    internal static class Program
    {
        internal static string LogPath { get { return Path.Combine(Path.GetTempPath(),"WindowPeek","input.log"); } }
        [STAThread]
        private static void Main(string[] args)
        {
            if (Array.Exists(args,arg=>String.Equals(arg,"--verbose",StringComparison.OrdinalIgnoreCase))) InputTrace.Open(LogPath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { using (var app = new WatchContext()) Application.Run(app); }
            finally { InputTrace.Flush(); }
        }
    }

    internal sealed class WatchContext : ApplicationContext
    {
        private readonly Picker picker = new Picker();
        private readonly Preview preview = new Preview();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly Timer health = new Timer { Interval = 500 };
        private readonly Native.EventProc foregroundChanged;
        private readonly IntPtr hook;
        private Target target;
        private IntPtr lastForeground;
        private bool logSettled;
        private int foregroundTick;

        internal WatchContext()
        {
            MainForm = picker;
            picker.Selected += StartWatching;
            preview.StopRequested += delegate { StopWatching(); OpenPicker(); };
            preview.ReturnRequested += delegate
            {
                if (target == null || !target.Exists()) { Sync(); return; }
                if (!Native.SetForegroundWindow(target.Handle))
                    InputTrace.Write("Windows 未允许切换前台");
                Sync();
            };
            menu.Items.Add("选择窗口…", null, delegate { OpenPicker(); });
            var verbose=new ToolStripMenuItem("详细诊断日志") { CheckOnClick=true, Checked=InputTrace.Enabled };
            menu.Items.Add(verbose);
            var openLog=menu.Items.Add("查看诊断日志",null,delegate
            {
                InputTrace.Flush();
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"),
                        "\""+Program.LogPath+"\"") { UseShellExecute=false });
                }
                catch (Win32Exception) { Notify("无法打开日志。请检查临时目录的写入权限。"); }
            });
            openLog.Enabled=verbose.Checked;
            verbose.CheckedChanged+=delegate
            {
                if (verbose.Checked) InputTrace.Open(Program.LogPath);
                else InputTrace.Close();
                openLog.Enabled=verbose.Checked;
            };
            using (var self=Process.GetCurrentProcess())
                if (IntegrityLevel.Read((uint)self.Id)<0x3000)
                    menu.Items.Add("以管理员身份重新启动…",null,delegate { RestartElevated(); });
            preview.InputProblem+=Notify;
            menu.Items.Add("退出 WindowPeek", null, delegate { ExitThread(); });
            picker.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            tray.Icon = picker.Icon;
            tray.Text = "WindowPeek · 选择窗口";
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { OpenPicker(); };
            tray.Visible = true;

            // Out-of-context hooks deliver notifications on this UI thread.
            foregroundChanged = delegate { Sync(); };
            hook = Native.SetWinEventHook(Native.ForegroundEvent, Native.ForegroundEvent,
                IntPtr.Zero, foregroundChanged, 0, 0, 0);
            // Also detects minimization, destruction and size changes without a focus event.
            health.Tick += delegate { Sync(); };
            picker.Show();
        }

        private void Notify(string message)
        {
            tray.ShowBalloonTip(5000,"WindowPeek",message,ToolTipIcon.Info);
        }

        private void RestartElevated()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath,InputTrace.Enabled ? "--verbose" : "")
                    { UseShellExecute=true, Verb="runas" });
                ExitThread();
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode!=1223) Notify("无法以管理员身份启动，Windows 错误 "+ex.NativeErrorCode+"。");
            }
        }

        private void OpenPicker()
        {
            preview.Conceal();
            picker.Reload();
            picker.Show();
            if (picker.WindowState == FormWindowState.Minimized) picker.WindowState = FormWindowState.Normal;
            picker.Activate(); // Only in response to the user's tray action.
        }

        private void StartWatching(Target item)
        {
            if (!item.Exists())
            {
                picker.Reload();
                MessageBox.Show(picker, "这个窗口已经关闭，请重新选择。", "WindowPeek");
                return;
            }
            StopWatching();
            try { preview.Attach(item.Handle, item.ProcessName); }
            catch (COMException ex)
            {
                MessageBox.Show(picker, FailureMessage(ex), "WindowPeek");
                return;
            }
            target = item;
            lastForeground = IntPtr.Zero;
            InputTrace.Write("watch "+item.ProcessName);
            tray.Text = "WindowPeek · " + item.ProcessName.Substring(0, Math.Min(item.ProcessName.Length, 44));
            picker.Hide();
            health.Start();
            Sync();
            if (preview.TargetHigher) Notify(Preview.ElevationHint);
        }

        private void Sync()
        {
            if (target == null || picker.Visible) return;
            if (!target.Exists())
            {
                StopWatching();
                tray.ShowBalloonTip(2500, "WindowPeek", "目标窗口已关闭。可从托盘重新选择。", ToolTipIcon.Info);
                return;
            }
            IntPtr front = Native.GetForegroundWindow();
            if (front!=lastForeground)
            {
                lastForeground=front;
                foregroundTick=Environment.TickCount;
                logSettled=front==target.Handle;
                preview.TraceForeground("foreground changed");
            }
            else if (logSettled && unchecked(Environment.TickCount-foregroundTick)>=180)
            {
                preview.TraceForeground("foreground settled");
                logSettled=false;
            }
            if (front == IntPtr.Zero || !Native.IsWindowVisible(target.Handle) ||
                Native.IsIconic(target.Handle) || Native.IsCloaked(target.Handle) ||
                front == target.Handle || Native.GetAncestor(front, 3) == Native.GetAncestor(target.Handle, 3))
            {
                preview.Conceal();
                if (front == target.Handle) preview.RestoreForegroundInput();
                return;
            }
            try { preview.Present(Screen.FromHandle(front).WorkingArea); }
            catch (ExternalException ex)
            {
                StopWatching();
                tray.ShowBalloonTip(5000, "WindowPeek", FailureMessage(ex), ToolTipIcon.Warning);
            }
        }

        private static string FailureMessage(ExternalException ex)
        {
            return "无法显示这个窗口的 DWM 预览（0x" + ex.ErrorCode.ToString("X8") + "）。请从托盘重新选择窗口。";
        }

        private void StopWatching()
        {
            target = null;
            health.Stop();
            preview.Detach();
            tray.Text = "WindowPeek · 选择窗口";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook);
                StopWatching();
                health.Dispose();
                preview.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
