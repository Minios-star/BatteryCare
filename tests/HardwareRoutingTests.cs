using System;
using System.Collections.Generic;
using BatteryCare;
using BatteryCare.Hardware;

namespace BatteryCareTests
{
    /// <summary>无硬件副作用的方案替身：只返回预定的只读探针结果；任何写入立刻计为失败。</summary>
    internal sealed class StubPlan : IHardwarePlan
    {
        public readonly HardwarePlanInfo PlanInfo = new HardwarePlanInfo();
        public Func<MachineIdentity, HardwareProbeResult> ProbeFunc;
        public int ApplyCalls;
        public int RestoreCalls;
        public int SetProfileCalls;

        public HardwarePlanInfo Info { get { return PlanInfo; } }
        public HardwareProbeResult Probe(MachineIdentity machine) { return ProbeFunc(machine); }
        public HardwareStatus ReadStatus() { return new HardwareStatus { PlanId = PlanInfo.Id, PlanName = PlanInfo.DisplayName, Available = true }; }
        public bool TryApplyChargeLimit(int percent, out string error) { ApplyCalls++; error = "stub: writes are forbidden in routing tests"; return false; }
        public bool TryRestoreChargeLimit(out string error) { RestoreCalls++; error = "stub: writes are forbidden in routing tests"; return false; }
        public int ReadPerformance() { return -1; }
        public bool TrySetPerformance(int profile, out string error) { SetProfileCalls++; error = "stub: writes are forbidden in routing tests"; return false; }
        public void Dispose() { }
    }

    internal static class HardwareRoutingTests
    {
        private static int _passed;
        private static int _failed;
        private static readonly List<StubPlan> AllStubs = new List<StubPlan>();

        private static void Check(bool condition, string name)
        {
            if (condition) { _passed++; Console.WriteLine("PASS " + name); }
            else { _failed++; Console.WriteLine("FAIL " + name); }
        }

        private static MachineIdentity Machine(string vendor, string product, string sku)
        {
            return new MachineIdentity { Manufacturer = vendor, Product = product, Sku = sku, BoardProduct = sku.Split('-')[0] };
        }

        private static StubPlan NewPlan(string id, string display, Func<MachineIdentity, HardwareProbeResult> probe)
        {
            var p = new StubPlan();
            p.PlanInfo.Id = id;
            p.PlanInfo.DisplayName = display;
            p.PlanInfo.TargetModels = "stub";
            p.PlanInfo.Summary = "stub";
            p.ProbeFunc = probe;
            AllStubs.Add(p);
            return p;
        }

        private static HardwareProbeResult Result(bool modelMatched, bool protocolCompatible, string status)
        {
            return new HardwareProbeResult { ModelMatched = modelMatched, ProtocolCompatible = protocolCompatible, Status = status, Detail = "stub read-only" };
        }

        [STAThread]
        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Action<string> quiet = delegate(string message) { };
            Func<MachineIdentity, HardwareProbeResult> isRedmi = m =>
                Result(m.Sku.StartsWith("TM2135", StringComparison.OrdinalIgnoreCase) || m.Product.IndexOf("Redmi G 2022", StringComparison.OrdinalIgnoreCase) >= 0, true, "Redmi stub precheck pass");
            var a11 = NewPlan("a11-ec-0113", "Redmi G 2022 · EC 原生限充", isRedmi);
            a11.PlanInfo.SupportsPerformance = true;
            var other = NewPlan("other-model-plan", "其他机型方案（测试替身）", m => Result(m.Product == "OtherBook", true, "Other stub precheck pass"));
            var manager = new HardwareManager(new List<IHardwarePlan> { a11, other }, quiet);

            // 1. 适配机型直接执行自身方案，不受遗留选择影响。
            var redmi = Machine("TIMI", "Redmi G 2022", "TM2135-40770");
            var r = manager.Resolve(redmi, "other-model-plan");
            Check(r.Plan == a11 && r.ModelMatched && r.Ready && !r.Manual, "适配机型直接使用自身方案，忽略其他方案的选择");
            r = manager.Resolve(Machine("TIMI", "RedmiG2022", "TM2135-XXXXX"), "");
            Check(r.Plan == a11 && r.Ready && !r.Manual, "Redmi G 2022 同机型系列按机型直接执行（不依赖某一台机器）");
            r = manager.Resolve(Machine("TIMI", "Redmi G 2022", "UNKNOWN-SKU"), "");
            Check(r.Plan == a11 && r.Ready && !r.Manual, "Redmi G 2022 产品名匹配即可直接执行");
            r = manager.Resolve(Machine("TIMI", "Other Name", "TM2135-40770"), "");
            Check(r.Plan == a11 && r.Ready && !r.Manual, "TM2135 机型代号匹配即可直接执行");

            // 2. 适配机型预检失败：不投递到其他方案，也不降级为“用户手选”。
            var a11Fail = NewPlan("a11-fail", "Redmi 适配方案预检失败替身", m => Result(m.Sku.StartsWith("TM2135", StringComparison.Ordinal), false, "precheck failed"));
            var otherReady = NewPlan("other-ready", "其他方案", m => Result(false, true, "protocol ok only"));
            var mgrFail = new HardwareManager(new List<IHardwarePlan> { a11Fail, otherReady }, quiet);
            r = mgrFail.Resolve(redmi, "other-ready");
            Check(r.Plan == a11Fail && r.ModelMatched && !r.Ready && !r.Manual, "适配机型预检失败时不回退其他方案、不写入");
            Check(r.Info.Id == "a11-fail" && r.Probe.Status == "precheck failed", "预检失败保留对应方案与原因");

            // 3. 已适配的其他机型也按同样规则直接执行自己的方案。
            var otherBook = NewPlan("other-book", "OtherBook 适配替身", m => Result(m.Product == "OtherBook", true, "OtherBook ready"));
            var multi = new HardwareManager(new List<IHardwarePlan> { a11, otherBook }, quiet);
            r = multi.Resolve(Machine("VendorB", "OtherBook", "OB-1"), "a11-ec-0113");
            Check(r.Plan == otherBook && r.Ready && !r.Manual, "第二个适配机型直接执行自己的方案");

            // 4. 未适配机型默认不选择方案、不触发手选。
            var unknown = Machine("VendorC", "Unknown Laptop", "UK-001");
            r = manager.Resolve(unknown, "");
            Check(r.Plan == null && !r.Ready && !r.Manual, "未适配机型默认不使用任何硬件方案");
            r = manager.Resolve(unknown, null);
            Check(r.Plan == null && !r.Ready && !r.Manual, "未适配机型 null 选择不使用方案");
            r = manager.Resolve(unknown, "   ");
            Check(r.Plan == null && !r.Ready && !r.Manual, "未适配机型空白选择不使用方案");

            // 5. 未适配机型可由用户明确选择目前唯一方案；只读预检通过才 Ready。
            r = manager.Resolve(unknown, "a11-ec-0113");
            Check(r.Plan == a11 && r.Manual && r.Ready && !r.ModelMatched, "未适配机型用户明确选择后通过只读预检，允许该方案");
            r = manager.Resolve(unknown, "A11-EC-0113");
            Check(r.Plan == a11 && r.Manual && r.Ready, "用户选择方案 ID 兼容大小写");
            var a11Bad = NewPlan("a11-bad", "Redmi G 2022 预检失败替身", m => Result(false, false, "not compatible"));
            var mgrBad = new HardwareManager(new List<IHardwarePlan> { a11Bad }, quiet);
            r = mgrBad.Resolve(unknown, "a11-bad");
            Check(r.Plan == a11Bad && r.Manual && !r.Ready && !r.ModelMatched, "未适配机型所选方案预检失败时保持未就绪");
            r = manager.Resolve(unknown, "mifs-does-not-exist");
            Check(r.Plan == null && !r.Ready && !r.Manual, "未知方案 ID 不匹配任意方案");
            r = manager.Resolve(Machine("TIMI", "Redmi G 2023", "TM2309"), "a11-ec-0113");
            Check(r.Plan != null && r.Manual && r.Probe != null, "其他 Redmi 型号不会因品牌名被误判为适配机型");

            // 6. 路由过程绝不调用写入、恢复或调档。
            bool noWrites = true;
            foreach (var stub in AllStubs) if (stub.ApplyCalls != 0 || stub.RestoreCalls != 0 || stub.SetProfileCalls != 0) noWrites = false;
            Check(noWrites, "Resolve 全程只读，未调用任何写入/恢复/调档");

            // 7. 生产注册表当前只提供一个用户可选方案，名称明确指向 Redmi G 2022。
            var production = new HardwareManager();
            Check(production.Plans.Count == 1 && production.Plans[0].Info.Id == "a11-ec-0113", "生产注册表目前仅注册 Redmi G 2022 一个方案");
            Check(production.Plans[0].Info.DisplayName.IndexOf("Redmi G 2022", StringComparison.Ordinal) >= 0, "唯一方案名称明确标注 Redmi G 2022");
            Check(production.Plans[0].Info.SupportsPerformance, "Redmi G 2022 方案同时提供已验证的 EC 性能档位控制");
            production.Dispose();
            manager.Dispose();

            Console.WriteLine("RESULT passed=" + _passed + " failed=" + _failed);
            return _failed == 0 ? 0 : 1;
        }
    }
}
