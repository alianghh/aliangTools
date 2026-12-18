// aliangTools —— 公共部分：路径、设置文件、进程列表和几个 Windows API
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

[assembly: AssemblyTitle("aliangTools")]
[assembly: AssemblyProduct("aliangTools")]
[assembly: AssemblyDescription("代理开机自启、代理守卫、备忘录和自动脚本")]
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: AssemblyFileVersion("1.5.0.0")]

namespace AliangTools
{
    static class App
    {
        public const string Name = "aliangTools";
        public const string Version = "1.5";

        public static string ExePath, Dir, ConfigPath, LogPath, InstanceKey;
        public static bool IsDefaultConfig;
        public static string BackgroundTaskName, V2rayNTaskName, ClashTaskName;

        // configOverride：测试时用另一份设置文件；这时开机任务名会带上「测试」后缀，互不干扰
        public static void Init(string configOverride)
        {
            ExePath = Assembly.GetEntryAssembly().Location;
            Dir = Path.GetDirectoryName(ExePath);
            string defaultConfig = Path.Combine(Dir, "设置.ini");
            ConfigPath = string.IsNullOrEmpty(configOverride) ? defaultConfig : Path.GetFullPath(configOverride);
            IsDefaultConfig = string.Equals(ConfigPath, defaultConfig, StringComparison.OrdinalIgnoreCase);
            LogPath = Path.Combine(Path.GetDirectoryName(ConfigPath), "运行记录.log");
            InstanceKey = PathKey(ConfigPath);
            string suffix = IsDefaultConfig ? "" : "-测试-" + InstanceKey;
            BackgroundTaskName = "aliangTools-后台" + suffix;
            V2rayNTaskName = "v2rayN-AutoStart" + suffix;
            ClashTaskName = "aliangTools-Clash-AutoStart" + suffix;
        }

        public static string PathKey(string path)
        {
            using (var sha = SHA1.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant())), 0, 6).Replace("-", "");
        }

        // 窗口、后台之间通信用的命名对象（互斥量、事件）；同一份设置文件对应同一组名字
        public static string ObjectName(string role)
        {
            return "Local\\AliangTools." + InstanceKey + "." + role;
        }

        // 测试实例要把 --config 传给自己启动的子进程
        public static string ConfigArg()
        {
            return IsDefaultConfig ? "" : "--config \"" + ConfigPath + "\" ";
        }

        public static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }
    }

    // 设置文件（INI 格式，UTF-8）。界面负责写，后台发现文件变了会自动重新读取
    class Settings
    {
        static readonly string[] SectionOrder = { "Proxy", "v2rayN", "Clash", GuardConfig.Section };
        static readonly Dictionary<string, string> Comments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Proxy.Client", "自启和普通代理守卫共用的客户端：v2rayN / Clash（Clash Verge）" },
            { "Clash.GuardPort", "守卫检测的本地混合端口，0 表示自动读取 Clash Verge 配置" },
            { "v2rayN.GuardPort", "守卫检测的本地混合端口，0 表示自动读取 v2rayN 配置" },
            { "Clash.Path", "clash-verge.exe 的位置" },
            { "Clash.AutoStart", "登录后自动启动 Clash Verge" },
            { "Clash.RunAsAdmin", "以管理员身份启动 Clash Verge" },
            { "Clash.DelaySeconds", "登录后等待的秒数" },
            { GuardConfig.Section + ".ClashProxies", "Clash Verge 的代理内核进程名" },
            { "v2rayN.Path", "v2rayN.exe 的位置" },
            { "v2rayN.AutoStart", "登录 Windows 后自动启动 v2rayN：true / false" },
            { "v2rayN.DelaySeconds", "登录后等多少秒再启动 v2rayN" },
            { "v2rayN.RunAsAdmin", "以管理员身份启动 v2rayN（TUN 模式需要）：true / false" },
            { GuardConfig.Section + ".Enabled", "开启代理守卫：true / false" },
            { GuardConfig.Section + ".Mode", "代理没开时打开所选软件：ask 弹窗询问 / auto 自动打开所选客户端并重开 / block 只提示 / silent 不提示" },
            { GuardConfig.Section + ".CloseWhenProxyStops", "代理断开后自动关闭所选软件：true / false" },
            { GuardConfig.Section + ".CloseDelaySeconds", "0 表示检测到代理断开时立即关闭；1–600 表示客户端仍运行时等待的秒数" },
            { GuardConfig.Section + ".Targets", "要拦截的程序，逗号分隔；codex.exe 同时启用 Codex 桌面版和 CLI" },
            { GuardConfig.Section + ".Proxies", "v2rayN 的代理内核进程名（另外会自动算上 v2rayN 的 bin 文件夹里的内核）" },
        };

        readonly Dictionary<string, Dictionary<string, string>> data =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> order = new List<string>();

        public static Settings Load()
        {
            for (int attempt = 0; ; attempt++)
            {
                var s = new Settings();
                try
                {
                    if (File.Exists(App.ConfigPath)) s.Parse(File.ReadAllLines(App.ConfigPath, Encoding.UTF8));
                    return s;
                }
                catch (IOException)
                {
                    if (attempt >= 10) return s;
                    Thread.Sleep(50);   // 正好在被替换，等一下再读
                }
                catch { return s; }
            }
        }

        void Parse(string[] lines)
        {
            string section = "";
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq > 0) Set(section, line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
            }

            const string legacySection = "ClaudeGuard";
            Dictionary<string, string> legacy;
            if (!data.TryGetValue(legacySection, out legacy)) return;
            foreach (KeyValuePair<string, string> entry in legacy)
                if (Get(GuardConfig.Section, entry.Key, null, true) == null)
                    Set(GuardConfig.Section, entry.Key, entry.Value);
            data.Remove(legacySection);
            order.RemoveAll(name => string.Equals(name, legacySection, StringComparison.OrdinalIgnoreCase));
        }

        public string Get(string section, string key, string fallback, bool allowEmpty = false)
        {
            Dictionary<string, string> sec;
            string value;
            if (data.TryGetValue(section, out sec) && sec.TryGetValue(key, out value) && (allowEmpty || value.Length > 0)) return value;
            return fallback;
        }

        public bool GetBool(string section, string key, bool fallback)
        {
            string v = Get(section, key, null);
            if (v == null) return fallback;
            v = v.ToLowerInvariant();
            if (v == "true" || v == "1" || v == "yes" || v == "on" || v == "是") return true;
            if (v == "false" || v == "0" || v == "no" || v == "off" || v == "否") return false;
            return fallback;
        }

        public int GetInt(string section, string key, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse(Get(section, key, ""), out v)) return fallback;
            return Math.Max(min, Math.Min(max, v));
        }

        public void Set(string section, string key, string value)
        {
            Dictionary<string, string> sec;
            if (!data.TryGetValue(section, out sec))
            {
                sec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                data[section] = sec;
                order.Add(section);
            }
            sec[key] = value ?? "";
        }

        public void Set(string section, string key, bool value) { Set(section, key, value ? "true" : "false"); }
        public void Set(string section, string key, int value) { Set(section, key, value.ToString()); }

        // 先写临时文件再替换，后台不会读到写了一半的文件
        public void Save()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; aliangTools 的设置。一般在程序界面里改就行；手动改完保存，后台会自动重新读取。");
            var sections = new List<string>(SectionOrder);
            foreach (string name in order)
                if (!sections.Exists(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) sections.Add(name);
            foreach (string name in sections)
            {
                Dictionary<string, string> sec;
                if (!data.TryGetValue(name, out sec) || sec.Count == 0) continue;
                sb.AppendLine();
                sb.Append('[').Append(name).AppendLine("]");
                foreach (KeyValuePair<string, string> kv in sec)
                {
                    string comment;
                    if (Comments.TryGetValue(name + "." + kv.Key, out comment)) sb.Append("; ").AppendLine(comment);
                    sb.Append(kv.Key).Append(" = ").AppendLine(kv.Value);
                }
            }
            string dir = Path.GetDirectoryName(App.ConfigPath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = App.ConfigPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(true));
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(App.ConfigPath)) File.Replace(tmp, App.ConfigPath, null);
                    else File.Move(tmp, App.ConfigPath);
                    return;
                }
                catch (IOException)
                {
                    if (attempt >= 20) throw;
                    Thread.Sleep(50);   // 后台正好在读
                }
            }
        }
    }

    class ProcInfo
    {
        public int Pid, ParentPid;
        public string Name;
        public long Created;   // 创建时间（FILETIME，UTC）
    }

    static class Native
    {
        // ---------------- 进程列表 ----------------
        // 用 NtQuerySystemInformation：默认只取当前登录会话。需要查服务时单独收集会话 0，不能混入可拦截的进程列表

        static readonly object SnapLock = new object();
        static readonly int SessionId = Process.GetCurrentProcess().SessionId;
        static IntPtr snapBuf = IntPtr.Zero;
        static int snapBufSize;
        static IntPtr sessionArg = IntPtr.Zero;
        static bool sessionOnly = true;

        public static Dictionary<int, ProcInfo> Snapshot()
        {
            return Snapshot(null);
        }

        public static Dictionary<int, ProcInfo> Snapshot(Dictionary<int, ProcInfo> services)
        {
            lock (SnapLock)
            {
                if (snapBuf == IntPtr.Zero) { snapBufSize = 1 << 20; snapBuf = Marshal.AllocHGlobal(snapBufSize); }
                if (sessionArg == IntPtr.Zero) sessionArg = Marshal.AllocHGlobal(16);
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    int status, needed;
                    bool localOnly = services == null && sessionOnly;
                    if (localOnly)
                    {
                        Marshal.WriteInt32(sessionArg, 0, SessionId);
                        Marshal.WriteInt32(sessionArg, 4, snapBufSize);
                        Marshal.WriteIntPtr(sessionArg, 8, snapBuf);
                        status = NtQuerySystemInformation(SystemSessionProcessInformation, sessionArg, IntPtr.Size == 8 ? 16 : 12, out needed);
                    }
                    else
                    {
                        status = NtQuerySystemInformation(SystemProcessInformation, snapBuf, snapBufSize, out needed);
                    }

                    if (status == 0) return Parse(snapBuf, services);
                    if (status == STATUS_INFO_LENGTH_MISMATCH || status == STATUS_BUFFER_TOO_SMALL)
                    {
                        int size = Math.Max(snapBufSize * 2, needed + (64 << 10));
                        Marshal.FreeHGlobal(snapBuf);
                        snapBuf = Marshal.AllocHGlobal(size);
                        snapBufSize = size;
                        continue;
                    }
                    if (localOnly) { sessionOnly = false; continue; }   // 系统不支持按会话查询，改成取全部
                    throw new InvalidOperationException("取进程列表失败：0x" + status.ToString("X8"));
                }
                throw new InvalidOperationException("取进程列表失败：缓冲区不够");
            }
        }

        // SYSTEM_PROCESS_INFORMATION 各字段的位置（64 位 / 32 位）
        static Dictionary<int, ProcInfo> Parse(IntPtr buf, Dictionary<int, ProcInfo> services)
        {
            bool x64 = IntPtr.Size == 8;
            int offNameLen = 0x38, offNameBuf = x64 ? 0x40 : 0x3C, offPid = x64 ? 0x50 : 0x44, offParent = x64 ? 0x58 : 0x48;
            int offSession = x64 ? 0x64 : 0x50;
            var map = new Dictionary<int, ProcInfo>();
            int offset = 0;
            while (true)
            {
                int next = Marshal.ReadInt32(buf, offset);
                var p = new ProcInfo();
                p.Created = Marshal.ReadInt64(buf, offset + 0x20);
                int nameBytes = Marshal.ReadInt16(buf, offset + offNameLen) & 0xFFFF;
                IntPtr namePtr = Marshal.ReadIntPtr(buf, offset + offNameBuf);
                p.Name = nameBytes > 0 && namePtr != IntPtr.Zero ? Marshal.PtrToStringUni(namePtr, nameBytes / 2) : "";
                p.Pid = (int)Marshal.ReadIntPtr(buf, offset + offPid).ToInt64();
                p.ParentPid = (int)Marshal.ReadIntPtr(buf, offset + offParent).ToInt64();
                int session = Marshal.ReadInt32(buf, offset + offSession);
                if (session == SessionId) map[p.Pid] = p;
                else if (session == 0 && services != null) services[p.Pid] = p;
                if (next == 0) break;
                offset += next;
            }
            return map;
        }

        // 正在运行的、名字在名单里的进程名（去重）
        public static List<string> RunningNames(HashSet<string> names)
        {
            var found = new List<string>();
            foreach (ProcInfo p in Snapshot().Values)
                if (names.Contains(p.Name) && !found.Exists(x => string.Equals(x, p.Name, StringComparison.OrdinalIgnoreCase)))
                    found.Add(p.Name);
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        // ---------------- 小工具 ----------------

        // "a.exe, b" → {a.exe, b.exe}
        public static HashSet<string> ToSet(string list)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in (list ?? "").Split(new[] { ',', ';', '，', '；', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim().Trim('"');
                try { name = Path.GetFileName(name); } catch (ArgumentException) { continue; }   // 填了完整路径就只取文件名
                if (name.Length == 0) continue;
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
                set.Add(name);
            }
            return set;
        }

        public static string Join(IEnumerable<string> names)
        {
            var list = new List<string>(names);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(", ", list.ToArray());
        }

        public static bool Kill(ProcInfo process)
        {
            IntPtr h = OpenProcess(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, false, process.Pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                long created, exited, kernel, user;
                return GetProcessTimes(h, out created, out exited, out kernel, out user) &&
                    created == process.Created && TerminateProcess(h, 1);
            }
            finally { CloseHandle(h); }
        }

        public static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        // 商店（MSIX）版应用的启动 ID，例如 Claude_xxxx!Claude；普通程序返回 null
        public static string AppUserModelId(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                uint length = 256;
                var sb = new StringBuilder((int)length);
                return GetApplicationUserModelId(h, ref length, sb) == 0 ? sb.ToString() : null;
            }
            catch { return null; }
            finally { CloseHandle(h); }
        }

        // 读 PE 头判断是不是窗口程序（命令行程序被拦后不自动重开）
        public static bool IsGuiExe(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                using (var reader = new BinaryReader(fs))
                {
                    fs.Position = 0x3C;
                    int peOffset = reader.ReadInt32();
                    fs.Position = peOffset + 4 + 20 + 68;   // PE 签名 + COFF 头 + 可选头里 Subsystem 的位置
                    return reader.ReadUInt16() == 2;        // IMAGE_SUBSYSTEM_WINDOWS_GUI
                }
            }
            catch { return false; }
        }

        public static int MessageBox(string text, string caption, uint type)
        {
            return MessageBoxW(IntPtr.Zero, text, caption, type);
        }

        // ---------------- Windows API ----------------

        const int SystemProcessInformation = 5;
        const int SystemSessionProcessInformation = 53;
        const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
        const int STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023);
        public const uint PROCESS_TERMINATE = 0x1;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint SYNCHRONIZE = 0x00100000;
        public const uint MB_OK = 0x0, MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_ICONINFORMATION = 0x40,
            MB_SETFOREGROUND = 0x10000, MB_TOPMOST = 0x40000;
        public const int IDYES = 6;

        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] public static extern uint WaitForMultipleObjects(uint count, IntPtr[] handles, bool waitAll, uint milliseconds);
        [DllImport("kernel32.dll")] public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint exitCode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}
