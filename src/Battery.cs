using System;
using System.Globalization;
using System.Management;

namespace BatteryCare
{
    public class BatterySnapshot
    {
        public int ChargePercent;
        public int RemainingMWh;
        public int FullChargedMWh;
        public int DesignMWh;
        public int VoltageMmVolt;
        public int ChargeRateMw;
        public int DischargeRateMw;
        public int CycleCount;
        public bool PowerOnline;
        public bool Charging;
        public bool Discharging;
        public bool BatteryPresent;
        public double SohPercent;
        public DateTime Timestamp = DateTime.Now;
    }

    public static class BatteryMonitor
    {
        public static BatterySnapshot Read()
        {
            var s = new BatterySnapshot();
            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM BatteryStatus"))
                foreach (ManagementObject o in searcher.Get())
                using (o)
                {
                    s.PowerOnline = Convert.ToBoolean(o["PowerOnline"]);
                    s.Charging = Convert.ToBoolean(o["Charging"]);
                    s.Discharging = Convert.ToBoolean(o["Discharging"]);
                    s.RemainingMWh = Convert.ToInt32(o["RemainingCapacity"]);
                    s.ChargeRateMw = Convert.ToInt32(o["ChargeRate"]);
                    s.DischargeRateMw = Convert.ToInt32(o["DischargeRate"]);
                    s.VoltageMmVolt = Convert.ToInt32(o["Voltage"]);
                    break;
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("BatteryStatus error: " + ex.Message); }

            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM BatteryFullChargedCapacity"))
                foreach (ManagementObject o in searcher.Get())
                using (o)
                {
                    s.FullChargedMWh = Convert.ToInt32(o["FullChargedCapacity"]);
                    break;
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("BatteryFullChargedCapacity error: " + ex.Message); }

            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM BatteryStaticData"))
                foreach (ManagementObject o in searcher.Get())
                using (o)
                {
                    if (o["DesignedCapacity"] != null) s.DesignMWh = Convert.ToInt32(o["DesignedCapacity"]);
                    break;
                }
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM BatteryCycleCount"))
                foreach (ManagementObject o in searcher.Get())
                using (o)
                {
                    if (o["CycleCount"] != null) s.CycleCount = Convert.ToInt32(o["CycleCount"]);
                    break;
                }
            }
            catch { }

            s.BatteryPresent = s.FullChargedMWh > 0 || s.RemainingMWh > 0;
            if (s.FullChargedMWh > 0 && s.RemainingMWh >= 0)
                // 新电池的剩余容量可能暂时高于标定满充容量；展示与日志只取物理百分比 0–100。
                s.ChargePercent = Math.Max(0, Math.Min(100, (int)Math.Round(100.0 * s.RemainingMWh / s.FullChargedMWh)));
            if (s.DesignMWh > 0 && s.FullChargedMWh > 0)
                s.SohPercent = Math.Round(100.0 * s.FullChargedMWh / s.DesignMWh, 1);
            return s;
        }

        public static string FormatLogLine(BatterySnapshot s)
        {
            return "Battery snapshot: charge=" + s.ChargePercent + "% soh=" + s.SohPercent.ToString("0.0", CultureInfo.InvariantCulture) +
                "% full=" + s.FullChargedMWh + "mWh design=" + s.DesignMWh + "mWh cycles=" + s.CycleCount +
                " remaining=" + s.RemainingMWh + "mWh voltage=" + s.VoltageMmVolt + "mV chargeRate=" + s.ChargeRateMw +
                "mW dischargeRate=" + s.DischargeRateMw + "mW powerOnline=" + (s.PowerOnline ? "yes" : "no") +
                " charging=" + (s.Charging ? "yes" : "no") + " discharging=" + (s.Discharging ? "yes" : "no");
        }
    }
}
