using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml;

namespace AliangTools
{
    static class GuardRecognition
    {
        public sealed class DesktopEntry
        {
            public GuardApp App;
            public string Id, Exe, PackagePath;
        }

        public static string Check(GuardConfig config, out bool allRecognized)
        {
            GuardApp[] apps = Array.FindAll(GuardApp.BuiltIn, app => app.IsEnabled(config.ConfiguredTargets));
            var processes = Native.Snapshot().Values;
            // 内置名单中第一个文件名是开启该软件桌面版识别的选项。
            List<DesktopEntry> entries = ReadDesktopEntries(Array.FindAll(apps, app => config.ConfiguredTargets.Contains(app.Exes[0])));
            string[] searchPaths = (Environment.GetEnvironmentVariable("PATH") + ";" +
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) + ";" +
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine))
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

            var lines = new List<string>();
            allRecognized = true;
            foreach (GuardApp app in apps)
            {
                bool recognized;
                string status = CheckApp(app, config, entries, processes, searchPaths, out recognized);
                if (!recognized) allRecognized = false;
                lines.Add(app.Name + "：" + status);
            }
            return string.Join("\n\n", lines);
        }

        static string CheckApp(GuardApp app, GuardConfig config, List<DesktopEntry> entries,
            IEnumerable<ProcInfo> processes, string[] searchPaths, out bool recognized)
        {
            recognized = false;
            if (!app.IsEnabled(config.Targets))
                return "识别规则被代理进程名单排除，请检查「高级」里的代理进程。";

            List<DesktopEntry> installed = entries.FindAll(entry => entry.App == app);
            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcInfo process in processes)
                if (!config.Proxies.Contains(process.Name) && app.Matches(process, config.Targets)) matches.Add(process.Name);

            foreach (DesktopEntry entry in installed)
            {
                string exe = Path.GetFileName(entry.Exe);
                if (config.Proxies.Contains(exe))
                    return exe + " 在代理进程名单中，请检查「高级」里的代理进程。";
                if (!app.MatchesIdentity(exe, entry.Id, config.Targets))
                    return "找到桌面版，但当前守卫规则无法识别 " + exe + "。";
                // 对共用进程名的桌面版，同时验证已经启动的进程是否真的带有预期应用 ID。
                if (app.IsPackagedExe(exe) && !matches.Contains(exe) && processes.Any(process =>
                    string.Equals(process.Name, exe, StringComparison.OrdinalIgnoreCase) &&
                    App.SamePath(entry.Exe, Native.ImagePath(process.Pid))))
                    return "桌面版正在运行，但无法匹配它的 Windows 应用 ID。";
            }

            recognized = true;
            if (matches.Count > 0) return "已识别正在运行的进程（" + Native.Join(matches) + "）。";
            if (installed.Count > 0) return "已确认桌面版安装，启动后可以识别。";

            string command = app.Exes.FirstOrDefault(exe => config.Targets.Contains(exe) &&
                searchPaths.Any(dir => ExistsOnPath(dir, exe)));
            recognized = command != null;
            return recognized ? "已找到 " + command + "，以这个进程名启动时可以识别。" :
                "未找到可识别的安装或运行进程。若使用便携版，可先启动软件再检测。";
        }

        static bool ExistsOnPath(string directory, string exe)
        {
            directory = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
            try { return Path.IsPathRooted(directory) && File.Exists(Path.Combine(directory, exe)); }
            catch (ArgumentException) { return false; }
        }

        public static List<DesktopEntry> ReadDesktopEntries(GuardApp[] apps)
        {
            var result = new List<DesktopEntry>();
            if (apps.Length == 0) return result;
            dynamic shell = null, folder = null, items = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                folder = shell.NameSpace("shell:AppsFolder");
                if (folder == null) throw new IOException("无法读取 Windows 应用列表。");
                items = folder.Items();
                int count = items.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic item = items.Item(i);
                    if (item == null) continue;
                    try
                    {
                        string id = item.Path ?? "";
                        string name = item.Name;
                        GuardApp app = Array.Find(apps, candidate => candidate.IsDesktopEntry(id, name));
                        if (app == null) continue;
                        string packagePath = item.ExtendedProperty("System.AppUserModel.PackageInstallPath") as string;
                        string exe = string.IsNullOrEmpty(packagePath)
                            ? item.ExtendedProperty("System.Link.TargetParsingPath") as string
                            : ReadPackagedExecutable(packagePath, id);
                        if (File.Exists(exe))
                            result.Add(new DesktopEntry { App = app, Id = id, Exe = exe, PackagePath = packagePath });
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally
            {
                if (items != null) Marshal.ReleaseComObject(items);
                if (folder != null) Marshal.ReleaseComObject(folder);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
            return result;
        }

        static string ReadPackagedExecutable(string packagePath, string id)
        {
            int separator = id.IndexOf('!');
            if (separator < 0) return null;
            string appId = id.Substring(separator + 1);
            try
            {
                var manifest = new XmlDocument { XmlResolver = null };
                manifest.Load(Path.Combine(packagePath, "AppxManifest.xml"));
                foreach (XmlElement application in manifest.SelectNodes("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']"))
                {
                    string exe = application.GetAttribute("Executable");
                    if (exe.Length > 0 && string.Equals(application.GetAttribute("Id"), appId, StringComparison.OrdinalIgnoreCase))
                        return Path.Combine(packagePath, exe);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (XmlException) { }
            return null;
        }
    }
}
