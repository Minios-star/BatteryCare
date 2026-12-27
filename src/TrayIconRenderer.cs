using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BatteryCare
{
    /// <summary>
    /// 方案 D「玻璃能量仓」托盘图标的生产渲染器（纯 GDI+ 矢量，无外部图片依赖）。
    /// 高分辨率绘制后按系统小图标尺寸缩放；绿色/琥珀色与深/浅任务栏玻璃边缘自动适配。
    /// </summary>
    public static class TrayIconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private const int MasterSize = 512;
        private const float Grid = 32f;
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        /// <summary>当前任务栏是否为浅色（SystemUsesLightTheme）。读取失败时沿用深色边缘。</summary>
        public static bool IsLightTaskbar()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    if (key != null)
                    {
                        object value = key.GetValue("SystemUsesLightTheme");
                        if (value is int) return ((int)value) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>生成可直接赋给 NotifyIcon.Icon 的托管图标（拥有独立 HICON，调用方负责释放旧图标）。</summary>
        public static Icon CreateIcon(int percent, bool limitReached)
        {
            // 系统托盘在 100% 缩放下为 16×16；125%/150% 时为 20/24×24，按同一矢量重新采样。
            int side = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
            if (side < 16) side = 16;
            if (side > 64) side = 64;
            return CreateIcon(side, percent, limitReached, IsLightTaskbar());
        }

        /// <summary>按指定像素尺寸与任务栏明暗渲染图标；返回独立托管图标，供托盘与窗口/任务栏共用。</summary>
        public static Icon CreateIcon(int pixelSize, int percent, bool limitReached, bool lightTaskbar)
        {
            using (Bitmap bitmap = RenderBitmap(pixelSize, percent, limitReached, lightTaskbar))
            {
                IntPtr hIcon = bitmap.GetHicon();
                try
                {
                    using (Icon temporary = Icon.FromHandle(hIcon))
                        return (Icon)temporary.Clone();
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        /// <summary>返回指定像素尺寸的透明 PNG 级 ARGB 位图，供托盘与预览测试共用同一渲染路径。</summary>
        public static Bitmap RenderBitmap(int pixelSize, int percent, bool limitReached, bool lightTaskbar)
        {
            if (pixelSize < 8 || pixelSize > 1024) throw new ArgumentOutOfRangeException("pixelSize");
            percent = Math.Max(0, Math.Min(100, percent));
            using (Bitmap master = RenderMaster(percent, limitReached, lightTaskbar))
            {
                if (pixelSize == MasterSize) return (Bitmap)master.Clone();
                return Downscale(master, pixelSize);
            }
        }

        private static Bitmap RenderMaster(int percent, bool limitReached, bool lightTaskbar)
        {
            Bitmap surface = new Bitmap(MasterSize, MasterSize, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics g = Graphics.FromImage(surface))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    DrawGlass(g, MasterSize / Grid, percent, limitReached, lightTaskbar);
                }
                return surface;
            }
            catch
            {
                surface.Dispose();
                throw;
            }
        }

        private static void DrawGlass(Graphics g, float u, int percent, bool limitReached, bool lightTaskbar)
        {
            bool normal = !limitReached;
            Color rim;
            Color baseTop, baseBottom;
            Color nubColor;
            Color fillTop, fillBottom;
            int sheenAlpha;

            if (lightTaskbar)
            {
                rim = Color.FromArgb(176, 14, 105, 118);
                if (normal)
                {
                    baseTop = Color.FromArgb(52, 92, 193, 198);
                    baseBottom = Color.FromArgb(24, 44, 143, 153);
                    nubColor = Color.FromArgb(235, 33, 199, 180);
                    fillTop = Color.FromArgb(244, 96, 248, 202);
                    fillBottom = Color.FromArgb(238, 0, 150, 136);
                }
                else
                {
                    baseTop = Color.FromArgb(52, 242, 186, 130);
                    baseBottom = Color.FromArgb(24, 220, 143, 86);
                    nubColor = Color.FromArgb(232, 245, 140, 73);
                    fillTop = Color.FromArgb(246, 255, 209, 122);
                    fillBottom = Color.FromArgb(240, 255, 122, 66);
                }
                sheenAlpha = 58;
            }
            else
            {
                rim = Color.FromArgb(196, 228, 252, 255);
                if (normal)
                {
                    baseTop = Color.FromArgb(42, 214, 250, 255);
                    baseBottom = Color.FromArgb(22, 122, 198, 220);
                    nubColor = Color.FromArgb(230, 60, 220, 203);
                    fillTop = Color.FromArgb(244, 96, 248, 202);
                    fillBottom = Color.FromArgb(238, 0, 150, 136);
                }
                else
                {
                    baseTop = Color.FromArgb(42, 255, 234, 210);
                    baseBottom = Color.FromArgb(22, 235, 175, 132);
                    nubColor = Color.FromArgb(228, 255, 164, 95);
                    fillTop = Color.FromArgb(246, 255, 209, 122);
                    fillBottom = Color.FromArgb(240, 255, 122, 66);
                }
                sheenAlpha = 76;
            }

            // 1. 玻璃电极（先画，让主体覆盖其左端连接处）
            using (GraphicsPath nub = RoundRect(u, 27.0f, 12.4f, 3.1f, 7.2f, 2.8f))
            {
                using (SolidBrush b = new SolidBrush(nubColor)) g.FillPath(b, nub);
                using (Pen p = new Pen(rim, 1.05f * u)) g.DrawPath(p, nub);
            }

            // 2. 半透明磨砂玻璃外壳
            RectangleF bodyBounds = new RectangleF(2.9f * u, 6.3f * u, 24.5f * u, 19.4f * u);
            using (GraphicsPath body = RoundRect(u, 2.9f, 6.3f, 24.5f, 19.4f, 7.6f))
            {
                using (LinearGradientBrush baseBrush = new LinearGradientBrush(bodyBounds, baseTop, baseBottom, 90f))
                {
                    baseBrush.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(baseBrush, body);
                }

                // 3. 电量液体：由底部向上增长，弧度随液面高度收敛，低电量也不会溢出玻璃仓
                float innerX = 4.45f, innerBottom = 24.1f, innerW = 21.4f, innerH = 16.2f;
                float fillH = innerH * percent / 100f;
                float liquidTop = innerBottom - fillH;
                if (fillH > 0.01f)
                {
                    float innerRadius = Math.Min(6.2f, fillH / 2f);
                    RectangleF fillBounds = new RectangleF(innerX * u, liquidTop * u, innerW * u, fillH * u);
                    using (GraphicsPath liquid = RoundRect(u, innerX, liquidTop, innerW, fillH, innerRadius))
                    using (LinearGradientBrush fillBrush = new LinearGradientBrush(fillBounds, fillTop, fillBottom, 90f))
                    {
                        fillBrush.WrapMode = WrapMode.TileFlipXY;
                        g.FillPath(fillBrush, liquid);
                    }
                    // 4. 仅当气泡完整位于液面之下才绘制；低电量时自然消失
                    DrawBubble(g, u, 20.8f, 15.7f, 1.02f, 98, liquidTop);
                    DrawBubble(g, u, 22.25f, 17.75f, 0.56f, 84, liquidTop);
                    DrawBubble(g, u, 19.3f, 19.0f, 0.38f, 62, liquidTop);
                    DrawBubble(g, u, 15.2f, 20.15f, 0.30f, 48, liquidTop);
                }

                // 5. 顶部柔光与玻璃左上角的两处小高光
                Color sheenTop = Color.FromArgb(sheenAlpha, 255, 255, 255);
                Color sheenBottom = Color.FromArgb(0, 255, 255, 255);
                using (LinearGradientBrush sheen = new LinearGradientBrush(bodyBounds, sheenTop, sheenBottom, 90f))
                {
                    sheen.WrapMode = WrapMode.TileFlipXY;
                    g.FillPath(sheen, body);
                }
                using (SolidBrush gloss = new SolidBrush(Color.FromArgb(86, 255, 255, 255)))
                using (GraphicsPath glint = RoundRect(u, 5.4f, 7.9f, 2.6f, 1.0f, 0.5f))
                    g.FillPath(gloss, glint);
                using (SolidBrush gloss = new SolidBrush(Color.FromArgb(72, 255, 255, 255)))
                    g.FillEllipse(gloss, 9.15f * u, 8.05f * u, 0.90f * u, 0.90f * u);

                // 6. 玻璃边缘（最后叠加，保持通透的高光轮廓）
                using (Pen p = new Pen(rim, 1.5f * u))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawPath(p, body);
                }
            }
        }

        private static void DrawBubble(Graphics g, float u, float cx, float cy, float radius, int alpha, float liquidTop)
        {
            if (cy - radius < liquidTop + 0.20f) return;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255)))
                g.FillEllipse(b, (cx - radius) * u, (cy - radius) * u, radius * 2f * u, radius * 2f * u);
        }

        /// <summary>以 32 单位网格坐标创建圆角矩形；圆角自动限制在两个方向半宽以内。</summary>
        private static GraphicsPath RoundRect(float u, float x, float y, float w, float h, float radius)
        {
            if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException("w");
            radius = Math.Max(0f, Math.Min(radius, Math.Min(w, h) / 2f));
            float left = x * u, top = y * u, right = (x + w) * u, bottom = (y + h) * u;
            float d = radius * 2f * u;
            GraphicsPath path = new GraphicsPath();
            if (d <= 0.01f)
            {
                path.AddRectangle(RectangleF.FromLTRB(left, top, right, bottom));
                path.CloseFigure();
                return path;
            }
            path.AddArc(left, top, d, d, 180f, 90f);
            path.AddArc(right - d, top, d, d, 270f, 90f);
            path.AddArc(right - d, bottom - d, d, d, 0f, 90f);
            path.AddArc(left, bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static Bitmap Downscale(Bitmap source, int size)
        {
            Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics g = Graphics.FromImage(result))
                using (ImageAttributes attributes = new ImageAttributes())
                {
                    g.Clear(Color.Transparent);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    // TileFlipXY 避免透明边缘在缩小时混入画布外的黑/白边
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, source.Width, source.Height,
                        GraphicsUnit.Pixel, attributes);
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }
    }
}
