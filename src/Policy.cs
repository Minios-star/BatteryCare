using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Threading;
using BatteryCare.Hardware;

namespace BatteryCare
{
    public class PolicyEngine
    {
        private readonly BatteryCareConfig _cfg;
        private Timer _timer;
        private DateTime _lastNotify = DateTime.MinValue;
        private DateTime _lastBatteryLog = DateTime.MinValue;
        private int _activeProfile = -1;
        private bool _brightnessLowered = false;
        private int _brightnessBeforeDowngrade = -1;
        private bool _powerSettingsReady = false;
        private readonly object _powerLock = new object();
        private volatile bool _stopped = false;
        // 串行化整轮策略、手动档位与硬件方案切换，避免定时轮询把手动操作覆盖回旧档位。
        private readonly object _tickLock = new object();
        private readonly object _hardwareLock = new object();
        private HardwareManager _hardware;
        private HardwareActivation _activation;
        private IHardwarePlan _plan;
        private bool _hardwareReady = false;
        private HardwareStatus _hardwareStatus = new HardwareStatus();
        private string _hardwareError = "";
        private DateTime _lastHardwareRetry = DateTime.MinValue;
        private MachineIdentity _machine;

        public HardwareStatus HardwareStatus { get { return _hardwareStatus ?? new HardwareStatus(); } }
        public bool HardwareReady { get { return _hardwareReady; } }
        /// <summary>当前机器是否属于已登记方案的适配机型。仅用于识别与界面说明；未适配机型不会进入写入路径。</summary>
        public bool MachineRecognized { get { return _activation != null && _activation.ModelMatched; } }
        public bool IsHardwareManualAttempt { get { return _activation != null && _activation.Manual; } }
        public bool HardwareActive { get { return _hardwareStatus != null && _hardwareStatus.Active; } }
        public string HardwareError { get { return _hardwareError ?? ""; } }
        public string HardwarePlanId { get { return _plan != null ? _plan.Info.Id : ""; } }
        public string HardwarePlanName { get { return _plan != null ? _plan.Info.DisplayName : (_hardware == null ? "正在读取…" : "未选择方案"); } }
        public string HardwarePlanSummary { get { return _plan != null ? _plan.Info.Summary : ""; } }
        /// <summary>供设置页显示的机型摘要；逐字段原始身份仍写入启动诊断日志。</summary>
        public string MachineLine { get { return _machine != null ? _machine.Summary : ""; } }
        public string MachineName
        {
            get
            {
                if (_machine == null) return "";
                string name = (_machine.Manufacturer + " " + _machine.Product).Trim();
                return name != "" ? name : (_machine.BoardProduct != "" ? _machine.BoardProduct : "未知机型");
            }
        }
        public IList<HardwarePlanInfo> HardwarePlans
        {
            get
            {
                var list = new List<HardwarePlanInfo>();
                if (_hardware != null) foreach (var p in _hardware.Plans) list.Add(p.Info);
                return list;
            }
        }
        public bool HardwareSupportsPerformance
        {
            get { return _hardwareReady && _plan != null && _plan.Info.SupportsPerformance; }
        }
        public int MinimumChargeLimit
        {
            get { return _hardwareReady && _plan != null ? _plan.Info.MinimumChargeLimit : 50; }
        }
        public string HardwareDetailText
        {
            get
            {
                if (_hardwareStatus != null && !string.IsNullOrEmpty(_hardwareStatus.Detail))
                    return _hardwareStatus.Detail;
                if (!_hardwareReady) return _machine != null ? _machine.LogLine : "";
                return "";
            }
        }
        public string HardwareStatusText
        {
            get
            {
                var st = HardwareStatus;
                if (_hardwareReady && _plan != null)
                {
                    if (!string.IsNullOrEmpty(st.Error)) return "硬件操作异常：" + st.Error;
                    if (!string.IsNullOrEmpty(st.Summary)) return st.Summary;
                    return st.Active ? "固件限充已生效" : "硬件空闲（按电源状态正常充放电）";
                }
                if (_cfg.NativeEcLimitEnabled && _cfg.ChargeLimitPercent < 100)
                    return "策略守护模式（硬件限充未应用，仅软件提醒）";
                return "策略守护模式（未启用硬件限充）";
            }
        }
        public int ActiveProfile { get { return _activeProfile; } }

        public event Action<BatterySnapshot, string> OnStatus;
        public event Action<string> OnToast;

        public PolicyEngine(BatteryCareConfig cfg) { _cfg = cfg; }

        /// <summary>电池状态日志是否到期：启用、电池在位，且距上次记录已满 60 分钟。</summary>
        public static bool IsBatteryLogDue(bool enabled, bool batteryPresent, DateTime lastLog, DateTime now)
        {
            return enabled && batteryPresent && now - lastLog >= TimeSpan.FromMinutes(60);
        }

        /// <summary>
        /// 到限提醒是否到期。repeatHours=0 时每次连续插电到限只提醒一次，直到拔电或回落到阈值以下。
        /// </summary>
        public static bool IsReminderDue(bool enabled, bool batteryPresent, bool powerOnline, int percent, int threshold,
            int repeatHours, DateTime lastNotify, DateTime now)
        {
            if (!enabled || !batteryPresent || !powerOnline || percent < threshold) return false;
            if (repeatHours <= 0) return lastNotify == DateTime.MinValue;
            return now - lastNotify >= TimeSpan.FromHours(repeatHours);
        }

        public void Start()
        {
            lock (_tickLock)
            {
            lock (_hardwareLock)
            {
                if (_stopped || _timer != null) return;
                // Probe hardware capabilities once at startup
                int commands = MifsClient.Probe();
                BatteryCareConfig.Log("MIFS probe: instance=" + MifsClient.InstanceName + " dialect=" + MifsClient.Dialect +
                    " commands=" + commands + " hwChargeLimit=" + MifsClient.ChargeLimitWmiSupported);

                // Initialize managed power timeouts: snapshot originals once, then apply configured values
                var current = PowerSettings.ReadCurrent();
                BatteryCareConfig.Log("Powercfg current: AC(display=" + current.Ac.Display + ",sleep=" + current.Ac.Sleep +
                    ",hibernate=" + current.Ac.Hibernate + ") DC(display=" + current.Dc.Display + ",sleep=" + current.Dc.Sleep +
                    ",hibernate=" + current.Dc.Hibernate + ")");
                if (_cfg.OriginalTimeouts == null && current.Ac.Display >= 0)
                    _cfg.OriginalTimeouts = current;
                _powerSettingsReady = true;
                if (_cfg.TimeoutsManaged)
                {
                    bool applied = ApplyPowerTimeoutsCore(false);
                    var verify = PowerSettings.ReadCurrent();
                    BatteryCareConfig.Log("Powercfg after apply: ok=" + applied + " AC(display=" + verify.Ac.Display + ",sleep=" + verify.Ac.Sleep +
                        ",hibernate=" + verify.Ac.Hibernate + ") DC(display=" + verify.Dc.Display + ",sleep=" + verify.Dc.Sleep +
                        ",hibernate=" + verify.Dc.Hibernate + ")");
                }

                ConfigureHardware(true);
                _timer = new Timer(TickOnTimer, null, 1000, 15000);
            }
            }
        }

        public void Stop()
        {
            lock (_tickLock)
            {
                lock (_hardwareLock)
                {
                    _stopped = true;
                    if (_timer != null) { _timer.Dispose(); _timer = null; }
                    _hardwareReady = false;
                    if (_hardware != null) { _hardware.Dispose(); _hardware = null; }
                    _plan = null;
                    _activation = null;
                    _hardwareStatus = new HardwareStatus();
                }
                // 退出时撤销本引擎造成的亮度下调；不根据“当前开关值”决定是否还回。
                RestoreBrightnessCore();
            }
        }

        private void TickOnTimer(object state)
        {
            try { Tick(state); }
            catch (Exception ex) { BatteryCareConfig.Log("Policy tick failed: " + ex); }
        }

        private void RefreshHardwareStatusCore()
        {
            if (_hardwareReady && _plan != null)
            {
                try
                {
                    HardwareStatus st = _plan.ReadStatus();
                    _hardwareStatus = st ?? new HardwareStatus { PlanId = _plan.Info.Id, PlanName = _plan.Info.DisplayName, Error = "状态读取返回空值" };
                    _hardwareError = string.IsNullOrEmpty(_hardwareStatus.Error) ? "" : _hardwareStatus.Error;
                }
                catch (Exception ex)
                {
                    _hardwareError = ex.Message;
                    _hardwareStatus = new HardwareStatus { PlanId = _plan.Info.Id, PlanName = _plan.Info.DisplayName, Available = false, Error = ex.Message };
                }
            }
        }

        private void ConfigureHardware(bool silent)
        {
            lock (_hardwareLock)
            {
                if (_hardware != null) { _hardware.Dispose(); _hardware = null; }
                _activation = null;
                _plan = null;
                _hardwareReady = false;
                _hardwareError = "";
                _hardwareStatus = new HardwareStatus { Summary = "正在读取机型与固件…" };
                _machine = MachineIdentity.Read();
                BatteryCareConfig.Log(_machine.LogLine);
                _hardware = new HardwareManager();
                try
                {
                    _activation = _hardware.Resolve(_machine, _cfg.SelectedHardwarePlan);
                    _plan = _activation.Plan;
                    _hardwareReady = _activation.Ready && _plan != null;
                    if (_activation.ModelMatched && !string.IsNullOrEmpty(_cfg.SelectedHardwarePlan))
                    {
                        // 适配机型直接使用自己的方案；清除以前在其他机型上留下的尝试选择。
                        BatteryCareConfig.Log("Cleared manual-attempt selection '" + _cfg.SelectedHardwarePlan + "' because this model is directly supported.");
                        _cfg.SelectedHardwarePlan = "";
                        _cfg.Save();
                    }
                    BatteryCareConfig.Log("Hardware activation: plan=" + (_plan != null ? _plan.Info.Id : "none") +
                        " machineMatched=" + _activation.ModelMatched + " userSelectedAttempt=" + _activation.Manual +
                        " ready=" + _hardwareReady + " selected=" + (_cfg.SelectedHardwarePlan ?? ""));
                    if (_hardwareReady && _cfg.NativeEcLimitEnabled)
                    {
                        ApplyHardwareLimitCore(silent);
                    }
                    else if (_plan == null)
                    {
                        _hardwareError = "当前机型尚未适配，未选择要尝试的方案";
                        _hardwareStatus = new HardwareStatus
                        {
                            Available = false,
                            Active = false,
                            BatteryPercent = -1,
                            Summary = _hardwareError,
                            Detail = _machine.LogLine,
                            Error = _hardwareError
                        };
                        BatteryCareConfig.Log("Hardware plan none: current model is not supported and no plan was chosen; no hardware write.");
                        _cfg.NativeEcLastError = _hardwareError;
                        _cfg.Save();
                        if (!silent && _cfg.NativeEcLimitEnabled && _cfg.ChargeLimitPercent < 100)
                            RaiseToast("硬件限充未应用：" + _hardwareError);
                    }
                    else
                    {
                        RefreshHardwareStatusCore();
                        if (_hardwareReady)
                        {
                            BatteryCareConfig.Log("Hardware limit disabled by config; plan=" + _plan.Info.Id + " active=" + HardwareActive);
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(_hardwareError)) _hardwareError = _activation.Probe != null ? _activation.Probe.Status : "只读协议预检未通过";
                            _hardwareStatus = new HardwareStatus
                            {
                                PlanId = _plan != null ? _plan.Info.Id : "",
                                PlanName = _plan != null ? _plan.Info.DisplayName : "",
                                Available = false,
                                Active = false,
                                BatteryPercent = -1,
                                Summary = _hardwareError,
                                Detail = _machine.LogLine,
                                Error = _hardwareError
                            };
                            BatteryCareConfig.Log("Hardware plan unavailable: plan=" + _plan.Info.Id + " machineMatched=" + _activation.ModelMatched +
                                " userSelectedAttempt=" + _activation.Manual + " error=" + _hardwareError +
                                (_cfg.NativeEcLimitEnabled ? " | hardware limit requested, no write attempted" : ""));
                            _cfg.NativeEcLastError = _hardwareError;
                            _cfg.Save();
                            if (!silent && _cfg.NativeEcLimitEnabled && _cfg.ChargeLimitPercent < 100)
                                RaiseToast("硬件限充未应用：" + _hardwareError);
                        }
                    }
                    if (HardwareSupportsPerformance)
                    {
                        int p = _plan.ReadPerformance();
                        if (p >= 0) _activeProfile = p;
                        BatteryCareConfig.Log("Initial EC profile: " + MifsClient.ProfileName(_activeProfile) + " (" + _activeProfile + ")");
                    }
                    else
                    {
                        _activeProfile = -1;
                        BatteryCareConfig.Log("Performance profile control: not provided by selected hardware plan");
                    }
                }
                catch (Exception ex)
                {
                    _hardwareReady = false;
                    _hardwareError = "硬件初始化异常：" + ex.Message;
                    _hardwareStatus = new HardwareStatus { Available = false, Summary = _hardwareError, Error = _hardwareError };
                    BatteryCareConfig.Log("Hardware initialize exception: " + ex);
                }
            }
        }

        /// <summary>向当前选中的固件方案应用共享上限；未就绪或未验证时只报告，不触碰硬件。</summary>
        private bool ApplyHardwareLimitCore(bool silent)
        {
            int percent = _cfg.ChargeLimitPercent;
            if (!_hardwareReady || _plan == null)
            {
                _hardwareError = string.IsNullOrEmpty(_hardwareError) ? "没有通过预检的硬件方案" : _hardwareError;
                _cfg.NativeEcLastError = _hardwareError;
                BatteryCareConfig.Log("Hardware limit FAILED plan=" + (_plan != null ? _plan.Info.Id : "none") + " target=" + percent +
                    " error=" + _hardwareError + " (no write attempted)");
                _cfg.Save();
                if (!silent) RaiseToast("硬件限充未应用：" + _hardwareError);
                return false;
            }
            string err = "";
            bool ok = false;
            try { ok = _plan.TryApplyChargeLimit(percent, out err); }
            catch (Exception ex) { err = ex.Message; ok = false; }
            RefreshHardwareStatusCore();
            _hardwareError = ok ? "" : (string.IsNullOrEmpty(err) ? "固件未确认目标上限" : err);
            if (ok) _hardwareError = string.IsNullOrEmpty(_hardwareStatus.Error) ? "" : _hardwareStatus.Error;
            _cfg.NativeEcLastError = _hardwareError;
            BatteryCareConfig.Log("Hardware limit " + (ok ? "ENABLED" : "FAILED") + " plan=" + _plan.Info.Id + " target=" + percent +
                " error=" + (_hardwareError ?? "") + " | " + (_hardwareStatus != null ? _hardwareStatus.Detail : ""));
            _cfg.Save();
            if (!silent)
            {
                if (ok) RaiseToast(string.IsNullOrEmpty(_hardwareStatus.Summary) ? HardwareStatusText : _hardwareStatus.Summary);
                else RaiseToast("硬件限充未生效：" + _hardwareError);
            }
            return ok;
        }

        public void ApplyHardwareLimit(bool silent = false)
        {
            lock (_tickLock)
            {
                lock (_hardwareLock) { ApplyHardwareLimitCore(silent); }
            }
            try { PublishStatus(BatteryMonitor.Read()); }
            catch (Exception ex) { BatteryCareConfig.Log("Refresh after hardware limit failed: " + ex.Message); }
        }

        public void RestoreHardwareLimit()
        {
            lock (_tickLock)
            {
            lock (_hardwareLock)
            {
                string err = "";
                bool ok = false;
                if (_hardwareReady && _plan != null)
                {
                    try { ok = _plan.TryRestoreChargeLimit(out err); }
                    catch (Exception ex) { err = ex.Message; ok = false; }
                    RefreshHardwareStatusCore();
                    _hardwareError = ok ? (string.IsNullOrEmpty(_hardwareStatus.Error) ? "" : _hardwareStatus.Error) : (string.IsNullOrEmpty(err) ? "固件未确认恢复结果" : err);
                }
                else
                {
                    err = "当前硬件方案未就绪，未执行恢复";
                }
                _cfg.NativeEcLastError = _hardwareError;
                BatteryCareConfig.Log("Hardware limit RESTORE " + (ok ? "OK" : "FAILED") + " plan=" + (_plan != null ? _plan.Info.Id : "none") +
                    (ok ? "" : " error=" + _hardwareError));
                _cfg.Save();
                RaiseToast(ok ? (string.IsNullOrEmpty(_hardwareStatus.Summary) ? "已恢复方案默认充电策略" : _hardwareStatus.Summary) : "恢复失败：" + _hardwareError);
            }
            }
            try { PublishStatus(BatteryMonitor.Read()); }
            catch (Exception ex) { BatteryCareConfig.Log("Refresh after hardware restore failed: " + ex.Message); }
        }

        /// <summary>
        /// 设置页的“选择适配方案”。只对未适配机型生效：接受方案 ID，空字符串表示取消选择。
        /// 适配机型始终直接执行自己的方案。切换前恢复旧方案；新方案必须先通过只读预检。
        /// </summary>
        public string SelectHardwarePlan(string planId)
        {
            planId = (planId ?? "").Trim();
            lock (_tickLock)
            {
            lock (_hardwareLock)
            {
                if (_hardware == null || _machine == null) return "硬件方案尚未初始化";
                if (_activation != null && _activation.ModelMatched)
                {
                    return "当前机型已直接使用 " + (_plan != null ? _plan.Info.DisplayName : HardwarePlanName) + "，无需选择其他方案";
                }
                IHardwarePlan target = null;
                if (planId != "")
                {
                    foreach (var plan in _hardware.Plans)
                    {
                        if (string.Equals(plan.Info.Id, planId, StringComparison.OrdinalIgnoreCase)) { target = plan; break; }
                    }
                    if (target == null)
                    {
                        string unknown = "未知方案：" + planId + "，未更改选择";
                        BatteryCareConfig.Log(unknown);
                        RaiseToast(unknown);
                        return unknown;
                    }
                    planId = target.Info.Id;
                }
                string current = _cfg.SelectedHardwarePlan ?? "";
                if (planId == current)
                    return current == "" ? "当前未选择方案，不使用硬件方案，也不会写入硬件" : "当前已选择：" + HardwarePlanName;
                BatteryCareConfig.Log("Hardware plan selection requested: machine=" + _machine.LogLine + " current=" + (current == "" ? "none" : current) +
                    " target=" + (planId == "" ? "none(cancel)" : planId));
                if (_plan != null && _hardwareReady && HardwareActive)
                {
                    string err = "";
                    bool restored = false;
                    try { restored = _plan.TryRestoreChargeLimit(out err); }
                    catch (Exception ex) { err = ex.Message; }
                    if (!restored)
                    {
                        string msg = "切换中止：未能恢复旧方案 " + _plan.Info.DisplayName + "：" + err;
                        BatteryCareConfig.Log(msg);
                        RaiseToast(msg);
                        return msg;
                    }
                    BatteryCareConfig.Log("Old hardware plan restored before selection change: " + _plan.Info.Id);
                }
                _cfg.SelectedHardwarePlan = target == null ? "" : target.Info.Id;
                _cfg.Save();
                ConfigureHardware(true);
                string summary;
                if (target == null)
                {
                    summary = "已取消方案选择；仅保留软件策略守护，不应用或写入硬件";
                }
                else if (_activation != null && _activation.ModelMatched)
                {
                    summary = "当前机型直接使用：" + HardwarePlanName + (_hardwareReady ? "" : "（未就绪：" + _hardwareError + "）");
                }
                else if (_activation != null && _activation.Manual)
                {
                    summary = _hardwareReady
                        ? "已选择 " + HardwarePlanName + (_cfg.NativeEcLimitEnabled && _cfg.ChargeLimitPercent < 100
                            ? (HardwareActive ? "，硬件限充已生效" : "，只读预检通过，固件限充尚未生效：" + _hardwareError)
                            : "，只读预检通过；固件限充开关未启用")
                        : "已选择 " + HardwarePlanName + "；未写入：" + _hardwareError;
                }
                else
                {
                    summary = "方案未应用：" + _hardwareError;
                }
                BatteryCareConfig.Log("Hardware plan selection result: " + summary);
                RaiseToast(summary);
                return summary;
            }
            }
        }

        public void ForceEvaluate()
        {
            try { Tick(null); } catch (Exception ex) { BatteryCareConfig.Log("ForceEvaluate error: " + ex.Message); }
        }

        public bool ApplyPowerTimeouts(bool announce = false)
        {
            lock (_powerLock) { return ApplyPowerTimeoutsCore(announce); }
        }

        private bool ApplyPowerTimeoutsCore(bool announce)
        {
            if (!_powerSettingsReady || _stopped) return false;
            if (_cfg.OriginalTimeouts == null)
            {
                var current = PowerSettings.ReadCurrent();
                if (current.Ac.Display >= 0) _cfg.OriginalTimeouts = current;
            }
            if (!PowerSettings.Apply(_cfg.Timeouts))
            {
                // 部分写入失败时尽量回到操作前的实际状态，不把半应用状态标记为“已托管”。
                var rollback = PowerSettings.ReadCurrent();
                bool rolledBack = PowerSettings.Apply(rollback);
                BatteryCareConfig.Log("Powercfg apply incomplete; rollback " + (rolledBack ? "succeeded" : "failed") + "; TimeoutsManaged remains " + _cfg.TimeoutsManaged);
                RaiseToast("电源超时设置未完全生效" + (rolledBack ? "，已尝试恢复原设置" : "，且回滚未完全成功，请检查 Windows 电源设置"));
                return false;
            }
            _cfg.TimeoutsManaged = true;
            _cfg.Save();
            if (announce) RaiseToast("电源超时设置已应用并保存");
            return true;
        }

        public bool RestoreOriginalTimeouts()
        {
            lock (_powerLock)
            {
                if (_stopped) return false;
                var orig = _cfg.OriginalTimeouts;
                if (orig == null) orig = PowerSettings.ReadCurrent();
                if (!PowerSettings.Apply(orig))
                {
                    BatteryCareConfig.Log("Restore original powercfg timeouts failed; managed state unchanged");
                    RaiseToast("恢复系统原始电源超时设置失败，请检查当前电源设置");
                    return false;
                }
                if (_cfg.OriginalTimeouts == null) _cfg.OriginalTimeouts = CopyTimeouts(orig);
                // 不能把同一对象同时当作“原始快照”和“当前编辑值”；后续滑块修改会污染回滚值。
                _cfg.Timeouts = CopyTimeouts(orig);
                _cfg.TimeoutsManaged = false;
                _cfg.Save();
                RaiseToast("已恢复系统原始电源超时设置");
                return true;
            }
        }

        private static TimeoutConfig CopyTimeouts(TimeoutConfig value)
        {
            return new TimeoutConfig
            {
                Ac = new TimeoutTriple { Display = value.Ac.Display, Sleep = value.Ac.Sleep, Hibernate = value.Ac.Hibernate },
                Dc = new TimeoutTriple { Display = value.Dc.Display, Sleep = value.Dc.Sleep, Hibernate = value.Dc.Hibernate }
            };
        }

        public void SetProfile(int profile, bool manual)
        {
            lock (_tickLock)
            {
                lock (_hardwareLock)
                {
                    if (_stopped) return;
                    if (!HardwareSupportsPerformance)
                    {
                        BatteryCareConfig.Log("Profile switch ignored: selected hardware plan does not support performance control");
                        RaiseToast("当前机型方案不提供性能档位控制");
                        return;
                    }
                    string err = "";
                    bool ok = false;
                    try { ok = _plan.TrySetPerformance(profile, out err); }
                    catch (Exception ex) { err = ex.Message; ok = false; }
                    if (ok)
                    {
                        _activeProfile = profile;
                        if (manual)
                        {
                            _cfg.ManualProfile = profile;
                            _cfg.ManualOverrideActive = true;
                            _cfg.Save();
                        }
                        RaiseToast("已切换性能档位：" + MifsClient.ProfileName(profile) + "（硬件回读已确认）");
                        // 立即刷新界面与托盘提示，不等下一次 15 秒轮询
                        try { PublishStatus(BatteryMonitor.Read()); }
                        catch (Exception ex) { BatteryCareConfig.Log("Refresh after profile switch failed: " + ex.Message); }
                    }
                    else
                    {
                        BatteryCareConfig.Log("Profile switch not applied: requested=" + profile + " error=" + err);
                        RaiseToast("EC 档位切换失败：" + (string.IsNullOrEmpty(err) ? "固件未确认该档位，详情见日志" : err));
                    }
                }
            }
        }

        public void ClearManualOverride()
        {
            lock (_tickLock)
            {
                if (_stopped) return;
                _cfg.ManualOverrideActive = false;
                _cfg.Save();
            }
            ForceEvaluate();
            RaiseToast("已恢复自动档位策略");
        }

        private void RaiseToast(string message)
        {
            BatteryCareConfig.Log("Toast: " + message);
            Delegate[] handlers = OnToast != null ? OnToast.GetInvocationList() : new Delegate[0];
            foreach (Delegate d in handlers)
            {
                try { ((Action<string>)d)(message); }
                catch (Exception ex) { BatteryCareConfig.Log("Toast subscriber failed: " + ex.Message); }
            }
        }

        private void Tick(object state)
        {
            lock (_tickLock) { TickCore(state); }
        }

        private void TickCore(object state)
        {
            if (_stopped) return;
            BatterySnapshot s = BatteryMonitor.Read();

            // 0. Firmware charge limit: refresh through the selected plan; retry only when its own preconditions pass.
            lock (_hardwareLock)
            {
                if (_hardwareReady && _plan != null)
                {
                    RefreshHardwareStatusCore();
                    if (_cfg.NativeEcLimitEnabled && !HardwareActive && _cfg.ChargeLimitPercent < 100 && s.PowerOnline &&
                        (DateTime.Now - _lastHardwareRetry).TotalMinutes >= 1)
                    {
                        _lastHardwareRetry = DateTime.Now;
                        string retryErr = "";
                        bool retried = false;
                        try { retried = _plan.TryApplyChargeLimit(_cfg.ChargeLimitPercent, out retryErr); }
                        catch (Exception ex) { retryErr = ex.Message; retried = false; }
                        RefreshHardwareStatusCore();
                        _hardwareError = retried
                            ? (string.IsNullOrEmpty(_hardwareStatus.Error) ? "" : _hardwareStatus.Error)
                            : (string.IsNullOrEmpty(retryErr) ? "固件未确认目标上限" : retryErr);
                        _cfg.NativeEcLastError = _hardwareError;
                        BatteryCareConfig.Log("Hardware limit retry plan=" + _plan.Info.Id + " target=" + _cfg.ChargeLimitPercent +
                            (retried ? " -> OK" : " -> FAILED " + _hardwareError));
                        _cfg.Save();
                    }
                    if (HardwareSupportsPerformance)
                    {
                        int actual = _plan.ReadPerformance();
                        if (actual >= 0) _activeProfile = actual;
                    }
                }
            }

            // 1. Charge limit reminder (default on, threshold 80%)
            DateTime reminderNow = DateTime.Now;
            DateTime lastReminder = _cfg.RepeatReminderHours > 0 && _lastNotify == DateTime.MaxValue ? DateTime.MinValue : _lastNotify;
            bool reminderDue = IsReminderDue(_cfg.ChargeLimitNotifyEnabled, s.BatteryPresent, s.PowerOnline,
                s.ChargePercent, _cfg.ChargeLimitPercent, _cfg.RepeatReminderHours, lastReminder, reminderNow);
            if (reminderDue)
            {
                // 单次提醒用 MaxValue 标记本轮已提醒；拔电或回落到阈值以下时再复位。
                _lastNotify = _cfg.RepeatReminderHours <= 0 ? DateTime.MaxValue : reminderNow;
                RaiseToast("电量已达 " + _cfg.ChargeLimitPercent + "%，建议拔下电源以养护电池");
            }
            if (!s.PowerOnline || s.ChargePercent < _cfg.ChargeLimitPercent)
                _lastNotify = DateTime.MinValue;

            // 2. Auto downgrade at limit (default OFF) + 3. Auto profile by power source
            bool wantDowngrade = _cfg.AutoDowngradeEnabled && s.PowerOnline && s.BatteryPresent &&
                                 s.ChargePercent >= _cfg.ChargeLimitPercent;
            // 亮度独立跟踪“是否由本引擎下调过”：关闭降耗或亮度选项、拔电、退出软件都必须还回原值。
            bool wantDim = wantDowngrade && _cfg.AutoDowngradeBrightness;
            if (wantDim && !_brightnessLowered)
            {
                _brightnessBeforeDowngrade = GetBrightness();
                if (_brightnessBeforeDowngrade >= 0)
                {
                    SetBrightness(_cfg.AutoDowngradeBrightnessPercent);
                    BatteryCareConfig.Log("Auto downgrade lowered brightness from " + _brightnessBeforeDowngrade +
                        "% to " + _cfg.AutoDowngradeBrightnessPercent + "%");
                }
                // WMI 不支持的机型也记为已尝试，避免每个轮询周期重复调用；原值为 -1 时不做恢复写入。
                _brightnessLowered = true;
            }
            else if (!wantDim && _brightnessLowered)
            {
                RestoreBrightnessCore();
            }

            if (!_cfg.ManualOverrideActive)
            {
                int targetProfile;
                if (wantDowngrade)
                    targetProfile = _cfg.AutoDowngradeProfile;
                else if (_cfg.AutoProfileBySource)
                    targetProfile = s.PowerOnline ? _cfg.AcProfile : _cfg.DcProfile;
                else
                    targetProfile = _cfg.ManualProfile;

                if (targetProfile != _activeProfile && HardwareSupportsPerformance)
                {
                    lock (_hardwareLock)
                    {
                        string profileErr = "";
                        bool applied = false;
                        try { applied = _plan.TrySetPerformance(targetProfile, out profileErr); }
                        catch (Exception ex) { profileErr = ex.Message; applied = false; }
                        if (applied)
                        {
                            _activeProfile = targetProfile;
                            BatteryCareConfig.Log("Policy switched profile -> " + MifsClient.ProfileName(targetProfile));
                        }
                        else
                        {
                            BatteryCareConfig.Log("Policy profile switch failed -> " + MifsClient.ProfileName(targetProfile) + ": " + profileErr);
                        }
                    }
                }
            }

            // 4. 定时电池状态日志（每 60 分钟一次，可在设置中关闭；关键事件日志不受此开关影响）
            if (IsBatteryLogDue(_cfg.BatteryLogEnabled, s.BatteryPresent, _lastBatteryLog, DateTime.Now))
            {
                _lastBatteryLog = DateTime.Now;
                BatteryCareConfig.Log(BatteryMonitor.FormatLogLine(s));
            }

            PublishStatus(s);
        }

        private void PublishStatus(BatterySnapshot s)
        {
            string profileText = HardwareSupportsPerformance ? " · 档位 " + MifsClient.ProfileName(_activeProfile) : "";
            string status = "电量 " + s.ChargePercent + "% · " + (s.PowerOnline ? "交流供电" : "电池供电") + profileText +
                     " · " + HardwareStatusText;
            Delegate[] handlers = OnStatus != null ? OnStatus.GetInvocationList() : new Delegate[0];
            foreach (Delegate d in handlers)
            {
                try { ((Action<BatterySnapshot, string>)d)(s, status); }
                catch (Exception ex) { BatteryCareConfig.Log("Status subscriber failed: " + ex.Message); }
            }
        }

        private void RestoreBrightnessCore()
        {
            if (!_brightnessLowered) return;
            int original = _brightnessBeforeDowngrade;
            _brightnessLowered = false;
            _brightnessBeforeDowngrade = -1;
            if (original >= 0)
            {
                SetBrightness(original);
                BatteryCareConfig.Log("Auto downgrade restored brightness to " + original + "%");
            }
        }

        private static int GetBrightness()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightness"))
                foreach (ManagementObject o in s.Get())
                using (o)
                    return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch (Exception ex) { BatteryCareConfig.Log("GetBrightness unsupported: " + ex.Message); }
            return -1;
        }

        private static void SetBrightness(int percent)
        {
            try
            {
                using (var s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                foreach (ManagementObject o in s.Get())
                using (o)
                {
                    using (var p = o.GetMethodParameters("WmiSetBrightness"))
                    {
                        p["Timeout"] = 1;
                        p["Brightness"] = (byte)Math.Max(0, Math.Min(100, percent));
                        o.InvokeMethod("WmiSetBrightness", p, null);
                    }
                    break;
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("SetBrightness unsupported: " + ex.Message); }
        }
    }
}
