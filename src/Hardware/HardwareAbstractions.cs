using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace BatteryCare.Hardware
{
    /// <summary>只读的机器身份。用于识别适配机型与写入诊断日志，不作为安全边界。</summary>
    public sealed class MachineIdentity
    {
        public string Manufacturer = "";
        public string Product = "";
        public string Sku = "";
        public string BoardProduct = "";
        public string BiosVersion = "";
        public string BiosDate = "";

        public static MachineIdentity Read()
        {
            var m = new MachineIdentity();
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (k != null)
                    {
                        m.Manufacturer = Text(k, "SystemManufacturer");
                        m.Product = Text(k, "SystemProductName");
                        m.Sku = Text(k, "SystemSKU");
                        m.BoardProduct = Text(k, "BaseBoardProduct");
                        m.BiosVersion = Text(k, "BIOSVersion");
                        m.BiosDate = Text(k, "BIOSReleaseDate");
                    }
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("Machine identity read failed: " + ex.Message); }
            return m;
        }

        private static string Text(RegistryKey k, string name)
        {
            object v = k.GetValue(name);
            return v == null ? "" : v.ToString().Trim();
        }

        public string Summary
        {
            get
            {
                var parts = new List<string>();
                string name = (Manufacturer + " " + Product).Trim();
                if (name != "") parts.Add(name);
                if (Sku != "") parts.Add("SKU " + Sku);
                if (BoardProduct != "") parts.Add("主板 " + BoardProduct);
                if (BiosVersion != "") parts.Add("BIOS " + BiosVersion + (BiosDate != "" ? " (" + BiosDate + ")" : ""));
                return parts.Count == 0 ? "未知机型" : string.Join(" · ", parts.ToArray());
            }
        }

        public string LogLine
        {
            get
            {
                return "manufacturer=" + Manufacturer + " product=" + Product + " sku=" + Sku +
                       " board=" + BoardProduct + " bios=" + BiosVersion + " (" + BiosDate + ")";
            }
        }

        public bool SkuOrBoardStartsWith(string prefix)
        {
            string p = (prefix ?? "").Trim().ToUpperInvariant();
            return Sku.Trim().ToUpperInvariant().StartsWith(p, StringComparison.Ordinal) ||
                   BoardProduct.Trim().ToUpperInvariant().StartsWith(p, StringComparison.Ordinal);
        }
    }

    public sealed class HardwarePlanInfo
    {
        public string Id = "";
        public string DisplayName = "";
        public string TargetModels = "";
        public string Summary = "";
        public bool SupportsPerformance = false;
        public int MinimumChargeLimit = 50;
    }

    public sealed class HardwareProbeResult
    {
        public bool ModelMatched;
        public bool ProtocolCompatible;
        /// <summary>机型属于该方案的适配范围，且只读协议探针通过；适配机型据此直接使用方案。</summary>
        public bool ModelAndProtocolReady { get { return ModelMatched && ProtocolCompatible; } }
        public string Status = "";
        public string Detail = "";
    }

    public sealed class HardwareStatus
    {
        public string PlanId = "";
        public string PlanName = "";
        public bool Available;
        public bool Active;
        public int BatteryPercent = -1;
        public string Summary = "";
        public string Detail = "";
        public string Error = "";
    }

    public sealed class HardwareActivation
    {
        public IHardwarePlan Plan;
        public HardwarePlanInfo Info;
        public HardwareProbeResult Probe;
        /// <summary>true 仅表示未适配机型用户在设置页明确选择了尝试方案。</summary>
        public bool Manual;
        public bool Ready;
        public bool ModelMatched { get { return Probe != null && Probe.ModelMatched; } }
    }

    /// <summary>
    /// 机型适配边界：未来新增机型时实现此接口并在 HardwareManager 注册。
    /// 实现只负责自身的机型识别、只读协议探测、限充/恢复以及可选的性能档位；
    /// 定时、提醒、降档、日志等策略由 PolicyEngine 统一处理。
    /// </summary>
    public interface IHardwarePlan : IDisposable
    {
        HardwarePlanInfo Info { get; }
        HardwareProbeResult Probe(MachineIdentity machine);
        HardwareStatus ReadStatus();
        bool TryApplyChargeLimit(int percent, out string error);
        bool TryRestoreChargeLimit(out string error);
        int ReadPerformance();
        bool TrySetPerformance(int profile, out string error);
    }
}
