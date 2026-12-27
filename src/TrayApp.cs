using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;
using BatteryCare.UI;

namespace BatteryCare
{
    public class TrayApp
    {
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        private const int SW_RESTORE = 9;

        private readonly NotifyIcon _icon;
        private readonly BatteryCareConfig _cfg;
        private readonly PolicyEngine _policy;
        private MainWindow _window;
        private Icon _currentTrayIcon;
        private string _trayIconKey;
        private readonly object _iconLock = new object();
        private readonly object _lifecycleLock = new object();
        private readonly Action<BatterySnapshot, string> _statusHandler;
        private readonly Action<string> _toastHandler;
        private readonly Microsoft.Win32.PowerModeChangedEventHandler _powerHandler;
        private readonly ContextMenuStrip _menu;
        private bool _disposed;
        public event Action OnExit;
        public event Action OnRestart;

        public TrayApp(BatteryCareConfig cfg, PolicyEngine policy)
        {
            _cfg = cfg;
            _policy = policy;

            _icon = new NotifyIcon
            {
                Text = "BatteryCare · 电池养护中心"
            };
            _icon.DoubleClick += (s, e) => ShowWindow();

            _menu = new ContextMenuStrip();
            _menu.Items.Add("打开 BatteryCare", null, (s, e) => ShowWindow());
            _menu.Items.Add(new ToolStripSeparator());
            var profileMenu = new ToolStripMenuItem("性能档位");
            foreach (var pair in new[] { Tuple.Create("静谧", 2), Tuple.Create("平衡", 1), Tuple.Create("性能", 0) })
            {
                var p = pair;
                profileMenu.DropDownItems.Add(p.Item1, null, (s, e) => _policy.SetProfile(p.Item2, true));
            }
            _menu.Items.Add(profileMenu);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("退出", null, (s, e) => ExitApp());

            _icon.ContextMenuStrip = _menu;
            _statusHandler = HandlePolicyStatus;
            _toastHandler = HandlePolicyToast;
            _powerHandler = HandlePowerModeChanged;
            SetTrayIcon(80, false);
            _icon.Visible = true;
            _policy.OnStatus += _statusHandler;
            _policy.OnToast += _toastHandler;
            Microsoft.Win32.SystemEvents.PowerModeChanged += _powerHandler;
            _policy.Start();
        }

        private void HandlePolicyStatus(BatterySnapshot snapshot, string status)
        {
            lock (_iconLock)
            {
                if (_disposed) return;
                try
                {
                    _icon.Text = FitToolTip(status);
                    SetTrayIcon(snapshot.ChargePercent, snapshot.ChargePercent >= _cfg.ChargeLimitPercent);
                }
                catch (Exception ex) { BatteryCareConfig.Log("Tray status update failed: " + ex.Message); }
            }
        }

        private void HandlePolicyToast(string message)
        {
            lock (_iconLock)
            {
                if (_disposed) return;
                try { _icon.ShowBalloonTip(4000, "BatteryCare", message, ToolTipIcon.Info); }
                catch (Exception ex) { BatteryCareConfig.Log("Tray notification failed: " + ex.Message); }
            }
        }

        private void HandlePowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            try
            {
                BatteryCareConfig.Log("PowerModeChanged: " + e.Mode);
                if (e.Mode == Microsoft.Win32.PowerModes.Resume || e.Mode == Microsoft.Win32.PowerModes.StatusChange)
                {
                    // Windows may reset timeout values or profile on S0 resume; reassert managed state
                    if (_cfg.TimeoutsManaged) _policy.ApplyPowerTimeouts(false);
                    _policy.ForceEvaluate();
                }
            }
            catch (Exception ex) { BatteryCareConfig.Log("PowerModeChanged handling failed: " + ex.Message); }
        }

        /// <summary>NotifyIcon.Text 在不同 Windows 版本对长度有限制；超长会抛异常并使后续提示全部丢失。</summary>
        public static string FitToolTip(string text)
        {
            string clean = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            const int max = 63;
            return clean.Length <= max ? clean : clean.Substring(0, max - 1) + "…";
        }

        public void ShowWindow(string toast = null, string page = null)
        {
            lock (_lifecycleLock) { if (_disposed) return; }
            if (_window == null)
            {
                _window = new MainWindow(_cfg, _policy);
                _window.Closed += (s, e) => _window = null;
                _window.RequestExit = ExitApp;
                _window.RequestRestart = RestartApp;
            }
            _window.Show();
            // 从托盘的 Hide() 或最小化恢复时，Show() 之后窗口仍可能停在 Minimized（出现在屏幕外）；
            // 这里在显示后再归一化状态并调用原生 SW_RESTORE，确保窗口真正回到屏幕内。
            if (_window.WindowState == System.Windows.WindowState.Minimized)
                _window.WindowState = System.Windows.WindowState.Normal;
            var handle = new WindowInteropHelper(_window).Handle;
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, SW_RESTORE);
                SetForegroundWindow(handle);
            }
            _window.Activate();
            try { _window.Topmost = true; _window.Topmost = false; } catch { }
            if (!string.IsNullOrEmpty(page)) _window.ShowPageByName(page);
            if (!string.IsNullOrEmpty(toast)) _window.ShowToast(toast);
        }

        private void ExitApp()
        {
            Shutdown(false);
        }

        private void RestartApp()
        {
            Shutdown(true);
        }

        private void Shutdown(bool restart)
        {
            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
            }
            // 先断开外部事件源，再等待仍在执行的硬件调用结束，防止释放后回调重入。
            _policy.OnStatus -= _statusHandler;
            _policy.OnToast -= _toastHandler;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= _powerHandler;
            var win = _window;
            _window = null;
            if (win != null) { try { win.CloseWithoutPrompt(); } catch (Exception ex) { BatteryCareConfig.Log("Close window failed: " + ex.Message); } }
            try { _policy.Stop(); } catch (Exception ex) { BatteryCareConfig.Log("Policy stop failed: " + ex.Message); }
            lock (_iconLock)
            {
                try { _icon.Visible = false; } catch { }
                try { _icon.Dispose(); } catch { }
                try { _menu.Dispose(); } catch { }
                DisposeTrayIcon();
            }
            Action callback = restart && OnRestart != null ? OnRestart : OnExit;
            OnExit = null;
            OnRestart = null;
            if (callback != null) callback();
        }

        /// <summary>仅在电量、上限状态、任务栏明暗或图标尺寸变化时重绘，避免每次轮询重复创建 HICON。</summary>
        private void SetTrayIcon(int percent, bool limitReached)
        {
            lock (_iconLock)
            {
                if (_disposed) return;
                percent = Math.Max(0, Math.Min(100, percent));
                bool lightTaskbar = TrayIconRenderer.IsLightTaskbar();
                int side = SystemInformation.SmallIconSize.Width;
                string key = percent + "|" + (limitReached ? "limit" : "normal") + "|" + (lightTaskbar ? "light" : "dark") + "|" + side;
                if (key == _trayIconKey && _currentTrayIcon != null) return;
                Icon fresh = TrayIconRenderer.CreateIcon(percent, limitReached);
                Icon old = _currentTrayIcon;
                try
                {
                    _icon.Icon = fresh;
                    _currentTrayIcon = fresh;
                    _trayIconKey = key;
                }
                catch
                {
                    fresh.Dispose();
                    throw;
                }
                if (old != null) old.Dispose();
            }
        }

        private void DisposeTrayIcon()
        {
            if (_currentTrayIcon != null)
            {
                _currentTrayIcon.Dispose();
                _currentTrayIcon = null;
            }
            _trayIconKey = null;
        }
    }
}
