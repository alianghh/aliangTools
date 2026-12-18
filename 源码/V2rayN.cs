// aliangTools —— 和 v2rayN 有关的：读取 v2rayN 的设置和内核
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AliangTools
{
    static class V2rayN
    {
        // v2rayN 的内核：bin 下各个内核文件夹里的程序（bin\xray\xray.exe、bin\mihomo\mihomo-windows-amd64-v1.exe ……）。
        // 直接放在 bin 里的是小工具（比如 EnableLoopback.exe），不算。
        public static List<string> CoreExeNames(string v2rayNPath)
        {
            var names = new List<string>();
            try
            {
                if (string.IsNullOrEmpty(v2rayNPath)) return names;
                string bin = Path.Combine(Path.GetDirectoryName(v2rayNPath), "bin");
                if (!Directory.Exists(bin)) return names;
                foreach (string dir in Directory.GetDirectories(bin))
                {
                    foreach (string file in Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileName(file);
                        if (name.IndexOf("loopback", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (!names.Exists(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) names.Add(name);
                    }
                }
            }
            catch { }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        public class GuiSettings
        {
            public bool Found, AutoRun, AutoHideStartup, EnableTun;
        }

        // 读 v2rayN 的 guiConfigs\guiNConfig.json 里几个开关；读不到 Found = false
        public static GuiSettings ReadGuiSettings(string exe)
        {
            var g = new GuiSettings();
            try
            {
                string file = Path.Combine(Path.GetDirectoryName(exe), "guiConfigs", "guiNConfig.json");
                if (!File.Exists(file)) return g;
                string json;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                    json = reader.ReadToEnd();
                g.Found = true;
                g.AutoRun = JsonBool(json, "AutoRun");
                g.AutoHideStartup = JsonBool(json, "AutoHideStartup");
                g.EnableTun = JsonBool(json, "EnableTun");
            }
            catch { }
            return g;
        }

        static bool JsonBool(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success && m.Groups[1].Value.ToLowerInvariant() == "true";
        }
    }
}
