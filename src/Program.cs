// desktop-helper v0.4.0 entry point: single instance, tray icon,
// emergency hotkey, stop.flag compatibility with stop-helper.bat.
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Forms;

namespace DesktopHelper
{
    public static class Program
    {
        private static HelperServer server;
        private static MainWindow window;
        private static NotifyIcon tray;
        private static ToolStripMenuItem pauseItem;
        private static System.Windows.Application app;
        private static Mutex mutex;
        private static EventWaitHandle showEvent;

        [STAThread]
        public static void Main(string[] args)
        {
            // --instance=<name> allows a parallel test instance with
            // its own config/port; default behaviour unchanged.
            string instanceSuffix = "";
            foreach (string a in args)
                if (a.StartsWith("--instance="))
                    instanceSuffix = "-" + a.Substring(11);
            bool createdNew;
            mutex = new Mutex(true,
                "Local\\DesktopHelperSingleInstance" + instanceSuffix,
                out createdNew);
            showEvent = new EventWaitHandle(false,
                EventResetMode.AutoReset,
                "Local\\DesktopHelperShowWindow" + instanceSuffix);
            if (!createdNew)
            {
                try { showEvent.Set(); } catch { }
                return;
            }

            if (!Native.TrySetPerMonitorAwareV2())
                Native.SetProcessDPIAware();

            bool firstRun = !ConfigStore.Exists;
            if (firstRun)
            {
                // First setup: create config; the devices page guides
                // adding the first authorized device (old setup.ps1 job).
                ConfigStore.Save(new HelperConfig());
            }
            try
            {
                if (File.Exists(Paths.StopFlag)) File.Delete(Paths.StopFlag);
            }
            catch { }

            server = new HelperServer();
            app = new System.Windows.Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window = new MainWindow(server);

            Native.PauseChanged = delegate(bool paused)
            {
                window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    window.RefreshOverview();
                    UpdateTray();
                }));
            };
            server.StateChanged += delegate
            {
                window.Dispatcher.BeginInvoke(new Action(UpdateTray));
            };

            SetupTray();
            Native.StartEmergencyHotkey();
            UserActivity.Start();
            server.Start();
            window.RefreshOverview();
            UpdateTray();

            bool startInTray = false;
            foreach (string a in args)
                if (a == "--tray") startInTray = true;
            if (!startInTray || firstRun)
            {
                window.Show();
                if (firstRun) window.ShowPage("devices", false);
            }

            Thread showThread = new Thread(delegate()
            {
                while (true)
                {
                    showEvent.WaitOne();
                    window.Dispatcher.BeginInvoke(new Action(delegate
                    { window.ShowFromTray(); }));
                }
            });
            showThread.IsBackground = true;
            showThread.Start();

            Thread stopThread = new Thread(delegate()
            {
                while (true)
                {
                    Thread.Sleep(500);
                    try
                    {
                        if (File.Exists(Paths.StopFlag))
                        {
                            try { File.Delete(Paths.StopFlag); } catch { }
                            window.Dispatcher.BeginInvoke(new Action(ExitApp));
                            return;
                        }
                    }
                    catch { }
                }
            });
            stopThread.IsBackground = true;
            stopThread.Start();

            app.Run();
        }

        private static Icon MakeIcon(Color bg)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode =
                    System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (SolidBrush brush = new SolidBrush(bg))
                using (System.Drawing.Drawing2D.GraphicsPath path =
                    RoundedRect(1, 1, 30, 30, 8))
                    g.FillPath(brush, path);
                using (Font font = new Font("Segoe UI", 17, System.Drawing.FontStyle.Bold))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("D", font, Brushes.White,
                        new RectangleF(0, 1, 32, 32), sf);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(
            int x, int y, int w, int h, int r)
        {
            System.Drawing.Drawing2D.GraphicsPath p =
                new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90);
            p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void SetupTray()
        {
            tray = new NotifyIcon();
            tray.Icon = MakeIcon(Color.FromArgb(34, 197, 94));
            tray.Text = "Desktop Helper";
            tray.Visible = true;
            tray.DoubleClick += delegate { window.ShowFromTray(); };

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new ToolStripProfessionalRenderer(
                new DarkMenuColors());
            menu.BackColor = Color.FromArgb(27, 30, 39);
            menu.ForeColor = Color.FromArgb(242, 244, 248);
            menu.Font = new Font("Microsoft YaHei UI", 10f);
            ToolStripMenuItem open = new ToolStripMenuItem("打开窗口");
            open.Click += delegate { window.ShowFromTray(); };
            menu.Items.Add(open);
            pauseItem = new ToolStripMenuItem("暂停操控");
            pauseItem.Click += delegate { Native.SetPaused(!Native.IsPaused); };
            menu.Items.Add(pauseItem);
            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { ExitApp(); };
            menu.Items.Add(exit);
            tray.ContextMenuStrip = menu;
        }

        private static void UpdateTray()
        {
            if (tray == null) return;
            if (Native.IsPaused)
            {
                tray.Icon = MakeIcon(Color.FromArgb(245, 158, 11));
                tray.Text = "Desktop Helper（已暂停）";
                pauseItem.Text = "恢复操控";
            }
            else if (server != null && server.IsRunning)
            {
                tray.Icon = MakeIcon(Color.FromArgb(34, 197, 94));
                tray.Text = "Desktop Helper（运行中 " + server.BindIp +
                    ":" + server.Port + "）";
                pauseItem.Text = "暂停操控";
            }
            else
            {
                tray.Icon = MakeIcon(Color.FromArgb(120, 128, 145));
                tray.Text = "Desktop Helper（服务未运行）";
                pauseItem.Text = "暂停操控";
            }
        }

        private static void ExitApp()
        {
            try { server.Stop(); } catch { }
            try { if (tray != null) { tray.Visible = false; tray.Dispose(); } }
            catch { }
            window.ReallyExit = true;
            app.Shutdown();
        }
    }

    // Dark tray menu matching the window palette (owner feedback
    // 2026-12-31: default light surfaces clash with the dark UI).
    public class DarkMenuColors : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(27, 30, 39);
        private static readonly Color Hover = Color.FromArgb(35, 40, 57);
        private static readonly Color Border = Color.FromArgb(46, 52, 72);
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Border; } }
        public override Color MenuItemBorder { get { return Hover; } }
        public override Color MenuItemSelected { get { return Hover; } }
        public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
        public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
        public override Color MenuItemPressedGradientBegin { get { return Hover; } }
        public override Color MenuItemPressedGradientEnd { get { return Hover; } }
        public override Color SeparatorDark { get { return Border; } }
        public override Color SeparatorLight { get { return Border; } }
    }
}
