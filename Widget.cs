using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using D = System.Drawing;
using Forms = System.Windows.Forms;

namespace StockWidget
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int State, Flags, Color, Animation; }
        [StructLayout(LayoutKind.Sequential)]
        struct CompositionAttribute { public int Attribute; public IntPtr Data; public UIntPtr Size; }
        [DllImport("user32.dll")]
        static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionAttribute attribute);

        internal static bool EnableBackdropBlur(IntPtr hwnd)
        {
            const int blurBehind = 3, accentPolicyAttribute = 19;
            var policy = new AccentPolicy { State = blurBehind };
            int size = Marshal.SizeOf(policy);
            var buffer = Marshal.AllocHGlobal(size);
            try {
                Marshal.StructureToPtr(policy, buffer, false);
                var attribute = new CompositionAttribute { Attribute = accentPolicyAttribute, Data = buffer, Size = (UIntPtr)size };
                return SetWindowCompositionAttribute(hwnd, ref attribute);
            }
            catch (EntryPointNotFoundException) { return false; }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] internal static extern int SetWindowLong(IntPtr hwnd, int index, int style);
        [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(D.Point p);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int count);
        internal static bool InTray(D.Point p)
        {
            var name = new System.Text.StringBuilder(128);
            GetClassName(GetAncestor(WindowFromPoint(p), 2), name, name.Capacity);
            return new[] { "NotifyIconOverflowWindow", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TopLevelWindowForOverflowXamlIsland" }.Contains(name.ToString());
        }
    }

    internal sealed class Tray : IDisposable
    {
        readonly Forms.NotifyIcon icon = new Forms.NotifyIcon();
        readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        readonly D.Icon glyph;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        readonly Window popup;
        readonly StackPanel rows = new StackPanel();
        readonly Dictionary<string, TextBlock> prices = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, TextBlock> changes = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, TextBlock> labels = new Dictionary<string, TextBlock>();
        Dictionary<string, Quote> cache = new Dictionary<string, Quote>();
        List<Stock> stocks;
        Window editor;
        int revision;
        bool pending, disposed;
        bool showChange;
        DateTime trayDismissed;
        D.Point dismissalPoint;

        static SolidColorBrush Ink(string hex) { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex); }
        static D.Icon MakeIcon()
        {
            using (var image = new D.Bitmap(32, 32))
            using (var g = D.Graphics.FromImage(image)) {
                g.SmoothingMode = D.Drawing2D.SmoothingMode.AntiAlias;
                using (var bg = new D.SolidBrush(D.Color.FromArgb(255, 85, 96, 107)))
                using (var rim = new D.Pen(D.Color.FromArgb(215, 216, 222, 225), 1.7f))
                using (var line = new D.Pen(D.Color.FromArgb(240, 244, 245), 2.7f)) {
                    g.FillEllipse(bg, 3, 3, 26, 26); g.DrawEllipse(rim, 3, 3, 26, 26);
                    line.StartCap = line.EndCap = D.Drawing2D.LineCap.Round;
                    g.DrawLine(line, 10, 13, 22, 13); g.DrawLine(line, 10, 19, 18, 19);
                }
                var handle = image.GetHicon();
                try { using (var native = D.Icon.FromHandle(handle)) return (D.Icon)native.Clone(); }
                finally { Native.DestroyIcon(handle); }
            }
        }
        public Tray()
        {
            stocks = Watchlist.Load(out showChange);
            popup = new Window { Title = "速览", SizeToContent = SizeToContent.WidthAndHeight, MaxHeight = 340,
                ShowInTaskbar = false, Topmost = true, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true, Background = Brushes.Transparent, Foreground = Ink("#E0E0E0"),
                FontFamily = new FontFamily("Segoe UI"), UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.Manual };
            var surface = new Border { CornerRadius = new CornerRadius(3), Background = Ink("#191919"),
                BorderBrush = Ink("#20FFFFFF"), BorderThickness = new Thickness(1), Padding = new Thickness(3, 1, 3, 1),
                Child = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } };
            popup.Content = surface;
            popup.SourceInitialized += delegate {
                var hwnd = new WindowInteropHelper(popup).Handle;
                Native.SetWindowLong(hwnd, -20, Native.GetWindowLong(hwnd, -20) | 0x80);
                var transparency = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 1);
                if (!SystemParameters.HighContrast && Convert.ToInt32(transparency) != 0 && Native.EnableBackdropBlur(hwnd))
                    surface.Background = Ink("#AD080808");
            };
            popup.Deactivated += delegate {
                if (!popup.IsVisible) return;
                var p = Forms.Cursor.Position;
                if (Native.InTray(p)) { trayDismissed = DateTime.UtcNow; dismissalPoint = p; }
                popup.Hide();
            };
            popup.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) popup.Hide(); };
            menu.Items.Add("管理自选…", null, delegate { OpenEditor(); });
            var changeOption = new Forms.ToolStripMenuItem("显示涨跌幅") { Checked = showChange };
            changeOption.Click += delegate {
                try { Watchlist.Save(stocks, !showChange); }
                catch (Exception ex) { MessageBox.Show("无法保存显示设置。" + ex.Message, "速览"); return; }
                showChange = !showChange; changeOption.Checked = showChange; ApplyChangeVisibility();
            };
            menu.Items.Add(changeOption);
            menu.Items.Add("退出", null, delegate { Application.Current.Shutdown(); });
            menu.Opening += delegate { popup.Hide(); };
            glyph = MakeIcon(); icon.Icon = glyph; icon.Text = "速览"; icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object sender, Forms.MouseEventArgs e) {
                if (e.Button == Forms.MouseButtons.Left) Toggle();
            };
            BuildRows();
            icon.Visible = true;
            timer.Tick += delegate { Update(); };
            timer.Start(); Update();
        }
        void BuildRows()
        {
            rows.Children.Clear(); prices.Clear(); labels.Clear(); changes.Clear();
            foreach (var s in stocks) {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var label = new TextBlock { Text = s.Initials.Length > 0 ? s.Initials : "…", FontSize = 11, Opacity = .82,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
                var price = new TextBlock { Text = "—", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                Typography.SetNumeralAlignment(price, FontNumeralAlignment.Tabular);
                AutomationProperties.SetAutomationId(label, "Initials"); AutomationProperties.SetAutomationId(price, "Price");
                row.Children.Add(label); row.Children.Add(price); rows.Children.Add(row);
                var change = new TextBlock { Text = "—", FontSize = 11, Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Typography.SetNumeralAlignment(change, FontNumeralAlignment.Tabular);
                AutomationProperties.SetAutomationId(change, "Change"); AutomationProperties.SetHelpText(change, "涨跌幅");
                row.Children.Add(change); changes.Add(s.Code, change);
                prices.Add(s.Code, price); labels.Add(s.Code, label);
            }
            ApplyChangeVisibility();
        }
        void ApplyChangeVisibility()
        {
            foreach (var cell in changes.Values) cell.Visibility = showChange ? Visibility.Visible : Visibility.Collapsed;
        }
        void Display(Dictionary<string, Quote> fresh)
        {
            foreach (var s in stocks) {
                Quote q;
                bool ok = fresh.TryGetValue(s.Code, out q);
                if (ok) cache[s.Code] = q;
                if (!cache.TryGetValue(s.Code, out q)) q = new Quote { Price = "—" };
                var price = prices[s.Code]; price.Text = q.Price; price.Opacity = ok ? 1 : .48;
                price.ToolTip = (ok ? "报价时间  " : "暂未更新  ") + (q.Stamp ?? "暂无报价");
                var change = changes[s.Code]; change.Text = q.Change ?? "—"; change.Opacity = ok ? .80 : .48;
            }
        }
        async void Update()
        {
            if (pending || disposed) return;
            pending = true; int ticket = revision; var snapshot = stocks;
            try {
                Dictionary<string, Quote> data;
                try { data = await Feed.Read(snapshot.Select(s => s.Code)); }
                catch (System.Net.Http.HttpRequestException) { data = new Dictionary<string, Quote>(); }
                catch (OperationCanceledException) { data = new Dictionary<string, Quote>(); }
                if (disposed || ticket != revision) return;
                Display(data);
                foreach (var s in snapshot.Where(x => x.Initials.Length == 0)) {
                    var name = await Feed.Initials(s.Code);
                    if (disposed || ticket != revision) return;
                    s.Initials = name; labels[s.Code].Text = name;
                    try { Watchlist.Save(stocks, showChange); } catch (System.IO.IOException) { }
                }
            }
            catch (Exception) { /* Retry unresolved initials during the next scheduled refresh. */ }
            finally { if (ticket == revision) pending = false; }
        }
        void Toggle()
        {
            if (editor != null) { editor.Activate(); return; }
            if (popup.IsVisible) { popup.Hide(); return; }
            var p = Forms.Cursor.Position;
            if ((DateTime.UtcNow - trayDismissed).TotalMilliseconds < Forms.SystemInformation.DoubleClickTime &&
                Math.Abs(p.X - dismissalPoint.X) <= 5 && Math.Abs(p.Y - dismissalPoint.Y) <= 5) { trayDismissed = DateTime.MinValue; return; }
            var hwnd = new WindowInteropHelper(popup).EnsureHandle();
            var area = Forms.Screen.FromPoint(p).WorkingArea;
            var transform = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice;
            var content = (FrameworkElement)popup.Content;
            content.Measure(new Size(double.PositiveInfinity, popup.MaxHeight));
            int w = (int)Math.Ceiling(content.DesiredSize.Width * transform.M11);
            int h = (int)Math.Ceiling(content.DesiredSize.Height * transform.M22);
            var x = Math.Max(area.Left, Math.Min(area.Right - w, p.X + 12 - w));
            var y = p.Y - 12 - h;
            if (y < area.Top) y = Math.Min(area.Bottom - h, p.Y + 12);
            Native.SetWindowPos(hwnd, IntPtr.Zero, x, Math.Max(area.Top, Math.Min(area.Bottom - h, y)), 0, 0, 0x15);
            popup.Show(); Native.SetForegroundWindow(hwnd); popup.Activate();
        }

        void OpenEditor()
        {
            popup.Hide();
            if (editor != null) { editor.Activate(); return; }
            var dialog = new Window { Title = "管理自选", Width = 355, SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, FontFamily = new FontFamily("Microsoft YaHei UI"), Background = Ink("#F7F8F8") };
            editor = dialog;
            var body = new StackPanel { Margin = new Thickness(18, 14, 18, 15) }; dialog.Content = body;
            body.Children.Add(new TextBlock { Text = "股票代码", FontWeight = FontWeights.SemiBold, FontSize = 14 });
            body.Children.Add(new TextBlock { Text = "每行一只，自动取拼音首字母。也可填写“代码 缩写”。",
                Margin = new Thickness(0, 5, 0, 9), TextWrapping = TextWrapping.Wrap, Foreground = Ink("#565E64") });
            var box = new TextBox { Text = string.Join(Environment.NewLine, stocks.Select(s => (s.Code + " " + s.Initials).TrimEnd())),
                Height = 136, AcceptsReturn = true, Padding = new Thickness(8, 6, 8, 6), FontFamily = new FontFamily("Consolas"),
                FontSize = 14, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(box, "股票代码"); body.Children.Add(box);
            body.Children.Add(new TextBlock { Text = "例如 600519、hk00700 或 AAPL。删掉一行即可移除。", Margin = new Thickness(0, 6, 0, 0),
                FontSize = 11, Foreground = Ink("#596169"), TextWrapping = TextWrapping.Wrap });
            var error = new TextBlock { Foreground = Ink("#914525"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 6) };
            body.Children.Add(error);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "取消", Padding = new Thickness(12, 3, 12, 3) };
            var save = new Button { Content = "保存", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(7, 0, 0, 0) };
            buttons.Children.Add(cancel); buttons.Children.Add(save); body.Children.Add(buttons);
            cancel.Click += delegate { dialog.Close(); };
            dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) dialog.Close(); };
            save.Click += async delegate {
                if (!save.IsEnabled) return;
                save.IsEnabled = box.IsEnabled = false;
                try {
                    var entries = Watchlist.Parse(box.Text);
                    error.Text = "正在校验代码…";
                    var data = await Feed.Read(entries.Select(s => s.Code));
                    foreach (var s in entries) {
                        if (!data.ContainsKey(s.Code)) throw new FormatException("未找到代码 " + s.Code + "，请检查后重试。");
                        if (s.Initials.Length == 0) s.Initials = await Feed.Initials(s.Code);
                    }
                    if (!dialog.IsVisible) return;
                    Watchlist.Save(entries, showChange); revision++; pending = false;
                    stocks = entries; cache = data; BuildRows(); Display(data); dialog.Close();
                }
                catch (Exception ex) { error.Text = ex is FormatException ? ex.Message : "未能保存，请检查网络或稍后重试。"; }
                finally { save.IsEnabled = box.IsEnabled = true; }
            };
            dialog.Closed += delegate { editor = null; };
            dialog.Show(); dialog.Activate(); box.Focus();
        }
        public void Dispose()
        {
            disposed = true; timer.Stop(); icon.Visible = false; icon.Dispose(); menu.Dispose(); glyph.Dispose();
        }
    }
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            bool first;
            using (var instance = new Mutex(true, @"Local\StockWidget_6E091", out first)) {
                if (!first) return;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                // A tray-only app has no initial WPF window to install its dispatcher context.
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                using (var tray = new Tray()) app.Run();
            }
        }
    }
}
