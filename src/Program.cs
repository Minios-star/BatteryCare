using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;

namespace BatteryCare
{
    internal static class Program
    {
        private static Mutex _mutex;
        private const string ShowEventName = "BatteryCare_ShowWindow_Event";

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--verify")
            {
                Verify();
                return;
            }

            bool created;
            _mutex = new Mutex(true, "BatteryCare_SingleInstance", out created);
            if (!created)
            {
                // 软件已在运行（例如从托盘驻留状态再次打开）：通知已有实例把主窗口显示出来
                try
                {
                    using (var show = EventWaitHandle.OpenExisting(ShowEventName))
                        show.Set();
                }
                catch
                {
                    MessageBox.Show("BatteryCare 已在运行，请从系统托盘打开主窗口。", "BatteryCare",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            bool startMinimized = false;
            foreach (var a in args)
                if (a == "--minimized" || a == "--tray" || a == "--startup") startMinimized = true;
            var cfg = BatteryCareConfig.Load();
            BatteryCare.UI.Theme.Dark = cfg.ThemeDark;
            var policy = new PolicyEngine(cfg);
            var app = new App();
            var tray = new TrayApp(cfg, policy);
            EventWaitHandle showSignal = null;
            try { showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); }
            catch (Exception ex) { BatteryCareConfig.Log("Show signal create failed: " + ex.Message); }
            if (showSignal != null)
            {
                var waiter = new Thread(() =>
                {
                    while (true)
                    {
                        try
                        {
                            if (!showSignal.WaitOne()) continue;
                            app.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                try { tray.ShowWindow(); }
                                catch (Exception ex) { BatteryCareConfig.Log("ShowWindow signal failed: " + ex.Message); }
                            }));
                        }
                        catch (ObjectDisposedException) { return; }
                        catch (Exception ex)
                        {
                            BatteryCareConfig.Log("Show signal loop stopped: " + ex.Message);
                            return;
                        }
                    }
                });
                waiter.IsBackground = true;
                waiter.Name = "BatteryCare.ShowSignal";
                waiter.Start();
            }
            tray.OnExit += () => app.Shutdown();
            tray.OnRestart += () =>
            {
                var exe = Assembly.GetExecutingAssembly().Location;
                try { _mutex.ReleaseMutex(); _mutex.Close(); } catch { }
                try
                {
                    // 重启软件：新实例不带 --minimized，启动后会显示主窗口
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                }
                catch (Exception ex) { BatteryCareConfig.Log("Restart failed: " + ex.Message); }
                app.Shutdown();
            };

            bool showUi = !startMinimized;
            bool toast = false;
            string page = null;
            if (args.Length > 0 && args[0] == "--ui") showUi = true;
            foreach (var a in args)
            {
                if (a == "--toast") toast = true;
                if (a.StartsWith("--page=")) page = a.Substring(7);
            }
            if (toast) BatteryCare.UI.MainWindow.ToastDurationSeconds = 12;
            var pageMap = new Dictionary<string, string>
            {
                { "overview", "总览" }, { "protection", "电池保护" }, { "power", "性能与电源" }, { "settings", "设置" }
            };
            if (page != null && pageMap.ContainsKey(page)) page = pageMap[page];
            BatteryCareConfig.Log("Startup args=" + string.Join("|", args) + " showUi=" + showUi + " page=" + (page ?? "<null>"));
            if (showUi)
                tray.ShowWindow(toast ? "设置已保存：EC 原生硬件限充上限 80% / 回充 60%" : null, page);
            app.Run();
        }

        private static void Verify()
        {
            Console.WriteLine("BatteryCare 自检");
            Console.WriteLine("MIFS 实例: " + MifsClient.Init() + " / " + MifsClient.InstanceName);
            int n = MifsClient.Probe();
            Console.WriteLine("GET 命令数: " + n + " | 方言: " + MifsClient.Dialect + " | 支持列表: " + string.Join(",", MifsClient.SupportedGetCommands.ToArray()));
            Console.WriteLine("硬件限充 0x10: " + MifsClient.ChargeLimitWmiSupported);
            Console.WriteLine("当前 EC 档位: " + MifsClient.ProfileName(MifsClient.GetProfile()));
            var b = BatteryMonitor.Read();
            Console.WriteLine("电量: " + b.ChargePercent + "% | SOH: " + b.SohPercent + "% | 循环: " + b.CycleCount +
                " | 满充: " + b.FullChargedMWh + " | 设计: " + b.DesignMWh + " | 电压: " + b.VoltageMmVolt + " | 交流: " + b.PowerOnline);
            var t = PowerSettings.ReadCurrent();
            Console.WriteLine("powercfg AC: 显示=" + t.Ac.Display + " 睡眠=" + t.Ac.Sleep + " 休眠=" + t.Ac.Hibernate);
            Console.WriteLine("powercfg DC: 显示=" + t.Dc.Display + " 睡眠=" + t.Dc.Sleep + " 休眠=" + t.Dc.Hibernate);
        }
    }

    internal class App : Application { }
}
