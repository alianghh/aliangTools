// aliangTools —— 让开机任务、后台进程跟设置文件保持一致（界面的「保存」和命令行 --apply 都走这里）
using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Threading;

namespace AliangTools
{
    static class Manager
    {
        public const string BackgroundDescription = "aliangTools 的后台（代理守卫等）。由「aliangTools」创建，在它的界面里关掉功能会自动删除。";

        // ---------------- 后台进程 ----------------

        public static string BackgroundArgs()
        {
            return App.ConfigArg() + "--background";
        }

        public static bool BackgroundRunning()
        {
            Mutex m;
            try
            {
                if (!Mutex.TryOpenExisting(App.ObjectName("Background"), MutexRights.Synchronize, out m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
        }

        static bool Signal(string role)
        {
            EventWaitHandle e;
            try
            {
                if (!EventWaitHandle.TryOpenExisting(App.ObjectName(role), EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, out e))
                    return false;
                using (e) e.Set();
                return true;
            }
            catch { return false; }
        }

        // 通知后台重新读设置
        public static void ReloadBackground() { Signal("Reload"); }

        // 让后台退出；返回 true 表示原来在运行、现在已经退出
        public static bool QuitBackground(int timeoutMs)
        {
            if (!BackgroundRunning()) return false;
            Signal("Quit");
            return WaitBackground(false, timeoutMs);
        }

        static bool WaitBackground(bool running, int timeoutMs)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                if (BackgroundRunning() == running) return true;
                if (watch.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(100);
            }
        }

        // 启动后台：优先通过计划任务启动（和开机时一样），不行再直接启动
        public static bool StartBackground()
        {
            // 手动打开工具箱或保存设置也可以显示便签。登录任务直接进入 Background.Run。
            using (var request = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("ManualMemo")))
            {
                request.Set();
                return EnsureBackground();
            }
        }

        static bool EnsureBackground()
        {
            if (BackgroundRunning()) { ReloadBackground(); return true; }
            try
            {
                if (Tasks.Get(App.BackgroundTaskName).Exists)
                {
                    Tasks.Run(App.BackgroundTaskName);
                    if (WaitBackground(true, 3000)) return true;
                    Log.Error(Log.General, "登录任务启动后台超时，尝试直接启动。");
                }
            }
            catch (Exception ex) { Log.Error(Log.General, "后台任务调用失败，尝试直接启动：" + Tasks.Describe(ex)); }
            var psi = new ProcessStartInfo(App.ExePath, BackgroundArgs());
            psi.UseShellExecute = false;
            psi.WorkingDirectory = App.Dir;
            using (Process.Start(psi)) { }
            return WaitBackground(true, 3000);
        }

        // 有需要后台的功能开着 → 注册开机任务并确保后台在运行；都关了 → 后台自己退出，删掉开机任务
        public static bool ApplyBackground(Settings s, out string error)
        {
            error = null;
            bool guardEnabled = s.GetBool(GuardConfig.Section, "Enabled", false);
            var memo = new MemoConfig(s);
            try
            {
                TaskInfo t = Tasks.Get(App.BackgroundTaskName);
                if (guardEnabled || (memo.Enabled && memo.AutoStart))
                {
                    bool same = t.Exists && t.Enabled && App.SamePath(t.Exe, App.ExePath) && t.Args == BackgroundArgs()
                        && t.Description == BackgroundDescription;
                    if (!same)
                        Tasks.Register(App.BackgroundTaskName, Tasks.LogonTaskXml(Tasks.CurrentUser, App.ExePath, BackgroundArgs(), 0,
                            false, BackgroundDescription, true));
                }
                else if (t.Exists) Tasks.Delete(App.BackgroundTaskName);
                if (guardEnabled || memo.Enabled)
                {
                    if (!StartBackground()) { error = "后台没有启动起来，详情见运行记录。"; return false; }
                }
                else if (BackgroundRunning()) ReloadBackground();
                return true;
            }
            catch (Exception ex)
            {
                error = Tasks.Describe(ex);
                return false;
            }
        }

        // 保留旧任务名以兼容已安装的 v2rayN。切换时先注册新任务，再撤下旧任务。
        public static bool ApplyProxy(Settings s, out string error)
        {
            ProxyClient client = ProxyClient.Selected(s);
            bool enabled = s.GetBool(client.Key, "AutoStart", false);
            int delay = s.GetInt(client.Key, "DelaySeconds", 10, 0, 3600);
            bool admin = s.GetBool(client.Key, "RunAsAdmin", false);
            bool ok = ApplyProxyTask(client, enabled, s.Get(client.Key, "Path", "").Trim().Trim('"'),
                delay, admin, Tasks.CurrentUser, out error);
            string mode = enabled ? "已启用，延迟 " + delay + " 秒，" + (admin ? "管理员权限" : "普通权限") : "已关闭";
            Log.Write(Log.Startup, client.Name + " 登录任务" + (ok ? mode : "应用失败：" + error), !ok);
            return ok;
        }

        public static bool ApplyProxyTask(ProxyClient client, bool enable, string exe, int delay,
            bool admin, string user, out string error)
        {
            error = null;
            if (App.IsDefaultConfig && StrictMode.Enabled && !ProxySwitch.Active &&
                ProxyClient.Selected(Settings.Load()) != client)
            {
                error = "启用严格代理时请用一键切换，同时更新专用入口。";
                return false;
            }
            if (enable && (!File.Exists(exe) || !client.ExeName.Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)))
            {
                error = "请为 " + client.Name + " 选择 " + client.ExeName + "。";
                return false;
            }
            try
            {
                TaskInfo current = Tasks.Get(client.TaskName), old = Tasks.Get(client.Other.TaskName);
                bool change = enable ? !(current.Exists && current.Enabled && App.SamePath(current.Exe, exe)
                    && current.DelaySeconds == delay && current.Highest == admin && current.Args.Length == 0
                    && current.Description == client.TaskDescription) : current.Exists;
                if (!change && !old.Exists) return true;
                if (!App.IsElevated() && ((change && (current.Highest || (enable && admin))) || old.Highest))
                    return ElevateProxy(client, enable, exe, delay, admin, user, out error);

                if (change)
                {
                    if (enable) Tasks.Register(client.TaskName,
                        Tasks.LogonTaskXml(user, exe, "", delay, admin, client.TaskDescription, false));
                    else Tasks.Delete(client.TaskName);
                }
                if (old.Exists)
                {
                    try { Tasks.Delete(client.Other.TaskName); }
                    catch
                    {
                        if (enable && !current.Exists) Tasks.Delete(client.TaskName);
                        throw;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!App.IsElevated() && Tasks.IsAccessDenied(ex))
                    return ElevateProxy(client, enable, exe, delay, admin, user, out error);
                error = Tasks.Describe(ex);
                return false;
            }
        }

        static bool ElevateProxy(ProxyClient client, bool enable, string exe, int delay, bool admin, string user, out string error)
        {
            string args = string.Format("proxy \"{0}\" {1} \"{2}\" {3} {4} \"{5}\"",
                client.Key, enable ? 1 : 0, enable ? exe : "-", delay, admin ? 1 : 0, user);
            return Tasks.RunElevated(args, out error);
        }
    }
}
