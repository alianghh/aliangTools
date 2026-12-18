// aliangTools —— 代理守卫（在后台进程里运行）
//
// · 代理就绪时等待进程退出，并定期核对本地端口的监听进程；
// · 代理没在运行时：每 0.2 秒检查进程，拦截新打开的受保护软件，并按设置弹窗；
// · 默认只拦截新启动的进程；同一软件的子进程跟着主进程走；
// · 开了「自动关闭受保护的软件」：代理从开变成关 ——
//     选了「立即关闭」            → 检测到代理断开就关闭；
//     客户端也退出了               → 1 秒后关闭受保护的软件；
//     客户端还开着（比如切换节点） → 等设定的秒数还没恢复才关闭。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AliangTools
{
    // 守卫的设置；每次重新读设置文件都生成一份新的
    class GuardConfig
    {
        public const string Section = "ProxyGuard";
        public const string DefaultTargets = "claude.exe, claude-science.exe";

        public bool Enabled;
        public string Mode = "ask";                    // ask | auto | block | silent
        public bool CloseWhenProxyStops;
        public int CloseDelaySeconds = 5;
        public HashSet<string> ConfiguredTargets, Targets, Proxies;
        public List<string> Cores = new List<string>();
        public ProxyClient Client;
        public string ClientPath;
        public bool RunAsAdmin;
        public ProxyPort Port;

        public static GuardConfig From(Settings s)
        {
            var c = new GuardConfig();
            c.Enabled = s.GetBool(Section, "Enabled", false);
            string mode = s.Get(Section, "Mode", "ask").ToLowerInvariant();
            c.Mode = mode == "auto" || mode == "block" || mode == "silent" ? mode : "ask";
            c.CloseWhenProxyStops = s.GetBool(Section, "CloseWhenProxyStops", false);
            int delay = s.GetInt(Section, "CloseDelaySeconds", 5, int.MinValue, 600);
            c.CloseDelaySeconds = delay < 0 ? 1 : delay;
            c.ConfiguredTargets = Native.ToSet(s.Get(Section, "Targets", DefaultTargets, true));
            c.Targets = new HashSet<string>(c.ConfiguredTargets, StringComparer.OrdinalIgnoreCase);
            c.Client = ProxyClient.Selected(s);
            c.ClientPath = c.Client.FindQuick(s);
            c.Port = new ProxyPort(c.Client, c.ClientPath, s.GetInt(c.Client.Key, "GuardPort", 0, 0, 65535));
            c.RunAsAdmin = s.GetBool(c.Client.Key, "RunAsAdmin", false);
            c.Proxies = Native.ToSet(s.Get(Section, c.Client.ProxiesKey, c.Client.DefaultProxies));
            if (!c.Client.IsClash)
                foreach (string core in V2rayN.CoreExeNames(c.ClientPath))
                    if (c.Proxies.Add(core)) c.Cores.Add(core);
            c.Targets.ExceptWith(c.Proxies);
            return c;
        }

        // 界面、后台和重开等待共用同一个进程快照规则。
        public ProxyStatus Inspect()
        {
            // 两种客户端都需要显示占用端口的服务名，服务进程不会进入保护名单。
            var services = new Dictionary<int, ProcInfo>();
            var status = new ProxyStatus();
            status.Local = Native.Snapshot(services);
            foreach (ProcInfo p in status.Local.Values)
            {
                if (Client.ExeName.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) status.ClientRunning = true;
                else if (Proxies.Contains(p.Name)) status.AddCore(p);
            }
            if (Client.IsClash)
            {
                foreach (ProcInfo p in services.Values)
                {
                    ProcInfo parent;
                    if (!Proxies.Contains(p.Name) || !services.TryGetValue(p.ParentPid, out parent)
                        || parent.Created > p.Created || !parent.Name.Equals("clash-verge-service.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    status.AddCore(p);
                    status.ServiceMode = true;
                }
            }
            status.Port = Port.Resolve();
            if (status.Port != 0)
            {
                status.Owner = ProxyPort.Listener(status.Port);
                ProcInfo owner;
                if (status.Local.TryGetValue(status.Owner, out owner) ||
                    services.TryGetValue(status.Owner, out owner)) status.OwnerName = owner.Name;
            }
            return status;
        }

        public static string ModeText(string mode)
        {
            switch (mode)
            {
                case "auto": return "被拦时自动打开所选客户端并重开";
                case "block": return "被拦时只提示";
                case "silent": return "被拦时不提示";
                default: return "被拦时弹窗询问";
            }
        }

        public string Describe()
        {
            string close = "只拦截新启动的程序";
            if (CloseWhenProxyStops)
                close = CloseDelaySeconds == 0 ? "检测到代理断开时立即关闭受保护的软件" :
                    "客户端关闭时关闭受保护的软件（代理中断超过 " + CloseDelaySeconds + " 秒也关）";
            return Client.Name + "，检测端口 " + (Port.Manual == 0 ? "自动" : Port.Manual.ToString()) + "，拦截 " + Native.Join(Targets) + "；代理进程 " + Native.Join(Proxies) + "；" + ModeText(Mode) + "；" +
                close;
        }
    }

    sealed class ProxyStatus
    {
        public Dictionary<int, ProcInfo> Local;
        public bool ClientRunning, ServiceMode;
        public readonly List<int> Pids = new List<int>();
        readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Port, Owner;
        public string OwnerName;
        public bool Conflict { get { return Owner > 0 && !Pids.Contains(Owner); } }
        public bool Up { get { return Owner > 0 && Pids.Contains(Owner); } }
        public string PortText()
        {
            if (Port == 0) return "未读到代理端口，请在高级设置中填写";
            string address = "127.0.0.1:" + Port;
            if (Owner == 0) return address + " 未监听";
            string process = string.IsNullOrEmpty(OwnerName) ? "PID " + Owner : OwnerName;
            return Conflict ? address + " 被 " + process + " 占用" : address + " 正由 " + process + " 监听";
        }

        public void AddCore(ProcInfo p)
        {
            Pids.Add(p.Pid);
            names.Add(p.Name);
        }

        public string Summary() { return CoreText() + "，" + PortText(); }

        public string CoreText()
        {
            if (Pids.Count == 0) return ClientRunning ? "客户端已打开，未检测到内核" : "客户端和内核均未运行";
            return (ServiceMode ? "服务模式，" : "") + "内核运行中（" + Native.Join(names) + "）";
        }
    }

    class ProxyGuard
    {
        const string Title = "代理守卫";
        const int IntervalMs = 200;          // 代理没开时的检查间隔
        const uint ProxyCheckMs = 1000;      // 代理开着时，最长隔多久核对一次
        const int ProxyWaitSeconds = 60;     // 自动打开所选客户端后最多等多久
        const int GraceSeconds = 60;         // 守卫开启前这么多秒内打开的也要检查

        class Decision { public bool Allowed; public long Created; public string Target; }
        class AppRef { public string Name, Exe, AppId; }
        enum ProxyState { Unknown, Up, Down }

        readonly Dictionary<int, Decision> decisions = new Dictionary<int, Decision>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile GuardConfig pending;
        volatile bool stopping;
        Thread thread;

        // 以下只在守卫线程里用
        GuardConfig cfg;
        long allowCreatedBefore;             // 在这个时刻之前打开、还没处理过的程序，直接放行
        string allowReason;
        ProxyState proxyState;
        long switchSince;
        long downSince;                      // 代理断开的时刻（Stopwatch 时间戳）；0 = 不在计时
        bool outageHandled;                  // 这次断开已经处理过（或者不需要处理）
        int busy;                            // 1 = 正在弹窗或等代理；这期间不重复弹窗

        public void Start(GuardConfig config)
        {
            pending = config;
            stopping = false;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "ProxyGuard";
            thread.Start();
        }

        public void Update(GuardConfig config)
        {
            pending = config;
            wake.Set();
        }

        public void Stop()
        {
            stopping = true;
            wake.Set();
            if (thread != null) thread.Join(5000);
            thread = null;
        }

        void Loop()
        {
            cfg = pending;
            decisions.Clear();
            allowCreatedBefore = DateTime.UtcNow.ToFileTimeUtc() - GraceSeconds * 10000000L;
            allowReason = "守卫开启前就已打开";
            proxyState = ProxyState.Unknown;
            switchSince = 0;
            downSince = 0;
            outageHandled = true;
            Log.Write(Log.Guard, "守卫开启：" + cfg.Describe());
            string lastError = null;
            DateTime lastErrorTime = DateTime.MinValue;
            while (!stopping)
            {
                GuardConfig next = pending;
                if (next != cfg) Apply(next);
                List<int> proxyPids = null;
                try { proxyPids = Tick(); }
                catch (Exception ex)
                {
                    if (ex.Message != lastError || (DateTime.Now - lastErrorTime).TotalSeconds > 60)
                    {
                        Log.Error(Log.Guard, "守卫出错：" + ex.Message);
                        lastError = ex.Message;
                        lastErrorTime = DateTime.Now;
                    }
                }
                if (stopping) break;
                if (proxyPids != null && proxyPids.Count > 0) WaitWhileProxyRuns(proxyPids);
                else wake.WaitOne(IntervalMs);
            }
            Log.Write(Log.Guard, "守卫已关闭");
        }

        void Apply(GuardConfig next)
        {
            GuardConfig old = cfg;
            cfg = next;
            if (!next.Targets.SetEquals(old.Targets))
            {
                // 刚加进名单的程序如果已经开着，不去关它
                long now = DateTime.UtcNow.ToFileTimeUtc();
                if (now > allowCreatedBefore) { allowCreatedBefore = now; allowReason = "改设置前就已打开"; }
            }
            if (next.CloseWhenProxyStops && !old.CloseWhenProxyStops) outageHandled = true;   // 正在进行的断开不追溯
            if (next.Describe() != old.Describe()) Log.Write(Log.Guard, "守卫设置已更新：" + next.Describe());
        }

        // ---------------- 每一轮 ----------------

        // 处理代理开关和受保护的进程，返回正在运行的代理进程
        List<int> Tick()
        {
            ProxyStatus status = cfg.Inspect();
            Dictionary<int, ProcInfo> all = status.Local;
            var targets = new Dictionary<int, string>();
            foreach (ProcInfo p in all.Values)
            {
                if (cfg.Proxies.Contains(p.Name)) continue;
                string target = MatchTarget(p);
                if (target != null) targets.Add(p.Pid, target);
            }

            // 忘掉已经退出的进程
            var gone = new List<int>();
            foreach (KeyValuePair<int, Decision> kv in decisions)
            {
                ProcInfo p;
                string target;
                if (!targets.TryGetValue(kv.Key, out target) || !all.TryGetValue(kv.Key, out p) ||
                    p.Created != kv.Value.Created || !SameTarget(target, kv.Value.Target)) gone.Add(kv.Key);
            }
            foreach (int pid in gone) decisions.Remove(pid);

            // 手动交接最多延缓 60 秒关闭旧进程。新启动的程序仍受拦截，严格过滤始终有效。
            bool switching = ProxySwitch.Active;
            if (!switching) switchSince = 0;
            else if (switchSince == 0) switchSince = Stopwatch.GetTimestamp();
            bool defer = switching && Seconds(switchSince) < 60 && !(App.IsDefaultConfig && StrictMode.Enabled);
            if (!defer || status.Up)
            {
                if (proxyState == ProxyState.Unknown || (proxyState == ProxyState.Down && status.Up) ||
                    (proxyState == ProxyState.Up && !status.Up)) Log.Write(Log.Guard, cfg.Client.Name + "：" + status.Summary(), status.Conflict);
                if (TrackProxy(status.Up, status.ClientRunning, all, targets)) return null;
            }

            foreach (int pid in targets.Keys)
            {
                ProcInfo p = all[pid];
                try { Decide(p, all, targets, status.Up, 0); }
                catch (Exception ex) { Log.Error(Log.Guard, "处理 " + p.Name + " pid=" + p.Pid + " 出错：" + ex.Message); }
            }
            // 内核存在但端口未就绪时仍按断开状态轮询，及时处理延时关闭和重开。
            return status.Up ? status.Pids : null;
        }

        string MatchTarget(ProcInfo process)
        {
            foreach (GuardApp app in GuardApp.BuiltIn)
                if (app.Matches(process, cfg.Targets)) return app.Name;
            return cfg.Targets.Contains(process.Name) ? process.Name : null;
        }

        static bool SameTarget(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        // 跟踪代理开关，按设置和等待时间关闭受保护的软件。返回 true 表示刚关过
        bool TrackProxy(bool proxyUp, bool clientRunning, Dictionary<int, ProcInfo> all, Dictionary<int, string> targets)
        {
            if (proxyUp)
            {
                if (proxyState == ProxyState.Down && downSince != 0)
                    Log.Write(Log.Guard, "代理恢复了（断开了 " + Seconds(downSince).ToString("0.0") + " 秒）");
                proxyState = ProxyState.Up;
                downSince = 0;
                outageHandled = false;
                return false;
            }
            if (proxyState == ProxyState.Unknown)
            {
                proxyState = ProxyState.Down;   // 守卫开启时代理就没开，不触发断开时的关闭
                return false;
            }
            if (proxyState == ProxyState.Up)
            {
                proxyState = ProxyState.Down;
                downSince = Stopwatch.GetTimestamp();
                outageHandled = !cfg.CloseWhenProxyStops;
                Log.Error(Log.Guard, clientRunning ? "代理断开了" : "代理断开了（" + cfg.Client.Name + " 没在运行）");
            }
            if (outageHandled || downSince == 0) return false;

            double seconds = Seconds(downSince);
            bool due = seconds >= cfg.CloseDelaySeconds || (!clientRunning && seconds >= 1.0);
            if (!due) return false;
            outageHandled = true;              // 之后再启动的程序走正常的拦截流程
            if (targets.Count == 0) return false;
            return CloseAll(all, targets, clientRunning);
        }

        static double Seconds(long since)
        {
            return (Stopwatch.GetTimestamp() - since) / (double)Stopwatch.Frequency;
        }

        Decision Decide(ProcInfo p, Dictionary<int, ProcInfo> all, Dictionary<int, string> targets, bool proxyUp, int depth)
        {
            Decision d;
            if (decisions.TryGetValue(p.Pid, out d) && d.Created == p.Created) return d;

            // 只继承同一软件的决定，避免从另一个受保护软件启动时跳过检查。
            string target = targets[p.Pid];
            Decision inherited = null;
            ProcInfo parent = TargetAncestor(p, all, targets, target);
            if (parent != null && depth < 16) inherited = Decide(parent, all, targets, proxyUp, depth + 1);

            bool root = inherited == null;
            bool early = root && p.Created < allowCreatedBefore;
            d = new Decision();
            d.Created = p.Created;
            d.Target = target;
            d.Allowed = root ? (early || proxyUp) : inherited.Allowed;
            decisions[p.Pid] = d;

            if (!d.Allowed) Block(p, root, target);
            else if (root) Log.Write(Log.Guard, "放行 " + p.Name + " pid=" + p.Pid + "（" + (early ? allowReason : "代理端口已就绪") + "）");
            return d;
        }

        // 查找同一软件最近的祖先进程。
        static ProcInfo TargetAncestor(ProcInfo p, Dictionary<int, ProcInfo> all, Dictionary<int, string> targets, string target)
        {
            ProcInfo cur = p;
            for (int hop = 0; hop < 16; hop++)
            {
                ProcInfo parent;
                if (cur.ParentPid == 0 || !all.TryGetValue(cur.ParentPid, out parent)) return null;
                if (parent.Created > cur.Created) return null;   // PID 被复用了，不是真正的父进程
                string parentTarget;
                if (targets.TryGetValue(parent.Pid, out parentTarget))
                    return SameTarget(parentTarget, target) ? parent : null;
                cur = parent;
            }
            return null;
        }

        // 代理在运行：等任一代理进程退出、设置变了，或者到点再核对一次；期间几乎不占 CPU
        void WaitWhileProxyRuns(List<int> pids)
        {
            var handles = new List<IntPtr>();
            foreach (int pid in pids)
            {
                if (handles.Count >= 63) break;
                IntPtr h = Native.OpenProcess(Native.SYNCHRONIZE | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h != IntPtr.Zero) handles.Add(h);
            }
            if (handles.Count == 0) { wake.WaitOne(1000); return; }   // 打不开代理进程（比如它以管理员身份运行），退回每秒核对一次
            try
            {
                var waitList = new IntPtr[handles.Count + 1];
                handles.CopyTo(waitList);
                waitList[handles.Count] = wake.SafeWaitHandle.DangerousGetHandle();
                uint r = Native.WaitForMultipleObjects((uint)waitList.Length, waitList, false, ProxyCheckMs);
                if (r < (uint)handles.Count)   // 有代理进程退出了：在它退出之前启动的软件算正常打开
                {
                    long created, exited, kernel, user;
                    long cutoff = Native.GetProcessTimes(handles[(int)r], out created, out exited, out kernel, out user) && exited > 0
                        ? exited : DateTime.UtcNow.ToFileTimeUtc();
                    if (cutoff > allowCreatedBefore)
                    {
                        allowCreatedBefore = cutoff;
                        allowReason = "代理关闭前就已打开";
                    }
                }
            }
            finally { foreach (IntPtr h in handles) Native.CloseHandle(h); }
        }

        // ---------------- 拦截和关闭 ----------------

        void Block(ProcInfo p, bool root, string target)
        {
            AppRef app = Describe(p, root, target);
            bool killed = Native.Kill(p);
            Log.Write(Log.Guard, (killed ? "已拦截 " : "拦截失败 ") + p.Name + " pid=" + p.Pid +
                (root ? "（代理未就绪）" : "（被拦截程序的子进程）") + (app.Exe != null ? "  " + app.Exe : ""), !killed);
            if (!killed || !root || cfg.Mode == "silent" || ProxySwitch.Active) return;
            if (App.IsDefaultConfig && StrictMode.Enabled) return;
            GuardApp builtIn = GuardApp.Find(target);
            if (builtIn != null && builtIn.IsCompanionExe(p.Name)) return;
            GuardConfig config = cfg;
            RunDialog(() => NotifyBlocked(app, config));
        }

        // 代理关闭了：先关主进程，再关剩下的子进程。
        bool CloseAll(Dictionary<int, ProcInfo> all, Dictionary<int, string> targets, bool clientRunning)
        {
            var roots = new List<ProcInfo>();
            var children = new List<ProcInfo>();
            foreach (KeyValuePair<int, string> target in targets)
            {
                ProcInfo p = all[target.Key];
                (TargetAncestor(p, all, targets, target.Value) == null ? roots : children).Add(p);
            }
            roots.AddRange(children);
            int killed = 0;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var closed = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcInfo p in roots)
            {
                if (!Native.Kill(p)) continue;
                killed++;
                names.Add(p.Name);
                closed.Add(targets[p.Pid]);
            }
            string why = cfg.Client.Name + " 已关闭";
            if (clientRunning)
                why = cfg.CloseDelaySeconds == 0 ? "检测到代理断开" : "代理中断超过 " + cfg.CloseDelaySeconds + " 秒";
            Log.Write(Log.Guard, why + "，已关闭 " + (killed > 0 ? Native.Join(names) + "（" + killed + " 个进程）" : "—— 没有关掉任何进程"), killed == 0);
            if (killed > 0 && cfg.Mode != "silent")
            {
                string what = string.Join("、", closed);
                string text = why + "，已关闭 " + what + "。\n\n要继续用的话，先打开 " + cfg.Client.Name + "，再打开对应软件。";
                RunDialog(() => Native.MessageBox(text, Title, Native.MB_OK | Native.MB_ICONINFORMATION | Native.MB_TOPMOST | Native.MB_SETFOREGROUND));
            }
            return killed > 0;
        }

        AppRef Describe(ProcInfo p, bool root, string target)
        {
            var app = new AppRef();
            app.Name = target;
            app.Exe = Native.ImagePath(p.Pid);
            if (!root) return app;
            GuardApp builtIn = GuardApp.Find(target);
            if (builtIn != null && builtIn.AppId != null)
            {
                // Codex CLI 可能继承桌面版的应用 ID，只有桌面版主程序才用这个 ID 重开。
                if (builtIn.IsPackagedExe(p.Name)) app.AppId = builtIn.AppId;
            }
            else if (app.Exe != null && app.Exe.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0)
                app.AppId = Native.AppUserModelId(p.Pid);
            return app;
        }

        // 弹窗在单独的线程里，不耽误守卫继续工作；同一时间只弹一个
        void RunDialog(Action action)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            var t = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { Log.Error(Log.Guard, "提示出错：" + ex.Message); }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
            t.IsBackground = true;
            t.Start();
        }

        void NotifyBlocked(AppRef app, GuardConfig config)
        {
            string what = DisplayName(app);
            string exe = config.ClientPath;
            string client = config.Client.Name;
            bool canStart = File.Exists(exe) && config.Client.ExeName.Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase);
            bool canReopen = app.AppId != null || (app.Exe != null && Native.IsGuiExe(app.Exe));
            ProxyStatus detected = config.Inspect();
            string head = client + " 未就绪，已阻止 " + what + " 打开。\n" + detected.PortText();
            const uint style = Native.MB_ICONWARNING | Native.MB_TOPMOST | Native.MB_SETFOREGROUND;

            if (detected.Conflict)
            {
                Native.MessageBox(head + "\n\n请先解决端口问题，再启动受保护的软件。", Title, Native.MB_OK | style);
                return;
            }
            if (config.Mode == "block" || !canStart)
            {
                Native.MessageBox(head + "\n\n请先打开 " + client + "，再打开 " + what + "。", Title, Native.MB_OK | style);
                return;
            }
            if (config.Mode == "ask")
            {
                string question = head + "\n\n点「是」：现在打开 " + client + "，" +
                    (canReopen ? "代理就绪后自动重新打开 " + what + "。" : "代理就绪后请再手动打开 " + what + "。") +
                    "\n点「否」：什么也不做。";
                if (Native.MessageBox(question, Title, Native.MB_YESNO | style) != Native.IDYES) return;
            }

            if (stopping || ProxySwitch.Active || pending.Client != config.Client) return;
            detected = config.Inspect();
            if (detected.Conflict)
            {
                Native.MessageBox(detected.PortText(), Title, Native.MB_OK | style);
                return;
            }
            if (!detected.ClientRunning && !detected.Up)
            {
                config.Client.Start(exe, config.RunAsAdmin);
                Log.Write(Log.Guard, "已打开 " + client + "：" + exe);
            }
            if (!WaitForProxy(config, ProxyWaitSeconds))
            {
                if (stopping || ProxySwitch.Active || pending.Client != config.Client) return;
                Log.Error(Log.Guard, "等了 " + ProxyWaitSeconds + " 秒，代理还没起来");
                Native.MessageBox("等了 " + ProxyWaitSeconds + " 秒，" + config.Inspect().PortText() + "，请检查 " + client + "。", Title,
                    Native.MB_OK | Native.MB_ICONWARNING | Native.MB_TOPMOST);
                return;
            }
            if (!canReopen) return;
            Thread.Sleep(2000);   // 给客户端一点时间设好系统代理
            if (stopping || ProxySwitch.Active || pending.Client != config.Client || !pending.Inspect().Up) return;
            if (app.AppId != null)
                Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + app.AppId) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(app.Exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app.Exe) });
            Log.Write(Log.Guard, "代理已就绪，已重新打开 " + what);
        }

        bool WaitForProxy(GuardConfig config, int seconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                if (stopping || ProxySwitch.Active || pending.Client != config.Client) return false;
                if (pending.Inspect().Up) return true;
                Thread.Sleep(500);
            }
            return pending.Inspect().Up;
        }

        static string DisplayName(AppRef app)
        {
            if (GuardApp.Find(app.Name) != null) return app.Name;
            try
            {
                if (app.Exe != null)
                {
                    string product = FileVersionInfo.GetVersionInfo(app.Exe).ProductName;
                    if (!string.IsNullOrEmpty(product)) return product;
                }
            }
            catch { }
            return app.Name;
        }
    }
}
