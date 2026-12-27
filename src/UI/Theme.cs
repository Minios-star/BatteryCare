using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;
using System.Windows.Shapes;

namespace BatteryCare.UI
{
    public static class Theme
    {
        public static bool Dark = false;

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI");

        public static Color Bg { get { return Dark ? Color.FromRgb(0x1A, 0x1B, 0x20) : Color.FromRgb(0xF4, 0xF5, 0xF8); } }
        public static Color Surface { get { return Dark ? Color.FromRgb(0x26, 0x28, 0x30) : Color.FromRgb(0xFF, 0xFF, 0xFF); } }
        public static Color SurfaceHover { get { return Dark ? Color.FromRgb(0x2D, 0x30, 0x3A) : Color.FromRgb(0xF7, 0xF8, 0xFB); } }
        public static Color StrokeColor { get { return Dark ? Color.FromRgb(0x36, 0x39, 0x44) : Color.FromRgb(0xE6, 0xE8, 0xEE); } }
        public static Color Subtle { get { return Dark ? Color.FromRgb(0x2F, 0x32, 0x3C) : Color.FromRgb(0xEE, 0xF0, 0xF5); } }
        public static Color Text { get { return Dark ? Color.FromRgb(0xF2, 0xF3, 0xF7) : Color.FromRgb(0x1D, 0x1F, 0x26); } }
        public static Color TextMuted { get { return Dark ? Color.FromRgb(0x9A, 0x9F, 0xAD) : Color.FromRgb(0x6B, 0x72, 0x80); } }
        public static Color Accent { get { return Dark ? Color.FromRgb(0x5B, 0x8D, 0xFF) : Color.FromRgb(0x2F, 0x6B, 0xFF); } }
        public static Color Green { get { return Dark ? Color.FromRgb(0x4C, 0xD9, 0x8A) : Color.FromRgb(0x16, 0xA3, 0x4E); } }
        public static Color Orange { get { return Dark ? Color.FromRgb(0xFF, 0xAA, 0x4D) : Color.FromRgb(0xE8, 0x8A, 0x10); } }
        public static Color Red { get { return Dark ? Color.FromRgb(0xFF, 0x6B, 0x6B) : Color.FromRgb(0xDC, 0x35, 0x35); } }
        public static Color Purple { get { return Dark ? Color.FromRgb(0xA0, 0x7B, 0xFF) : Color.FromRgb(0x7C, 0x4D, 0xFF); } }

        public static SolidColorBrush Brush(Color c) { return new SolidColorBrush(c); }
        public static SolidColorBrush TextBrush { get { return Brush(Text); } }
        public static SolidColorBrush MutedBrush { get { return Brush(TextMuted); } }
        public static SolidColorBrush AccentBrush { get { return Brush(Accent); } }
        public static SolidColorBrush CardBrush { get { return Brush(Surface); } }
        public static SolidColorBrush BorderBrush { get { return Brush(StrokeColor); } }
        public static string Hex(Color c) { return "#FF" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void ApplyWindowEffect(Window w)
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                int dark = Dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);            // DWMWA_USE_IMMERSIVE_DARK_MODE
                int round = 2;                                            // DWMWA_WINDOW_CORNER_PREFERENCE = Round
                DwmSetWindowAttribute(hwnd, 33, ref round, 4);
                // WindowStyle=None + Mica 在无边框窗口上会出现黑色背景，统一使用不透明主题底色
                int none = 0;                                             // DWMWA_SYSTEMBACKDROP_TYPE = None
                DwmSetWindowAttribute(hwnd, 38, ref none, 4);
                // 将 1px 系统边框染成主题底色，消除左侧/底部黑边
                if (Environment.OSVersion.Version.Build >= 22000)
                {
                    var c = Bg;
                    int colorRef = c.R | (c.G << 8) | (c.B << 16);
                    DwmSetWindowAttribute(hwnd, 34, ref colorRef, 4);      // DWMWA_BORDER_COLOR
                }
                w.Background = Brush(Bg);
            }
            catch { }
        }

        public static TextBlock Label(string text, double size = 14, Color? color = null, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = UiFont,
                FontSize = size,
                Foreground = Brush(color ?? Text),
                FontWeight = weight ?? FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        public static Border Card(UIElement content, double radius = 20, Color? background = null, Thickness? padding = null)
        {
            return new Border
            {
                Background = Brush(background ?? Surface),
                CornerRadius = new CornerRadius(radius),
                BorderBrush = Brush(StrokeColor),
                BorderThickness = new Thickness(1),
                Padding = padding ?? new Thickness(20),
                Child = content
            };
        }

        public static SpacingStackPanel Stack(double spacing = 10, Orientation orientation = Orientation.Vertical)
        {
            return new SpacingStackPanel { Orientation = orientation, Spacing = spacing, Margin = new Thickness(0) };
        }

        // Windows WPF 4.8 的 StackPanel 没有 Spacing 属性，这里真正按间距排版，
        // 解决原界面控件紧贴、滑动条背景与上下行重叠的问题。
        public class SpacingStackPanel : StackPanel
        {
            public double Spacing { get; set; }
            protected override Size MeasureOverride(Size availableSize)
            {
                bool vertical = Orientation == Orientation.Vertical;
                double w = 0, h = 0;
                foreach (UIElement c in InternalChildren)
                {
                    c.Measure(vertical ? new Size(availableSize.Width, double.PositiveInfinity)
                                       : new Size(double.PositiveInfinity, availableSize.Height));
                    if (vertical) { h += c.DesiredSize.Height + Spacing; w = Math.Max(w, c.DesiredSize.Width); }
                    else { w += c.DesiredSize.Width + Spacing; h = Math.Max(h, c.DesiredSize.Height); }
                }
                if (InternalChildren.Count > 0)
                {
                    if (vertical) h -= Spacing; else w -= Spacing;
                }
                return new Size(Math.Max(0, w), Math.Max(0, h));
            }
            protected override Size ArrangeOverride(Size finalSize)
            {
                bool vertical = Orientation == Orientation.Vertical;
                double x = 0, y = 0;
                foreach (UIElement c in InternalChildren)
                {
                    if (vertical)
                    {
                        double ch = Math.Min(c.DesiredSize.Height, Math.Max(0, finalSize.Height - y));
                        c.Arrange(new Rect(0, y, finalSize.Width, ch));
                        y += c.DesiredSize.Height + Spacing;
                    }
                    else
                    {
                        double cw = Math.Min(c.DesiredSize.Width, Math.Max(0, finalSize.Width - x));
                        c.Arrange(new Rect(x, 0, cw, finalSize.Height));
                        x += c.DesiredSize.Width + Spacing;
                    }
                }
                return finalSize;
            }
        }

        // HyperOS-style capsule switch
        public static Grid Toggle(string title, string subtitle, bool isOn, Action<bool> changed)
        {
            var root = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var texts = Stack(4);
            texts.Children.Add(Label(title, 15, Text, FontWeights.SemiBold));
            if (!string.IsNullOrEmpty(subtitle)) texts.Children.Add(Label(subtitle, 12, TextMuted));
            Grid.SetColumn(texts, 0);
            root.Children.Add(texts);

            var sw = new ToggleButton
            {
                Width = 48, Height = 26,
                Margin = new Thickness(16, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = isOn,
                Template = ToggleTemplate()
            };
            sw.Checked += (s, e) => { if (changed != null) changed(true); };
            sw.Unchecked += (s, e) => { if (changed != null) changed(false); };
            Grid.SetColumn(sw, 1);
            root.Children.Add(sw);
            return root;
        }

        private static ControlTemplate ToggleTemplate()
        {
            var t = new ControlTemplate(typeof(ToggleButton));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Track";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
            border.SetValue(Border.BackgroundProperty, Brush(Subtle));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            var grid = new FrameworkElementFactory(typeof(Grid));
            var knob = new FrameworkElementFactory(typeof(Border));
            knob.Name = "Knob";
            knob.SetValue(Border.WidthProperty, 20.0);
            knob.SetValue(Border.HeightProperty, 20.0);
            knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            knob.SetValue(Border.BackgroundProperty, Brushes.White);
            knob.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(Border.MarginProperty, new Thickness(3, 0, 0, 0));
            grid.AppendChild(knob);
            border.AppendChild(grid);
            t.VisualTree = border;
            var trigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            trigger.Setters.Add(new Setter(Border.BackgroundProperty, AccentBrush, "Track"));
            trigger.Setters.Add(new Setter(Border.MarginProperty, new Thickness(25, 0, 0, 0), "Knob"));
            t.Triggers.Add(trigger);
            return t;
        }

        public static Button PillButton(string text, Action click, Color? background = null, Color? foreground = null)
        {
            var b = new Button
            {
                Content = text,
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = Brush(foreground ?? Text),
                Background = Brush(background ?? Subtle),
                BorderBrush = Brush(StrokeColor),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 8, 16, 8),
                Cursor = Cursors.Hand
            };
            b.Style = null;
            b.Template = ButtonTemplate();
            b.Click += (s, e) => click();
            return b;
        }

        // Win11 风格标题栏矢量按钮：三键同尺寸 46x34， crisp Path 图标，无低分辨率字符
        public static Button CaptionButton(string kind, Action click, bool close = false)
        {
            var b = new Button
            {
                Width = 46,
                Height = 34,
                FontFamily = UiFont,
                Foreground = TextBrush,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                SnapsToDevicePixels = true,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            b.Tag = close;
            SetCaptionGlyph(b, kind);
            b.Click += (s, e) => click();
            return b;
        }

        public static void SetCaptionGlyph(Button b, string kind)
        {
            bool close = b.Tag is bool && (bool)b.Tag;
            b.Template = CaptionTemplate(kind, close);
        }

        private static ControlTemplate CaptionTemplate(string kind, bool close)
        {
            string data;
            switch (kind)
            {
                case "min": data = "M 2 10 L 18 10"; break;
                case "restore": data = "M 3 6 L 14 6 L 14 17 L 3 17 Z M 6 3 L 17 3 L 17 14"; break;
                case "close": data = "M 4 4 L 16 16 M 16 4 L 4 16"; break;
                default: data = "M 3 3 L 17 3 L 17 17 L 3 17 Z"; break;
            }
            var t = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "B";
            border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));

            var path = new FrameworkElementFactory(typeof(Path));
            path.SetValue(Path.DataProperty, Geometry.Parse(data));
            path.SetValue(Path.WidthProperty, 12.0);
            path.SetValue(Path.HeightProperty, 12.0);
            path.SetValue(Path.StretchProperty, Stretch.Uniform);
            path.SetValue(Path.StrokeThicknessProperty, 1.2);
            path.SetValue(Path.StrokeLineJoinProperty, PenLineJoin.Round);
            path.SetValue(Path.StrokeStartLineCapProperty, PenLineCap.Round);
            path.SetValue(Path.StrokeEndLineCapProperty, PenLineCap.Round);
            path.SetBinding(Path.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            path.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            path.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(path);
            t.VisualTree = border;

            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, close ? Brush(Red) : Brush(Subtle), "B"));
            if (close) hover.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            t.Triggers.Add(hover);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, close ? Brush(Color.FromRgb(0xB8, 0x24, 0x24)) : Brush(StrokeColor), "B"));
            if (close) pressed.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            t.Triggers.Add(pressed);
            return t;
        }

        private static ControlTemplate ButtonTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "B";
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = new System.Windows.Data.RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            content.SetValue(ContentPresenter.MarginProperty, new Thickness(12, 6, 12, 6));
            content.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("Content") { RelativeSource = new System.Windows.Data.RelativeSource(RelativeSourceMode.TemplatedParent) });
            content.SetBinding(TextElement.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            content.SetBinding(TextElement.FontFamilyProperty, new Binding("FontFamily") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            content.SetBinding(TextElement.FontSizeProperty, new Binding("FontSize") { RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent) });
            border.AppendChild(content);
            t.VisualTree = border;
            var trig = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            trig.Setters.Add(new Setter(Border.OpacityProperty, 0.85, "B"));
            t.Triggers.Add(trig);
            return t;
        }

        public static NumberTextBox NumberBox(int value, int min, int max, Action<int> committed)
        {
            var tb = new NumberTextBox
            {
                Text = value.ToString(),
                Width = 70,
                Height = 32,
                FontFamily = UiFont,
                FontSize = 14,
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Foreground = TextBrush,
                Background = Brush(Subtle),
                BorderBrush = Brush(StrokeColor),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 2, 4, 2),
                Template = TextBoxTemplate()
            };
            tb.OnCommit = () =>
            {
                int v;
                if (!int.TryParse(tb.Text.Trim(), out v)) v = min;
                v = Math.Max(min, Math.Min(max, v));
                tb.Text = v.ToString();
                committed(v);
            };
            tb.LostFocus += (s, e) => tb.Commit();
            tb.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { tb.Commit(); Keyboard.ClearFocus(); }
            };
            return tb;
        }

        // 圆角输入框模板，避免 WPF 默认系统模板在深色模式下变黑底黑字
        public static ControlTemplate TextBoxTemplate()
        {
            string xaml =
              "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"TextBox\">" +
              "<Border x:Name=\"B\" CornerRadius=\"10\" Background=\"" + Hex(Subtle) + "\" BorderBrush=\"" + Hex(StrokeColor) + "\" BorderThickness=\"1\">" +
              "<ScrollViewer x:Name=\"PART_ContentHost\" Margin=\"0\" VerticalAlignment=\"Center\"/>" +
              "</Border>" +
              "<ControlTemplate.Triggers>" +
              "<Trigger Property=\"IsKeyboardFocusWithin\" Value=\"True\">" +
              "<Setter TargetName=\"B\" Property=\"BorderBrush\" Value=\"" + Hex(Accent) + "\"/>" +
              "</Trigger>" +
              "</ControlTemplate.Triggers>" +
              "</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // 统一圆角扁平滑块样式：轨道、填充、圆形滑钮
        public static Style SliderStyle()
        {
            string xaml =
              "<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"Slider\">" +
              "<Setter Property=\"Height\" Value=\"26\"/>" +
              "<Setter Property=\"IsMoveToPointEnabled\" Value=\"true\"/>" +
              "<Setter Property=\"Template\"><Setter.Value>" +
              "<ControlTemplate TargetType=\"Slider\">" +
              "<Grid VerticalAlignment=\"Center\">" +
              "<Border Height=\"6\" CornerRadius=\"3\" Background=\"" + Hex(Subtle) + "\" Margin=\"8,0\"/>" +
              "<Track x:Name=\"PART_Track\" Orientation=\"Horizontal\">" +
              "<Track.DecreaseRepeatButton><RepeatButton Command=\"Slider.DecreaseLarge\" Focusable=\"false\">" +
              "<RepeatButton.Template><ControlTemplate TargetType=\"RepeatButton\">" +
              "<Border Height=\"6\" CornerRadius=\"3\" Background=\"" + Hex(Accent) + "\" Margin=\"8,0\"/>" +
              "</ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>" +
              "<Track.Thumb><Thumb Width=\"16\" Height=\"16\" Focusable=\"false\">" +
              "<Thumb.Template><ControlTemplate TargetType=\"Thumb\">" +
              "<Border Width=\"16\" Height=\"16\" CornerRadius=\"8\" Background=\"White\" BorderBrush=\"" + Hex(Accent) + "\" BorderThickness=\"2\"/>" +
              "</ControlTemplate></Thumb.Template></Thumb></Track.Thumb>" +
              "<Track.IncreaseRepeatButton><RepeatButton Command=\"Slider.IncreaseLarge\" Focusable=\"false\">" +
              "<RepeatButton.Template><ControlTemplate TargetType=\"RepeatButton\"><Border/></ControlTemplate></RepeatButton.Template>" +
              "</RepeatButton></Track.IncreaseRepeatButton>" +
              "</Track></Grid></ControlTemplate></Setter.Value></Setter></Style>";
            return (Style)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        // Slider + precise numeric input; value 0 renders "从不"
        public static Grid SliderRow(string title, int value, int max, Action<int> onValue, Func<int, string> formatter = null, int min = 0)
        {
            var root = new Grid { Margin = new Thickness(0, 6, 0, 6), MinHeight = 32 };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = Label(title, 13, TextMuted);
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, 0);
            root.Children.Add(name);

            var slider = new Slider
            {
                Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)),
                TickFrequency = 1, IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 0),
                Foreground = AccentBrush,
                Style = SliderStyle()
            };
            Grid.SetColumn(slider, 1);
            root.Children.Add(slider);

            var box = NumberBox(Math.Max(min, Math.Min(max, value)), min, max, v => slider.Value = v);
            Grid.SetColumn(box, 2);
            root.Children.Add(box);

            var display = Label(formatter != null ? formatter(value) : PowerSettings.FormatMinutes(value), 13, Text);
            display.MinWidth = 100;
            display.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(display, 3);
            root.Children.Add(display);

            Action<int> sync = v =>
            {
                box.Text = v.ToString();
                display.Text = formatter != null ? formatter(v) : PowerSettings.FormatMinutes(v);
                display.Foreground = v == 0 ? Brush(TextMuted) : TextBrush;
                onValue(v);
            };
            slider.ValueChanged += (s, e) =>
            {
                if (slider.Tag is bool && (bool)slider.Tag) return;
                sync((int)slider.Value);
            };
            slider.Tag = false;
            display.Foreground = value == 0 ? Brush(TextMuted) : TextBrush;
            return root;
        }
    }

    public class NumberTextBox : TextBox
    {
        public Action OnCommit;
        public void Commit() { if (OnCommit != null) OnCommit(); }
    }
}
