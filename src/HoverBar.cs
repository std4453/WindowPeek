using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WindowPeek
{
    internal enum PipAction { None, ClickOnce, Return, Close }

    // Button pixels handle mouse input explicitly. The empty gradient passes input to the host.
    internal sealed class HoverBar : Form
    {
        private readonly IntPtr host;
        private Rectangle bounds;
        private int dpi;
        private PipAction hot;
        private bool wanted, shown;
        private double visibility;
        private readonly double[] highlights = new double[4];
        private readonly Timer timer = new Timer { Interval = 15 };
        private readonly Stopwatch clock = new Stopwatch();
        private Bitmap background;

        internal HoverBar(IntPtr host)
        {
            this.host = host;
            timer.Tick += delegate { Animate(); };
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var config = base.CreateParams;
                config.Parent = host;
                config.ExStyle |= 0x80000 | Native.NoActivateStyle | Native.ToolWindowStyle;
                return config;
            }
        }

        [DllImport("user32")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr state, IntPtr point);
        internal event Action PointerLeft;
        private void Forward(int message, IntPtr state, Point point)
        {
            Native.MapWindowPoints(Handle, host, ref point, 1);
            SendMessage(host, message, state, new IntPtr((point.X & 0xffff) | (point.Y << 16)));
        }

        protected override void WndProc(ref Message m)
        {
            int packed = unchecked((int)m.LParam.ToInt64());
            Point point = new Point((short)packed, (short)(packed >> 16));
            if (m.Msg == 0x84)
            {
                Point local = PointToClient(point);
                m.Result = new IntPtr(wanted && Hit(bounds.Width, dpi, local) != PipAction.None ? 1 : -1);
                return;
            }
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            if (m.Msg == 0x201 || m.Msg == 0x202 || m.Msg == 0x204 || m.Msg == 0x205)
            {
                Forward(m.Msg, m.WParam, point);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = Cursors.Hand;
            Forward(0x200, IntPtr.Zero, e.Location);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (PointerLeft != null) PointerLeft();
        }

        internal static int Px(int dip, int dpi) { return Math.Max(1, (int)Math.Round(dip * dpi / 96.0)); }

        internal static Rectangle ButtonRect(int width, int dpi, PipAction action)
        {
            int side = Px(32, dpi), gap = Px(2, dpi), right = Px(8, dpi);
            int index = (int)PipAction.Close - (int)action;
            return new Rectangle(width - right - side - index * (side + gap), Px(6, dpi), side, side);
        }

        internal static PipAction Hit(int width, int dpi, Point point)
        {
            for (PipAction a = PipAction.ClickOnce; a <= PipAction.Close; ++a)
                if (ButtonRect(width, dpi, a).Contains(point)) return a;
            return PipAction.None;
        }

        private static Bitmap MakeBackground(Size size, int dpi)
        {
            var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            var data = image.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var row = new byte[size.Width * 4];
                int radius = Px(8, dpi);
                for (int y = 0; y < size.Height; ++y)
                {
                    double v = 1.0 - (double)y / size.Height;
                    for (int x = 0; x < size.Width; ++x)
                    {
                        double h = Math.Min(1, (double)x / Px(52, dpi));
                        double dx = Math.Max(0, x - (size.Width - radius)), dy = Math.Max(0, radius - y);
                        double edge = Math.Min(1, Math.Max(0, radius + 0.5 - Math.Sqrt(dx * dx + dy * dy)));
                        row[x * 4 + 3] = (byte)(194 * v * v * h * edge);
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { image.UnlockBits(data); }
            return image;
        }

        private Bitmap PaintButtons()
        {
            var image = (Bitmap)background.Clone();
            Size size = image.Size;
            using (Graphics g = Graphics.FromImage(image))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                for (PipAction a = PipAction.ClickOnce; a <= PipAction.Close; ++a)
                {
                    Rectangle r = ButtonRect(size.Width, dpi, a);
                    if (highlights[(int)a] > 0)
                    {
                        Color color = Color.FromArgb((int)(72 * Smooth(highlights[(int)a])), Color.White);
                        using (var fill = new SolidBrush(color)) g.FillEllipse(fill, r);
                    }
                    var state = g.Save();
                    g.TranslateTransform(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                    g.ScaleTransform(dpi / 96f, dpi / 96f);
                    using (var pen = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    {
                        if (a == PipAction.Close)
                        {
                            g.DrawLine(pen, -6, -6, 6, 6);
                            g.DrawLine(pen, -6, 6, 6, -6);
                        }
                        else if (a == PipAction.Return)
                        {
                            g.DrawLines(pen, new[] { new Point(0,-6), new Point(-8,-6), new Point(-8,6), new Point(7,6), new Point(7,1) });
                            g.DrawLine(pen, 0, 0, 7, -7);
                            g.DrawLines(pen, new[] { new Point(2,-7), new Point(7,-7), new Point(7,-2) });
                        }
                        else
                        {
                            var arrow = new[] { new Point(-6,-8), new Point(6,0), new Point(1,1), new Point(4,7), new Point(1,8), new Point(-2,2), new Point(-5,6) };
                            g.DrawPolygon(pen, arrow);
                        }
                    }
                    g.Restore(state);
                }

            }
            return image;
        }

        private static double Smooth(double x) { return x * x * (3 - 2 * x); }

        private static double Approach(double value, double target, double step)
        {
            return value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);
        }

        private void StartAnimation()
        {
            if (timer.Enabled) return;
            clock.Restart();
            timer.Start();
        }

        private void Animate()
        {
            double ms = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            visibility = Approach(visibility, wanted ? 1 : 0, ms / 160);
            bool moving = visibility != (wanted ? 1 : 0);
            for (int n = 1; n < highlights.Length; n++)
            {
                double target = wanted && n == (int)hot ? 1 : 0;
                highlights[n] = Approach(highlights[n], target, ms / 120);
                moving |= highlights[n] != target;
            }
            if (visibility <= 0 && !wanted) { Conceal(); return; }
            PaintCurrent();
            if (!moving) timer.Stop();
        }

        private void PaintCurrent()
        {
            using (var bitmap = PaintButtons())
                Native.PaintLayer(Handle, bitmap, bounds.Location, (byte)Math.Round(255 * Smooth(visibility)));
            if (!shown)
            {
                if (!Native.SetWindowPos(Handle, Native.Topmost, bounds.X, bounds.Y, bounds.Width, bounds.Height,
                        Native.NoActivate | Native.Show)) throw new Win32Exception();
                shown = true;
            }
        }

        internal void Display(Rectangle client, int newDpi, PipAction newHot)
        {
            int width = Math.Min(client.Width, Px(170, newDpi));
            var rect = new Rectangle(client.Right - width, client.Top, width, Math.Min(client.Height, Px(70, newDpi)));
            if (rect.Width <= 0 || rect.Height <= 0) return;
            bool resized = rect.Size != bounds.Size || dpi != newDpi || background == null;
            bool animate = !wanted || newHot != hot;
            bool moved = rect.Location != bounds.Location;
            bounds = rect;
            dpi = newDpi;
            hot = newHot;
            wanted = true;
            if (resized)
            {
                if (background != null) background.Dispose();
                background = MakeBackground(rect.Size, dpi);
            }
            if (resized && shown) PaintCurrent();
            else if (shown && moved)
                Native.SetWindowPos(Handle, IntPtr.Zero, rect.X, rect.Y, 0, 0, Native.NoActivate | 0x205);
            if (animate) StartAnimation();
        }

        internal void FadeOut()
        {
            if (!wanted) return;
            wanted = false;
            hot = PipAction.None;
            StartAnimation();
        }

        internal void Conceal()
        {
            timer.Stop();
            wanted = shown = false;
            visibility = 0;
            Array.Clear(highlights, 0, highlights.Length);
            if (IsHandleCreated)
                Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, Native.Hide | Native.NoActivate | 7);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                if (background != null) background.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
