using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BatteryCare
{
    /// <summary>
    /// Redmi G 2022（TM2135，A11 EC 01.13.00.00）原生充电阈值客户端。
    /// 通过 WinRing0 内核驱动访问 EC 端口 0x62/0x66，使用 IT5570 扩展命令
    /// 0x92(读 XRAM)/0x93(写 XRAM) 操作 0x8150..0x8154 固件邮箱，启用 EC 原生 80/60 滞回限充。
    /// 写入白名单严格限制在 8153/8154/8151/8150 四个字节，绝不触碰 10/0C（主动放电）。
    /// </summary>
    public sealed class EcChargeState
    {
        public int Mail, Sub, Result, Upper, Lower;
        public int Mode, SubState, CfgUpper, CfgLower, Sched, RequestCurrent;
        public int Ecwr, Soc, FullCap, RemCap, Voltage;
        public bool NativeActive { get { return Mode == 0x48 && CfgUpper > 0 && Result == 0x55; } }
        public bool Charging { get { return (Ecwr & 0x04) != 0; } }
        public bool Discharging { get { return (Ecwr & 0x08) != 0; } }
        public bool AcPresent { get { return (Ecwr & 0x01) != 0; } }
    }

    public sealed class EcChargeClient : IDisposable
    {
        private const uint IOCTL_READ_IO_PORT_BYTE = 0x9C4060CC;
        private const uint IOCTL_WRITE_IO_PORT_BYTE = 0x9C40A0D8;
        private const string DeviceName = @"\\.\WinRing0_1_2_0";
        private const byte EC_STATUS = 0x66;
        private const byte EC_DATA = 0x62;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint creation, uint flags, IntPtr overlay);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, uint inLen, IntPtr outBuf, uint outLen, out uint ret, IntPtr overlapped);

        private IntPtr _h = IntPtr.Zero;
        private readonly object _gate = new object();
        private string _status = "未初始化";
        public string Status { get { return _status; } private set { _status = value; } }
        public static bool DriverPresent
        {
            get
            {
                return File.Exists(@"C:\Windows\System32\drivers\WinRing0x64.sys")
                    || File.Exists(@"C:\Windows\System32\drivers\WinRing0.sys");
            }
        }

        public bool Open()
        {
            lock (_gate)
            {
                return OpenCore();
            }
        }

        private bool OpenCore()
        {
            if (_h != IntPtr.Zero && _h != new IntPtr(-1)) return true;
            _h = CreateFile(DeviceName, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (_h == new IntPtr(-1))
            {
                _h = IntPtr.Zero;
                Status = "WinRing0 驱动未加载（需管理员权限启动）";
                return false;
            }
            Status = "EC 原生限充通道已连接";
            return true;
        }

        private byte ReadIo(ushort port)
        {
            byte[] inb = BitConverter.GetBytes((uint)port);
            byte[] o = new byte[4];
            uint ret;
            GCHandle pinIn = GCHandle.Alloc(inb, GCHandleType.Pinned);
            GCHandle pinOut = GCHandle.Alloc(o, GCHandleType.Pinned);
            try
            {
                if (!DeviceIoControl(_h, IOCTL_READ_IO_PORT_BYTE,
                    pinIn.AddrOfPinnedObject(), 4,
                    pinOut.AddrOfPinnedObject(), 1, out ret, IntPtr.Zero))
                    throw new IOException("ReadIo err=" + Marshal.GetLastWin32Error());
                return o[0];
            }
            finally
            {
                pinOut.Free();
                pinIn.Free();
            }
        }

        private void WriteIo(ushort port, byte val)
        {
            byte[] inb = new byte[8];
            BitConverter.GetBytes((uint)port).CopyTo(inb, 0);
            inb[4] = val;
            uint ret;
            GCHandle pinIn = GCHandle.Alloc(inb, GCHandleType.Pinned);
            try
            {
                if (!DeviceIoControl(_h, IOCTL_WRITE_IO_PORT_BYTE,
                    pinIn.AddrOfPinnedObject(), 8,
                    IntPtr.Zero, 0, out ret, IntPtr.Zero))
                    throw new IOException("WriteIo err=" + Marshal.GetLastWin32Error());
            }
            finally
            {
                pinIn.Free();
            }
        }

        private bool WaitIbfClear(int timeoutMs = 200)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if ((ReadIo(EC_STATUS) & 0x02) == 0) return true;
                Thread.Sleep(1);
            }
            return false;
        }

        private bool WaitObf(int timeoutMs = 200)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if ((ReadIo(EC_STATUS) & 0x01) != 0) return true;
                Thread.Sleep(1);
            }
            return false;
        }

        public int ReadXram(ushort addr)
        {
            lock (_gate)
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (!OpenCore()) return -1;
                    if (!WaitIbfClear()) continue;
                    WriteIo(EC_STATUS, 0x92);
                    if (!WaitIbfClear()) continue;
                    WriteIo(EC_DATA, (byte)(addr >> 8));
                    if (!WaitIbfClear()) continue;
                    WriteIo(EC_DATA, (byte)(addr & 0xFF));
                    if (WaitObf()) return ReadIo(EC_DATA);
                    Thread.Sleep(10);
                }
                return -1;
            }
        }

        // 调用方持有 _gate。任一字节读取失败都返回 -1，绝不能把失败掩码成 0xFF 的有效读数。
        private int ReadWord(ushort lowAddress)
        {
            int lo = ReadXram(lowAddress);
            int hi = ReadXram((ushort)(lowAddress + 1));
            return lo < 0 || hi < 0 ? -1 : (lo | (hi << 8));
        }

        private bool WriteXram(ushort addr, byte val, bool verify)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (!OpenCore()) return false;
                if (!WaitIbfClear()) continue;
                WriteIo(EC_STATUS, 0x93);
                if (!WaitIbfClear()) continue;
                WriteIo(EC_DATA, (byte)(addr >> 8));
                if (!WaitIbfClear()) continue;
                WriteIo(EC_DATA, (byte)(addr & 0xFF));
                if (!WaitIbfClear()) continue;
                WriteIo(EC_DATA, val);
                Thread.Sleep(5);
                if (!verify) return true;
                if (ReadXram(addr) == val) return true;
                Thread.Sleep(30);
            }
            return false;
        }

        public EcChargeState GetState()
        {
            lock (_gate)
            {
                return new EcChargeState
                {
                    Mail = ReadXram(0x8150), Sub = ReadXram(0x8151), Result = ReadXram(0x8152),
                    Upper = ReadXram(0x8153), Lower = ReadXram(0x8154),
                    Mode = ReadXram(0x83C0), SubState = ReadXram(0x83A0),
                    CfgUpper = ReadXram(0x83A1), CfgLower = ReadXram(0x83A2),
                    Sched = ReadXram(0x8370),
                    RequestCurrent = ReadWord(0x837C),
                    Ecwr = ReadXram(0x8460), Soc = ReadXram(0x847C),
                    FullCap = ReadWord(0x8468),
                    RemCap = ReadWord(0x846E),
                    Voltage = ReadWord(0x8470)
                };
            }
        }

        private static bool StateReadable(EcChargeState s)
        {
            return s != null && s.Mail >= 0 && s.Sub >= 0 && s.Result >= 0 && s.Upper >= 0 && s.Lower >= 0
                && s.Mode >= 0 && s.SubState >= 0 && s.CfgUpper >= 0 && s.CfgLower >= 0 && s.Sched >= 0
                && s.RequestCurrent >= 0 && s.Ecwr >= 0 && s.Soc >= 0 && s.FullCap >= 0 && s.RemCap >= 0 && s.Voltage >= 0;
        }

        /// <summary>
        /// 启用 EC 原生滞回限充：SOC 到 upper 停充，掉到 lower 才回充。
        /// 必须先确认 SOC &lt; upper（否则会命中固件主动放电初始化分支）。
        /// </summary>
        public bool TrySetLimit(int upper, out string error)
        {
            lock (_gate)
            {
                error = null;
                if (upper < 50 || upper > 100) { error = "上限需在 50–100% 之间"; return false; }
                int lower = Math.Max(30, upper - 20);
                if (!OpenCore()) { error = Status; return false; }
                var s = GetState();
                if (!StateReadable(s)) { error = "EC 状态读取不完整，已放弃写入"; return false; }
                if (s.Mail != 0) { error = "EC 邮箱忙（0x8150 != 0），已放弃写入"; return false; }
                if (s.Mode != 0x00 && s.Mode != 0x48) { error = "EC 处于非默认模式（0x83C0=" + s.Mode.ToString("X2") + "），已放弃写入"; return false; }
                if (s.Soc > 100) { error = "EC 电量读数越界（" + s.Soc + "%），已放弃写入"; return false; }
                if (s.SubState == 1) { error = "EC 正处于初始化子状态，已放弃写入"; return false; }
                // 已是指定阈值时先确认幂等成功；此时 SOC 常等于上限，不能误判为需要改写。
                if (s.NativeActive && s.CfgUpper == upper && s.CfgLower == lower) return true;
                if (s.Soc >= upper) { error = "当前 EC 电量 " + s.Soc + "% 已 ≥ 目标 " + upper + "%，为避免触发主动放电分支已放弃写入"; return false; }

                if (!WriteXram(0x8153, (byte)upper, true) || !WriteXram(0x8154, (byte)lower, true))
                { error = "写入阈值参数失败，已放弃触发"; return false; }
                if (!WriteXram(0x8151, 0x0D, true) || !WriteXram(0x8150, 0x10, false))
                { error = "提交 10/0D 邮箱命令失败"; string ignored; RestoreCore(out ignored); return false; }

                for (int i = 0; i < 8; i++)
                {
                    Thread.Sleep(500);
                    s = GetState();
                    if (!StateReadable(s)) continue;
                    if (s.NativeActive && s.CfgUpper == upper && s.CfgLower == lower && s.SubState != 1)
                    { Status = "EC 原生限充已生效：" + upper + "% / " + lower + "%"; return true; }
                    if (s.SubState == 1)
                    {
                        string ignored;
                        bool restored = RestoreCore(out ignored);
                        error = restored ? "EC 进入初始化子状态，已立即恢复原厂策略"
                            : "EC 进入初始化子状态，且恢复原厂策略未获确认，请立即关机检查";
                        return false;
                    }
                }
                // 已提交触发命令但未获确认：不能把不确定性留在硬件里，主动尝试回到原厂策略。
                string restoreError;
                bool restoredAfterTimeout = RestoreCore(out restoreError);
                string mode = s != null && s.Mode >= 0 ? s.Mode.ToString("X2") : "读取失败";
                error = "EC 未在 4 秒内确认限充状态（0x83C0=" + mode + "）；" +
                    (restoredAfterTimeout ? "已恢复原厂策略" : "恢复原厂策略未获确认，请立即关机检查");
                return false;
            }
        }

        public bool Restore(out string error)
        {
            lock (_gate)
            {
                return RestoreCore(out error);
            }
        }

        private bool RestoreCore(out string error)
        {
            error = null;
            if (!OpenCore()) { error = Status; return false; }
            if (!WriteXram(0x8151, 0x0F, true) || !WriteXram(0x8150, 0x10, false))
            { error = "提交 10/0F 恢复命令失败"; return false; }
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(500);
                var s = GetState();
                if (StateReadable(s) && s.Mode == 0x00 && s.Sched == 0x04) { Status = "EC 已恢复原厂充电策略"; return true; }
            }
            error = "EC 未确认恢复";
            return false;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_h != IntPtr.Zero && _h != new IntPtr(-1)) CloseHandle(_h);
                _h = IntPtr.Zero;
            }
        }
    }
}
