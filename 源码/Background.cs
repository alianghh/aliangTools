// aliangTools —— 后台进程：登录后由计划任务启动，按设置运行需要常驻的功能
//
// 界面保存设置后会发「重新读取」信号；设置文件被手动改了也会自动重新读取。
// 所有后台功能都关掉了，后台就自己退出。
using System;
using System.IO;
using System.Threading;

namespace AliangTools
{
    static class Background
    {
        public static int Run()
        {
            bool createdNew;
            using (var showMemo = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("ManualMemo")))
            using (var mutex = new Mutex(true, App.ObjectName("Background"), out createdNew))
            {
                if (!createdNew) return 0;   // 已经有一个后台在运行
                bool quitting = false;
                using (var reload = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("Reload")))
                using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("Quit")))
                using (FileSystemWatcher watcher = WatchConfig(reload))
                using (var memo = new MemoHost())
                using (var strict = App.IsDefaultConfig ? new StrictProxy() : null)
                {
                    Log.Write(Log.General, "后台启动，版本 " + App.Version + "（" + App.ExePath + "）");
                    if (App.IsDefaultConfig) ThreadPool.QueueUserWorkItem(delegate
                    {
                        try
                        {
                            string flag = Path.Combine(ScriptCatalog.Folder, "zl", "data", "resume.interval");
                            int seconds;
                            if (!File.Exists(flag) || !int.TryParse(File.ReadAllText(flag), out seconds)) return;
                            System.Collections.Generic.List<string> issues;
                            var script = ScriptCatalog.Read(out issues).Find(item => item.BuiltIn);
                            if (script != null && File.Exists(flag)) ScriptCatalog.Run(script, "start", seconds);
                        }
                        catch (Exception e) { Log.Error(Log.Script, "恢复 zl 监测失败 " + e.Message); }
                    });
                    var guard = new ProxyGuard();
                    bool guardOn = false;
                    bool showThisSession = showMemo.WaitOne(0);
                    var signals = new WaitHandle[] { reload, quit, showMemo };
                    while (true)
                    {
                        GuardConfig gc = null;
                        bool memoOn = false;
                        try
                        {
                            Settings settings = Settings.Load();
                            gc = GuardConfig.From(settings);
                            var options = new MemoConfig(settings);
                            options.Enabled = options.Enabled && (options.AutoStart || showThisSession);
                            memoOn = options.Enabled;
                            if (memoOn) showThisSession = true;
                            memo.Apply(options);
                        }
                        catch (Exception ex) { Log.Error(Log.General, "读取设置出错：" + ex.Message); }
                        if (gc != null)
                        {
                            if (gc.Enabled && !guardOn) { guard.Start(gc); guardOn = true; }
                            else if (!gc.Enabled && guardOn) { guard.Stop(); guardOn = false; }
                            else if (gc.Enabled) guard.Update(gc);
                        }
                        if (!guardOn && !memoOn)
                        {
                            Log.Write(Log.General, "没有需要在后台运行的功能，后台退出");
                            break;
                        }
                        int signal = WaitHandle.WaitAny(signals);
                        if (signal == 1) { quitting = true; break; }
                        if (signal == 2) showThisSession = true;
                        Thread.Sleep(300);   // 合并紧挨着的几次修改
                    }
                    if (guardOn) guard.Stop();
                }
                if (quitting) Log.Write(Log.General, "后台已退出");
            }
            return 0;
        }

        static FileSystemWatcher WatchConfig(EventWaitHandle reload)
        {
            try
            {
                var watcher = new FileSystemWatcher(Path.GetDirectoryName(App.ConfigPath), Path.GetFileName(App.ConfigPath));
                watcher.Changed += delegate { reload.Set(); };
                watcher.Created += delegate { reload.Set(); };
                watcher.Deleted += delegate { reload.Set(); };
                watcher.Renamed += delegate { reload.Set(); };
                watcher.EnableRaisingEvents = true;
                return watcher;
            }
            catch (Exception ex)
            {
                Log.Error(Log.General, "无法监视设置文件的变化：" + ex.Message);
                return null;
            }
        }
    }
}
