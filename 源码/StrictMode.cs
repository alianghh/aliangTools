using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AliangTools
{
    static class StrictMode
    {
        public const string AgentName = @"Local\aliangTools.StrictProxy.Filter";
        const string TaskName = "aliangTools-严格代理";
        public static readonly string InstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "aliangTools Strict Proxy");
        static readonly string PolicyPath = Path.Combine(InstallDir, "policy.json");
        static readonly string AgentPath = Path.Combine(InstallDir, "aliangStrictFilter.exe");
        public static readonly string RelayPath = Path.Combine(InstallDir, "aliangStrictXray.exe");

        public static string RelayFor(Policy policy)
        {
            return policy != null && !string.IsNullOrEmpty(policy.Clash) ?
                Path.Combine(InstallDir, "aliangStrictMihomo.exe") : RelayPath;
        }

        public sealed class Policy
        {
            public string V2rayN { get; set; }
            public string Clash { get; set; }
            public string Selection { get; set; }
            public Dictionary<string, string> Desktop { get; set; }
            public Dictionary<string, string> Paths { get; set; }
        }

        public static bool Enabled { get { return File.Exists(PolicyPath); } }

        public static Policy ReadPolicy()
        {
            if (!Enabled) return null;
            var result = new JavaScriptSerializer().Deserialize<Policy>(File.ReadAllText(PolicyPath, Encoding.UTF8));
            result.Paths = new Dictionary<string, string>(result.Paths, StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static bool HasMutex(string name)
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(name, MutexRights.Synchronize, out mutex)) return false;
            mutex.Dispose();
            return true;
        }

        public static bool Ready
        {
            get
            {
                if (!Enabled || !HasMutex(AgentName) || !HasMutex(StrictProxy.ReadyName)) return false;
                Policy policy = ReadPolicy();
                int pid = ProxyPort.Listener(StrictProxy.Port);
                return policy != null && pid > 0 && App.SamePath(Native.ImagePath(pid), RelayFor(policy));
            }
        }

        public static void Launch(string group)
        {
            if (ProxySwitch.Active || !Ready) throw new InvalidOperationException("专用代理还没就绪，请检查所选客户端和运行记录。");
            Policy policy = ReadPolicy();
            GuardApp selected = GuardApp.Find(group);
            string path;
            if (policy == null || selected == null || !policy.Desktop.TryGetValue(group, out path) ||
                !GuardRecognition.ReadDesktopEntries(new[] { selected }).Exists(entry => App.SamePath(entry.Exe, path)))
                throw new InvalidOperationException("软件安装位置已变化，请重新保存严格代理设置。");
            CloseProtected(policy, group, "从专用入口重开");
            for (int n = 0; n < 10 && HasDesktopProcess(path); n++) Thread.Sleep(75);
            if (HasDesktopProcess(path)) throw new InvalidOperationException("软件还未退出，请关掉它再重开。");
            string endpoint = StrictProxy.Endpoint;
            var start = new ProcessStartInfo(path, "--proxy-server=" + endpoint +
                " --disable-quic --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE 127.0.0.1\"")
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
            };
            start.EnvironmentVariables["HTTP_PROXY"] = endpoint;
            start.EnvironmentVariables["HTTPS_PROXY"] = endpoint;
            start.EnvironmentVariables["ALL_PROXY"] = endpoint;
            start.EnvironmentVariables["NO_PROXY"] = "";
            using (var process = Process.Start(start)) { }
            Log.Write(Log.Strict, "已通过专用入口启动 " + group);
        }

        static bool HasDesktopProcess(string path)
        {
            string name = Path.GetFileName(path);
            return Native.Snapshot().Values.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                App.SamePath(Native.ImagePath(p.Pid), path));
        }

        public static void CloseProtected(Policy policy, string group, string reason)
        {
            var names = new HashSet<string>(policy.Paths.Where(item => group == null || group == item.Value)
                .Select(item => Path.GetFileName(item.Key)), StringComparer.OrdinalIgnoreCase);
            int count = 0;
            foreach (ProcInfo proc in Native.Snapshot().Values)
            {
                string processGroup;
                if (!names.Contains(proc.Name)) continue;
                if (!policy.Paths.TryGetValue(proc.Name, out processGroup))
                {
                    string image = Native.ImagePath(proc.Pid);
                    if (image == null || !policy.Paths.TryGetValue(image, out processGroup)) continue;
                }
                if ((group == null || group == processGroup) && Native.Kill(proc)) count++;
            }
            if (count > 0) Log.Write(Log.Strict, "严格代理：" + reason + "，已关闭 " + (group ?? "受保护软件") + "（" + count + " 个进程）。");
        }

        public static int RunFilter()
        {
            if (!App.IsElevated() || !App.SamePath(App.ExePath, AgentPath)) return 2;
            Policy policy = ReadPolicy();
            if (policy == null) return 0;
            using (var firewall = new StrictFirewall())
            using (var wake = new AutoResetEvent(false))
            {
                var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                firewall.Listen(group =>
                {
                    lock (dropped) dropped.Add(group);
                    wake.Set();
                });
                bool first;
                using (var marker = new Mutex(false, AgentName, out first))
                {
                    if (!first) return 0;
                    while (Enabled)
                    {
                        wake.WaitOne(500);
                        string[] groups;
                        lock (dropped) { groups = dropped.ToArray(); dropped.Clear(); }
                        foreach (string group in groups)
                            CloseProtected(policy, group, "Windows 已拦截连接");
                    }
                }
            }
            return 0;
        }

        public static bool Configure(bool enable, HashSet<string> selected, Settings settings, out string error)
        {
            error = null;
            if (!App.IsDefaultConfig) { error = "严格代理会修改 Windows 过滤规则，只能在正式设置中启用。"; return false; }
            if (enable)
            {
                try
                {
                    Policy policy = BuildPolicy(selected, settings);
                    Uri probe;
                    StrictProxy.GetConfiguration(policy, out probe);
                    Policy old = ReadPolicy();
                    if (old != null && SamePolicy(old, policy) && HasMutex(AgentName)) return true;
                }
                catch (Exception ex) { error = ex.Message; return false; }
            }
            string argument = enable ? "strict-on \"" + Native.Join(selected) + "\"" : "strict-off";
            return Tasks.RunElevated(argument, out error);
        }

        static bool SamePolicy(Policy before, Policy after)
        {
            return (App.SamePath(before.V2rayN, after.V2rayN) || App.SamePath(before.Clash, after.Clash)) && before.Selection == after.Selection &&
                before.Paths.Count == after.Paths.Count && after.Paths.All(pair =>
                { string group; return before.Paths.TryGetValue(pair.Key, out group) && group == pair.Value; });
        }

        static Policy BuildPolicy(HashSet<string> selected, Settings settings)
        {
            if (selected.Count == 0 || selected.Any(exe => !GuardApp.BuiltIn.Any(app => app.Exes.Contains(exe, StringComparer.OrdinalIgnoreCase))))
                throw new InvalidOperationException("严格代理支持已勾选的内置软件，请先移除「其他程序」中的文件名。");
            ProxyClient client = ProxyClient.Selected(settings);
            string clientPath = client.FindQuick(settings);
            var policy = new Policy
            {
                V2rayN = client.IsClash ? null : clientPath, Clash = client.IsClash ? clientPath : null, Selection = Native.Join(selected),
                Desktop = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };
            GuardApp[] apps = Array.FindAll(GuardApp.BuiltIn, app => app.IsEnabled(selected));
            var entries = GuardRecognition.ReadDesktopEntries(apps);
            foreach (GuardApp app in apps)
            {
                var entry = entries.Find(item => item.App == app && app.MatchesIdentity(Path.GetFileName(item.Exe), item.Id, selected));
                if (entry == null) throw new InvalidOperationException("无法核对 " + app.Name + " 的桌面版安装路径。");
                policy.Desktop.Add(app.Name, entry.Exe);
                // 内置的独立文件名和普通守卫的规则一致。Codex 的 ChatGPT.exe 依安装路径识别。
                foreach (string name in app.Exes.Where(selected.Contains))
                    policy.Paths[name] = app.Name;
                policy.Paths[Path.GetFullPath(entry.Exe)] = app.Name;
                if (!string.IsNullOrEmpty(entry.PackagePath))
                    AddExecutables(policy, entry.PackagePath, app.Name);
                else if (app.Name == "Antigravity")
                {
                    string companion = Path.Combine(Path.GetDirectoryName(entry.Exe), @"resources\bin\language_server.exe");
                    if (File.Exists(companion)) policy.Paths[companion] = app.Name;
                }
            }
            foreach (ProcInfo process in Native.Snapshot().Values)
            {
                GuardApp app = Array.Find(apps, candidate => candidate.Matches(process, selected));
                if (app == null) continue;
                string path = Native.ImagePath(process.Pid);
                if (path != null && File.Exists(path)) policy.Paths[path] = app.Name;
            }
            return policy;
        }

        static void AddExecutables(Policy policy, string directory, string group)
        {
            foreach (string exe in Directory.EnumerateFiles(directory, "*.exe"))
                policy.Paths[exe] = group;
            foreach (string subdir in Directory.EnumerateDirectories(directory))
                if ((File.GetAttributes(subdir) & FileAttributes.ReparsePoint) == 0)
                    AddExecutables(policy, subdir, group);
        }

        public static void ApplyElevated(bool enable, string selection)
        {
            if (!App.IsElevated() || !App.IsDefaultConfig)
                throw new InvalidOperationException("Windows 出站过滤需要管理员权限。");
            Policy previous = ReadPolicy();
            if (!enable)
            {
                if (previous != null) CloseProtected(previous, null, "已切回普通模式");
                using (var firewall = new StrictFirewall()) firewall.Replace(new Dictionary<string, string>(), 0, null);
                File.Delete(PolicyPath);
                Tasks.Stop(TaskName);
                Tasks.Delete(TaskName);
                return;
            }

            Settings settings = Settings.Load();
            Policy next = BuildPolicy(Native.ToSet(selection), settings);
            Uri probe;
            StrictProxy.GetConfiguration(next, out probe);
            EnsureInstallDir();
            string relay = RelayFor(next);
            string source = next.Clash == null ? Path.Combine(Path.GetDirectoryName(next.V2rayN), @"bin\xray\xray.exe")
                : Path.Combine(Path.GetDirectoryName(next.Clash), "verge-mihomo.exe");
            if (!File.Exists(source)) throw new FileNotFoundException("缺少严格代理内核。");
            if (!File.Exists(relay)) File.Copy(source, relay);
            if (previous == null)
            {
                var ip = IPGlobalProperties.GetIPGlobalProperties();
                if (ip.GetActiveTcpListeners().Any(item => item.Port == StrictProxy.Port) ||
                    ip.GetActiveUdpListeners().Any(item => item.Port == StrictProxy.Port))
                    throw new InvalidOperationException("专用入口端口已被占用。");
            }
            bool replaced = false;
            try
            {
                Tasks.Stop(TaskName);
                for (int n = 0; n < 25 && HasMutex(AgentName); n++) Thread.Sleep(100);
                if (HasMutex(AgentName)) throw new InvalidOperationException("原过滤守卫尚未退出。");
                File.Copy(App.ExePath, AgentPath, true);
                using (var firewall = new StrictFirewall())
                {
                    firewall.Replace(next.Paths, StrictProxy.Port, relay);
                    replaced = true;
                }
                CloseProtected(next, null, "切换严格代理");
                WritePolicy(next);
                RegisterFilterTask();
                Tasks.Run(TaskName);
                for (int n = 0; n < 25 && !HasMutex(AgentName); n++) Thread.Sleep(100);
                if (!HasMutex(AgentName)) throw new InvalidOperationException("Windows 过滤守卫没有启动。");
            }
            catch
            {
                if (replaced)
                {
                    Tasks.Stop(TaskName);
                    using (var firewall = new StrictFirewall())
                        firewall.Replace(previous == null ? new Dictionary<string, string>() : previous.Paths, StrictProxy.Port, RelayFor(previous));
                    if (previous == null) { File.Delete(PolicyPath); Tasks.Delete(TaskName); }
                    else { WritePolicy(previous); RegisterFilterTask(); Tasks.Run(TaskName); }
                }
                else if (previous != null) Tasks.Run(TaskName);
                throw;
            }
        }

        static void WritePolicy(Policy policy)
        {
            string temp = PolicyPath + ".new";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(policy), Encoding.UTF8);
            if (File.Exists(PolicyPath)) File.Replace(temp, PolicyPath, null);
            else File.Move(temp, PolicyPath);
        }

        static void RegisterFilterTask()
        {
            Tasks.Register(TaskName, Tasks.LogonTaskXml(Tasks.CurrentUser, AgentPath, "--strict-filter", 0, true,
                "aliangTools 严格代理的 Windows 过滤事件守卫", true));
        }

        static void EnsureInstallDir()
        {
            // 高权限计划任务只执行这个目录中的副本，普通权限不能替换。
            var acl = new DirectorySecurity();
            acl.SetSecurityDescriptorSddlForm("D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)");
            if (!Directory.Exists(InstallDir)) Directory.CreateDirectory(InstallDir, acl);
            if ((File.GetAttributes(InstallDir) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("严格代理安装目录指向其他位置。");
            Directory.SetAccessControl(InstallDir, acl);
        }
    }
}
