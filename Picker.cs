using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class Target
    {
        internal IntPtr Handle;
        internal uint ProcessId;
        internal string Title, ProcessName;
        internal bool? SessionGameMode;

        internal static List<Target> ListWindows()
        {
            var result = new List<Target>();
            uint self;
            using (Process p = Process.GetCurrentProcess()) self = (uint)p.Id;
            IntPtr shell = Native.GetShellWindow();
            Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                uint pid;
                if (Native.GetWindowThreadProcessId(hwnd, out pid) == 0 || pid == self ||
                    hwnd == shell || !Native.IsWindowVisible(hwnd) || Native.IsCloaked(hwnd)) return true;
                var title = new StringBuilder(512);
                if (Native.GetWindowText(hwnd, title, title.Capacity) == 0) return true;
                string processName;
                try
                {
                    using (Process p = Process.GetProcessById((int)pid)) processName = p.ProcessName;
                }
                catch (ArgumentException) { return true; } // Closed during enumeration.
                catch (InvalidOperationException) { return true; }
                catch (System.ComponentModel.Win32Exception) { processName = IntegrityLevel.ReadName(pid) ?? "PID " + pid; }
                result.Add(new Target { Handle = hwnd, ProcessId = pid, Title = title.ToString(), ProcessName = processName });
                return true;
            }, IntPtr.Zero);
            return result;
        }

        internal bool Exists()
        {
            uint current;
            return Native.GetWindowThreadProcessId(Handle, out current) != 0 && current == ProcessId;
        }
    }

    internal sealed class Picker : Form
    {
        private readonly ListView list = new ListView();
        private readonly TableLayoutPanel layout = new TableLayoutPanel();
        private readonly Button refresh = new Button();
        private readonly Button start = new Button();
        private readonly CheckBox gameMode = new CheckBox { Text = "游戏兼容模式", AutoSize = true, Enabled = false };
        internal event Action<Target> Selected;
        internal event Action AboutRequested;

        internal Picker()
        {
            Text = "WindowPeek · 选择窗口";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(820, 540);
            StartPosition = FormStartPosition.CenterScreen;

            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 4;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.Controls.Add(new Label { Text = "选择要查看的窗口。切走时显示画中画，切回时自动收起。", AutoSize = true, Margin = new Padding(0, 0, 0, 10) }, 0, 0);
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.FullRowSelect = true;
            list.MultiSelect = false;
            list.HideSelection = false;
            list.Columns.Add("窗口标题", 390);
            list.Columns.Add("进程", 160);
            list.Resize += delegate
            {
                int width = Math.Max(80, list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6);
                list.Columns[1].Width = width / 4;
                list.Columns[0].Width = width - list.Columns[1].Width;
            };
            list.SelectedIndexChanged += delegate { UpdateSelection(); };
            list.DoubleClick += delegate { Choose(); };
            layout.Controls.Add(list, 0, 1);
            gameMode.Click += delegate
            {
                Target item = SelectedTarget;
                if (item == null) return;
                bool saved = GameCompatibility.Save(item.ProcessName, gameMode.Checked);
                item.SessionGameMode = saved ? (bool?)null : gameMode.Checked;
                UpdateSelection();
            };
            layout.Controls.Add(gameMode, 0, 2);

            var actions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 3, RowCount = 1 };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            start.Text = "开始预览";
            start.AutoSize = true;
            start.Enabled = false;
            start.Click += delegate { Choose(); };
            refresh.Text = "刷新列表";
            start.AutoSize = refresh.AutoSize = false;
            start.Anchor = refresh.Anchor = AnchorStyles.Right;
            refresh.Click += delegate { Reload(); };
            var about=new Button { Text="关于",AutoSize=true,Anchor=AnchorStyles.Left };
            about.Click+=delegate { if (AboutRequested!=null) AboutRequested(); };
            actions.Controls.Add(about,0,0);
            actions.Controls.Add(refresh, 1, 0);
            actions.Controls.Add(start, 2, 0);
            layout.Controls.Add(actions, 0, 3);
            Controls.Add(layout);
            AcceptButton = start;
            Load += delegate { SizeLayout(true); };
            Shown += delegate { Reload(); };
        }

        private void SizeLayout(bool opening)
        {
            Rectangle area = Screen.FromHandle(Handle).WorkingArea;
            int dpi = Math.Max(96, (int)Native.GetDpiForWindow(Handle));
            int pad = HoverBar.Px(14, dpi), gap = HoverBar.Px(6, dpi);
            int buttonHeight = Math.Max(start.PreferredSize.Height, HoverBar.Px(34, dpi));
            layout.Padding = new Padding(pad);
            start.Size = refresh.Size = new Size(HoverBar.Px(106, dpi), buttonHeight);
            start.Margin = refresh.Margin = new Padding(gap, 0, 0, 0);
            gameMode.Margin = new Padding(0, gap, 0, gap);
            layout.RowStyles[3].Height = buttonHeight + gap * 2;
            MinimumSize = new Size(Math.Min(area.Width, HoverBar.Px(460,dpi)), Math.Min(area.Height, HoverBar.Px(290,dpi)));
            if (opening)
            {
                Size = new Size(Math.Min(area.Width, HoverBar.Px(840, dpi)), Math.Min(area.Height, HoverBar.Px(565, dpi)));
                Location = new Point(area.Left + (area.Width - Width)/2, area.Top + (area.Height - Height)/2);
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x02e0 && IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { SizeLayout(false); });
        }

        internal void Reload()
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                UpdateSelection();
                foreach (Target item in Target.ListWindows())
                {
                    var row = new ListViewItem(item.Title);
                    row.SubItems.Add(item.ProcessName);
                    row.Tag = item;
                    list.Items.Add(row);
                }
            }
            finally { list.EndUpdate(); }
        }

        private Target SelectedTarget
        {
            get { return list.SelectedItems.Count == 1 ? (Target)list.SelectedItems[0].Tag : null; }
        }

        private void UpdateSelection()
        {
            Target item = SelectedTarget;
            start.Enabled = gameMode.Enabled = item != null;
            gameMode.Checked = item != null && (item.SessionGameMode ?? GameCompatibility.Read(item.ProcessName));
            gameMode.Text = item != null && item.SessionGameMode.HasValue
                ? "游戏兼容模式（无法保存，仅本次生效）" : "游戏兼容模式";
        }

        private void Choose()
        {
            Target item = SelectedTarget;
            if (item != null && Selected != null) Selected(item);
        }
    }
}
