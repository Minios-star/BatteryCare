using System;
using System.IO;
using System.Web.Script.Serialization;

namespace BatteryCare
{
    public class TimeoutTriple
    {
        public int Display = -1;    // minutes, 0 = never, -1 = unset
        public int Sleep = -1;
        public int Hibernate = -1;
    }

    public class TimeoutConfig
    {
        public TimeoutTriple Ac = new TimeoutTriple();
        public TimeoutTriple Dc = new TimeoutTriple();
    }

    public class BatteryCareConfig
    {
        private const int MaxTimeoutMinutes = 525600;
        private readonly object _saveLock = new object();
        private static readonly object _logLock = new object();

        // Battery protection switches (independent)
        public bool ChargeLimitNotifyEnabled = true;
        public int ChargeLimitPercent = 80;
        public int RepeatReminderHours = 2;
        public bool AutoDowngradeEnabled = false;
        public int AutoDowngradeProfile = 2;          // 0=Turbo,1=Balanced,2=Silent
        public bool AutoDowngradeBrightness = false;
        public int AutoDowngradeBrightnessPercent = 60;
        public bool BatteryLogEnabled = true;          // 每 60 分钟向 batterycare.log 记录一次电池状态

        // Performance mode
        public int ManualProfile = 1;                  // default Balanced
        public bool AutoProfileBySource = false;
        public int AcProfile = 0;                      // plugged in: Performance
        public int DcProfile = 1;                      // battery: Balanced
        public bool ManualOverrideActive = false;

        // Power timeouts (minutes, 0 = never)
        public TimeoutConfig Timeouts = new TimeoutConfig();
        public TimeoutConfig OriginalTimeouts = null;  // snapshot captured before first write
        public bool TimeoutsManaged = false;

        // Misc
        public bool StartWithWindows = false;
        public bool NativeEcLimitEnabled = true;       // EC 原生滞回限充（0x92/0x93 邮箱 10/0D，已在本机验证）
        public string NativeEcLastError = "";
        public string SelectedHardwarePlan = "";       // 仅未适配机型使用：用户在设置页明确选择尝试的方案 ID；空=不尝试
        public bool ThemeDark = false;                 // 深浅主题持久化
        public bool ClosePromptEnabled = true;         // 点击窗口 X 时是否弹出选择
        public int CloseDefaultAction = 1;              // 0=退出软件，1=最小化到状态栏

        public static string ConfigDir
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryCare");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string ConfigPath { get { return Path.Combine(ConfigDir, "config.json"); } }
        public static string LogPath { get { return Path.Combine(ConfigDir, "batterycare.log"); } }

        public static BatteryCareConfig Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var cfg = new JavaScriptSerializer().Deserialize<BatteryCareConfig>(json);
                    if (cfg == null) throw new InvalidDataException("config root is null");
                    return Normalize(cfg);
                }
            }
            catch (Exception ex) { Log("Config load failed: " + ex.Message); }
            return new BatteryCareConfig();
        }

        /// <summary>把外部可编辑 JSON 中的字段收敛到界面与硬件协议允许的范围，避免脏配置导致崩溃或错误写入。</summary>
        public static BatteryCareConfig Normalize(BatteryCareConfig cfg)
        {
            if (cfg == null) cfg = new BatteryCareConfig();
            cfg.ChargeLimitPercent = Clamp(cfg.ChargeLimitPercent, 50, 100);
            // 0 表示本次到限只提醒一次；正数表示持续插电且到限时的重复间隔（小时）。
            cfg.RepeatReminderHours = Clamp(cfg.RepeatReminderHours, 0, 24);
            cfg.AutoDowngradeProfile = Clamp(cfg.AutoDowngradeProfile, 0, 2);
            cfg.AutoDowngradeBrightnessPercent = Clamp(cfg.AutoDowngradeBrightnessPercent, 0, 100);
            cfg.ManualProfile = Clamp(cfg.ManualProfile, 0, 2);
            cfg.AcProfile = Clamp(cfg.AcProfile, 0, 2);
            cfg.DcProfile = Clamp(cfg.DcProfile, 0, 2);
            cfg.CloseDefaultAction = Clamp(cfg.CloseDefaultAction, 0, 1);
            cfg.Timeouts = NormalizeTimeouts(cfg.Timeouts);
            if (cfg.OriginalTimeouts != null) cfg.OriginalTimeouts = NormalizeTimeouts(cfg.OriginalTimeouts);
            if (cfg.NativeEcLastError == null) cfg.NativeEcLastError = "";
            cfg.SelectedHardwarePlan = (cfg.SelectedHardwarePlan ?? "").Trim();
            if (cfg.SelectedHardwarePlan.Length > 64) cfg.SelectedHardwarePlan = cfg.SelectedHardwarePlan.Substring(0, 64);
            return cfg;
        }

        private static int Clamp(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }

        private static TimeoutConfig NormalizeTimeouts(TimeoutConfig value)
        {
            if (value == null) value = new TimeoutConfig();
            value.Ac = NormalizeTriple(value.Ac);
            value.Dc = NormalizeTriple(value.Dc);
            return value;
        }

        private static TimeoutTriple NormalizeTriple(TimeoutTriple value)
        {
            if (value == null) return new TimeoutTriple();
            value.Display = NormalizeTimeout(value.Display);
            value.Sleep = NormalizeTimeout(value.Sleep);
            value.Hibernate = NormalizeTimeout(value.Hibernate);
            return value;
        }

        private static int NormalizeTimeout(int value)
        {
            // -1 表示“尚未设置/不修改”；其他负值按未设置处理。
            return value < 0 ? -1 : Math.Min(value, MaxTimeoutMinutes);
        }

        public void Save()
        {
            string temp = null;
            try
            {
                lock (_saveLock)
                {
                    var json = new JavaScriptSerializer().Serialize(this);
                    string path = ConfigPath;
                    temp = path + "." + ProcessId() + "." + System.Threading.Thread.CurrentThread.ManagedThreadId + ".tmp";
                    File.WriteAllText(temp, json);
                    if (File.Exists(path))
                    {
                        try { File.Replace(temp, path, null); }
                        catch
                        {
                            // 某些重定向/非 NTFS 目录不支持 Replace；退而求其次，仍保证写完后才发布完整文件。
                            File.Copy(temp, path, true);
                        }
                    }
                    else
                    {
                        File.Move(temp, path);
                        temp = null;
                    }
                    // Replace 成功会消费临时文件；退回到 Copy 时手动清理，避免数据目录残留 .tmp。
                    if (temp != null) { try { File.Delete(temp); } catch { } temp = null; }
                }
            }
            catch (Exception ex)
            {
                Log("Config save failed: " + ex.Message);
                if (temp != null) { try { File.Delete(temp); } catch { } }
            }
        }

        private static int ProcessId()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().Id; }
            catch { return 0; }
        }

        public static void Log(string message)
        {
            try
            {
                lock (_logLock)
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + message + Environment.NewLine);
            }
            catch { }
        }
    }
}
