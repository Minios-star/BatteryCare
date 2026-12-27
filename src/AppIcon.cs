using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BatteryCare
{
    /// <summary>
    /// Windows 任务栏与 Alt+Tab 使用的窗口图标：复用托盘「玻璃能量仓」渲染器，不依赖外部图片或运行时文件。
    /// </summary>
    public static class AppIcon
    {
        private const int IconPercent = 75;
        private const int IconSize = 256;

        /// <summary>返回已冻结的 256px ARGB 图标；WPF 会按任务栏和 Alt+Tab 所需尺寸取样。</summary>
        public static ImageSource CreateWindowIcon()
        {
            // 使用与托盘一致的正常电量配色；深色边框适配当前主任务栏的深色背景。
            using (System.Drawing.Icon icon = TrayIconRenderer.CreateIcon(IconSize, IconPercent, false, false))
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                    icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
        }
    }
}
