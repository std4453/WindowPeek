using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace WindowPeek
{
    internal sealed class AppDialog : Form
    {
        private readonly FlowLayoutPanel actions=new FlowLayoutPanel();
        private AppDialog(string title,string description)
        {
            Text=title;
            Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            FormBorderStyle=FormBorderStyle.FixedDialog;
            StartPosition=FormStartPosition.CenterScreen;
            MinimizeBox=MaximizeBox=false;
            AutoScaleMode=AutoScaleMode.Font;
            Font=SystemFonts.MessageBoxFont;
            AutoSize=true;
            AutoSizeMode=AutoSizeMode.GrowAndShrink;
            var layout=new TableLayoutPanel { AutoSize=true, Padding=new Padding(16), ColumnCount=2, RowCount=2 };
            var bitmap=Icon.ToBitmap();
            var logo=new PictureBox { Image=bitmap, SizeMode=PictureBoxSizeMode.Zoom, Size=new Size(40,40), Margin=new Padding(0,0,14,0) };
            logo.Disposed+=delegate { bitmap.Dispose(); };
            layout.Controls.Add(logo,0,0);
            layout.Controls.Add(new Label { Text=description, AutoSize=true, MaximumSize=new Size(370,0), Margin=new Padding(0,4,0,8) },1,0);
            actions.AutoSize=true;
            actions.WrapContents=false;
            actions.Anchor=AnchorStyles.Right;
            layout.Controls.Add(actions,0,1);
            layout.SetColumnSpan(actions,2);
            Controls.Add(layout);
        }

        private Button AddButton(string label, DialogResult result)
        {
            var button=new Button { Text=label, AutoSize=true, Padding=new Padding(4), DialogResult=result };
            actions.Controls.Add(button);
            return button;
        }

        internal static AppDialog Input(string message,bool offerElevation)
        {
            var form=new AppDialog("WindowPeek · 小窗操作",message);
            if (offerElevation) form.AddButton("以管理员身份重新启动…",DialogResult.Yes);
            var close=form.AddButton(offerElevation ? "继续预览" : "关闭",DialogResult.Cancel);
            form.CancelButton=form.AcceptButton=close;
            return form;
        }

        internal static AppDialog About()
        {
            var version=typeof(AppDialog).Assembly.GetName().Version.ToString(3);
            var form=new AppDialog("关于 WindowPeek","WindowPeek "+version+"\n桌面窗口画中画\n\nMIT 许可证 · WindowPeek contributors");
            form.AddLink("项目主页","https://github.com/std4453/WindowPeek");
            form.AddLink("提交 Issue","https://github.com/std4453/WindowPeek/issues/new");
            var close=form.AddButton("关闭",DialogResult.Cancel);
            form.CancelButton=form.AcceptButton=close;
            return form;
        }

        private void AddLink(string label,string url)
        {
            AddButton(label,DialogResult.None).Click+=delegate
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute=true }); }
                catch (Win32Exception) { MessageBox.Show(this,"无法打开浏览器。\n"+url,"WindowPeek"); }
            };
        }
    }
}
