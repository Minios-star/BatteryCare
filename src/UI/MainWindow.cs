using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;
using BatteryCare.Hardware;

namespace BatteryCare.UI
{
    public class MainWindow : Window
    {
        private readonly BatteryCareConfig _cfg;
        private readonly PolicyEngine _policy;
        private Grid _root;
        private Grid _content;
        private TextBlock _toast;
        private Border _toastBg;
        private System.Windows.Threading.DispatcherTimer _toastTimer;
        public static double ToastDurationSeconds = 3.5;
        private readonly Dictionary<string, UIElement> _pages = new Dictionary<string, UIElement>();
        private readonly Dictionary<string, Button> _navButtons = new Dictionary<string, Button>();
        private readonly List<Action<BatterySnapshot>> _statusUpdaters = new List<Action<BatterySnapshot>>();
        public Action RequestExit;
        public Action RequestRestart;
        private bool _allowClose = false;
        private bool _closed = false;
        private TextBlock _themeBadge;
        private readonly Action<BatterySnapshot, string> _statusHandler;
        private readonly Action<string> _toastHandler;
        private readonly System.Windows.Threading.DispatcherTimer _chargeApplyTimer;
        private readonly System.Windows.Threading.DispatcherTimer _timeoutApplyTimer;

        public MainWindow(BatteryCareConfig cfg, PolicyEngine policy)
        {
            _cfg = cfg;
            _policy = policy;
            Title = "BatteryCare · 电池养护中心";
            Icon = AppIcon.CreateWindowIcon();
            Width = 1020; Height = 700;
            MinWidth = 860; MinHeight = 580;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            AllowsTransparency = false;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            FontFamily = Theme.UiFont;
            Background = Theme.Brush(Theme.Bg);
            Foreground = Theme.TextBrush;
            _statusHandler = (s, status) => Post(() => UpdateStatus(s, status));
            _toastHandler = msg => Post(() => ShowToast(msg));
            _policy.OnStatus += _statusHandler;
            _policy.OnToast += _toastHandler;
            // 拖动滑块时立即更新界面与配置，稳定 650 ms 后才提交一次硬件/Windows 设置。
            _chargeApplyTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            _chargeApplyTimer.Tick += (s, e) =>
            {
                _chargeApplyTimer.Stop();
                if (!_closed && _cfg.NativeEcLimitEnabled) _policy.ApplyHardwareLimit(false);
            };
            _timeoutApplyTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            _timeoutApplyTimer.Tick += (s, e) =>
            {
                _timeoutApplyTimer.Stop();
                if (!_closed) _policy.ApplyPowerTimeouts();
            };
            Build();
            Theme.ApplyWindowEffect(this);
            Loaded += (s, e) => Theme.ApplyWindowEffect(this);
            StateChanged += (s, e) =>
            {
                if (_maxGlyph != null)
                    Theme.SetCaptionGlyph(_maxGlyph, WindowState == WindowState.Maximized ? "restore" : "max");
                Theme.ApplyWindowEffect(this);
            };
            Closing += (s, e) =>
            {
                if (_allowClose) return;
                e.Cancel = true;
                HandleCloseRequest();
            };
            Closed += (s, e) =>
            {
                if (_closed) return;
                _closed = true;
                _policy.OnStatus -= _statusHandler;
                _policy.OnToast -= _toastHandler;
                FlushPendingChanges();
                if (_toastTimer != null) { _toastTimer.Stop(); _toastTimer = null; }
            };
        }

        private Button _maxGlyph;

        private static void StyleChoice(Button button, bool selected)
        {
            button.Background = Theme.Brush(selected ? Theme.Accent : Theme.Subtle);
            button.Foreground = selected ? Brushes.White : Theme.TextBrush;
        }

        private void Post(Action action)
        {
            if (_closed) return;
            // 回调可能在窗口关闭后才被调度；必须在真正执行时再检查一次，旧状态不能写回已销毁的控件。
            try { Dispatcher.BeginInvoke(new Action(() => { if (!_closed) action(); })); }
            catch (InvalidOperationException) { }
            catch (System.Threading.Tasks.TaskCanceledException) { }
        }

        private void ScheduleChargeApply()
        {
            if (_closed) return;
            _chargeApplyTimer.Stop();
            _chargeApplyTimer.Start();
        }

        private void ScheduleTimeoutApply()
        {
            if (_closed) return;
            _timeoutApplyTimer.Stop();
            _timeoutApplyTimer.Start();
        }

        // 实际关闭窗口（退出或重启软件）前，把仍在防抖窗口里的最后一次调整提交掉。
        private void FlushPendingChanges()
        {
            if (_chargeApplyTimer.IsEnabled)
            {
                _chargeApplyTimer.Stop();
                if (_cfg.NativeEcLimitEnabled) _policy.ApplyHardwareLimit(false);
            }
            if (_timeoutApplyTimer.IsEnabled)
            {
                _timeoutApplyTimer.Stop();
                _policy.ApplyPowerTimeouts();
            }
        }

        private void Build()
        {
            _root = new Grid();
            _root.Background = Theme.Brush(Theme.Bg);
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Content = _root;

            // Left navigation rail
            var rail = new Border
            {
                Background = Theme.Brush(Theme.Dark ? Color.FromRgb(0x20, 0x22, 0x29) : Color.FromRgb(0xEB, 0xEE, 0xF5)),
                BorderBrush = Theme.BorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 0)
            };
            var railStack = Theme.Stack(6);
            railStack.Margin = new Thickness(14, 16, 14, 16);

            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 0, 18) };
            var badge = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(11),
                Background = Theme.AccentBrush, Margin = new Thickness(0, 0, 10, 0)
            };
            badge.Child = Theme.Label("B", 18, Colors.White, FontWeights.Bold);
            ((TextBlock)badge.Child).HorizontalAlignment = HorizontalAlignment.Center;
            brand.Children.Add(badge);
            var brandText = Theme.Stack(1);
            brandText.Children.Add(Theme.Label("BatteryCare", 15, Theme.Text, FontWeights.Bold));
            brandText.Children.Add(Theme.Label("电池养护中心", 11, Theme.TextMuted));
            brand.Children.Add(brandText);
            railStack.Children.Add(brand);

            var nav = new StackPanel();
            string[] items = { "总览", "电池保护", "性能与电源", "设置" };
            foreach (var item in items)
            {
                var btn = new Button
                {
                    Content = item,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    FontFamily = Theme.UiFont, FontSize = 14,
                    Foreground = Theme.TextBrush, Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 2, 0, 2)
                };
                btn.Template = NavButtonTemplate();
                btn.Click += (s, e) => ShowPage(item, btn);
                nav.Children.Add(btn);
                _navButtons[item] = btn;
            }
            railStack.Children.Add(nav);

            var navFoot = Theme.Label("固件限充 · 本地运行", 11, Theme.TextMuted);
            navFoot.Margin = new Thickness(8, 24, 0, 0);
            railStack.Children.Add(navFoot);
            rail.Child = railStack;
            Grid.SetColumn(rail, 0);
            _root.Children.Add(rail);

            // Main column
            var main = new Grid { Background = Theme.Brush(Theme.Bg) };
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(main, 1);
            _root.Children.Add(main);

            // Custom title bar
            var titleBar = new Grid
            {
                Background = Theme.Brush(Theme.Bg),
                Margin = new Thickness(0)
            };
            titleBar.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            var titleText = Theme.Label("BatteryCare · 版本 " + AppVersion.Display, 13, Theme.TextMuted);
            var titleLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(22, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleText.Margin = new Thickness(0);
            _themeBadge = Theme.Label(Theme.Dark ? "深色主题" : "浅色主题", 11, Theme.Accent);
            _themeBadge.Margin = new Thickness(12, 0, 0, 0);
            titleLeft.Children.Add(titleText);
            titleLeft.Children.Add(_themeBadge);
            titleBar.Children.Add(titleLeft);

            var winBtns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 0, 0)
            };
            winBtns.Children.Add(Theme.CaptionButton("min", () => WindowState = WindowState.Minimized));
            _maxGlyph = Theme.CaptionButton("max", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            winBtns.Children.Add(_maxGlyph);
            winBtns.Children.Add(Theme.CaptionButton("close", () => Close(), true));
            titleBar.Children.Add(winBtns);
            Grid.SetRow(titleBar, 0);
            main.Children.Add(titleBar);

            var topRule = new Border
            {
                Background = Theme.BorderBrush,
                Height = 1,
                Opacity = 0.55,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false
            };
            titleBar.Children.Add(topRule);

            _content = new Grid { Margin = new Thickness(28, 10, 28, 24) };
            Grid.SetRow(_content, 1);
            main.Children.Add(_content);

            // Toast 提示：与主界面一致的浅色 Fluent 卡片，避免深色块与文字不可见
            _toast = new TextBlock
            {
                FontFamily = Theme.UiFont, FontSize = 13, FontWeight = FontWeights.Medium,
                Foreground = Theme.Brush(Theme.Text), TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            var toastRow = new StackPanel { Orientation = Orientation.Horizontal };
            toastRow.Children.Add(new Border
            {
                Width = 4, Height = 16, CornerRadius = new CornerRadius(2),
                Background = Theme.Brush(Theme.Accent), Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            toastRow.Children.Add(_toast);
            _toastBg = new Border
            {
                Background = Theme.Brush(Theme.Surface),
                BorderBrush = Theme.Brush(Theme.StrokeColor), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 16, 10),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 22), IsHitTestVisible = false, Opacity = 0,
                Effect = new DropShadowEffect { Color = Colors.Black, Opacity = 0.14, ShadowDepth = 3, BlurRadius = 14 }
            };
            _toastBg.Child = toastRow;
            _root.Children.Add(_toastBg);
            Grid.SetColumn(_toastBg, 1);

            _pages["总览"] = BuildOverview();
            _pages["电池保护"] = BuildProtection();
            _pages["性能与电源"] = BuildPerformanceAndPower();
            _pages["设置"] = BuildSettings();
            ((Button)nav.Children[0]).Background = Theme.Brush(Theme.Subtle);
            ShowPage("总览", (Button)nav.Children[0]);
        }

        private static ControlTemplate NavButtonTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(RelativeSourceMode.TemplatedParent) });
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.MarginProperty, new Thickness(14, 10, 14, 10));
            cp.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            cp.SetBinding(TextElement.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            cp.SetBinding(TextElement.FontFamilyProperty, new Binding("FontFamily") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            cp.SetBinding(TextElement.FontSizeProperty, new Binding("FontSize") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            b.AppendChild(cp);
            t.VisualTree = b;
            return t;
        }

        private void ShowPage(string key, Button clicked)
        {
            _content.Children.Clear();
            _content.Children.Add(_pages[key]);
            var parent = (Panel)clicked.Parent;
            foreach (UIElement child in parent.Children)
                ((Button)child).Background = Brushes.Transparent;
            clicked.Background = Theme.Brush(Theme.Subtle);
        }

        public void ShowPageByName(string key)
        {
            Button btn;
            if (!string.IsNullOrEmpty(key) && _pages.ContainsKey(key) && _navButtons.TryGetValue(key, out btn))
                ShowPage(key, btn);
        }

        public void ShowToast(string message)
        {
            if (_closed) return;
            if (_toastTimer != null) { _toastTimer.Stop(); _toastTimer = null; }
            _toast.Text = message;
            _toastBg.BeginAnimation(UIElement.OpacityProperty, null);
            _toastBg.Opacity = 1;
            _toastBg.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            _toastTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(ToastDurationSeconds) };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                _toastTimer = null;
                _toastBg.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260)));
            };
            _toastTimer.Start();
        }

        private UIElement PageShell(string title, string subtitle, UIElement body)
        {
            var stack = Theme.Stack(20);
            var header = Theme.Stack(6);
            header.Children.Add(Theme.Label(title, 24, Theme.Text, FontWeights.Bold));
            header.Children.Add(Theme.Label(subtitle, 12, Theme.TextMuted));
            stack.Children.Add(header);
            stack.Children.Add(body);
            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
            return sv;
        }

        private UIElement BuildOverview()
        {
            var wrap = Theme.Stack(18);
            var hero = Theme.Stack(18);
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Battery ring
            var ring = new Grid { Width = 150, Height = 150, Margin = new Thickness(0, 0, 24, 0) };
            var track = new Ellipse { Width = 132, Height = 132, Stroke = Theme.Brush(Theme.Subtle), StrokeThickness = 12, Fill = Brushes.Transparent };
            var arc = new ArcShape { Width = 132, Height = 132, StrokeThickness = 12, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Stroke = Theme.Brush(Theme.Green) };
            var pctText = Theme.Label("--%", 32, Theme.Text, FontWeights.Bold);
            pctText.HorizontalAlignment = HorizontalAlignment.Center;
            var subText = Theme.Label("正在读取", 11, Theme.TextMuted);
            subText.HorizontalAlignment = HorizontalAlignment.Center;
            var ringInner = Theme.Stack(0);
            ringInner.Children.Add(pctText);
            ringInner.Children.Add(subText);
            ring.Children.Add(track); ring.Children.Add(arc);
            var inner = new Viewbox { Child = ringInner, Width = 110, Height = 60 };
            ring.Children.Add(inner);
            Grid.SetColumn(ring, 0); top.Children.Add(ring);

            var info = Theme.Stack(8);
            info.Children.Add(Theme.Label("电池状态", 18, Theme.Text, FontWeights.SemiBold));
            var statusLine = Theme.Label("初始化中…", 13, Theme.TextMuted);
            var modeLine = Theme.Label("EC 原生限充检测中…", 13, Theme.Accent);
            var guardLine = Theme.Label("当前性能档位：读取中", 13, Theme.TextMuted);
            info.Children.Add(statusLine); info.Children.Add(modeLine); info.Children.Add(guardLine);
            var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var profileButtons = new List<Tuple<Button, int>>();
            foreach (var pair in new[] { Tuple.Create("静谧", 2), Tuple.Create("平衡", 1), Tuple.Create("性能", 0) })
            {
                var b = Theme.PillButton(pair.Item1, () => _policy.SetProfile(pair.Item2, true));
                b.Margin = new Thickness(0, 0, 8, 0);
                quick.Children.Add(b);
                profileButtons.Add(Tuple.Create(b, pair.Item2));
            }
            info.Children.Add(quick);
            Grid.SetColumn(info, 1); top.Children.Add(info);
            hero.Children.Add(top);

            // 电池健康指标：直接并入「电池状态」卡片，不再单独设健康报告页
            var metrics = new Grid();
            for (int i = 0; i < 4; i++)
                metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var healthLabels = new[] { "电池健康度（SOH）", "满充容量", "设计容量", "循环次数" };
            var healthValues = new TextBlock[4];
            for (int i = 0; i < 4; i++)
            {
                var cell = Theme.Stack(6);
                cell.Children.Add(Theme.Label(healthLabels[i], 12, Theme.TextMuted));
                healthValues[i] = Theme.Label("--", 18, Theme.Text, FontWeights.Bold);
                cell.Children.Add(healthValues[i]);
                var tile = new Border
                {
                    Child = cell,
                    Background = Theme.Brush(Theme.Subtle),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(16, 12, 16, 12),
                    Margin = new Thickness(0, 0, i < 3 ? 10 : 0, 0)
                };
                Grid.SetColumn(tile, i);
                metrics.Children.Add(tile);
            }
            hero.Children.Add(metrics);
            wrap.Children.Add(Theme.Card(hero, 24, padding: new Thickness(24)));

            _statusUpdaters.Add(s =>
            {
                pctText.Text = s.BatteryPresent ? s.ChargePercent + "%" : "--";
                arc.Percent = s.ChargePercent;
                arc.Stroke = Theme.Brush(s.ChargePercent >= _cfg.ChargeLimitPercent ? Theme.Orange : Theme.Green);
                subText.Text = s.Charging ? "充电中" : (s.Discharging ? "放电中" : (s.PowerOnline ? "已接电源" : "电池供电"));
                statusLine.Text = (s.PowerOnline ? "交流供电" : "电池供电") + " · " +
                    (s.VoltageMmVolt > 0 ? (s.VoltageMmVolt / 1000.0).ToString("0.00") + " V" : "") +
                    (s.ChargeRateMw > 0 ? " · 充电 " + (s.ChargeRateMw / 1000.0).ToString("0.0") + " W" : "") +
                    (s.DischargeRateMw > 0 ? " · 放电 " + (s.DischargeRateMw / 1000.0).ToString("0.0") + " W" : "");
                healthValues[0].Text = s.SohPercent > 0 ? Math.Min(100, s.SohPercent).ToString("0.0") + "%" : "--";
                healthValues[1].Text = s.FullChargedMWh > 0 ? s.FullChargedMWh.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " mWh" : "--";
                healthValues[2].Text = s.DesignMWh > 0 ? s.DesignMWh.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " mWh" : "--";
                healthValues[3].Text = s.BatteryPresent ? s.CycleCount + " 次" : "--";
                modeLine.Text = _policy.HardwareStatusText;
                bool hwWarn = (!_policy.HardwareReady && _cfg.NativeEcLimitEnabled && _cfg.ChargeLimitPercent < 100) ||
                              (_policy.HardwareReady && !string.IsNullOrEmpty(_policy.HardwareStatus.Error));
                modeLine.Foreground = Theme.Brush(hwWarn ? Theme.Orange : Theme.Accent);
                bool supportsProfile = _policy.HardwareSupportsPerformance;
                guardLine.Text = supportsProfile
                    ? "当前性能档位：" + MifsClient.ProfileName(_policy.ActiveProfile) + (_cfg.ManualOverrideActive ? " · 手动覆盖中" : "")
                    : "性能档位：当前硬件方案不提供控制";
                foreach (var pb in profileButtons)
                {
                    pb.Item1.IsEnabled = supportsProfile;
                    pb.Item1.Opacity = supportsProfile ? 1.0 : 0.45;
                    StyleChoice(pb.Item1, supportsProfile && _policy.ActiveProfile == pb.Item2);
                }
            });
            return PageShell("总览", "实时电池状态与健康指标", wrap);
        }

        private UIElement BuildProtection()
        {
            var wrap = Theme.Stack(16);
            var ecBannerText = Theme.Label("正在读取固件限充状态…", 13, Theme.Text);
            ecBannerText.TextWrapping = TextWrapping.Wrap;
            var banner = Theme.Card(ecBannerText, 16);
            wrap.Children.Add(banner);

            // 0. Firmware charge limit: every backend is reached only through HardwareManager / IHardwarePlan.
            var card0 = Theme.Stack(14);
            var hwToggleRow = Theme.Toggle("固件硬件限充（推荐）",
                "Redmi G 2022 直接执行已适配方案；其他机型须在设置中选择方案并通过预检，否则不写入任何寄存器",
                _cfg.NativeEcLimitEnabled, null);
            var hwSwitch = hwToggleRow.Children.OfType<ToggleButton>().FirstOrDefault();
            bool hwSwitchSyncing = false;
            Action<bool> onHwChanged = v =>
            {
                if (hwSwitchSyncing) return;
                _chargeApplyTimer.Stop();
                _cfg.NativeEcLimitEnabled = v;
                _cfg.Save();
                if (v) _policy.ApplyHardwareLimit(false);
                else _policy.RestoreHardwareLimit();
            };
            if (hwSwitch != null)
            {
                hwSwitch.Checked += (s, e) => onHwChanged(true);
                hwSwitch.Unchecked += (s, e) => onHwChanged(false);
            }
            card0.Children.Add(hwToggleRow);
            var ecInfo = Theme.Label("当前 EC 阈值状态：读取中", 12, Theme.TextMuted);
            ecInfo.TextWrapping = TextWrapping.Wrap;
            ecInfo.Margin = new Thickness(0, 2, 0, 2);
            card0.Children.Add(ecInfo);
            var ecButtons = new StackPanel { Orientation = Orientation.Horizontal };
            var applyBtn = Theme.PillButton("立即应用上限", () =>
            {
                _chargeApplyTimer.Stop();
                if (!_cfg.NativeEcLimitEnabled)
                {
                    _cfg.NativeEcLimitEnabled = true;
                    _cfg.Save();
                    hwSwitchSyncing = true;
                    if (hwSwitch != null) hwSwitch.IsChecked = true;
                    hwSwitchSyncing = false;
                }
                _policy.ApplyHardwareLimit(false);
            });
            var restoreBtn = Theme.PillButton("恢复默认策略", () =>
            {
                _chargeApplyTimer.Stop();
                if (_cfg.NativeEcLimitEnabled)
                {
                    _cfg.NativeEcLimitEnabled = false;
                    _cfg.Save();
                    hwSwitchSyncing = true;
                    if (hwSwitch != null) hwSwitch.IsChecked = false;
                    hwSwitchSyncing = false;
                }
                _policy.RestoreHardwareLimit();
            });
            restoreBtn.Margin = new Thickness(10, 0, 0, 0);
            ecButtons.Children.Add(applyBtn); ecButtons.Children.Add(restoreBtn);
            card0.Children.Add(ecButtons);
            wrap.Children.Add(Theme.Card(card0, 20));

            // 1. Charge limit notify
            var card1 = Theme.Stack(14);
            card1.Children.Add(Theme.Toggle("充电上限提醒（到限提醒拔电）", "电量达到阈值且持续插电时提醒拔下电源", _cfg.ChargeLimitNotifyEnabled, v =>
            {
                _cfg.ChargeLimitNotifyEnabled = v; _cfg.Save();
                if (v) ShowToast("已开启充电上限提醒：" + _cfg.ChargeLimitPercent + "%");
            }));
            var limitRow = Theme.SliderRow("充电上限 / 提醒阈值", _cfg.ChargeLimitPercent, 100, v =>
            {
                _cfg.ChargeLimitPercent = v; _cfg.Save();
                if (_cfg.NativeEcLimitEnabled) ScheduleChargeApply();
            }, v => v + "%", 50);
            card1.Children.Add(new Border { Child = limitRow, Background = Theme.Brush(Theme.Subtle), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10) });
            var repeatRow = Theme.SliderRow("重复提醒", _cfg.RepeatReminderHours, 12, v =>
            {
                _cfg.RepeatReminderHours = v; _cfg.Save();
            }, v => v == 0 ? "仅提醒一次" : "每 " + v + " 小时");
            card1.Children.Add(new Border { Child = repeatRow, Background = Theme.Brush(Theme.Subtle), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10) });
            wrap.Children.Add(Theme.Card(card1, 20));

            // 2. Auto downgrade (default OFF)
            var card2 = Theme.Stack(14);
            card2.Children.Add(Theme.Toggle("到限自动降档降耗", "到阈值仍插电时自动切到低耗档位，默认关闭", _cfg.AutoDowngradeEnabled, v =>
            {
                _cfg.AutoDowngradeEnabled = v; _cfg.Save();
                ShowToast("到限自动降档降耗已" + (v ? "开启" : "关闭"));
            }));
            var targetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            targetRow.Children.Add(Theme.Label("降档目标：", 13, Theme.TextMuted));
            var downgradeTargetButtons = new List<Tuple<Button, int>>();
            foreach (var pair in new[] { Tuple.Create("静谧", 2), Tuple.Create("平衡", 1) })
            {
                var b = Theme.PillButton(pair.Item1, () =>
                {
                    _cfg.AutoDowngradeProfile = pair.Item2;
                    _cfg.Save();
                    foreach (var choice in downgradeTargetButtons)
                        StyleChoice(choice.Item1, _cfg.AutoDowngradeProfile == choice.Item2);
                    ShowToast("降档目标：" + pair.Item1);
                });
                StyleChoice(b, _cfg.AutoDowngradeProfile == pair.Item2);
                b.Margin = new Thickness(6, 0, 0, 0);
                targetRow.Children.Add(b);
                downgradeTargetButtons.Add(Tuple.Create(b, pair.Item2));
            }
            card2.Children.Add(targetRow);
            card2.Children.Add(Theme.Toggle("同步降低屏幕亮度", "仅支持 WmiMonitorBrightness 的机型生效", _cfg.AutoDowngradeBrightness, v =>
            {
                _cfg.AutoDowngradeBrightness = v; _cfg.Save();
            }));
            wrap.Children.Add(Theme.Card(card2, 20));

            _statusUpdaters.Add(s =>
            {
                if (!_policy.HardwareReady)
                {
                    ecBannerText.Text = "固件限充未生效：" + _policy.HardwareError + "。未向硬件写入，仍可使用下方软件保护策略。";
                    ecInfo.Text = "当前机型方案：" + _policy.HardwarePlanName + "\n" + _policy.MachineLine;
                    return;
                }
                ecBannerText.Text = _policy.HardwareStatusText;
                ecInfo.Text = string.IsNullOrEmpty(_policy.HardwareDetailText)
                    ? "当前方案：" + _policy.HardwarePlanName
                    : "当前方案：" + _policy.HardwarePlanName + "\n" + _policy.HardwareDetailText;
            });
            return PageShell("电池保护", "三个独立开关，互不影响", wrap);
        }

        private UIElement BuildPerformanceAndPower()
        {
            var wrap = Theme.Stack(16);

            // Performance mode
            var perf = Theme.Stack(14);
            perf.Children.Add(Theme.Label("性能模式", 16, Theme.Text, FontWeights.SemiBold));
            var perfNotice = Theme.Label("当前硬件方案不提供性能档位控制；Windows 关闭显示、睡眠与休眠仍可独立设置。", 12, Theme.Orange);
            perfNotice.TextWrapping = TextWrapping.Wrap;
            perf.Children.Add(perfNotice);
            var performanceButtons = new List<Button>();
            var mainProfileButtons = new List<Tuple<Button, int>>();
            var modes = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var pair in new[] { Tuple.Create("静谧", 2), Tuple.Create("平衡（默认）", 1), Tuple.Create("性能", 0) })
            {
                var b = Theme.PillButton(pair.Item1, () => _policy.SetProfile(pair.Item2, true));
                b.Margin = new Thickness(0, 0, 10, 0);
                modes.Children.Add(b);
                performanceButtons.Add(b);
                mainProfileButtons.Add(Tuple.Create(b, pair.Item2));
            }
            perf.Children.Add(modes);
            perf.Children.Add(Theme.Toggle("按供电自动切换档位", "插入电源与电池电源分别指定档位；默认关闭", _cfg.AutoProfileBySource, v =>
            {
                _cfg.AutoProfileBySource = v; _cfg.Save(); _policy.ForceEvaluate();
            }));
            var sourceRow = new StackPanel { Orientation = Orientation.Horizontal };
            var acProfileButtons = new List<Tuple<Button, int>>();
            var dcProfileButtons = new List<Tuple<Button, int>>();
            sourceRow.Children.Add(Theme.Label("插入电源档：", 13, Theme.TextMuted));
            foreach (var pair in new[] { Tuple.Create("性能", 0), Tuple.Create("平衡", 1), Tuple.Create("静谧", 2) })
            {
                var b = Theme.PillButton(pair.Item1, () =>
                {
                    _cfg.AcProfile = pair.Item2; _cfg.Save();
                    foreach (var choice in acProfileButtons) StyleChoice(choice.Item1, _cfg.AcProfile == choice.Item2);
                    _policy.ForceEvaluate();
                });
                StyleChoice(b, _cfg.AcProfile == pair.Item2);
                b.Margin = new Thickness(4, 0, 0, 0);
                sourceRow.Children.Add(b);
                performanceButtons.Add(b);
                acProfileButtons.Add(Tuple.Create(b, pair.Item2));
            }
            sourceRow.Children.Add(Theme.Label("   电池电源档：", 13, Theme.TextMuted));
            foreach (var pair in new[] { Tuple.Create("性能", 0), Tuple.Create("平衡", 1), Tuple.Create("静谧", 2) })
            {
                var b = Theme.PillButton(pair.Item1, () =>
                {
                    _cfg.DcProfile = pair.Item2; _cfg.Save();
                    foreach (var choice in dcProfileButtons) StyleChoice(choice.Item1, _cfg.DcProfile == choice.Item2);
                    _policy.ForceEvaluate();
                });
                StyleChoice(b, _cfg.DcProfile == pair.Item2);
                b.Margin = new Thickness(4, 0, 0, 0);
                sourceRow.Children.Add(b);
                performanceButtons.Add(b);
                dcProfileButtons.Add(Tuple.Create(b, pair.Item2));
            }
            perf.Children.Add(sourceRow);
            var overrideRow = new StackPanel { Orientation = Orientation.Horizontal };
            var overrideText = Theme.Label("当前：自动策略", 12, Theme.TextMuted);
            overrideRow.Children.Add(overrideText);
            var clearBtn = Theme.PillButton("恢复自动策略", () => _policy.ClearManualOverride());
            clearBtn.Margin = new Thickness(12, 0, 0, 0);
            overrideRow.Children.Add(clearBtn);
            perf.Children.Add(overrideRow);
            _statusUpdaters.Add(s =>
            {
                bool supports = _policy.HardwareSupportsPerformance;
                perfNotice.Visibility = supports ? Visibility.Collapsed : Visibility.Visible;
                foreach (var pb in performanceButtons) { pb.IsEnabled = supports; pb.Opacity = supports ? 1.0 : 0.45; }
                foreach (var choice in mainProfileButtons)
                    StyleChoice(choice.Item1, supports && _policy.ActiveProfile == choice.Item2);
                foreach (var choice in acProfileButtons)
                    StyleChoice(choice.Item1, supports && _cfg.AcProfile == choice.Item2);
                foreach (var choice in dcProfileButtons)
                    StyleChoice(choice.Item1, supports && _cfg.DcProfile == choice.Item2);
                clearBtn.IsEnabled = supports;
                clearBtn.Opacity = supports ? 1.0 : 0.45;
                overrideText.Text = !supports
                    ? "当前方案：" + _policy.HardwarePlanName + "（性能控制不可用）"
                    : (_cfg.ManualOverrideActive ? "当前：手动覆盖（点击右侧恢复自动）" : "当前：自动策略 · " + MifsClient.ProfileName(_policy.ActiveProfile));
            });
            wrap.Children.Add(Theme.Card(perf, 20));

            // Power timeouts (slider + precise number box; 0 = 从不)
            var power = Theme.Stack(12);
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headText = Theme.Label("屏幕与睡眠超时（滑块精确设定，0 = 从不）", 16, Theme.Text, FontWeights.SemiBold);
            Grid.SetColumn(headText, 0); head.Children.Add(headText);
            var restore = Theme.PillButton("恢复系统原值", () =>
            {
                _timeoutApplyTimer.Stop();
                _policy.RestoreOriginalTimeouts();
                RefreshTimeoutValues();
            });
            Grid.SetColumn(restore, 1); head.Children.Add(restore);
            power.Children.Add(head);
            power.Children.Add(Theme.Label("插入电源 / 电池电源分别独立设置；步进 1 分钟，可直接输入精确分钟数", 12, Theme.TextMuted));

            var timeoutRows = new List<Action<TimeoutConfig>>();
            AddTimeoutGroup(power, timeoutRows, "关闭显示", 180, t => t.Ac.Display, t => t.Dc.Display, (t, v) => t.Ac.Display = v, (t, v) => t.Dc.Display = v);
            AddTimeoutGroup(power, timeoutRows, "睡眠", 360, t => t.Ac.Sleep, t => t.Dc.Sleep, (t, v) => t.Ac.Sleep = v, (t, v) => t.Dc.Sleep = v);
            AddTimeoutGroup(power, timeoutRows, "休眠", 720, t => t.Ac.Hibernate, t => t.Dc.Hibernate, (t, v) => t.Ac.Hibernate = v, (t, v) => t.Dc.Hibernate = v);

            var verify = Theme.Label("", 11, Theme.TextMuted);
            var verifyBtn = Theme.PillButton("回读校验 powercfg", () =>
            {
                var now = PowerSettings.ReadCurrent();
                verify.Text = "powercfg 实际值：关闭显示 插入电源 " + PowerSettings.FormatMinutes(now.Ac.Display) + " / 电池电源 " + PowerSettings.FormatMinutes(now.Dc.Display) +
                    "；睡眠 插入电源 " + PowerSettings.FormatMinutes(now.Ac.Sleep) + " / 电池电源 " + PowerSettings.FormatMinutes(now.Dc.Sleep) +
                    "；休眠 插入电源 " + PowerSettings.FormatMinutes(now.Ac.Hibernate) + " / 电池电源 " + PowerSettings.FormatMinutes(now.Dc.Hibernate);
            });
            verifyBtn.Margin = new Thickness(0, 6, 0, 0);
            power.Children.Add(verifyBtn);
            power.Children.Add(verify);
            wrap.Children.Add(Theme.Card(power, 20));
            return PageShell("性能与电源", "EC 性能档位与 Windows 超时互相独立", wrap);
        }

        private readonly List<Action<TimeoutConfig>> _timeoutRefreshers = new List<Action<TimeoutConfig>>();

        private void AddTimeoutGroup(Panel parent, List<Action<TimeoutConfig>> refreshers, string title, int max,
            Func<TimeoutConfig, int> acGet, Func<TimeoutConfig, int> dcGet,
            Action<TimeoutConfig, int> acSet, Action<TimeoutConfig, int> dcSet)
        {
            int acVal = acGet(_cfg.Timeouts) < 0 ? (acGet(_cfg.OriginalTimeouts ?? _cfg.Timeouts) < 0 ? 0 : acGet(_cfg.OriginalTimeouts)) : acGet(_cfg.Timeouts);
            int dcVal = dcGet(_cfg.Timeouts) < 0 ? (dcGet(_cfg.OriginalTimeouts ?? _cfg.Timeouts) < 0 ? 0 : dcGet(_cfg.OriginalTimeouts)) : dcGet(_cfg.Timeouts);

            var group = Theme.Stack(8);
            group.Children.Add(Theme.Label(title, 13, Theme.Text, FontWeights.SemiBold));
            var acRow = Theme.SliderRow("插入电源", acVal, max, v => { acSet(_cfg.Timeouts, v); _cfg.Save(); ScheduleTimeoutApply(); });
            var dcRow = Theme.SliderRow("电池电源", dcVal, max, v => { dcSet(_cfg.Timeouts, v); _cfg.Save(); ScheduleTimeoutApply(); });
            group.Children.Add(acRow);
            group.Children.Add(dcRow);
            parent.Children.Add(group);
            refreshers.Add(cfg =>
            {
                // rebuild values by re-creating slider state through Tag/stored controls
                SetSliderRow(acRow, acGet(cfg));
                SetSliderRow(dcRow, dcGet(cfg));
            });
            _timeoutRefreshers.Add(refreshers[refreshers.Count - 1]);
        }

        private static void SetSliderRow(Grid row, int value)
        {
            var slider = row.Children.OfType<Slider>().FirstOrDefault();
            if (slider == null) return;
            slider.Tag = true;
            slider.Value = value;
            var box = row.Children.OfType<NumberTextBox>().FirstOrDefault();
            if (box != null) box.Text = value.ToString();
            var label = row.Children.OfType<TextBlock>().LastOrDefault();
            if (label != null)
            {
                label.Text = PowerSettings.FormatMinutes(value);
                label.Foreground = value == 0 ? Theme.Brush(Theme.TextMuted) : Theme.TextBrush;
            }
            slider.Tag = false;
        }

        private void RefreshTimeoutValues()
        {
            foreach (var r in _timeoutRefreshers) r(_cfg.Timeouts);
        }

        private UIElement BuildSettings()
        {
            var wrap = Theme.Stack(18);
            // 方案选择只改变硬件控制，不改变提醒、降档与 Windows 超时等共享设置。
            var cHw = Theme.Stack(12);
            cHw.Children.Add(Theme.Label("硬件适配方案", 16, Theme.Text, FontWeights.SemiBold));
            var hwSelected = Theme.Label("", 12, Theme.Accent);
            hwSelected.TextWrapping = TextWrapping.Wrap;
            var hwCapability = Theme.Label("", 12, Theme.TextMuted);
            hwCapability.TextWrapping = TextWrapping.Wrap;
            var hwState = Theme.Label("", 12, Theme.TextMuted);
            hwState.TextWrapping = TextWrapping.Wrap;
            cHw.Children.Add(hwSelected);
            cHw.Children.Add(hwCapability);
            cHw.Children.Add(hwState);
            var planButtons = new Dictionary<string, Button>();
            var planRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 2) };
            Action<string> addPlanButton = (key) =>
            {
                Button b = null;
                string label = key == "" ? "不使用硬件方案" : "";
                foreach (var info in _policy.HardwarePlans) if (info.Id == key) label = info.DisplayName;
                if (label == "") return;
                b = Theme.PillButton(label, () =>
                {
                    _policy.SelectHardwarePlan(key);
                    _statusUpdaters.ForEach(u => { try { u(BatteryMonitor.Read()); } catch { } });
                });
                b.Margin = new Thickness(0, 0, 8, 8);
                planButtons[key] = b;
                planRow.Children.Add(b);
            };
            addPlanButton("");
            foreach (var info in _policy.HardwarePlans) addPlanButton(info.Id);
            cHw.Children.Add(planRow);
            var hwIntro = Theme.Label("", 11, Theme.TextMuted);
            hwIntro.TextWrapping = TextWrapping.Wrap;
            cHw.Children.Add(hwIntro);
            Action refreshHardwarePlanUi = () =>
            {
                bool direct = _policy.MachineRecognized;
                // Redmi G 2022 不做选择：直接执行对应方案。只有未适配机型显示方案按钮。
                planRow.Visibility = direct ? Visibility.Collapsed : Visibility.Visible;
                string selected = direct ? "" : (_cfg.SelectedHardwarePlan ?? "");
                if (!planButtons.ContainsKey(selected)) selected = "";
                foreach (var entry in planButtons)
                {
                    bool on = entry.Key == selected;
                    StyleChoice(entry.Value, on);
                }
                string mode;
                if (direct)
                {
                    mode = !_policy.HardwareReady ? "已适配机型 · 当前未就绪"
                        : (_policy.HardwareActive ? "已适配机型 · 硬件限充生效" : "已适配机型 · 方案就绪");
                }
                else if (_policy.IsHardwareManualAttempt)
                {
                    mode = !_policy.HardwareReady ? "已选择 · 只读预检未通过，未写入"
                        : (_policy.HardwareActive ? "已选择 · 硬件限充生效" : "已选择 · 只读预检通过");
                }
                else
                {
                    mode = "未适配机型 · 未选择方案 · 不写入硬件";
                }
                hwIntro.Text = direct
                    ? "当前机型属于已适配的 Redmi G 2022 系列：直接执行这套方案，无需手动选择，也不使用通用回退方案。"
                    : "当前机型不在已适配列表中：默认不执行硬件写入。可在上方选择要尝试的方案（目前仅提供 Redmi G 2022 方案）；选择后先做只读预检，通过后才会应用，也可随时取消。";
                hwSelected.Text = "当前机型：" + _policy.MachineName + "\n硬件方案：" + _policy.HardwarePlanName + " · " + mode;
                hwCapability.Text = string.IsNullOrEmpty(_policy.HardwarePlanSummary) ? "" : "方案说明：" + _policy.HardwarePlanSummary;
                hwState.Text = "状态：" + _policy.HardwareStatusText +
                    (!_policy.HardwareReady && !string.IsNullOrEmpty(_policy.HardwareError) ? "\n预检结果：" + _policy.HardwareError : "") +
                    "\n机型：" + _policy.MachineLine;
            };
            refreshHardwarePlanUi();
            _statusUpdaters.Add(s => refreshHardwarePlanUi());
            wrap.Children.Add(Theme.Card(cHw, 20));

            var c1 = Theme.Stack(16);
            c1.Children.Add(Theme.Toggle("开机自启", "登录 Windows 后自动在托盘运行", IsStartupEnabled(), v => SetStartup(v)));
            var themeLabel = Theme.Label("当前主题：" + (Theme.Dark ? "深色" : "浅色"), 12, Theme.Accent);
            c1.Children.Add(themeLabel);
            c1.Children.Add(Theme.Toggle("深色主题", "当前为" + (Theme.Dark ? "深色" : "浅色") + "主题；切换后需重启软件完整生效", Theme.Dark, v =>
            {
                bool previous = Theme.Dark;
                Theme.Dark = v;
                _cfg.ThemeDark = v;
                _cfg.Save();
                bool restart = Dialogs.ConfirmRestart(this, v);
                if (restart)
                {
                    var h = RequestRestart;
                    if (h != null) h();
                }
                else
                {
                    Theme.Dark = previous;
                    themeLabel.Text = "当前主题：" + (Theme.Dark ? "深色" : "浅色") + "（已保存为" + (v ? "深色" : "浅色") + "，下次启动生效）";
                    ShowToast("已保存" + (v ? "深色" : "浅色") + "主题，下次启动 BatteryCare 时生效");
                }
            }));
            wrap.Children.Add(Theme.Card(c1, 20));

            // 关闭窗口时的行为
            var c3 = Theme.Stack(16);
            c3.Children.Add(Theme.Label("关闭窗口行为", 15, Theme.Text, FontWeights.SemiBold));
            var defaultRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            defaultRow.Children.Add(Theme.Label("默认行为：", 13, Theme.TextMuted));
            var exitBtn = Theme.PillButton("退出软件", () => { },
                _cfg.CloseDefaultAction == 0 ? Theme.Accent : Theme.Subtle,
                _cfg.CloseDefaultAction == 0 ? Colors.White : Theme.Text);
            var trayBtn = Theme.PillButton("最小化到状态栏", () => { },
                _cfg.CloseDefaultAction == 1 ? Theme.Accent : Theme.Subtle,
                _cfg.CloseDefaultAction == 1 ? Colors.White : Theme.Text);
            Action refreshClose = () =>
            {
                exitBtn.Background = Theme.Brush(_cfg.CloseDefaultAction == 0 ? Theme.Accent : Theme.Subtle);
                exitBtn.Foreground = _cfg.CloseDefaultAction == 0 ? Brushes.White : Theme.TextBrush;
                trayBtn.Background = Theme.Brush(_cfg.CloseDefaultAction == 1 ? Theme.Accent : Theme.Subtle);
                trayBtn.Foreground = _cfg.CloseDefaultAction == 1 ? Brushes.White : Theme.TextBrush;
            };
            exitBtn.Click += (s, e) => { _cfg.CloseDefaultAction = 0; _cfg.Save(); refreshClose(); ShowToast("关闭窗口默认行为：退出软件"); };
            trayBtn.Click += (s, e) => { _cfg.CloseDefaultAction = 1; _cfg.Save(); refreshClose(); ShowToast("关闭窗口默认行为：最小化到状态栏"); };
            trayBtn.Margin = new Thickness(10, 0, 0, 0);
            defaultRow.Children.Add(exitBtn);
            defaultRow.Children.Add(trayBtn);
            c3.Children.Add(defaultRow);
            c3.Children.Add(Theme.Toggle("关闭窗口时重新提示", "关闭时可选择「退出软件」或「最小化到状态栏」；关闭后按默认行为执行", _cfg.ClosePromptEnabled, v =>
            {
                _cfg.ClosePromptEnabled = v; _cfg.Save();
                ShowToast(v ? "关闭窗口时将弹出选择提示" : "已记住选择，关闭窗口不再提示");
            }));
            c3.Children.Add(Theme.Label("说明：状态栏右键菜单「退出」始终直接退出软件，不会弹出此提示。", 11, Theme.TextMuted));
            wrap.Children.Add(Theme.Card(c3, 20));

            // 日志记录开关：定时电池状态快照写入 batterycare.log
            var cLog = Theme.Stack(14);
            cLog.Children.Add(Theme.Label("电池日志", 15, Theme.Text, FontWeights.SemiBold));
            cLog.Children.Add(Theme.Toggle("每 60 分钟记录一次电池状态日志",
                "定时记录电量、健康度、满充/设计容量、循环与充放电功率；关闭后仍保留关键事件日志",
                _cfg.BatteryLogEnabled, v =>
                {
                    _cfg.BatteryLogEnabled = v; _cfg.Save();
                    ShowToast(v ? "已开启定时电池状态日志（每 60 分钟）" : "已关闭定时电池状态日志");
                }));
            cLog.Children.Add(Theme.Label("日志文件：" + BatteryCareConfig.LogPath, 12, Theme.TextMuted));
            cLog.Children.Add(Theme.PillButton("打开日志", () =>
            {
                if (File.Exists(BatteryCareConfig.LogPath))
                    Process.Start(new ProcessStartInfo(BatteryCareConfig.LogPath) { UseShellExecute = true });
                else ShowToast("日志文件尚未生成");
            }));
            wrap.Children.Add(Theme.Card(cLog, 20));

            var c2 = Theme.Stack(8);
            c2.Children.Add(Theme.Label("诊断信息", 15, Theme.Text, FontWeights.SemiBold));
            c2.Children.Add(Theme.Label("MIFS 实例：" + MifsClient.InstanceName + " · 方言：" + MifsClient.Dialect, 12, Theme.TextMuted));
            c2.Children.Add(Theme.Label("支持的 GET 命令：" + string.Join(", ", MifsClient.SupportedGetCommands.ToArray()), 12, Theme.TextMuted));
            var diagHardware = Theme.Label("", 12, Theme.TextMuted);
            diagHardware.TextWrapping = TextWrapping.Wrap;
            c2.Children.Add(diagHardware);
            _statusUpdaters.Add(s =>
            {
                diagHardware.Text = "当前机型：" + _policy.MachineLine +
                    "\n当前方案：" + _policy.HardwarePlanName + " [" + _policy.HardwarePlanId + "]" +
                    "\n硬件状态：" + _policy.HardwareStatusText +
                    (string.IsNullOrEmpty(_policy.HardwareDetailText) ? "" : "\n" + _policy.HardwareDetailText);
            });
            wrap.Children.Add(Theme.Card(c2, 20));
            return PageShell("设置", "硬件方案、自启、主题、日志与诊断", wrap);
        }

        private void MinimizeToTray()
        {
            Hide();
        }

        private void HandleCloseRequest()
        {
            if (!_cfg.ClosePromptEnabled)
            {
                if (_cfg.CloseDefaultAction == 0)
                {
                    var exit = RequestExit;
                    if (exit != null) exit(); else CloseWithoutPrompt();
                }
                else MinimizeToTray();
                return;
            }
            bool remember;
            int? choice = Dialogs.ChooseCloseAction(this, _cfg, out remember);
            if (choice == null) return;
            if (remember)
            {
                _cfg.ClosePromptEnabled = false;
                _cfg.CloseDefaultAction = choice.Value;
                _cfg.Save();
            }
            if (choice.Value == 0)
            {
                var exit = RequestExit;
                if (exit != null) exit(); else CloseWithoutPrompt();
            }
            else MinimizeToTray();
        }

        public void CloseWithoutPrompt()
        {
            _allowClose = true;
            Close();
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("BatteryCare") != null;
            }
            catch { return false; }
        }

        private static void SetStartup(bool enabled)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k == null) return;
                    if (enabled) k.SetValue("BatteryCare", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --minimized");
                    else k.DeleteValue("BatteryCare", false);
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("Startup toggle failed: " + ex.Message); }
        }

        private void UpdateStatus(BatterySnapshot s, string status)
        {
            foreach (var u in _statusUpdaters) u(s);
        }
    }

    public class ArcShape : FrameworkElement
    {
        private double _percent;
        public double Percent { get { return _percent; } set { _percent = value; InvalidateVisual(); } }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double cx = w / 2, cy = h / 2, r = Math.Min(w, h) / 2 - StrokeThickness / 2 - 2;
            double sweep = Math.Max(0.5, 360.0 * Math.Max(0, Math.Min(100, Percent)) / 100.0);
            var start = new Point(cx, cy - r);
            var end = new Point(cx + r * Math.Sin(sweep * Math.PI / 180), cy - r * Math.Cos(sweep * Math.PI / 180));
            var seg = new ArcSegment
            {
                Point = end, Size = new Size(r, r),
                IsLargeArc = sweep > 180, SweepDirection = SweepDirection.Clockwise
            };
            var fig = new PathFigure { StartPoint = start, IsClosed = false };
            fig.Segments.Add(seg);
            dc.DrawGeometry(null, new Pen(Stroke, StrokeThickness) { StartLineCap = StrokeStartLineCap, EndLineCap = StrokeEndLineCap },
                new PathGeometry(new[] { fig }));
        }
        public Brush Stroke { get; set; }
        public double StrokeThickness { get; set; }
        public PenLineCap StrokeStartLineCap { get; set; }
        public PenLineCap StrokeEndLineCap { get; set; }
    }
}
