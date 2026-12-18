// aliangTools —— 自动脚本目录与执行入口。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AliangTools
{
    sealed class ScriptDefinition
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Entry { get; set; }
        public bool RunOnce { get; set; }

        public bool BuiltIn { get { return Id == "zl"; } }
        public string Folder { get { return Path.Combine(ScriptCatalog.Folder, Id); } }
        public string DataFolder { get { return Path.Combine(Folder, "data"); } }
        public string ReportFolder { get { return BuiltIn ? Path.Combine(DataFolder, "异常报告") : DataFolder; } }

        public override string ToString() { return Name; }
    }

    sealed class ScriptResult
    {
        public readonly int ExitCode;
        public readonly string Text;

        public ScriptResult(int exitCode, string text)
        {
            ExitCode = exitCode;
            Text = text;
        }
    }

    static class ScriptCatalog
    {
        public const int DefaultInterval = 15;
        public const int MinimumInterval = 15;
        public const int MaximumInterval = 3600;

        public static string Folder
        {
            get
            {
                if (App.IsDefaultConfig) return Path.Combine(App.Dir, "自动脚本");
                return Path.Combine(Path.GetDirectoryName(App.ConfigPath),
                    Path.GetFileNameWithoutExtension(App.ConfigPath) + ".自动脚本");
            }
        }

        public static List<ScriptDefinition> Read(out List<string> issues)
        {
            issues = new List<string>();
            var items = new List<ScriptDefinition>();
            if (Assembly.GetExecutingAssembly().GetManifestResourceInfo("Scripts.monitor_zl.py") != null)
                items.Add(new ScriptDefinition
                {
                    Id = "zl", Name = "zl 网络与真连接监测", Entry = "monitor_zl.py", RunOnce = true,
                    Description = "仅测 zl，保留 14 天采样。需 v2rayN 节点和 Xray。随工具箱后台恢复，点击停止可取消。"
                });
            if (!Directory.Exists(Folder)) return items;
            foreach (string dir in Directory.GetDirectories(Folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                string manifest = Path.Combine(dir, "script.json");
                if (id.Equals("zl", StringComparison.OrdinalIgnoreCase) || !File.Exists(manifest)) continue;
                try
                {
                    if (!Regex.IsMatch(id, @"^[A-Za-z0-9][A-Za-z0-9_-]*$"))
                        throw new InvalidDataException("脚本子目录名只能使用英文字母、数字、短横线和下划线。");
                    ScriptDefinition item = new JavaScriptSerializer().Deserialize<ScriptDefinition>(
                        File.ReadAllText(manifest, Encoding.UTF8));
                    if (item == null || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Entry) ||
                        item.Entry.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        item.Entry != Path.GetFileName(item.Entry) || !SupportedEntry(item.Entry))
                        throw new InvalidDataException("需要 Name 和同目录的 .py 或 .ps1 Entry。");
                    if (!File.Exists(Path.Combine(dir, item.Entry)))
                        throw new FileNotFoundException("入口文件不存在。");
                    item.Id = id;
                    items.Add(item);
                }
                catch (Exception ex) { issues.Add(id + " · " + ex.Message); }
            }
            return items;
        }

        static bool SupportedEntry(string file)
        {
            string suffix = Path.GetExtension(file).ToLowerInvariant();
            return suffix == ".py" || suffix == ".ps1";
        }

        // 只记动作和可核对的结果，自定义脚本的输出可能包含私有数据。
        public static ScriptResult Run(ScriptDefinition item, string action, int interval, bool automatic = false)
        {
            string label = action == "start" ? "启动" : action == "stop" ? "停止" :
                action == "once" ? "立即检测" : action == "status" ? "查询状态" : "未知操作";
            string operation = item.Id + " · " + label;
            if (item.BuiltIn && action == "start") operation += "（请求间隔 " + interval + " 秒）";
            var watch = Stopwatch.StartNew();
            try
            {
                ScriptResult result = Execute(item, action, interval);
                if (!automatic)
                {
                    string outcome = result.ExitCode == 0 ? "命令完成" : "命令失败";
                    if (result.Text.StartsWith("脚本操作等待超时")) outcome = "等待超时";
                    else if (result.Text.StartsWith("脚本操作已退出，但输出未关闭")) outcome = "输出未关闭";
                    else if (item.BuiltIn && result.ExitCode == 0)
                    {
                        if (result.Text.StartsWith("监测未运行")) outcome = "未运行";
                        else if (result.Text.StartsWith("正在运行") || result.Text.StartsWith("监测已经运行")) outcome = "正在运行";
                        else if (result.Text.StartsWith("已在后台启动")) outcome = "已启动";
                        else if (result.Text.StartsWith("监测已停止")) outcome = "已停止";
                    }
                    bool probeFailed = item.BuiltIn && action == "once" && result.Text.Contains("系统默认路由  失败");
                    if (probeFailed) outcome = "默认路由检测失败";
                    Log.Write(Log.Script, operation + "：" + outcome + "，退出码 " + result.ExitCode +
                        "，耗时 " + watch.ElapsedMilliseconds + " ms", result.ExitCode != 0 || probeFailed);
                }
                return result;
            }
            catch (Exception ex)
            {
                if (!automatic) Log.Error(Log.Script, operation + " 失败：" + ex.Message);
                throw;
            }
        }

        static ScriptResult Execute(ScriptDefinition item, string action, int interval)
        {
            if (action != "start" && action != "stop" && action != "status" && !(action == "once" && item.RunOnce))
                throw new ArgumentException("该脚本不支持这个操作。");
            if (interval < MinimumInterval || interval > MaximumInterval)
                throw new ArgumentOutOfRangeException("interval", "间隔必须在 15 到 3600 秒之间。");

            string entry = Path.Combine(item.Folder, item.Entry);
            if (item.BuiltIn) ExtractMonitor(entry);
            if (!File.Exists(entry)) throw new FileNotFoundException("找不到脚本入口。", entry);

            bool python = Path.GetExtension(entry).Equals(".py", StringComparison.OrdinalIgnoreCase);
            string executable = python ? FindPython() : Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            string arguments = python ? "-B " : "-NoProfile -NonInteractive -File ";
            arguments += Quote(entry) + " " + action;
            if (item.BuiltIn)
            {
                if (action == "start") arguments += " --no-notification --interval " + interval;
                string installed = ProxyClient.V2.FindQuick(Settings.Load());
                if (File.Exists(installed)) arguments += " --v2ray-dir " + Quote(Path.GetDirectoryName(installed));
            }

            Directory.CreateDirectory(item.DataFolder);
            var start = new ProcessStartInfo(executable, arguments)
            {
                WorkingDirectory = item.Folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = python ? Encoding.UTF8 : Console.OutputEncoding,
                StandardErrorEncoding = python ? Encoding.UTF8 : Console.OutputEncoding
            };
            start.EnvironmentVariables["ALIANG_SCRIPT_DATA"] = item.DataFolder;
            if (item.BuiltIn)
            {
                start.EnvironmentVariables["ALIANG_PROXY_CONFIG"] = App.ConfigPath;
                start.EnvironmentVariables["ALIANG_TOOLS_EXE"] = App.ExePath;
            }
            if (python) start.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            using (var process = Process.Start(start))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(35000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    return new ScriptResult(1, "脚本操作等待超时，可查询状态确认后台是否已经启动。");
                }
                if (!Task.WaitAll(new Task[] { output, error }, 2000))
                    return new ScriptResult(1, "脚本操作已退出，但输出未关闭。");
                string message = (output.Result.Trim() + Environment.NewLine + error.Result.Trim()).Trim();
                return new ScriptResult(process.ExitCode, message.Length > 0 ? message :
                    (process.ExitCode == 0 ? "操作完成。" : "脚本退出码为 " + process.ExitCode + "。"));
            }
        }

        static readonly object ExtractLock = new object();

        static void ExtractMonitor(string entry)
        {
            lock (ExtractLock)
            {
                using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("Scripts.monitor_zl.py"))
                {
                    if (source == null) throw new InvalidDataException("程序缺少内置 zl 脚本资源，请重新编译。");
                    using (var stream = new MemoryStream())
                    {
                        source.CopyTo(stream);
                        byte[] content = stream.ToArray();
                        if (File.Exists(entry) && File.ReadAllBytes(entry).SequenceEqual(content)) return;
                        Directory.CreateDirectory(Path.GetDirectoryName(entry));
                        string pending = entry + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllBytes(pending, content);
                            if (File.Exists(entry)) File.Replace(pending, entry, null);
                            else File.Move(pending, entry);
                        }
                        catch (IOException)
                        {
                            if (!File.Exists(entry) || !File.ReadAllBytes(entry).SequenceEqual(content)) throw;
                        }
                        finally { if (File.Exists(pending)) File.Delete(pending); }
                    }
                }
            }
        }

        static string FindPython()
        {
            foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using (RegistryKey python = hive.OpenSubKey(@"SOFTWARE\Python\PythonCore"))
                {
                    if (python == null) continue;
                    foreach (string key in python.GetSubKeyNames().OrderByDescending(VersionFromKey))
                    {
                        using (RegistryKey install = python.OpenSubKey(key + @"\InstallPath"))
                        {
                            if (install == null) continue;
                            string registered = install.GetValue("ExecutablePath") as string;
                            if (File.Exists(registered)) return registered;
                            string folder = install.GetValue(null) as string;
                            if (folder == null) continue;
                            string candidate = Path.Combine(folder, "python.exe");
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                }
            }
            foreach (string value in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string folder = value.Trim().Trim('"');
                if (folder.Length == 0 || Path.GetFileName(folder.TrimEnd('\\')).Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
                    continue;
                string candidate = Path.Combine(folder, "python.exe");
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException("找不到可用的 Python，请安装 Python 3 后重试。");
        }

        static Version VersionFromKey(string key)
        {
            Version value;
            return Version.TryParse(key.Split('-')[0], out value) ? value : new Version(0, 0);
        }

        static string Quote(string path)
        {
            return "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";
        }
    }
}

