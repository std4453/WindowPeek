using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class Target
    {
        internal IntPtr Handle;
        internal uint ProcessId;
        internal string Title, ProcessName, ImagePath;
        internal InputMode? SessionInputMode;
        internal string ProcessFileName
        {
            get
            {
                if (ImagePath!=null) return Path.GetFileName(ImagePath);
                return ProcessName=="PID "+ProcessId ? ProcessName : ProcessName+".exe";
            }
        }

        internal static List<Target> ListWindows()
        {
            var result = new List<Target>();
            var paths = new Dictionary<uint,string>();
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
                string path;
                if (!paths.TryGetValue(pid,out path)) paths[pid]=path=IntegrityLevel.ReadImagePath(pid);
                string processName=Path.GetFileNameWithoutExtension(path);
                if (processName==null)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById((int)pid)) processName = p.ProcessName;
                    }
                    catch (ArgumentException) { return true; } // Closed during enumeration.
                    catch (InvalidOperationException) { return true; }
                    catch (System.ComponentModel.Win32Exception) { processName = "PID " + pid; }
                }
                result.Add(new Target { Handle = hwnd, ProcessId = pid, Title = title.ToString(), ProcessName = processName, ImagePath=path });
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
        private readonly Button about = new Button { Text="关于" };
        private readonly TableLayoutPanel header = new TableLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, Margin=Padding.Empty, ColumnCount=2, RowCount=1 };
        private readonly TableLayoutPanel footer = new TableLayoutPanel { Dock=DockStyle.Fill, AutoSize=true, Margin=Padding.Empty, ColumnCount=5, RowCount=1 };
        private bool reloading, pendingSelectionCheck;
        private readonly ComboBox inputMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
        private readonly Label modeLabel = new Label { Text = "输入方式", AutoSize = true, Anchor = AnchorStyles.Left };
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
            layout.RowCount = 3;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label { Text = "选择要查看的窗口。切走时显示画中画，切回时自动收起。", AutoSize = true, Anchor=AnchorStyles.Left, Margin=Padding.Empty },0,0);
            header.Controls.Add(refresh,1,0);
            layout.Controls.Add(header,0,0);
            list.Margin=Padding.Empty;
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
            list.SelectedIndexChanged += delegate
            {
                if (reloading || Disposing || !IsHandleCreated) return;
                if (SelectedTarget!=null) { UpdateSelection(); return; }
                // ListView reports deselecting the old row before selecting the new one.
                if (pendingSelectionCheck) return;
                pendingSelectionCheck=true;
                BeginInvoke((Action)delegate {
                    pendingSelectionCheck=false;
                    if (!IsDisposed && SelectedTarget==null) UpdateSelection();
                });
            };
            list.DoubleClick += delegate { Choose(); };
            layout.Controls.Add(list, 0, 1);
            inputMode.Items.AddRange(new object[] { "普通窗口", "后台游戏兼容", "前台游戏输入" });
            inputMode.SelectionChangeCommitted += delegate
            {
                Target item = SelectedTarget;
                if (item == null) return;
                InputMode mode = (InputMode)inputMode.SelectedIndex;
                item.SessionInputMode = GameCompatibility.Save(item.ProcessName,mode) ? (InputMode?)null : mode;
                UpdateSelection();
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            start.Text = "开始预览";
            start.Enabled = false;
            start.Click += delegate { Choose(); };
            refresh.Text = "刷新列表";
            start.Anchor = refresh.Anchor = about.Anchor = AnchorStyles.Right;
            inputMode.Anchor=AnchorStyles.Left;
            refresh.Click += delegate { Reload(); };
            about.Click+=delegate { if (AboutRequested!=null) AboutRequested(); };
            footer.Controls.Add(modeLabel,0,0);
            footer.Controls.Add(inputMode,1,0);
            footer.Controls.Add(about,3,0);
            footer.Controls.Add(start,4,0);
            layout.Controls.Add(footer,0,2);
            Controls.Add(layout);
            list.TabIndex=0;
            footer.TabIndex=1;
            header.TabIndex=2;
            AcceptButton = start;
            Load += delegate { SizeLayout(true); };
            Shown += delegate { Reload(); };
        }

        private void SizeLayout(bool opening)
        {
            Rectangle area = Screen.FromHandle(Handle).WorkingArea;
            int dpi = Math.Max(96, (int)Native.GetDpiForWindow(Handle));
            int pad = HoverBar.Px(16, dpi), gap = HoverBar.Px(8, dpi);
            int buttonHeight = Math.Max(start.PreferredSize.Height, HoverBar.Px(32, dpi));
            layout.Padding = new Padding(pad);
            start.Size = new Size(HoverBar.Px(106,dpi), buttonHeight);
            refresh.Size = new Size(HoverBar.Px(90,dpi), buttonHeight);
            about.Size = new Size(HoverBar.Px(62,dpi), buttonHeight);
            start.Margin = refresh.Margin = about.Margin = new Padding(gap, 0, 0, 0);
            header.Padding=new Padding(0,0,0,gap);
            footer.Padding=new Padding(0,gap,0,0);
            modeLabel.Margin=Padding.Empty;
            inputMode.Margin = new Padding(gap,0,0,0);
            inputMode.Width=HoverBar.Px(132,dpi);
            MinimumSize = new Size(Math.Min(area.Width, HoverBar.Px(510,dpi)), Math.Min(area.Height, HoverBar.Px(290,dpi)));
            if (opening)
            {
                Size = new Size(Math.Min(area.Width, HoverBar.Px(840, dpi)), Math.Min(area.Height, HoverBar.Px(565, dpi)));
                Location = new Point(area.Left + (area.Width - Width)/2, area.Top + (area.Height - Height)/2);
            }
            if (list.SmallImageList!=null && list.SmallImageList.ImageSize.Width!=HoverBar.Px(22,dpi))
                PopulateIcons(dpi);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x02e0 && IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate { SizeLayout(false); });
        }

        internal void Reload()
        {
            Target previous=SelectedTarget;
            reloading=true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (Target item in Target.ListWindows())
                {
                    var row = new ListViewItem(item.Title);
                    row.SubItems.Add(item.ProcessFileName);
                    row.Tag = item;
                    list.Items.Add(row);
                    if (previous!=null && previous.Handle==item.Handle && previous.ProcessId==item.ProcessId)
                    {
                        item.SessionInputMode=previous.SessionInputMode;
                        row.Selected=row.Focused=true;
                    }
                }
                PopulateIcons(Math.Max(96,(int)Native.GetDpiForWindow(list.Handle)));
            }
            finally { list.EndUpdate(); reloading=false; UpdateSelection(); }
            if (list.SelectedItems.Count!=0) list.SelectedItems[0].EnsureVisible();
        }

        [DllImport("shell32",CharSet=CharSet.Unicode)] private static extern uint ExtractIconExW(string path,int index,out IntPtr large,IntPtr small,uint count);
        [DllImport("user32")] private static extern bool DestroyIcon(IntPtr icon);

        private static void AddIcon(ImageList images,Icon icon,int inset)
        {
            int size=images.ImageSize.Width;
            using (var source=icon.ToBitmap())
            using (var tile=new Bitmap(size,size))
            {
                using (var g=Graphics.FromImage(tile))
                {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(source,new Rectangle(inset,inset,size-2*inset,size-2*inset));
                }
                images.Images.Add(tile);
            }
        }

        private void PopulateIcons(int dpi)
        {
            int size=HoverBar.Px(22,dpi), inset=HoverBar.Px(2,dpi);
            var images=new ImageList { ColorDepth=ColorDepth.Depth32Bit, ImageSize=new Size(size,size) };
            // The list HWND already exists. Attaching first copies each bitmap into the native list on Add.
            ImageList old=list.SmallImageList;
            list.SmallImageList=images;
            if (old!=null) old.Dispose();
            var indices=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            AddIcon(images,SystemIcons.Application,inset);
            foreach (ListViewItem row in list.Items)
            {
                string path=((Target)row.Tag).ImagePath;
                int index=0;
                if (path!=null && !indices.TryGetValue(path,out index))
                {
                    IntPtr handle;
                    if (ExtractIconExW(path,0,out handle,IntPtr.Zero,1)==1 && handle!=IntPtr.Zero)
                    {
                        try
                        {
                            index=images.Images.Count;
                            using (Icon icon=Icon.FromHandle(handle)) AddIcon(images,icon,inset);
                        }
                        finally { DestroyIcon(handle); }
                    }
                    indices[path]=index;
                }
                row.ImageIndex=index;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && list.SmallImageList!=null)
            {
                var images=list.SmallImageList;
                list.SmallImageList=null;
                images.Dispose();
            }
            base.Dispose(disposing);
        }

        private Target SelectedTarget
        {
            get { return list.SelectedItems.Count == 1 ? (Target)list.SelectedItems[0].Tag : null; }
        }

        private void UpdateSelection()
        {
            Target item = SelectedTarget;
            start.Enabled = inputMode.Enabled = item != null;
            inputMode.SelectedIndex = item==null ? -1 : (int)(item.SessionInputMode ?? GameCompatibility.ReadMode(item.ProcessName));
            modeLabel.Text = item!=null && item.SessionInputMode.HasValue ? "输入方式（仅本次）" : "输入方式";
        }

        private void Choose()
        {
            Target item = SelectedTarget;
            if (item != null && Selected != null) Selected(item);
        }
    }
}
