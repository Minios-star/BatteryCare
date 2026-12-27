using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BatteryCare.UI
{
    /// <summary>与主体 Fluent 风格一致的模态对话框（主题切换确认、关闭行为选择）。</summary>
    public static class Dialogs
    {
        private static Window MakeDialog(Window owner, string title, UIElement body = null, double width = 430)
        {
            var d = new Window
            {
                Title = title,
                Width = width,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = owner,
                ShowInTaskbar = false,
                FontFamily = Theme.UiFont,
                UseLayoutRounding = true,
                SnapsToDevicePixels = true,
                Background = Theme.Brush(Theme.Bg),
                Foreground = Theme.TextBrush
            };
            var frame = new Border
            {
                Background = Theme.Brush(Theme.Bg),
                BorderBrush = Theme.Brush(Theme.StrokeColor),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 22, 24, 22),
                Child = body
            };
            d.Content = frame;
            Theme.ApplyWindowEffect(d);
            return d;
        }

        private static CheckBox ThemedCheckBox(string text, bool isChecked = false)
        {
            string xaml =
              "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"CheckBox\">" +
              "<StackPanel Orientation=\"Horizontal\" VerticalAlignment=\"Center\">" +
              "<Border x:Name=\"Box\" Width=\"18\" Height=\"18\" CornerRadius=\"5\" Background=\"" + Theme.Hex(Theme.Subtle) +
              "\" BorderBrush=\"" + Theme.Hex(Theme.StrokeColor) + "\" BorderThickness=\"1\" Margin=\"0,0,10,0\">" +
              "<Path x:Name=\"Tick\" Data=\"M 3 9 L 7 13 L 15 4\" Stroke=\"White\" StrokeThickness=\"2\" " +
              "StrokeStartLineCap=\"Round\" StrokeEndLineCap=\"Round\" StrokeLineJoin=\"Round\" Visibility=\"Collapsed\" " +
              "HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/>" +
              "</Border>" +
              "<ContentPresenter VerticalAlignment=\"Center\" RecognizesAccessKey=\"True\"/>" +
              "</StackPanel>" +
              "<ControlTemplate.Triggers>" +
              "<Trigger Property=\"IsChecked\" Value=\"True\">" +
              "<Setter TargetName=\"Box\" Property=\"Background\" Value=\"" + Theme.Hex(Theme.Accent) + "\"/>" +
              "<Setter TargetName=\"Box\" Property=\"BorderBrush\" Value=\"" + Theme.Hex(Theme.Accent) + "\"/>" +
              "<Setter TargetName=\"Tick\" Property=\"Visibility\" Value=\"Visible\"/>" +
              "</Trigger>" +
              "</ControlTemplate.Triggers>" +
              "</ControlTemplate>";
            return new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                FontFamily = Theme.UiFont,
                FontSize = 13,
                Foreground = Theme.TextBrush,
                Cursor = Cursors.Hand,
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml)
            };
        }

        /// <summary>主题切换后询问是否立即重启软件。true=立即重启软件，false=稍后重启软件。</summary>
        public static bool ConfirmRestart(Window owner, bool toDark)
        {
            var d = MakeDialog(owner, "重启软件以应用主题");
            var stack = Theme.Stack(16);
            stack.Children.Add(Theme.Label("重启软件以应用主题", 18, Theme.Text, FontWeights.SemiBold));
            stack.Children.Add(Theme.Label("主题已切换为「" + (toDark ? "深色" : "浅色") +
                "」。需要重启软件才能完整应用新主题，是否现在重启软件？", 13, Theme.TextMuted));
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var later = Theme.PillButton("稍后重启软件", () => d.DialogResult = false);
            var now = Theme.PillButton("立即重启软件", () => d.DialogResult = true, Theme.Accent, Colors.White);
            now.Margin = new Thickness(10, 0, 0, 0);
            btns.Children.Add(later);
            btns.Children.Add(now);
            stack.Children.Add(btns);
            ((Border)d.Content).Child = stack;
            return d.ShowDialog() == true;
        }

        /// <summary>点击窗口 X 时的行为选择。返回 0=退出软件，1=最小化到状态栏，null=取消。</summary>
        public static int? ChooseCloseAction(Window owner, BatteryCareConfig cfg, out bool remember)
        {
            remember = false;
            var d = MakeDialog(owner, "关闭 BatteryCare");
            var stack = Theme.Stack(16);
            stack.Children.Add(Theme.Label("关闭 BatteryCare", 18, Theme.Text, FontWeights.SemiBold));
            stack.Children.Add(Theme.Label("选择关闭窗口后的行为：", 13, Theme.TextMuted));

            int choice = cfg.CloseDefaultAction == 0 ? 0 : 1;
            var minimize = Theme.PillButton("最小化到状态栏（推荐）", () => { },
                choice == 1 ? Theme.Accent : Theme.Subtle, choice == 1 ? Colors.White : Theme.Text);
            var exit = Theme.PillButton("退出软件", () => { },
                choice == 0 ? Theme.Accent : Theme.Subtle, choice == 0 ? Colors.White : Theme.Text);
            Action refresh = () =>
            {
                minimize.Background = Theme.Brush(choice == 1 ? Theme.Accent : Theme.Subtle);
                minimize.Foreground = choice == 1 ? Brushes.White : Theme.TextBrush;
                exit.Background = Theme.Brush(choice == 0 ? Theme.Accent : Theme.Subtle);
                exit.Foreground = choice == 0 ? Brushes.White : Theme.TextBrush;
            };
            minimize.Click += (s, e) => { choice = 1; refresh(); };
            exit.Click += (s, e) => { choice = 0; refresh(); };
            var opts = new StackPanel { Orientation = Orientation.Horizontal };
            opts.Children.Add(minimize);
            exit.Margin = new Thickness(10, 0, 0, 0);
            opts.Children.Add(exit);
            stack.Children.Add(opts);

            var cb = ThemedCheckBox("不再提示并记住选择");
            stack.Children.Add(cb);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = Theme.PillButton("取消", () => d.DialogResult = false);
            var ok = Theme.PillButton("确定", () => { d.DialogResult = true; }, Theme.Accent, Colors.White);
            ok.Margin = new Thickness(10, 0, 0, 0);
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            stack.Children.Add(btns);
            ((Border)d.Content).Child = stack;

            if (d.ShowDialog() != true) return null;
            remember = cb.IsChecked == true;
            return choice;
        }
    }
}
