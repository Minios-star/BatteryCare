using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading;

namespace BatteryCare
{
    public static class MifsClient
    {
        private static ManagementObject _instance;
        private static bool _initAttempted;
        private static readonly object _gate = new object();
        public static string InstanceName = "";
        public static string Dialect = "unknown";
        public static bool ChargeLimitWmiSupported = false;
        public static List<string> SupportedGetCommands = new List<string>();

        public static bool Init()
        {
            lock (_gate)
            {
                if (_initAttempted) return _instance != null;
                _initAttempted = true;
                try
                {
                    using (var cls = new ManagementClass("root\\WMI:MiCommonInterface"))
                    {
                        foreach (ManagementObject obj in cls.GetInstances())
                        {
                            _instance = obj;
                            InstanceName = obj["InstanceName"] == null ? "" : obj["InstanceName"].ToString();
                            break;
                        }
                    }
                }
                catch (Exception ex) { BatteryCareConfig.Log("MIFS init error: " + ex.Message); }
                return _instance != null;
            }
        }

        // InData[1]=op(0xFA GET/0xFB SET), InData[3]=cmd, InData[4]=arg(FUN3 low), InData[6]=arg2(FUN4 low)
        public static byte[] Call(byte op, byte cmd, byte arg = 0, byte arg2 = 0)
        {
            lock (_gate)
            {
                if (!Init()) return null;
                using (var p = _instance.GetMethodParameters("MiInterface"))
                {
                    var input = new byte[32];
                    input[1] = op;
                    input[3] = cmd;
                    input[4] = arg;
                    input[6] = arg2;
                    p["InData"] = input;
                    using (var result = _instance.InvokeMethod("MiInterface", p, null))
                    {
                        if (result == null || result["OutData"] == null) return null;
                        var raw = result["OutData"] as byte[];
                        if (raw == null)
                        {
                            var arr = result["OutData"] as Array;
                            if (arr == null) return null;
                            raw = arr.Cast<object>().Select(x => Convert.ToByte(x)).ToArray();
                        }
                        return raw;
                    }
                }
            }
        }

        public static string Hex(byte[] b)
        {
            return b == null ? "(null)" : string.Join(" ", b.Select(x => x.ToString("X2")));
        }

        // RETS: [0..1]=SGER, [2..3]=FUTR(cmd echo), [4..5]=FRD0
        public static bool IsValidResponse(byte[] r, byte expectedCmd)
        {
            if (r == null || r.Length < 6) return false;
            ushort sger = (ushort)(r[0] | (r[1] << 8));
            ushort futr = (ushort)(r[2] | (r[3] << 8));
            return sger == 0x8000 && futr == (ushort)(expectedCmd << 8);
        }

        // SET（0xFB）成功时固件只回状态字 SGER=0x8000，不把命令号回显到 FUN2/FUTR
        // （实测 OutData 为 00 80 00 00 ...），因此不能用 GET 的 IsValidResponse 去校验 SET。
        public static bool IsSetAccepted(byte[] r)
        {
            if (r == null || r.Length < 2) return false;
            ushort sger = (ushort)(r[0] | (r[1] << 8));
            return sger == 0x8000;
        }

        public static int Probe()
        {
            lock (_gate)
            {
                if (!Init()) return -1;
                SupportedGetCommands.Clear();
                ChargeLimitWmiSupported = false;
                for (int c = 1; c <= 0x30; c++)
                {
                    byte[] r = null;
                    try { r = Call(0xFA, (byte)c); } catch { }
                    if (IsValidResponse(r, (byte)c))
                    {
                        SupportedGetCommands.Add("0x" + c.ToString("X2"));
                        if (c == 0x08)
                        {
                            if (r[1] == 0x80 || r[1] == 0xE0) Dialect = "Classic";
                            else if (r[1] == 0x08) Dialect = "Echo";
                        }
                    }
                }
                // 0x10 的限充组数据位于 FUN4（InData[6]），必须按真实协议 0x10/02 探测并解码，
                // 不能把泛用 arg=0 响应或 Echo 方言当作支持限充。
                byte[] limit = null;
                try { limit = Call(0xFA, 0x10, 0x02, 0); } catch { }
                if (limit != null && limit.Length >= 7 && limit[1] == 0x80 && limit[3] == 0x10)
                {
                    int code = limit[6];
                    if (code == 0 || code == 1 || code == 4 || (code >= 5 && code <= 8))
                    {
                        ChargeLimitWmiSupported = true;
                        if (!SupportedGetCommands.Contains("0x10/02")) SupportedGetCommands.Add("0x10/02");
                    }
                }
                return SupportedGetCommands.Count;
            }
        }

        // GET 0x08 FRD0: 3=Turbo(ITSM 0), 1=Balanced(ITSM 1), 2=Silent(ITSM 2), 4=ITSM 3
        public static int GetProfile()
        {
            lock (_gate)
            {
                byte[] r = null;
                try { r = Call(0xFA, 0x08); } catch (Exception ex) { BatteryCareConfig.Log("GetProfile error: " + ex.Message); }
                if (!IsValidResponse(r, 0x08)) return -1;
                ushort frd0 = (ushort)(r[4] | (r[5] << 8));
                if (frd0 == 3 || frd0 == 4) return 0;
                if (frd0 == 1) return 1;
                if (frd0 == 2) return 2;
                return -1;
            }
        }

        // SET 0xFB / 0x08 with FUN3 = ITSM (0=Turbo, 1=Balanced, 2=Silent)
        public static bool SetProfile(int profile)
        {
            lock (_gate)
            {
                if (profile < 0 || profile > 2) return false;
                byte[] r = null;
                try { r = Call(0xFB, 0x08, (byte)profile); } catch (Exception ex) { BatteryCareConfig.Log("SetProfile error: " + ex.Message); return false; }
                bool accepted = IsSetAccepted(r);
                int readback = -1;
                if (accepted)
                {
                    // 档位切换可能比 WMI 调用返回稍慢，短轮询等待回读一致（最多约 400ms）
                    for (int i = 0; i < 8; i++)
                    {
                        readback = GetProfile();
                        if (readback == profile) break;
                        Thread.Sleep(50);
                    }
                }
                BatteryCareConfig.Log("SetProfile(" + profile + ") accepted=" + accepted + " readback=" + readback + " out=" + Hex(r));
                return accepted && readback == profile;
            }
        }

        public static string ProfileName(int p)
        {
            if (p == 0) return "性能";
            if (p == 1) return "平衡";
            if (p == 2) return "静谧";
            return "未知";
        }
    }
}
