// 两个客户端各自保存路径、延迟、权限和内核名单。旧配置默认选用 v2rayN。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace AliangTools
{
    sealed class ProxyClient
    {
        public static readonly ProxyClient V2 = new ProxyClient("v2rayN", "v2rayN", "v2rayN.exe");
        public static readonly ProxyClient Clash = new ProxyClient("Clash", "Clash Verge", "clash-verge.exe");
        public readonly string Key, Name, ExeName;
        public bool IsClash { get { return this == Clash; } }
        public ProxyClient Other { get { return IsClash ? V2 : Clash; } }
        public string TaskName { get { return IsClash ? App.ClashTaskName : App.V2rayNTaskName; } }
        public string TaskDescription { get { return "登录 Windows 后自动启动 " + Name + "。由「aliangTools」创建，在它的界面里可以关闭。"; } }
        public string ProxiesKey { get { return IsClash ? "ClashProxies" : "Proxies"; } }
        public string DefaultProxies { get { return IsClash ? "verge-mihomo.exe, verge-mihomo-alpha.exe" : "xray.exe, v2ray.exe, sing-box.exe, mihomo.exe"; } }

        ProxyClient(string key, string name, string exe) { Key = key; Name = name; ExeName = exe; }
        public override string ToString() { return Name; }

        public static ProxyClient Selected(Settings s)
        {
            return s.Get("Proxy", "Client", V2.Key).Equals(Clash.Key, StringComparison.OrdinalIgnoreCase) ? Clash : V2;
        }

        public string FindQuick(Settings s)
        {
            string path = s.Get(Key, "Path", "").Trim().Trim('"');
            if (File.Exists(path)) return path;
            TaskInfo t = Tasks.TryGet(TaskName);
            if (t.Exists && File.Exists(t.Exe)) return t.Exe;
            return RunningPath() ?? InstalledPath() ?? path;
        }

        public string InstalledPath()
        {
            if (IsClash)
                foreach (string dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
                {
                    string file = Path.Combine(dir, "Clash Verge", ExeName);
                    if (File.Exists(file)) return file;
                }
            return null;
        }

        public string RunningPath()
        {
            try
            {
                foreach (ProcInfo p in Native.Snapshot().Values)
                    if (string.Equals(p.Name, ExeName, StringComparison.OrdinalIgnoreCase))
                    {
                        string image = Native.ImagePath(p.Pid);
                        if (image != null) return image;
                    }
            }
            catch { }
            return null;
        }

        public void Start(string exe, bool admin)
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) };
            if (admin && !App.IsElevated()) psi.Verb = "runas";
            using (Process.Start(psi)) { }
        }

        public string Search()
        {
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            };
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType == DriveType.Fixed && d.IsReady) roots.Add(d.RootDirectory.FullName); }
                catch { }
            }
            string best = null;
            DateTime bestTime = DateTime.MinValue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root) || !seen.Add(root) || !Directory.Exists(root)) continue;
                foreach (string d1 in SubDirs(root))
                {
                    if (MatchesDirectory(d1)) { Scan(d1, 3, ref best, ref bestTime); continue; }
                    foreach (string d2 in SubDirs(d1))
                        if (MatchesDirectory(d2)) Scan(d2, 3, ref best, ref bestTime);
                }
            }
            return best;
        }

        void Scan(string dir, int depth, ref string best, ref DateTime bestTime)
        {
            try
            {
                string exe = Path.Combine(dir, ExeName);
                if (File.Exists(exe))
                {
                    DateTime t = File.GetLastWriteTimeUtc(exe);
                    if (t > bestTime) { best = exe; bestTime = t; }
                }
            }
            catch { }
            if (depth <= 0) return;
            foreach (string sub in SubDirs(dir)) Scan(sub, depth - 1, ref best, ref bestTime);
        }

        static string[] SubDirs(string dir)
        {
            try { return Directory.GetDirectories(dir); }
            catch { return new string[0]; }
        }

        bool MatchesDirectory(string dir)
        {
            return Path.GetFileName(dir).IndexOf(IsClash ? "clash" : "v2ray", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 只在能确认两个开关都关闭时提示。未找到配置或版本格式不同则不下结论。
        public static bool ClashRoutingOff()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "io.github.clash-verge-rev.clash-verge-rev");
                bool systemOff = false, inTun = false;
                foreach (string line in File.ReadLines(Path.Combine(dir, "verge.yaml")))
                    if (line.TrimEnd() == "enable_system_proxy: false") { systemOff = true; break; }
                if (!systemOff) return false;
                foreach (string line in File.ReadLines(Path.Combine(dir, "clash-verge.yaml")))
                {
                    if (line.Length == 0 || line.TrimStart().StartsWith("#")) continue;
                    if (!char.IsWhiteSpace(line[0])) inTun = line.TrimEnd() == "tun:";
                    else if (inTun && line.TrimStart().StartsWith("enable:"))
                        return line.Trim() == "enable: false";
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        // 客户端自带的「开机自动启动」是否开着：
        // 普通权限时它写注册表 Run 项（v2rayNAutoRun_xxx），管理员权限时建计划任务 v2rayNAutoRun_xxx
        public bool BuiltinAutoRunOn()
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                {
                    if (run != null)
                    {
                        foreach (string name in run.GetValueNames())
                        {
                            string value = Convert.ToString(run.GetValue(name)) ?? "";
                            if (value.Trim().Length == 0) continue;
                            if (!name.StartsWith(IsClash ? "Clash Verge" : "v2rayN", StringComparison.OrdinalIgnoreCase) &&
                                value.IndexOf(ExeName, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            byte[] flag = approved != null ? approved.GetValue(name) as byte[] : null;
                            if (flag != null && flag.Length > 0 && (flag[0] & 1) == 1) continue;   // 在「启动应用」里被禁用了
                            return true;
                        }
                    }
                }
            }
            catch { }
            try { return !IsClash && Tasks.AnyStartsWith("v2rayNAutoRun"); }
            catch { return false; }
        }

    }
}
