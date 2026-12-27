using System;
using System.Collections.Generic;

namespace BatteryCare.Hardware
{
    /// <summary>
    /// 机型适配注册表。规则只有两条：
    /// 1) 当前机型属于某个已适配方案 → 直接使用该方案；
    /// 2) 当前机型未适配 → 只有用户在设置页明确选择的方案才可进入只读预检，绝不替用户挑选或回退到其他方案。
    /// 探测全部只读；预检失败的方案不会进入写入路径。
    /// </summary>
    public sealed class HardwareManager : IDisposable
    {
        private readonly List<IHardwarePlan> _plans = new List<IHardwarePlan>();
        private readonly Action<string> _log;
        private bool _disposed;

        public HardwareManager() : this(null) { }

        /// <summary>可注入方案目录，便于新增机型与验证机型分支；无参构造注册目前唯一的 Redmi G 2022 方案。</summary>
        public HardwareManager(IEnumerable<IHardwarePlan> plans) : this(plans, null) { }

        /// <summary>可注入方案目录与诊断日志接收器；生产环境省略日志参数即写入 BatteryCare 日志。</summary>
        public HardwareManager(IEnumerable<IHardwarePlan> plans, Action<string> log)
        {
            _log = log ?? BatteryCareConfig.Log;
            if (plans == null)
            {
                _plans.Add(new A11EcHardwarePlan());
            }
            else
            {
                foreach (var plan in plans)
                {
                    if (plan == null) throw new ArgumentException("plan is null", "plans");
                    if (plan.Info == null || string.IsNullOrEmpty(plan.Info.Id)) throw new ArgumentException("plan has no id", "plans");
                    foreach (var existing in _plans)
                        if (string.Equals(existing.Info.Id, plan.Info.Id, StringComparison.OrdinalIgnoreCase))
                            throw new ArgumentException("duplicate plan id: " + plan.Info.Id, "plans");
                    _plans.Add(plan);
                }
            }
        }

        public IList<IHardwarePlan> Plans { get { return _plans.AsReadOnly(); } }

        public HardwareActivation Resolve(MachineIdentity machine, string selectedPlanId)
        {
            if (_disposed) throw new ObjectDisposedException("HardwareManager");
            if (machine == null) throw new ArgumentNullException("machine");
            var probes = new List<KeyValuePair<IHardwarePlan, HardwareProbeResult>>();
            foreach (var plan in _plans)
            {
                HardwareProbeResult probe;
                try { probe = plan.Probe(machine); }
                catch (Exception ex)
                {
                    probe = new HardwareProbeResult { Status = "探针异常：" + ex.Message, Detail = ex.ToString() };
                    Log("Hardware probe exception [" + plan.Info.Id + "]: " + ex.Message);
                }
                if (probe == null) probe = new HardwareProbeResult { Status = "探针无结果", Detail = "Probe returned null" };
                probes.Add(new KeyValuePair<IHardwarePlan, HardwareProbeResult>(plan, probe));
                Log("Hardware probe [" + plan.Info.Id + "]: " + plan.Info.DisplayName +
                    " | modelMatched=" + probe.ModelMatched + " protocolCompatible=" + probe.ProtocolCompatible +
                    " | " + probe.Status + " | " + probe.Detail);
            }

            // 适配机型：直接采用对应方案，不提供“自动挑选”选项，也不因预检失败改投其他方案。
            IHardwarePlan matchedPlan = null;
            HardwareProbeResult matchedProbe = null;
            foreach (var pair in probes)
            {
                if (!pair.Value.ModelMatched) continue;
                if (matchedPlan == null) { matchedPlan = pair.Key; matchedProbe = pair.Value; }
                if (pair.Value.ProtocolCompatible)
                {
                    matchedPlan = pair.Key;
                    matchedProbe = pair.Value;
                    break;
                }
            }
            if (matchedPlan != null)
            {
                var direct = new HardwareActivation
                {
                    Plan = matchedPlan, Info = matchedPlan.Info, Probe = matchedProbe,
                    Manual = false, Ready = matchedProbe.ProtocolCompatible
                };
                Log("Hardware route: model-matched plan=" + matchedPlan.Info.Id +
                    " ready=" + direct.Ready + " | " + matchedProbe.Status);
                return direct;
            }

            // 未适配机型：只接受用户在设置页明确点选的方案；不接受“auto”等隐藏默认值。
            string selected = (selectedPlanId ?? "").Trim();
            if (selected != "")
            {
                foreach (var pair in probes)
                {
                    if (!string.Equals(pair.Key.Info.Id, selected, StringComparison.OrdinalIgnoreCase)) continue;
                    var attempt = new HardwareActivation
                    {
                        Plan = pair.Key, Info = pair.Key.Info, Probe = pair.Value,
                        Manual = true, Ready = pair.Value.ProtocolCompatible
                    };
                    Log("Hardware route: non-matching model, user-selected plan=" + pair.Key.Info.Id +
                        " ready=" + attempt.Ready + " | " + pair.Value.Status);
                    return attempt;
                }
                Log("Hardware selection ignored: plan '" + selected + "' is not registered; no write attempted.");
            }
            Log("Hardware route: non-matching model, no plan selected; no hardware write.");
            return new HardwareActivation { Manual = false, Ready = false };
        }

        private void Log(string message)
        {
            try { _log(message); } catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var p in _plans)
            {
                try { p.Dispose(); } catch { }
            }
        }
    }
}
