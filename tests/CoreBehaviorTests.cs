using System;
using System.Drawing;
using System.Windows.Media.Imaging;
using BatteryCare;
using BatteryCare.Hardware;

namespace BatteryCareTests
{
    /// <summary>不接触固件、WMI 写入或注册表的纯逻辑回归测试。</summary>
    internal static class CoreBehaviorTests
    {
        private static int _passed;
        private static int _failed;

        private static void Check(bool condition, string name)
        {
            if (condition) { _passed++; Console.WriteLine("PASS " + name); }
            else { _failed++; Console.WriteLine("FAIL " + name); }
        }

        [STAThread]
        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            // 配置：旧字段/缺失字段/null 嵌套对象要回到安全默认，外部编辑的越界值要收敛。
            var fresh = BatteryCareConfig.Normalize(null);
            Check(fresh.ChargeLimitNotifyEnabled && fresh.NativeEcLimitEnabled && fresh.ClosePromptEnabled && fresh.BatteryLogEnabled, "新配置保护、硬件限充、关闭提示与电池日志默认开启");
            Check(fresh.ChargeLimitPercent == 80 && fresh.RepeatReminderHours == 2, "默认上限 80%、提醒间隔 2 小时");
            Check(!fresh.AutoDowngradeEnabled && !fresh.ManualOverrideActive && !fresh.TimeoutsManaged, "自动降耗、手动覆盖与超时托管默认关闭");
            Check(fresh.SelectedHardwarePlan == "" && fresh.ManualProfile == 1, "默认不选择跨机型方案，性能档为平衡");
            var dirty = new BatteryCareConfig
            {
                ChargeLimitPercent = 5, RepeatReminderHours = 99, AutoDowngradeProfile = -3,
                AutoDowngradeBrightnessPercent = 900, ManualProfile = 8, AcProfile = -9, DcProfile = 7,
                CloseDefaultAction = 5, SelectedHardwarePlan = "  " + new string('x', 100) + "  ",
                NativeEcLastError = null, Timeouts = null, OriginalTimeouts = new TimeoutConfig { Ac = new TimeoutTriple { Sleep = 600000 }, Dc = new TimeoutTriple { Display = -50, Hibernate = 30 } }
            };
            dirty = BatteryCareConfig.Normalize(dirty);
            Check(dirty.ChargeLimitPercent == 50 && dirty.RepeatReminderHours == 24, "越界限充与提醒间隔收敛到允许范围");
            Check(dirty.AutoDowngradeProfile == 0 && dirty.AutoDowngradeBrightnessPercent == 100, "自动降耗配置不越界");
            Check(dirty.ManualProfile == 2 && dirty.AcProfile == 0 && dirty.DcProfile == 2 && dirty.CloseDefaultAction == 1, "档位与关闭行为不越界");
            Check(dirty.NativeEcLastError == "" && dirty.Timeouts != null && dirty.Timeouts.Ac != null && dirty.Timeouts.Dc != null, "空对象归一化不产生空引用");
            Check(dirty.SelectedHardwarePlan.Length == 64, "外部超长方案 ID 截断");
            Check(dirty.OriginalTimeouts.Ac.Sleep == 525600 && dirty.OriginalTimeouts.Dc.Display == -1 && dirty.OriginalTimeouts.Dc.Hibernate == 30, "超时快照仅负数视为未设置并限制上限");

            // 提醒：关闭、无电池、AC 断开、低于阈值均不提醒；重复间隔与仅一次由时间状态独立表达。
            var now = new DateTime(2026, 12, 28, 1, 0, 0);
            Check(!PolicyEngine.IsReminderDue(false, true, true, 80, 80, 2, DateTime.MinValue, now), "关闭提醒时不触发");
            Check(!PolicyEngine.IsReminderDue(true, false, true, 80, 80, 2, DateTime.MinValue, now), "无电池不提醒");
            Check(!PolicyEngine.IsReminderDue(true, true, false, 80, 80, 2, DateTime.MinValue, now), "拔电后不提醒");
            Check(!PolicyEngine.IsReminderDue(true, true, true, 79, 80, 2, DateTime.MinValue, now), "低于阈值不提醒");
            Check(PolicyEngine.IsReminderDue(true, true, true, 80, 80, 0, DateTime.MinValue, now), "仅提醒一次：首次到限触发");
            Check(!PolicyEngine.IsReminderDue(true, true, true, 80, 80, 0, DateTime.MaxValue, now), "仅提醒一次：已提醒后不再触发");
            Check(PolicyEngine.IsReminderDue(true, true, true, 85, 80, 2, DateTime.MinValue, now), "重复提醒模式首次到限立即提醒，此后按间隔重复");
            Check(!PolicyEngine.IsReminderDue(true, true, true, 85, 80, 2, now.AddMinutes(-119), now), "重复提醒间隔未到不触发");
            Check(PolicyEngine.IsReminderDue(true, true, true, 85, 80, 2, now.AddHours(-2), now), "重复提醒满 2 小时触发");
            Check(!PolicyEngine.IsReminderDue(true, true, true, 90, 80, 1, now.AddMinutes(10), now), "系统时钟回拨不会刷屏提醒");

            // 电池日志：默认每 60 分钟一条；关闭、无电池、未到点、时钟回拨均跳过，迟到轮询可补记。
            var last = now.AddHours(-1);
            Check(PolicyEngine.IsBatteryLogDue(true, true, last, now), "启用且满 60 分钟记录电池快照");
            Check(!PolicyEngine.IsBatteryLogDue(false, true, last, now.AddHours(-2)), "关闭定时日志不记录");
            Check(!PolicyEngine.IsBatteryLogDue(true, false, last, now.AddHours(-2)), "无电池不记录快照");
            Check(!PolicyEngine.IsBatteryLogDue(true, true, last.AddSeconds(1), now), "不足 60 分钟不记录");
            Check(!PolicyEngine.IsBatteryLogDue(true, true, now.AddMinutes(1), now), "时钟回拨不重复记录");
            Check(PolicyEngine.IsBatteryLogDue(true, true, last, now.AddMinutes(3)), "迟到的轮询补记一次到期快照");

            // 托盘文本：Windows 限制 63 字符，不能因超长导致后续状态更新全部抛异常。
            string longTip = TrayApp.FitToolTip(" BatteryCare\r\n" + new string('电', 100) + " ");
            Check(longTip.Length == 63 && longTip.EndsWith("…") && longTip.IndexOf('\n') < 0 && longTip.IndexOf('\r') < 0, "超长托盘提示压平换行并截断到 63 字符");
            Check(TrayApp.FitToolTip(null) == "" && TrayApp.FitToolTip(" BatteryCare ") == "BatteryCare", "托盘提示空值与首尾空白处理");

            // 展示：机型摘要供设置页，原始 key=value 保留给日志；缺失字段不留空分隔符。
            var m = new MachineIdentity { Manufacturer = "TIMI", Product = "Redmi G 2022", Sku = "TM2135-40770", BoardProduct = "TM2135", BiosVersion = "RMGAD6T0P1313", BiosDate = "09/25/2025" };
            Check(m.Summary == "TIMI Redmi G 2022 · SKU TM2135-40770 · 主板 TM2135 · BIOS RMGAD6T0P1313 (09/25/2025)", "设置页机型摘要完整且可读");
            Check(new MachineIdentity().Summary == "未知机型" && new MachineIdentity { Sku = "ONLY-SKU" }.Summary == "SKU ONLY-SKU", "机型摘要省略空字段");
            var snap = new BatterySnapshot { ChargePercent = 75, SohPercent = 112.4, FullChargedMWh = 71180, DesignMWh = 63300, CycleCount = 1, RemainingMWh = 53050, VoltageMmVolt = 15997 };
            Check(BatteryMonitor.FormatLogLine(snap) == "Battery snapshot: charge=75% soh=112.4% full=71180mWh design=63300mWh cycles=1 remaining=53050mWh voltage=15997mV chargeRate=0mW dischargeRate=0mW powerOnline=no charging=no discharging=no", "电池日志字段与原始容量/SOH 保持完整");

            // 应用图标：窗口复用托盘的玻璃能量仓矢量渲染；EXE 同时嵌入绿色正常态资源供任务栏与资源管理器使用。
            Check(AppVersion.Display == "1.0.1", "界面显示的发布版本与程序集信息一致");
            BitmapSource windowIcon = AppIcon.CreateWindowIcon() as BitmapSource;
            Check(windowIcon != null && windowIcon.Width == 256 && windowIcon.Height == 256 && windowIcon.IsFrozen, "窗口图标由玻璃能量仓渲染为已冻结的 256px 图像");
            using (Icon trayIcon = TrayIconRenderer.CreateIcon(32, 75, false, false))
            {
                Check(trayIcon.Width == 32 && CountGreenPixels(trayIcon.ToBitmap()) > 200, "托盘渲染器在指定尺寸下仍输出绿色能量仓图标");
            }
            using (Icon embeddedIcon = Icon.ExtractAssociatedIcon(typeof(TrayApp).Assembly.Location))
            {
                bool embedded = embeddedIcon != null && embeddedIcon.Width >= 32;
                int green = embedded ? CountGreenPixels(embeddedIcon.ToBitmap()) : 0;
                Check(embedded && green > 100, "可执行文件嵌入绿色玻璃能量仓图标资源");
            }

            Console.WriteLine("RESULT passed=" + _passed + " failed=" + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static int CountGreenPixels(Bitmap bitmap)
        {
            using (bitmap)
            {
                int count = 0;
                for (int y = 0; y < bitmap.Height; y++)
                {
                    for (int x = 0; x < bitmap.Width; x++)
                    {
                        Color c = bitmap.GetPixel(x, y);
                        if (c.A > 0 && c.G > c.R + 20 && c.G > 80) count++;
                    }
                }
                return count;
            }
        }
    }
}
