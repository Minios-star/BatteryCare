using System;

namespace BatteryCare.Hardware
{
    /// <summary>
    /// Redmi G 2022（TM2135）A11 EC 01.13.00.00 原生滞回限充。
    /// 复用已在实机验证的 EcChargeClient：ITE 扩展命令 0x92/0x93 → 邮箱 0x8150..0x8154。
    /// </summary>
    public sealed class A11EcHardwarePlan : IHardwarePlan
    {
        private static readonly HardwarePlanInfo PlanInfo = new HardwarePlanInfo
        {
            Id = "a11-ec-0113",
            DisplayName = "Redmi G 2022 · EC 原生限充",
            TargetModels = "Redmi G 2022（TM2135）；本机验证固件 A11 EC 01.13.00.00",
            Summary = "适用于 Redmi G 2022：支持 50–100% 充电上限，回充阈值 = 上限 − 20%；同一机型方案同时管理静谧 / 平衡 / 性能档位。",
            SupportsPerformance = true,
            MinimumChargeLimit = 50
        };

        private EcChargeClient _client;
        private HardwareProbeResult _probe;
        private bool _protocolCompatible;
        private string _firmware = "";
        private string _controlError = "";

        public HardwarePlanInfo Info { get { return PlanInfo; } }

        public HardwareProbeResult Probe(MachineIdentity machine)
        {
            bool model = machine.SkuOrBoardStartsWith("TM2135") ||
                (!string.IsNullOrEmpty(machine.Product) &&
                 machine.Product.IndexOf("Redmi G 2022", StringComparison.OrdinalIgnoreCase) >= 0);
            var result = new HardwareProbeResult { ModelMatched = model };
            Dispose();
            _protocolCompatible = false;
            _firmware = "";
            _controlError = "";
            _client = new EcChargeClient();
            if (!_client.Open())
            {
                result.Status = "EC 端口通道不可用：" + _client.Status;
                result.Detail = "需要以管理员身份运行，且已加载 WinRing0_1_2_0 设备。";
                _probe = result;
                return result;
            }

            int b0 = _client.ReadXram(0x8410);
            int b1 = _client.ReadXram(0x8411);
            int b2 = _client.ReadXram(0x8412);
            int b3 = _client.ReadXram(0x8413);
            if (b0 < 0 || b1 < 0 || b2 < 0 || b3 < 0)
            {
                result.Status = "EC 扩展读命令 0x92 无响应";
                result.Detail = "未取得固件标签；未执行任何写入。";
                _probe = result;
                return result;
            }
            _firmware = Hex2(b0) + "." + Hex2(b1) + "." + Hex2(b2) + "." + Hex2(b3);
            bool family = b0 == 0x01 && b1 > 0 && b1 != 0xFF && b2 != 0xFF && b3 != 0xFF;
            bool exactTested = _firmware == "01.13.00.00";

            EcChargeState state = null;
            string stateError = "";
            try { state = _client.GetState(); stateError = ValidateState(state); }
            catch (Exception ex) { stateError = "读取状态异常：" + ex.Message; }

            _protocolCompatible = family && stateError == "";
            result.ProtocolCompatible = _protocolCompatible;
            result.Detail = "主板=" + machine.BoardProduct + " · EC 标签=" + _firmware +
                            (state != null ? " · EC 电量=" + state.Soc + "% · 模式=0x" + Hex2(state.Mode) +
                            " · 已存阈值=" + state.CfgUpper + "%/" + state.CfgLower + "%" : "");
            if (!family)
                result.Status = "EC 固件标签不匹配 A11（读到 " + _firmware + "）";
            else if (stateError != "")
                result.Status = "A11 协议指纹存在，但电池邮箱状态未通过只读检查：" + stateError;
            else if (model && exactTested)
                result.Status = "机型匹配 Redmi G 2022，A11 EC 01.13.00.00 邮箱与状态只读检查通过";
            else if (model)
                result.Status = "机型匹配 Redmi G 2022，EC 固件 " + _firmware + " 通过 A11 只读协议预检（本机验证版本为 01.13.00.00）";
            else
                result.Status = "非 Redmi G 2022，但 A11 EC " + _firmware + " 通过只读协议预检；可在设置中明确选择此方案尝试";
            result.Detail += " · " + result.Status;
            _probe = result;
            return result;
        }

        private static string Hex2(int v) { return (v & 0xFF).ToString("X2"); }

        private static string ValidateState(EcChargeState s)
        {
            if (s == null) return "无状态";
            if (s.Soc < 0 || s.Soc > 100) return "电量越界";
            if (s.Ecwr < 0 || s.Mail < 0 || s.Result < 0 || s.SubState < 0 || s.CfgUpper < 0 || s.CfgLower < 0 || s.Mode < 0)
                return "读取超时或字节不完整";
            if (s.Mode != 0x00 && s.Mode != 0x48) return "未知限充模式 0x" + Hex2(s.Mode);
            if (s.CfgUpper != 0 && (s.CfgUpper < 40 || s.CfgUpper > 100)) return "已存上限不在 A11 协议范围";
            if (s.CfgLower < 0 || s.CfgLower > 100) return "已存回充阈值不在 A11 协议范围";
            return "";
        }

        public HardwareStatus ReadStatus()
        {
            var st = new HardwareStatus { PlanId = PlanInfo.Id, PlanName = PlanInfo.DisplayName };
            if (!_protocolCompatible || _client == null || _probe == null)
            {
                st.Error = _probe == null ? "尚未探测" : _probe.Status;
                st.Summary = "A11 EC 限充不可用";
                st.Detail = _probe == null ? st.Error : _probe.Detail;
                return st;
            }
            try
            {
                var s = _client.GetState();
                st.Available = ValidateState(s) == "";
                if (!st.Available)
                {
                    st.Error = "A11 状态读取无效：" + ValidateState(s);
                    st.Summary = "A11 EC 限充状态不可读";
                    st.Detail = _probe.Detail;
                    return st;
                }
                st.Active = s.NativeActive;
                st.BatteryPercent = s.Soc;
                st.Error = _controlError;
                st.Summary = st.Active
                    ? "EC 原生限充已生效 · 上限 " + s.CfgUpper + "% / 回充 " + s.CfgLower + "% · EC " + s.Soc + "% " +
                      (s.Charging ? "充电中" : (s.Discharging ? "放电中" : "保持"))
                    : (_controlError != "" ? "EC 原生限充未生效：" + _controlError
                        : "EC 滞回限充未启用，固件按原厂策略充电");
                st.Detail = "EC 电量 " + s.Soc + "% · 充电 " + (s.Charging ? "是" : "否") +
                    " · 模式 0x" + Hex2(s.Mode) + " · 子状态 " + s.SubState +
                    " · 阈值 " + s.CfgUpper + "%/" + s.CfgLower + "%" +
                    " · 邮箱(8153/8154) " + s.Upper + "/" + s.Lower +
                    " · 请求电流 " + s.RequestCurrent + " mA · 固件 " + _firmware;
            }
            catch (Exception ex)
            {
                st.Available = false;
                st.Error = "A11 状态读取异常：" + ex.Message;
                st.Summary = "A11 EC 限充状态不可读";
                st.Detail = st.Error;
            }
            return st;
        }

        public bool TryApplyChargeLimit(int percent, out string error)
        {
            error = null;
            if (!_protocolCompatible || _client == null)
            {
                error = "A11 EC 方案未通过只读协议检查：" + (_probe == null ? "尚未探测" : _probe.Status);
                _controlError = error;
                return false;
            }
            bool ok;
            try { ok = _client.TrySetLimit(percent, out error); }
            catch (Exception ex) { error = "A11 EC 写入异常：" + ex.Message; ok = false; }
            _controlError = ok ? "" : (error ?? "固件未确认限充");
            return ok;
        }

        public bool TryRestoreChargeLimit(out string error)
        {
            error = null;
            if (!_protocolCompatible || _client == null)
            {
                error = "A11 EC 方案未通过只读协议检查，无法恢复：" + (_probe == null ? "尚未探测" : _probe.Status);
                _controlError = error;
                return false;
            }
            bool ok;
            try { ok = _client.Restore(out error); }
            catch (Exception ex) { error = "A11 EC 恢复异常：" + ex.Message; ok = false; }
            _controlError = ok ? "" : (error ?? "固件未确认恢复");
            return ok;
        }

        public int ReadPerformance()
        {
            if (_client == null || !_protocolCompatible) return -1;
            return MifsClient.GetProfile();
        }

        public bool TrySetPerformance(int profile, out string error)
        {
            error = null;
            if (_client == null || !_protocolCompatible)
            {
                error = "A11 方案未就绪，无法切换性能档位";
                return false;
            }
            if (!MifsClient.SetProfile(profile))
            {
                error = "固件未确认目标档位";
                return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (_client != null)
            {
                try { _client.Dispose(); } catch { }
                _client = null;
            }
        }
    }
}
