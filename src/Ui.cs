// desktop-helper v0.4.0 WPF UI (code-built, no XAML files).
// One window, five pages: overview / devices / log / self-test / settings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;

namespace DesktopHelper
{
    public class MainWindow : Window
    {
        private readonly HelperServer server;
        private HelperConfig cfg;
        private readonly Dictionary<string, FrameworkElement> pages =
            new Dictionary<string, FrameworkElement>();
        private readonly Dictionary<string, Button> navButtons =
            new Dictionary<string, Button>();
        private Grid pageHost;
        private string currentPage = "home";
        public bool ReallyExit;

        // overview controls
        private TextBlock statusTitle, statusSub, cardScreen, cardScale,
            cardDevices, cardRecent;
        private Button pauseBtn, serviceBtn;
        private StackPanel recentList;
        private Border statusDot;
        // devices
        private StackPanel deviceList;
        private TextBlock deviceNotice;
        // log
        private StackPanel logList;
        private ScrollViewer logScroll;
        // test
        private StackPanel testList;
        private Button testBtn;
        // settings
        private CheckBox autostartToggle, trayToggle, indicatorToggle,
            backgroundToggle, guardToggle;
        private TextBox portBox;
        private TextBlock settingsNote;

        private static readonly Brush Bg = Brush("#14161C");
        private static readonly Brush Panel = Brush("#1B1E27");
        private static readonly Brush CardBg = Brush("#212634");
        private static readonly Brush BorderBrush2 = Brush("#2E3448");
        private static readonly Brush TextMain = Brush("#F2F4F8");
        private static readonly Brush TextMuted = Brush("#9AA3B5");
        private static readonly Brush Accent = Brush("#4F7CFF");
        private static readonly Brush Green = Brush("#22C55E");
        private static readonly Brush Red = Brush("#EF4444");
        private static readonly Brush Amber = Brush("#F59E0B");

        private static Brush Brush(string hex)
        {
            return new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(hex));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attr, ref int value, int size);

        // Match the system title bar to the dark UI (owner feedback
        // 2026-12-31: the default light caption clashed with the window).
        // DWMWA_USE_IMMERSIVE_DARK_MODE=20, BORDER_COLOR=34,
        // CAPTION_COLOR=35, TEXT_COLOR=36 (Windows 11; older builds
        // ignore the color attributes and keep the dark caption).
        public static void ApplyDarkTitleBar(Window w)
        {
            w.SourceInitialized += delegate
            {
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
                int caption = 0x1C1614; // #14161C as COLORREF (BGR)
                DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
                int text = 0xF8F4F2;    // #F2F4F8
                DwmSetWindowAttribute(hwnd, 36, ref text, 4);
                int border = 0x48342E;  // #2E3448
                DwmSetWindowAttribute(hwnd, 34, ref border, 4);
            };
        }

        public MainWindow(HelperServer server)
        {
            this.server = server;
            cfg = ConfigStore.Load();
            Native.IndicatorEnabled = cfg.Indicator;

            Title = "Desktop Helper";
            try
            {
                using (System.Drawing.Icon ico = System.Drawing.Icon
                    .ExtractAssociatedIcon(
                        System.Reflection.Assembly
                            .GetExecutingAssembly().Location))
                {
                    if (ico != null)
                        Icon = System.Windows.Interop.Imaging
                            .CreateBitmapSourceFromHIcon(ico.Handle,
                                Int32Rect.Empty,
                                System.Windows.Media.Imaging
                                    .BitmapSizeOptions.FromEmptyOptions());
                }
            }
            catch { }
            Width = 1100; Height = 720;
            MinWidth = 880; MinHeight = 560;
            Background = Bg;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ApplyDarkTitleBar(this);
            LoadStyles();
            BuildLayout();
            RefreshAll();

            server.Activity += delegate(ActivityItem a)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    RefreshOverview();
                    AppendLogLine(FormatLog(a), a.Result == "auth_failed");
                    if (currentPage == "devices") RefreshDevices();
                }));
            };
            server.StateChanged += delegate
            {
                Dispatcher.BeginInvoke(new Action(RefreshOverview));
            };
            Closing += OnClosing;
        }

        private void LoadStyles()
        {
            string xaml =
@"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='NavBtn' TargetType='Button'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Foreground' Value='#9AA3B5'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='14,11'/>
    <Setter Property='Margin' Value='0,2'/>
    <Setter Property='FontSize' Value='14'/>
    <Setter Property='HorizontalContentAlignment' Value='Left'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Button'>
        <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='10'
                Padding='{TemplateBinding Padding}'>
          <ContentPresenter HorizontalAlignment='Left' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
            <Setter TargetName='bd' Property='Background' Value='#232839'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='PrimaryBtn' TargetType='Button'>
    <Setter Property='Background' Value='#4F7CFF'/>
    <Setter Property='Foreground' Value='White'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='16,9'/>
    <Setter Property='FontSize' Value='13.5'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='Button'>
        <Border x:Name='bd' Background='{TemplateBinding Background}' CornerRadius='10'
                Padding='{TemplateBinding Padding}'>
          <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
            <Setter TargetName='bd' Property='Background' Value='#6B92FF'/>
          </Trigger>
          <Trigger Property='IsEnabled' Value='False'>
            <Setter TargetName='bd' Property='Opacity' Value='0.45'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='GhostBtn' TargetType='Button' BasedOn='{StaticResource PrimaryBtn}'>
    <Setter Property='Background' Value='#262C3E'/>
    <Setter Property='Foreground' Value='#F2F4F8'/>
  </Style>
  <Style x:Key='DangerBtn' TargetType='Button' BasedOn='{StaticResource PrimaryBtn}'>
    <Setter Property='Background' Value='#3A2230'/>
    <Setter Property='Foreground' Value='#F87171'/>
  </Style>
  <Style x:Key='Switch' TargetType='CheckBox'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='CheckBox'>
        <Border x:Name='track' Width='46' Height='26' CornerRadius='13' Background='#3A4159'>
          <Ellipse x:Name='thumb' Width='20' Height='20' Fill='White'
                   HorizontalAlignment='Left' Margin='3,0,0,0'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsChecked' Value='True'>
            <Setter TargetName='track' Property='Background' Value='#22C55E'/>
            <Setter TargetName='thumb' Property='HorizontalAlignment' Value='Right'/>
            <Setter TargetName='thumb' Property='Margin' Value='0,0,3,0'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
  <Style x:Key='DarkTextBox' TargetType='TextBox'>
    <Setter Property='Background' Value='#171B25'/>
    <Setter Property='Foreground' Value='#F2F4F8'/>
    <Setter Property='BorderBrush' Value='#2E3448'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='10,8'/>
    <Setter Property='FontSize' Value='14'/>
    <Setter Property='CaretBrush' Value='White'/>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Width' Value='10'/>
    <Setter Property='Template'><Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Grid Background='Transparent'>
          <Track x:Name='PART_Track' IsDirectionReversed='True'>
            <Track.DecreaseRepeatButton>
              <RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/>
            </Track.DecreaseRepeatButton>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'>
                    <Border x:Name='thumbBd' Background='#3A4159' CornerRadius='5' Margin='2,0'/>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'>
                        <Setter TargetName='thumbBd' Property='Background' Value='#55617F'/>
                      </Trigger>
                      <Trigger Property='IsDragging' Value='True'>
                        <Setter TargetName='thumbBd' Property='Background' Value='#6B92FF'/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
            <Track.IncreaseRepeatButton>
              <RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/>
            </Track.IncreaseRepeatButton>
          </Track>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property='Orientation' Value='Horizontal'>
            <Setter Property='Width' Value='Auto'/>
            <Setter Property='Height' Value='10'/>
            <Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value></Setter>
  </Style>
</ResourceDictionary>";
            ResourceDictionary rd =
                (ResourceDictionary)XamlReader.Parse(xaml);
            foreach (object key in rd.Keys) Resources[key] = rd[key];
        }

        private TextBlock Text(string s, double size, Brush color, bool bold)
        {
            TextBlock t = new TextBlock();
            t.Text = s; t.FontSize = size; t.Foreground = color;
            if (bold) t.FontWeight = FontWeights.SemiBold;
            t.TextWrapping = TextWrapping.Wrap;
            return t;
        }

        private Border Card(UIElement child)
        {
            Border b = new Border();
            b.Background = CardBg;
            b.BorderBrush = BorderBrush2;
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(14);
            b.Padding = new Thickness(16);
            b.Child = child;
            return b;
        }

        private Button Btn(string label, string style)
        {
            Button b = new Button();
            b.Content = label;
            b.Style = (Style)Resources[style];
            return b;
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            root.ColumnDefinitions.Add(new ColumnDefinition());
            Content = root;

            // ---- nav ----
            Border navBorder = new Border();
            navBorder.Background = Panel;
            navBorder.BorderBrush = BorderBrush2;
            navBorder.BorderThickness = new Thickness(0, 0, 1, 0);
            Grid.SetColumn(navBorder, 0);
            root.Children.Add(navBorder);

            DockPanel nav = new DockPanel();
            nav.Margin = new Thickness(14);
            navBorder.Child = nav;

            StackPanel brand = new StackPanel();
            brand.Orientation = Orientation.Horizontal;
            brand.Margin = new Thickness(2, 4, 0, 20);
            Border logo = new Border();
            logo.Width = 36; logo.Height = 36;
            logo.CornerRadius = new CornerRadius(10);
            logo.Background = Accent;
            TextBlock logoText = Text("D", 18, Brushes.White, true);
            logoText.HorizontalAlignment = HorizontalAlignment.Center;
            logoText.VerticalAlignment = VerticalAlignment.Center;
            logo.Child = logoText;
            brand.Children.Add(logo);
            StackPanel brandText = new StackPanel();
            brandText.Margin = new Thickness(10, 0, 0, 0);
            brandText.Children.Add(Text("Desktop Helper", 14.5, TextMain, true));
            brandText.Children.Add(Text("v" + HelperServer.Version + " · " +
                Environment.MachineName, 11.5, TextMuted, false));
            brand.Children.Add(brandText);
            DockPanel.SetDock(brand, Dock.Top);
            nav.Children.Add(brand);

            TextBlock foot = Text("Ctrl+Alt+Q\n紧急暂停 / 恢复", 11.5, TextMuted, false);
            foot.Margin = new Thickness(6, 0, 0, 2);
            DockPanel.SetDock(foot, Dock.Bottom);
            nav.Children.Add(foot);

            StackPanel navList = new StackPanel();
            nav.Children.Add(navList);
            AddNav(navList, "home", "概览");
            AddNav(navList, "devices", "授权设备");
            AddNav(navList, "logs", "活动日志");
            AddNav(navList, "test", "连接测试");
            AddNav(navList, "settings", "设置");

            // ---- pages ----
            pageHost = new Grid();
            Grid.SetColumn(pageHost, 1);
            root.Children.Add(pageHost);
            pages["home"] = BuildHome();
            pages["devices"] = BuildDevices();
            pages["logs"] = BuildLogs();
            pages["test"] = BuildTest();
            pages["settings"] = BuildSettings();
            foreach (FrameworkElement p in pages.Values)
            {
                p.Visibility = Visibility.Collapsed;
                pageHost.Children.Add(p);
            }
            ShowPage("home", false);
        }

        private void AddNav(StackPanel host, string key, string label)
        {
            Button b = Btn(label, "NavBtn");
            b.Tag = key;
            b.Click += delegate { ShowPage(key, true); };
            navButtons[key] = b;
            host.Children.Add(b);
        }

        public void ShowPage(string key, bool animate)
        {
            currentPage = key;
            foreach (KeyValuePair<string, Button> kv in navButtons)
            {
                bool on = kv.Key == key;
                kv.Value.Background = on ? Brush("#262C3E") : Brushes.Transparent;
                kv.Value.Foreground = on ? TextMain : TextMuted;
                kv.Value.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            foreach (KeyValuePair<string, FrameworkElement> kv in pages)
                kv.Value.Visibility = kv.Key == key
                    ? Visibility.Visible : Visibility.Collapsed;
            if (key == "devices") RefreshDevices();
            if (key == "logs") RefreshLogs();
            if (key == "settings") RefreshSettings();
            if (key == "home") RefreshOverview();
            if (animate)
            {
                FrameworkElement page = pages[key];
                page.Opacity = 0;
                TranslateTransform tt = new TranslateTransform(0, 8);
                page.RenderTransform = tt;
                DoubleAnimation fade = new DoubleAnimation(0, 1,
                    new Duration(TimeSpan.FromMilliseconds(240)));
                DoubleAnimation slide = new DoubleAnimation(8, 0,
                    new Duration(TimeSpan.FromMilliseconds(240)));
                page.BeginAnimation(UIElement.OpacityProperty, fade);
                tt.BeginAnimation(TranslateTransform.YProperty, slide);
            }
        }

        private ScrollViewer PageScroll(StackPanel content)
        {
            content.Margin = new Thickness(26, 22, 26, 26);
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            sv.Content = content;
            return sv;
        }

        private StackPanel PageHead(string title, string sub)
        {
            StackPanel head = new StackPanel();
            head.Margin = new Thickness(0, 0, 0, 16);
            head.Children.Add(Text(title, 23, TextMain, true));
            TextBlock s = Text(sub, 13, TextMuted, false);
            s.Margin = new Thickness(0, 4, 0, 0);
            head.Children.Add(s);
            return head;
        }

        // ================= overview =================
        private FrameworkElement BuildHome()
        {
            StackPanel page = new StackPanel();
            page.Children.Add(PageHead("概览",
                "只有授权名单里的 Tailscale 设备能操控这台笔记本"));

            Grid heroGrid = new Grid();
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition());
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            statusDot = new Border();
            statusDot.Width = 14; statusDot.Height = 14;
            statusDot.CornerRadius = new CornerRadius(7);
            statusDot.Background = Green;
            statusDot.VerticalAlignment = VerticalAlignment.Center;
            statusDot.Margin = new Thickness(2, 0, 14, 0);
            Grid.SetColumn(statusDot, 0);
            heroGrid.Children.Add(statusDot);
            StackPanel heroText = new StackPanel();
            statusTitle = Text("正在运行", 20, TextMain, true);
            statusSub = Text("", 13, TextMuted, false);
            statusSub.Margin = new Thickness(0, 4, 0, 0);
            heroText.Children.Add(statusTitle);
            heroText.Children.Add(statusSub);
            Grid.SetColumn(heroText, 1);
            heroGrid.Children.Add(heroText);
            StackPanel heroBtns = new StackPanel();
            heroBtns.Orientation = Orientation.Horizontal;
            heroBtns.VerticalAlignment = VerticalAlignment.Center;
            pauseBtn = Btn("暂停操控", "DangerBtn");
            pauseBtn.Click += delegate { Native.SetPaused(!Native.IsPaused); };
            serviceBtn = Btn("停止服务", "GhostBtn");
            serviceBtn.Margin = new Thickness(10, 0, 0, 0);
            serviceBtn.Click += delegate
            {
                if (server.IsRunning) server.Stop();
                else server.Start();
                RefreshOverview();
            };
            heroBtns.Children.Add(pauseBtn);
            heroBtns.Children.Add(serviceBtn);
            Grid.SetColumn(heroBtns, 2);
            heroGrid.Children.Add(heroBtns);
            page.Children.Add(Card(heroGrid));

            Grid cards = new Grid();
            cards.Margin = new Thickness(0, 14, 0, 0);
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) cards.ColumnDefinitions.Add(
                    new ColumnDefinition { Width = new GridLength(12) });
                cards.ColumnDefinitions.Add(new ColumnDefinition());
            }
            cardScreen = StatCard(cards, 0, "屏幕");
            cardScale = StatCard(cards, 2, "显示缩放");
            cardDevices = StatCard(cards, 4, "授权设备");
            cardRecent = StatCard(cards, 6, "最近活动");
            page.Children.Add(cards);

            Border banner = new Border();
            banner.Background = Brush("#C62020");
            banner.CornerRadius = new CornerRadius(12);
            banner.Padding = new Thickness(14, 11, 14, 11);
            banner.Margin = new Thickness(0, 14, 0, 0);
            TextBlock bannerText = Text(
                "Muse 正在操控键盘鼠标，请勿操作 · Ctrl+Alt+Q 紧急暂停",
                13.5, Brushes.White, true);
            bannerText.HorizontalAlignment = HorizontalAlignment.Center;
            banner.Child = bannerText;
            page.Children.Add(banner);
            TextBlock bannerNote = Text(
                "上方是操控时屏幕顶部红框的样式预览；红框会自动适配分辨率与缩放。",
                12, TextMuted, false);
            bannerNote.Margin = new Thickness(2, 8, 0, 0);
            page.Children.Add(bannerNote);

            TextBlock recentHead = Text("最近活动", 15.5, TextMain, true);
            recentHead.Margin = new Thickness(0, 20, 0, 10);
            page.Children.Add(recentHead);
            recentList = new StackPanel();
            page.Children.Add(recentList);
            return PageScroll(page);
        }

        private TextBlock StatCard(Grid host, int col, string label)
        {
            StackPanel inner = new StackPanel();
            inner.Children.Add(Text(label, 12, TextMuted, false));
            TextBlock value = Text("-", 17, TextMain, true);
            value.Margin = new Thickness(0, 6, 0, 0);
            inner.Children.Add(value);
            Border card = Card(inner);
            Grid.SetColumn(card, col);
            host.Children.Add(card);
            return value;
        }

        private Border ActivityRow(ActivityItem a)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Border avatar = new Border();
            avatar.Width = 36; avatar.Height = 36;
            avatar.CornerRadius = new CornerRadius(11);
            avatar.Background = Brush("#262C3E");
            TextBlock at = Text(a.Client.Length > 0
                ? a.Client.Substring(0, 1).ToUpperInvariant() : "?",
                15, TextMain, true);
            at.HorizontalAlignment = HorizontalAlignment.Center;
            at.VerticalAlignment = VerticalAlignment.Center;
            avatar.Child = at;
            Grid.SetColumn(avatar, 0);
            g.Children.Add(avatar);
            StackPanel mid = new StackPanel();
            mid.Margin = new Thickness(12, 0, 0, 0);
            string title = a.Result == "auth_failed"
                ? "未授权尝试（已拒绝）" : a.Client;
            mid.Children.Add(Text(title, 14, a.Result == "auth_failed" ? Red : TextMain, true));
            mid.Children.Add(Text(a.Action + " · " + a.Source + " · " + a.Result +
                (a.Channel.Length > 0 ? " · via " + a.Channel : ""),
                12, TextMuted, false));
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            TextBlock time = Text(a.Time.ToString("MM-dd HH:mm"), 12, TextMuted, false);
            time.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(time, 2);
            g.Children.Add(time);
            Border row = Card(g);
            row.Padding = new Thickness(13);
            row.Margin = new Thickness(0, 0, 0, 9);
            return row;
        }

        public void RefreshOverview()
        {
            cfg = ConfigStore.Load();
            bool paused = Native.IsPaused;
            if (paused)
            {
                statusTitle.Text = "已暂停";
                statusSub.Text = "远程操控已暂停，按 Ctrl+Alt+Q 或点「恢复操控」继续";
                statusDot.Background = Amber;
                pauseBtn.Content = "恢复操控";
            }
            else if (server.IsRunning)
            {
                statusTitle.Text = "正在运行";
                statusSub.Text = "监听 " + server.BindIp + ":" + server.Port +
                    " · 仅 Tailscale 私网 · 自 " +
                    server.StartedAt.ToString("HH:mm") + " 起";
                statusDot.Background = Green;
                pauseBtn.Content = "暂停操控";
            }
            else
            {
                statusTitle.Text = "服务未运行";
                statusSub.Text = server.LastError != null
                    ? server.LastError : "点「启动服务」开始监听";
                statusDot.Background = Red;
                pauseBtn.Content = "暂停操控";
            }
            serviceBtn.Content = server.IsRunning ? "停止服务" : "启动服务";
            pauseBtn.IsEnabled = server.IsRunning;

            System.Drawing.Rectangle vs =
                System.Windows.Forms.SystemInformation.VirtualScreen;
            cardScreen.Text = vs.Width + "×" + vs.Height;
            double scale = 100;
            try
            {
                using (System.Drawing.Graphics g =
                    System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                    scale = Math.Round(g.DpiX / 96.0 * 100);
            }
            catch { }
            cardScale.Text = scale + "%";
            int enabled = 0;
            foreach (ClientEntry c in cfg.Clients) if (c.Enabled) enabled++;
            cardDevices.Text = enabled + " 台启用 / 共 " + cfg.Clients.Count + " 台";
            if (server.Recent.Count > 0)
            {
                ActivityItem last = server.Recent[server.Recent.Count - 1];
                cardRecent.Text = last.Time.ToString("HH:mm") + " " + last.Action +
                    (last.Channel.Length > 0 ? " · " + last.Channel : "");
            }
            else cardRecent.Text = "暂无";

            recentList.Children.Clear();
            int shown = 0;
            for (int i = server.Recent.Count - 1; i >= 0 && shown < 5; i--, shown++)
                recentList.Children.Add(ActivityRow(server.Recent[i]));
            if (shown == 0)
                recentList.Children.Add(Text("还没有活动记录。", 13, TextMuted, false));
        }

        // ================= devices =================
        private FrameworkElement BuildDevices()
        {
            StackPanel page = new StackPanel();
            Grid head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel headText = PageHead("授权设备",
                "保存后下一次连接立即生效，不用重启服务");
            Grid.SetColumn(headText, 0);
            head.Children.Add(headText);
            Button add = Btn("＋ 添加设备", "PrimaryBtn");
            add.VerticalAlignment = VerticalAlignment.Top;
            add.Click += delegate { EditDevice(null); };
            Grid.SetColumn(add, 1);
            head.Children.Add(add);
            page.Children.Add(head);
            deviceNotice = Text("", 13, Amber, false);
            deviceNotice.Margin = new Thickness(0, 0, 0, 12);
            deviceNotice.Visibility = Visibility.Collapsed;
            page.Children.Add(deviceNotice);
            deviceList = new StackPanel();
            page.Children.Add(deviceList);
            return PageScroll(page);
        }

        private void RefreshDevices()
        {
            cfg = ConfigStore.Load();
            deviceList.Children.Clear();
            if (cfg.Clients.Count == 0)
            {
                deviceNotice.Text = "还没有授权设备。点右上角「添加设备」，把 Muse 的 Tailscale 地址加进来。";
                deviceNotice.Visibility = Visibility.Visible;
            }
            else deviceNotice.Visibility = Visibility.Collapsed;

            foreach (ClientEntry c in cfg.Clients)
            {
                ClientEntry entry = c;
                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Border avatar = new Border();
                avatar.Width = 40; avatar.Height = 40;
                avatar.CornerRadius = new CornerRadius(12);
                avatar.Background = Brush("#262C3E");
                TextBlock at = Text(entry.Name.Length > 0
                    ? entry.Name.Substring(0, 1).ToUpperInvariant() : "?",
                    16, TextMain, true);
                at.HorizontalAlignment = HorizontalAlignment.Center;
                at.VerticalAlignment = VerticalAlignment.Center;
                avatar.Child = at;
                Grid.SetColumn(avatar, 0);
                g.Children.Add(avatar);
                StackPanel mid = new StackPanel();
                mid.Margin = new Thickness(13, 0, 0, 0);
                mid.Children.Add(Text(entry.Name, 15, TextMain, true));
                string seen = "尚无活动";
                DateTime t;
                if (server.LastSeen.TryGetValue(entry.Name, out t))
                    seen = "最近活动 " + t.ToString("MM-dd HH:mm");
                mid.Children.Add(Text(entry.Ip + " · " + seen, 12.5, TextMuted, false));
                Grid.SetColumn(mid, 1);
                g.Children.Add(mid);

                TextBlock state = Text(entry.Enabled ? "已启用" : "已停用",
                    12.5, entry.Enabled ? Green : TextMuted, true);
                state.VerticalAlignment = VerticalAlignment.Center;
                state.Margin = new Thickness(0, 0, 12, 0);
                Grid.SetColumn(state, 2);
                g.Children.Add(state);

                CheckBox toggle = new CheckBox();
                toggle.Style = (Style)Resources["Switch"];
                toggle.IsChecked = entry.Enabled;
                toggle.VerticalAlignment = VerticalAlignment.Center;
                toggle.Click += delegate
                {
                    HelperConfig fresh = ConfigStore.Load();
                    foreach (ClientEntry e in fresh.Clients)
                        if (e.Ip == entry.Ip) e.Enabled = toggle.IsChecked == true;
                    ConfigStore.Save(fresh);
                    RefreshDevices();
                    RefreshOverview();
                };
                Grid.SetColumn(toggle, 3);
                g.Children.Add(toggle);

                Button rename = Btn("改名", "GhostBtn");
                rename.Margin = new Thickness(12, 0, 0, 0);
                rename.Click += delegate { EditDevice(entry); };
                Grid.SetColumn(rename, 4);
                g.Children.Add(rename);

                Button del = Btn("删除", "DangerBtn");
                del.Margin = new Thickness(9, 0, 0, 0);
                del.Click += delegate
                {
                    if (!ConfirmDark("确认删除",
                        "删除授权设备「" + entry.Name + "」（" + entry.Ip +
                        "）？删除后它将无法再操控这台笔记本。",
                        "删除")) return;
                    HelperConfig fresh = ConfigStore.Load();
                    fresh.Clients.RemoveAll(delegate(ClientEntry e)
                    { return e.Ip == entry.Ip; });
                    ConfigStore.Save(fresh);
                    RefreshDevices();
                    RefreshOverview();
                };
                Grid.SetColumn(del, 5);
                g.Children.Add(del);

                Border row = Card(g);
                row.Margin = new Thickness(0, 0, 0, 10);
                deviceList.Children.Add(row);
            }
        }

        // Dark confirm dialog; the system MessageBox is light-themed
        // and clashes with the window (owner feedback 2026-12-31).
        private bool ConfirmDark(string title, string message,
            string okLabel)
        {
            Window dlg = new Window();
            dlg.Title = title;
            dlg.Width = 420; dlg.Height = 210;
            dlg.Background = Bg;
            dlg.FontFamily = FontFamily;
            dlg.Owner = this;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dlg.ResizeMode = ResizeMode.NoResize;
            ApplyDarkTitleBar(dlg);

            StackPanel body = new StackPanel();
            body.Margin = new Thickness(24);
            TextBlock msg = Text(message, 14, TextMain, false);
            msg.LineHeight = 22;
            body.Children.Add(msg);
            StackPanel btns = new StackPanel();
            btns.Orientation = Orientation.Horizontal;
            btns.HorizontalAlignment = HorizontalAlignment.Right;
            btns.Margin = new Thickness(0, 24, 0, 0);
            Button cancel = Btn("取消", "GhostBtn");
            cancel.Click += delegate { dlg.DialogResult = false; };
            Button ok = Btn(okLabel, "DangerBtn");
            ok.Margin = new Thickness(10, 0, 0, 0);
            ok.Click += delegate { dlg.DialogResult = true; };
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            body.Children.Add(btns);
            dlg.Content = body;
            return dlg.ShowDialog() == true;
        }

        private void EditDevice(ClientEntry existing)
        {
            Window dlg = new Window();
            dlg.Title = existing == null ? "添加授权设备" : "修改设备";
            dlg.Width = 420; dlg.Height = existing == null ? 330 : 300;
            dlg.Background = Bg;
            dlg.FontFamily = FontFamily;
            dlg.Owner = this;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dlg.ResizeMode = ResizeMode.NoResize;
            ApplyDarkTitleBar(dlg);

            StackPanel body = new StackPanel();
            body.Margin = new Thickness(24);
            body.Children.Add(Text(existing == null
                ? "把 Muse 的 Tailscale 地址加进白名单"
                : "修改设备名称", 16, TextMain, true));
            TextBlock nameLabel = Text("设备名称", 12.5, TextMuted, false);
            nameLabel.Margin = new Thickness(0, 18, 0, 6);
            body.Children.Add(nameLabel);
            TextBox nameBox = new TextBox();
            nameBox.Style = (Style)Resources["DarkTextBox"];
            nameBox.Text = existing != null ? existing.Name : "";
            body.Children.Add(nameBox);
            TextBox ipBox = null;
            if (existing == null)
            {
                TextBlock ipLabel = Text("Tailscale 地址（100.64–100.127 开头）",
                    12.5, TextMuted, false);
                ipLabel.Margin = new Thickness(0, 14, 0, 6);
                body.Children.Add(ipLabel);
                ipBox = new TextBox();
                ipBox.Style = (Style)Resources["DarkTextBox"];
                body.Children.Add(ipBox);
            }
            TextBlock error = Text("", 12.5, Red, false);
            error.Margin = new Thickness(0, 12, 0, 0);
            body.Children.Add(error);
            StackPanel btns = new StackPanel();
            btns.Orientation = Orientation.Horizontal;
            btns.HorizontalAlignment = HorizontalAlignment.Right;
            btns.Margin = new Thickness(0, 16, 0, 0);
            Button cancel = Btn("取消", "GhostBtn");
            cancel.Click += delegate { dlg.Close(); };
            Button save = Btn("保存", "PrimaryBtn");
            save.Margin = new Thickness(10, 0, 0, 0);
            save.Click += delegate
            {
                string name = nameBox.Text.Trim();
                if (name.Length == 0) { error.Text = "名称不能为空。"; return; }
                HelperConfig fresh = ConfigStore.Load();
                foreach (ClientEntry e in fresh.Clients)
                {
                    if (existing != null && e.Ip == existing.Ip) continue;
                    if (e.Name == name)
                    { error.Text = "已有同名设备「" + name + "」。"; return; }
                }
                if (existing == null)
                {
                    string ip = ipBox.Text.Trim();
                    if (!ConfigStore.IsTailnetIp(ip))
                    { error.Text = "这不是 Tailscale 地址（100.64.0.0/10）。"; return; }
                    foreach (ClientEntry e in fresh.Clients)
                        if (e.Ip == ip)
                        { error.Text = "地址 " + ip + " 已在名单里。"; return; }
                    ClientEntry c = new ClientEntry();
                    c.Name = name; c.Ip = ip; c.Enabled = true;
                    c.Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    fresh.Clients.Add(c);
                }
                else
                {
                    foreach (ClientEntry e in fresh.Clients)
                        if (e.Ip == existing.Ip) e.Name = name;
                }
                ConfigStore.Save(fresh);
                dlg.Close();
                RefreshDevices();
                RefreshOverview();
            };
            btns.Children.Add(cancel);
            btns.Children.Add(save);
            body.Children.Add(btns);
            dlg.Content = body;
            dlg.ShowDialog();
        }

        // ================= log =================
        private FrameworkElement BuildLogs()
        {
            StackPanel page = new StackPanel();
            Grid head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel headText = PageHead("活动日志",
                "记录时间、设备、来源地址和动作类型，不记录打字内容");
            Grid.SetColumn(headText, 0);
            head.Children.Add(headText);
            Button open = Btn("打开日志文件", "GhostBtn");
            open.VerticalAlignment = VerticalAlignment.Top;
            open.Click += delegate
            {
                try { Process.Start("notepad.exe", "\"" + Paths.Log + "\""); }
                catch { }
            };
            Grid.SetColumn(open, 1);
            head.Children.Add(open);
            page.Children.Add(head);
            logList = new StackPanel();
            Border box = Card(logList);
            page.Children.Add(box);
            FrameworkElement scroll = PageScroll(page);
            logScroll = (ScrollViewer)scroll;
            return scroll;
        }

        private static string FormatLog(ActivityItem a)
        {
            return a.Time.ToString("yyyy-MM-dd HH:mm:ss") + "  client=" +
                a.Client + "  source=" + a.Source + "  action=" + a.Action +
                "  result=" + a.Result;
        }

        private void AppendLogLine(string line, bool danger)
        {
            TextBlock t = Text(line, 12.5, danger ? Red : TextMuted, danger);
            t.FontFamily = new FontFamily("Consolas, Microsoft YaHei UI");
            t.Margin = new Thickness(0, 2, 0, 2);
            logList.Children.Add(t);
            while (logList.Children.Count > 200)
                logList.Children.RemoveAt(0);
            if (currentPage == "logs" && logScroll != null)
                logScroll.ScrollToEnd();
        }

        private void RefreshLogs()
        {
            logList.Children.Clear();
            try
            {
                if (File.Exists(Paths.Log))
                {
                    string[] lines = File.ReadAllLines(Paths.Log,
                        System.Text.Encoding.UTF8);
                    for (int i = Math.Max(0, lines.Length - 120);
                         i < lines.Length; i++)
                        AppendLogLine(lines[i],
                            lines[i].Contains("result=auth_failed"));
                }
            }
            catch { }
            if (logList.Children.Count == 0)
                AppendLogLine("暂无日志。", false);
            if (logScroll != null) logScroll.ScrollToEnd();
        }

        // ================= self test =================
        private FrameworkElement BuildTest()
        {
            StackPanel page = new StackPanel();
            Grid head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel headText = PageHead("连接测试",
                "一键自检服务、授权、截图、提示框和暂停热键");
            Grid.SetColumn(headText, 0);
            head.Children.Add(headText);
            testBtn = Btn("一键自检", "PrimaryBtn");
            testBtn.VerticalAlignment = VerticalAlignment.Top;
            testBtn.Click += delegate { RunSelfTest(); };
            Grid.SetColumn(testBtn, 1);
            head.Children.Add(testBtn);
            page.Children.Add(head);
            testList = new StackPanel();
            page.Children.Add(testList);
            TextBlock note = Text(
                "自检会在屏幕顶部短暂显示一次红色提示框，确认它完整不裁切。",
                12.5, TextMuted, false);
            note.Margin = new Thickness(2, 6, 0, 0);
            page.Children.Add(note);
            return PageScroll(page);
        }

        private void TestRow(string name, bool ok, string detail)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            TextBlock mark = Text(ok ? "✓" : "✗", 16, ok ? Green : Red, true);
            mark.Margin = new Thickness(0, 0, 12, 0);
            mark.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(mark, 0);
            g.Children.Add(mark);
            StackPanel mid = new StackPanel();
            mid.Children.Add(Text(name, 14, TextMain, true));
            mid.Children.Add(Text(detail, 12.5, TextMuted, false));
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            Border row = Card(g);
            row.Padding = new Thickness(14);
            row.Margin = new Thickness(0, 0, 0, 9);
            testList.Children.Add(row);
        }

        private void RunSelfTest()
        {
            testBtn.IsEnabled = false;
            testList.Children.Clear();
            Thread t = new Thread(delegate()
            {
                List<Action> rows = new List<Action>();
                HelperConfig fresh = ConfigStore.Load();
                bool running = server.IsRunning;
                rows.Add(delegate { TestRow("服务监听", running, running
                    ? server.BindIp + ":" + server.Port + "（仅 Tailscale 私网）"
                    : (server.LastError ?? "服务未运行")); });
                int enabled = 0;
                foreach (ClientEntry c in fresh.Clients) if (c.Enabled) enabled++;
                int total = fresh.Clients.Count;
                rows.Add(delegate { TestRow("授权设备", enabled > 0,
                    enabled + " 台启用 / 共 " + total + " 台"); });
                string shotDetail;
                bool shotOk = false;
                try
                {
                    System.Drawing.Rectangle vs =
                        System.Windows.Forms.SystemInformation.VirtualScreen;
                    using (System.Drawing.Bitmap bmp =
                        new System.Drawing.Bitmap(vs.Width, vs.Height))
                    using (System.Drawing.Graphics g =
                        System.Drawing.Graphics.FromImage(bmp))
                        g.CopyFromScreen(vs.X, vs.Y, 0, 0, vs.Size);
                    shotOk = true;
                    shotDetail = "截图尺寸 " + vs.Width + "×" + vs.Height +
                        "，与屏幕一致，点击坐标 1:1";
                }
                catch (Exception ex) { shotDetail = "截图失败：" + ex.Message; }
                rows.Add(delegate { TestRow("截图与坐标", shotOk, shotDetail); });
                bool hotkey = Native.HotkeyInstalled;
                rows.Add(delegate { TestRow("紧急暂停热键", hotkey, hotkey
                    ? "Ctrl+Alt+Q 已注册（物理键盘）"
                    : "热键钩子未安装成功，请重启程序"); });
                bool indicator = fresh.Indicator;
                rows.Add(delegate { TestRow("操控提示框", true, indicator
                    ? "已启用，正在屏幕顶部预览一次（自适应宽高）"
                    : "已在设置中关闭"); });
                int uiNodes = -1;
                string uiDetail;
                try
                {
                    uiNodes = UiAutomation.SnapshotNodeCount("Desktop Helper");
                    uiDetail = "对自身窗口元素快照成功，修剪后 " + uiNodes + " 个节点";
                }
                catch (Exception ex) { uiDetail = "元素快照失败：" + ex.Message; }
                int uiCount = uiNodes;
                rows.Add(delegate { TestRow("元素读取（UI Automation）",
                    uiCount > 0, uiDetail); });
                string bgDetail;
                bool bgOk = false;
                try
                {
                    string logName;
                    Dictionary<string, object> p2 =
                        new Dictionary<string, object>();
                    p2["window_title"] = "Desktop Helper";
                    p2["name"] = "连接测试";
                    p2["control_type"] = "Button";
                    UiAutomation.Invoke(p2, out logName);
                    IntPtr own = Win32.FindWindowByTitle("Desktop Helper");
                    Dictionary<string, object> pm =
                        PostMessageChannel.Click(own, -50, -50, "left", false);
                    bgOk = true;
                    bgDetail = "UIA Invoke 与 PostMessage 通道可用" +
                        "（postmessage verified=" + pm["verified"] + "），" +
                        "后台优先=" + (fresh.BackgroundFirst ? "开" : "关") +
                        "，用户守卫=" + (fresh.UserGuard ? "开" : "关");
                }
                catch (Exception ex)
                { bgDetail = "后台投递自检失败：" + ex.Message; }
                rows.Add(delegate { TestRow("后台投递（不抢键鼠）",
                    bgOk, bgDetail); });
                bool cfgOk = File.Exists(Paths.Config);
                rows.Add(delegate { TestRow("配置文件", cfgOk, Paths.Config); });

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    foreach (Action r in rows) r();
                    testBtn.IsEnabled = true;
                }));
                if (indicator) Native.ShowWorkingIndicator();
            });
            t.IsBackground = true;
            t.Start();
        }

        // ================= settings =================
        private FrameworkElement BuildSettings()
        {
            StackPanel page = new StackPanel();
            page.Children.Add(PageHead("设置",
                "原来散在脚本和配置文件里的选项，全部收进这里"));

            StackPanel rows = new StackPanel();
            autostartToggle = SettingRow(rows, "开机自动启动",
                "登录 Windows 后自动运行并缩到托盘（默认关）");
            autostartToggle.Click += delegate
            {
                SetAutostart(autostartToggle.IsChecked == true);
                settingsNote.Text = autostartToggle.IsChecked == true
                    ? "已开启开机自启。" : "已关闭开机自启。";
            };
            trayToggle = SettingRow(rows, "关闭窗口时缩到托盘",
                "服务继续运行，托盘图标可暂停或退出");
            trayToggle.Click += delegate
            {
                HelperConfig fresh = ConfigStore.Load();
                fresh.CloseToTray = trayToggle.IsChecked == true;
                ConfigStore.Save(fresh);
            };
            indicatorToggle = SettingRow(rows, "操控提示框",
                "操控时屏幕顶部红框，自动适配分辨率与缩放");
            indicatorToggle.Click += delegate
            {
                HelperConfig fresh = ConfigStore.Load();
                fresh.Indicator = indicatorToggle.IsChecked == true;
                ConfigStore.Save(fresh);
                Native.IndicatorEnabled = fresh.Indicator;
            };
            backgroundToggle = SettingRow(rows, "后台优先",
                "act 动作默认走不抢鼠标键盘的通道，做不到明确报错");
            backgroundToggle.Click += delegate
            {
                HelperConfig fresh = ConfigStore.Load();
                fresh.BackgroundFirst = backgroundToggle.IsChecked == true;
                ConfigStore.Save(fresh);
            };
            guardToggle = SettingRow(rows, "用户活动守卫",
                "你正在用键鼠时，前台租约动作自动让行（阈值 1.5 秒）");
            guardToggle.Click += delegate
            {
                HelperConfig fresh = ConfigStore.Load();
                fresh.UserGuard = guardToggle.IsChecked == true;
                ConfigStore.Save(fresh);
            };
            page.Children.Add(Card(rows));

            StackPanel portRows = new StackPanel();
            Grid portGrid = new Grid();
            portGrid.ColumnDefinitions.Add(new ColumnDefinition());
            portGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            portGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel portText = new StackPanel();
            portText.Children.Add(Text("监听端口", 14.5, TextMain, true));
            portText.Children.Add(Text("默认 47821，保存后自动重启服务生效",
                12.5, TextMuted, false));
            Grid.SetColumn(portText, 0);
            portGrid.Children.Add(portText);
            portBox = new TextBox();
            portBox.Style = (Style)Resources["DarkTextBox"];
            portBox.Width = 110;
            portBox.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(portBox, 1);
            portGrid.Children.Add(portBox);
            Button portSave = Btn("保存", "PrimaryBtn");
            portSave.Margin = new Thickness(10, 0, 0, 0);
            portSave.Click += delegate
            {
                int port;
                if (!int.TryParse(portBox.Text.Trim(), out port) ||
                    port < 1024 || port > 65535)
                {
                    settingsNote.Text = "端口要在 1024–65535 之间。";
                    return;
                }
                HelperConfig fresh = ConfigStore.Load();
                fresh.Port = port;
                ConfigStore.Save(fresh);
                bool wasRunning = server.IsRunning;
                if (wasRunning) server.Stop();
                bool ok = server.Start();
                settingsNote.Text = ok
                    ? "端口已改为 " + port + "，服务已重启。"
                    : "端口已保存，但服务启动失败：" + server.LastError;
                RefreshOverview();
            };
            Grid.SetColumn(portSave, 2);
            portGrid.Children.Add(portSave);
            portRows.Children.Add(portGrid);

            Border divider = new Border();
            divider.Height = 1; divider.Background = BorderBrush2;
            divider.Margin = new Thickness(0, 14, 0, 14);
            portRows.Children.Add(divider);

            Grid hotkeyGrid = new Grid();
            hotkeyGrid.ColumnDefinitions.Add(new ColumnDefinition());
            hotkeyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel hotkeyText = new StackPanel();
            hotkeyText.Children.Add(Text("紧急暂停热键", 14.5, TextMain, true));
            hotkeyText.Children.Add(Text(
                "物理键盘按下后立即暂停全部远程操控，再按恢复",
                12.5, TextMuted, false));
            Grid.SetColumn(hotkeyText, 0);
            hotkeyGrid.Children.Add(hotkeyText);
            TextBlock hotkeyValue = Text("Ctrl+Alt+Q", 14.5, TextMain, true);
            hotkeyValue.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(hotkeyValue, 1);
            hotkeyGrid.Children.Add(hotkeyValue);
            portRows.Children.Add(hotkeyGrid);

            Border card2 = Card(portRows);
            card2.Margin = new Thickness(0, 14, 0, 0);
            page.Children.Add(card2);

            settingsNote = Text("", 13, Amber, false);
            settingsNote.Margin = new Thickness(2, 14, 0, 0);
            page.Children.Add(settingsNote);

            StackPanel links = new StackPanel();
            links.Orientation = Orientation.Horizontal;
            links.Margin = new Thickness(0, 10, 0, 0);
            Button openFolder = Btn("打开程序文件夹", "GhostBtn");
            openFolder.Click += delegate
            {
                try { Process.Start("explorer.exe", "\"" + Paths.Dir + "\""); }
                catch { }
            };
            links.Children.Add(openFolder);
            page.Children.Add(links);
            return PageScroll(page);
        }

        private CheckBox SettingRow(StackPanel host, string title, string sub)
        {
            Grid g = new Grid();
            g.Margin = new Thickness(0, 7, 0, 7);
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel text = new StackPanel();
            text.Children.Add(Text(title, 14.5, TextMain, true));
            text.Children.Add(Text(sub, 12.5, TextMuted, false));
            Grid.SetColumn(text, 0);
            g.Children.Add(text);
            CheckBox toggle = new CheckBox();
            toggle.Style = (Style)Resources["Switch"];
            toggle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(toggle, 1);
            g.Children.Add(toggle);
            host.Children.Add(g);
            return toggle;
        }

        private static string AutostartValue()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return key == null ? null :
                        key.GetValue("DesktopHelper") as string;
            }
            catch { return null; }
        }

        private static void SetAutostart(bool on)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (on)
                    key.SetValue("DesktopHelper",
                        "\"" + Process.GetCurrentProcess().MainModule.FileName +
                        "\" --tray");
                else key.DeleteValue("DesktopHelper", false);
            }
        }

        private void RefreshSettings()
        {
            cfg = ConfigStore.Load();
            autostartToggle.IsChecked = AutostartValue() != null;
            trayToggle.IsChecked = cfg.CloseToTray;
            indicatorToggle.IsChecked = cfg.Indicator;
            backgroundToggle.IsChecked = cfg.BackgroundFirst;
            guardToggle.IsChecked = cfg.UserGuard;
            portBox.Text = cfg.Port.ToString();
        }

        public void RefreshAll()
        {
            RefreshOverview();
            RefreshDevices();
            RefreshLogs();
            RefreshSettings();
        }

        private void OnClosing(object sender,
            System.ComponentModel.CancelEventArgs e)
        {
            if (ReallyExit) return;
            HelperConfig fresh = ConfigStore.Load();
            if (fresh.CloseToTray)
            {
                e.Cancel = true;
                Hide();
            }
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }
    }
}
