using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace BatteryCare
{
    public static class PowerSettings
    {
        private static string Query(string guid)
        {
            try
            {
                string err, output;
                if (Run("/q SCHEME_CURRENT " + guid, 8000, out err, out output)) return output ?? "";
                BatteryCareConfig.Log("powercfg query failed: " + guid + " -> " + (err ?? "timeout"));
                return "";
            }
            catch (Exception ex) { BatteryCareConfig.Log("powercfg query error: " + ex.Message); return ""; }
        }

        // 同时异步排空 stdout/stderr；超时必须终止子进程，不能让界面线程无限等待 powercfg。
        private static bool Run(string arguments, int timeoutMs, out string stderr, out string stdout)
        {
            stderr = "";
            stdout = "";
            var psi = new ProcessStartInfo("powercfg", arguments)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) { stderr = "powercfg could not start"; return false; }
                Task<string> outTask = p.StandardOutput.ReadToEndAsync();
                Task<string> errTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(1000); } catch { }
                    stderr = "timeout after " + timeoutMs + " ms";
                    return false;
                }
                stdout = outTask.GetAwaiter().GetResult();
                stderr = errTask.GetAwaiter().GetResult();
                return p.ExitCode == 0;
            }
        }

        private static System.Collections.Generic.List<uint> FindIndices(string output, string alias)
        {
            var list = new System.Collections.Generic.List<uint>();
            int pos = output.IndexOf("GUID 别名: " + alias, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) pos = output.IndexOf("GUID Alias: " + alias, StringComparison.OrdinalIgnoreCase);
            if (pos < 0) return list;
            var matches = Regex.Matches(output.Substring(pos), @"(?:当前(?:交流|直流)电源设置索引|Current (?:AC|DC) Power Setting Index):\s*0x([0-9a-fA-F]+)");
            foreach (Match m in matches) list.Add(Convert.ToUInt32(m.Groups[1].Value, 16));
            return list;
        }

        private static int ParseFirstIndex(string output, string alias)
        {
            var ms = FindIndices(output, alias);
            return ms.Count > 0 ? (int)(ms[0] / 60u) : -1;
        }

        private static int ParseSecondIndex(string output, string alias)
        {
            var ms = FindIndices(output, alias);
            return ms.Count > 1 ? (int)(ms[1] / 60u) : -1;
        }

        public static TimeoutConfig ReadCurrent()
        {
            var cfg = new TimeoutConfig();
            string video = Query("SUB_VIDEO VIDEOIDLE");
            string sleep = Query("SUB_SLEEP STANDBYIDLE");
            string hibernate = Query("SUB_SLEEP HIBERNATEIDLE");
            cfg.Ac.Display = ParseFirstIndex(video, "VIDEOIDLE");
            cfg.Dc.Display = ParseSecondIndex(video, "VIDEOIDLE");
            cfg.Ac.Sleep = ParseFirstIndex(sleep, "STANDBYIDLE");
            cfg.Dc.Sleep = ParseSecondIndex(sleep, "STANDBYIDLE");
            cfg.Ac.Hibernate = ParseFirstIndex(hibernate, "HIBERNATEIDLE");
            cfg.Dc.Hibernate = ParseSecondIndex(hibernate, "HIBERNATEIDLE");
            return cfg;
        }

        public static bool Write(string setting, string acdc, int minutes)
        {
            if (minutes < 0) return false;
            if (minutes > 525600) return false;
            if (setting != "monitor-timeout" && setting != "standby-timeout" && setting != "hibernate-timeout") return false;
            if (acdc != "ac" && acdc != "dc") return false;
            string arguments = "/change " + setting + "-" + acdc + " " + ((long)minutes * 60L);
            try
            {
                string err, output;
                if (!Run(arguments, 8000, out err, out output))
                {
                    BatteryCareConfig.Log("powercfg write failed: " + arguments + " -> " + err);
                    return false;
                }
                BatteryCareConfig.Log("powercfg " + arguments);
                return true;
            }
            catch (Exception ex) { BatteryCareConfig.Log("powercfg write error: " + ex.Message); return false; }
        }

        public static bool Apply(TimeoutConfig target)
        {
            if (target == null || target.Ac == null || target.Dc == null) return false;
            bool ok = true;
            if (target.Ac.Display >= 0) ok &= Write("monitor-timeout", "ac", target.Ac.Display);
            if (target.Dc.Display >= 0) ok &= Write("monitor-timeout", "dc", target.Dc.Display);
            if (target.Ac.Sleep >= 0) ok &= Write("standby-timeout", "ac", target.Ac.Sleep);
            if (target.Dc.Sleep >= 0) ok &= Write("standby-timeout", "dc", target.Dc.Sleep);
            if (target.Ac.Hibernate >= 0) ok &= Write("hibernate-timeout", "ac", target.Ac.Hibernate);
            if (target.Dc.Hibernate >= 0) ok &= Write("hibernate-timeout", "dc", target.Dc.Hibernate);
            return ok;
        }

        public static string FormatMinutes(int minutes)
        {
            if (minutes <= 0) return "从不";
            if (minutes < 60) return minutes + " 分钟";
            int h = minutes / 60, m = minutes % 60;
            return m == 0 ? h + " 小时" : h + " 小时 " + m + " 分钟";
        }
    }
}
