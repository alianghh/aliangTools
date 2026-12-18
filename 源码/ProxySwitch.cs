using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace AliangTools
{
    // 切换只由用户点击触发。旧客户端完全退出、端口释放后，才允许启动新客户端。
    static class ProxySwitch
    {
        public static bool Active
        {
            get { return StrictMode.HasMutex(App.ObjectName("ProxySwitch")); }
        }

        internal static bool IsFixture(string exe)
        {
            return !App.IsDefaultConfig && App.SamePath(Path.GetDirectoryName(exe), Path.GetDirectoryName(App.ConfigPath));
        }

        // 普通“保存”只更改偏好，可能与实际占用入口的客户端不同。
        public static GuardConfig Source()
        {
            Settings s = Settings.Load();
            GuardConfig saved = GuardConfig.From(s);
            if (saved.Inspect().Up || ProxyExit.Running(saved.Client, saved.ClientPath) != null) return saved;
            s.Set("Proxy", "Client", saved.Client.Other.Key);
            GuardConfig other = GuardConfig.From(s);
            return other.Inspect().Up || ProxyExit.Running(other.Client, other.ClientPath) != null ? other : saved;
        }

        static void Validate(GuardConfig cfg)
        {
            if (!File.Exists(cfg.ClientPath) || !cfg.Client.ExeName.Equals(Path.GetFileName(cfg.ClientPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请先确认 " + cfg.Client.Name + " 的程序位置。");
            if (!App.IsDefaultConfig && !IsFixture(cfg.ClientPath))
                throw new InvalidOperationException("测试配置只能切换同目录内的模拟客户端。");
            if (cfg.Port.Resolve() == 0) throw new InvalidOperationException("无法确认 " + cfg.Client.Name + " 的检测端口。");
        }

        static void WaitFree(int port)
        {
            for (int i = 0; i < 50; i++)
            {
                if (ProxyPort.Listener(port) == 0) return;
                Thread.Sleep(150);
            }
            throw new InvalidOperationException("端口 " + port + " 尚未释放。");
        }

        static void WaitReady(GuardConfig cfg)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 18000)
            {
                ProxyStatus state = cfg.Inspect();
                if (state.Conflict) throw new InvalidOperationException(state.PortText());
                if (state.Up)
                {
                    try
                    {
                        if (ProxyPort.HandshakeOK(state.Port, state.Owner) && cfg.Inspect().Up) return;
                    }
                    catch (IOException) { }
                    catch (System.Net.Sockets.SocketException) { }
                }
                Thread.Sleep(250);
            }
            throw new InvalidOperationException(cfg.Client.Name + " 的本地 SOCKS5 入口未就绪。");
        }

        static ProcInfo Start(GuardConfig cfg)
        {
            cfg.Client.Start(cfg.ClientPath, cfg.RunAsAdmin);
            for (int i = 0; i < 25; i++)
            {
                var p = ProxyExit.Running(cfg.Client, cfg.ClientPath);
                if (p != null) return p;
                Thread.Sleep(100);
            }
            throw new InvalidOperationException(cfg.Client.Name + " 未能启动。");
        }

        [DllImport("wininet.dll")]
        static extern bool InternetSetOption(IntPtr h, int option, IntPtr buf, int length);
        const string Internet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        static bool UsesLocal(int port)
        {
            if (!App.IsDefaultConfig || port <= 0) return false;
            using (var k = Registry.CurrentUser.OpenSubKey(Internet))
                return k != null && Equals(k.GetValue("ProxyEnable"), 1) &&
                    string.Equals(Convert.ToString(k.GetValue("ProxyServer")), "127.0.0.1:" + port, StringComparison.OrdinalIgnoreCase);
        }

        static void TransferLocal(int port)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Internet, true))
            {
                k.SetValue("ProxyServer", "127.0.0.1:" + port);
                k.SetValue("ProxyEnable", 1);
            }
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
            if (!UsesLocal(port)) throw new InvalidOperationException("Windows 系统代理未能指向新端口。");
        }

        static void UpdateStrict(Settings settings)
        {
            string error;
            var cfg = GuardConfig.From(settings);
            if (!StrictMode.Configure(true, cfg.ConfiguredTargets, settings, out error))
                throw new InvalidOperationException("严格代理切换失败：" + error);
            for (int i = 0; i < 60; i++)
            {
                var policy = StrictMode.ReadPolicy();
                if (policy != null && cfg.Client.IsClash == !string.IsNullOrEmpty(policy.Clash) && StrictMode.Ready) return;
                Thread.Sleep(200);
            }
            throw new InvalidOperationException("专用入口未通过联网检测，过滤仍保留。");
        }

        public static void Run(Settings next, Action<string> progress)
        {
            bool first;
            using (var marker = new Mutex(false, App.ObjectName("ProxySwitch"), out first))
            {
                if (!first) throw new InvalidOperationException("另一个切换操作正在进行。");
                Settings before = Settings.Load();
                GuardConfig old = Source(), target = GuardConfig.From(next);
                if (old.Client == target.Client) throw new InvalidOperationException("代理状态已变化，已刷新切换目标。");
                Validate(target);
                ProcInfo original = ProxyExit.Running(old.Client, old.ClientPath);
                if (original != null) Validate(old);
                var oldState = old.Inspect();
                var newState = target.Inspect();
                if (oldState.Up && original == null) throw new InvalidOperationException("找不到原代理的客户端进程，无法安全退出。");
                if (newState.Conflict && (!oldState.Up || newState.Owner != oldState.Owner))
                    throw new InvalidOperationException(newState.PortText());
                if (ProxyExit.Running(target.Client, target.ClientPath) != null && !newState.Up)
                    throw new InvalidOperationException("目标客户端已在运行但端口未就绪，请先退出它。");
                bool carry = UsesLocal(oldState.Port);
                bool strict = App.IsDefaultConfig && StrictMode.Enabled;
                bool tasks = false, saved = false, attempted = false;
                ProcInfo started = null;
                Log.Write(Log.Switch, "开始切换代理：" + old.Client.Name + " → " + target.Client.Name);
                try
                {
                    string error;
                    progress("正在更新登录任务…");
                    if (!Manager.ApplyProxy(next, out error)) throw new InvalidOperationException(error);
                    tasks = true;
                    if (original != null)
                    {
                        progress("正在退出 " + old.Client.Name + "…");
                        ProxyExit.Stop(old, original);
                        if (carry) TransferLocal(oldState.Port);
                        if (oldState.Up) WaitFree(oldState.Port);
                    }
                    if (!newState.Up)
                    {
                        WaitFree(newState.Port);
                        progress("正在启动 " + target.Client.Name + "…");
                        if (ProxyExit.Running(target.Client, target.ClientPath) != null)
                            throw new InvalidOperationException("目标客户端在切换期间被其他程序启动。");
                        attempted = true;
                        started = Start(target);
                    }
                    progress("正在检查本地端口和 SOCKS5…");
                    WaitReady(target);
                    if (carry) TransferLocal(target.Port.Resolve());
                    next.Save();
                    saved = true;
                    Manager.ReloadBackground();
                    if (strict) { progress("正在验证严格代理…"); UpdateStrict(next); }
                    // 后台会合并设置变更事件；交接期间保留标记。
                    Thread.Sleep(700);
                    if (!target.Inspect().Up) throw new InvalidOperationException("新代理入口在切换期间丢失。");
                    if (carry && !UsesLocal(target.Port.Resolve())) TransferLocal(target.Port.Resolve());
                    Log.Write(Log.Switch, "已切换到 " + target.Client.Name + "，端口 " + target.Port.Resolve() + " 的 SOCKS5 握手通过。");
                }
                catch (Exception cause)
                {
                    if (!tasks) throw;
                    progress("切换失败，正在恢复原代理…");
                    string failures = "";
                    Action<Action> recover = op => { try { op(); } catch (Exception ex) { failures += "\n" + ex.Message; } };
                    if (attempted) recover(() =>
                    {
                        var p = started ?? ProxyExit.Running(target.Client, target.ClientPath);
                        if (p != null) ProxyExit.Stop(target, p);
                    });
                    if (saved) recover(() => { before.Save(); Manager.ReloadBackground(); });
                    recover(() =>
                    {
                        string error;
                        if (!Manager.ApplyProxy(before, out error)) throw new InvalidOperationException("恢复登录任务失败：" + error);
                    });
                    if (original != null) recover(() =>
                    {
                        if (ProxyExit.Running(old.Client, old.ClientPath) == null)
                        {
                            WaitFree(oldState.Port);
                            Start(old);
                        }
                        WaitReady(old);
                        if (carry) TransferLocal(oldState.Port);
                    });
                    if (saved && strict) recover(() => UpdateStrict(before));
                    Thread.Sleep(700);
                    string text = cause.Message + (failures.Length == 0 ? "\n已恢复原状态。" : "\n恢复未完成：" + failures);
                    throw new InvalidOperationException(text);
                }
            }
        }
    }
}
