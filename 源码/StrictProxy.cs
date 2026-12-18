using Microsoft.Win32;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AliangTools
{
    // 专用入口使用当前节点的出站。配置经 stdin 传给内核，内存中只有一份可用配置。
    sealed class StrictProxy : IDisposable
    {
        public const int Port = 41726;
        public const string Endpoint = "http://127.0.0.1:41726";
        public const string ReadyName = @"Local\aliangTools.StrictProxy.Ready";
        readonly Thread worker;
        readonly ManualResetEvent quit = new ManualResetEvent(false);
        Process core;
        Mutex ready;
        string loadedConfig, lastError;
        long nextProbe;

        public StrictProxy()
        {
            worker = new Thread(Loop) { IsBackground = true, Name = "StrictProxy" };
            worker.Start();
        }

        void Loop()
        {
            while (!quit.WaitOne(0))
            {
                StrictMode.Policy policy = null;
                try
                {
                    policy = StrictMode.ReadPolicy();
                    if (policy == null) StopCore();
                    else Tick(policy);
                }
                catch (Exception ex)
                {
                    StopCore();
                    if (ex.Message != lastError)
                    {
                        lastError = ex.Message;
                        Log.Error(Log.Strict, "严格代理不可用：" + ex.Message);
                    }
                    if (policy != null) StrictMode.CloseProtected(policy, null, "专用代理不可用");
                }
                if (quit.WaitOne(policy == null ? 1500 : 500)) break;
            }
            StopCore();
        }

        void Tick(StrictMode.Policy policy)
        {
            if (!StrictMode.HasMutex(StrictMode.AgentName))
                throw new InvalidOperationException("Windows 过滤守卫未运行。");

            Uri probe;
            string configuration = GetConfiguration(policy, out probe);
            if (quit.WaitOne(0)) return;
            if (core == null || core.HasExited || configuration != loadedConfig)
            {
                StopCore();
                StartCore(configuration, policy);
            }
            if (quit.WaitOne(0)) return;
            if (ProxyPort.Listener(Port) != core.Id)
                throw new InvalidOperationException("严格代理端口不属于专用内核。");
            if (Stopwatch.GetTimestamp() < nextProbe) return;
            CheckRelay(probe);
            if (core.HasExited || ProxyPort.Listener(Port) != core.Id)
                throw new InvalidOperationException("严格代理检测期间内核已变化。");
            if (ready == null) { ready = new Mutex(false, ReadyName); Log.Write(Log.Strict, "严格代理专用入口已就绪。"); }
            nextProbe = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            if (lastError != null) Log.Write(Log.Strict, "严格代理已恢复。");
            lastError = null;
        }

        public static string GetConfiguration(StrictMode.Policy policy, out Uri probe)
        {
            if (!string.IsNullOrEmpty(policy.Clash))
            {
                probe = new Uri("https://www.gstatic.com/generate_204");
                return ClashStrict.Configuration(policy);
            }
            string v2rayN = policy.V2rayN;
            if (string.IsNullOrEmpty(v2rayN) || !File.Exists(v2rayN))
                throw new InvalidOperationException("找不到 v2rayN。");
            string dir = Path.GetDirectoryName(v2rayN);
            string xray = Path.Combine(dir, @"bin\xray\xray.exe");
            var processes = Native.Snapshot();
            if (!processes.Values.Any(p => p.Name.Equals("xray.exe", StringComparison.OrdinalIgnoreCase) &&
                App.SamePath(Native.ImagePath(p.Pid), xray) &&
                processes.ContainsKey(p.ParentPid) && App.SamePath(Native.ImagePath(p.ParentPid), v2rayN)))
                throw new InvalidOperationException("v2rayN 的 Xray 主内核未运行。");

            var gui = LoadJson(Path.Combine(dir, @"guiConfigs\guiNConfig.json"));
            var active = LoadJson(Path.Combine(dir, @"binConfigs\config.json"));
            if (Text(Object(gui, "TunModeItem"), "EnableTun") == "True")
                CheckTunMode(Path.Combine(dir, @"binConfigs\configPre.json"));
            else
            {
                using (RegistryKey internet = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                    if (internet == null || !Equals(internet.GetValue("ProxyEnable"), 1))
                        throw new InvalidOperationException("系统代理和 TUN 均未启用。");
            }

            // 仅接受单个没有链式转发的 VLESS 节点。目前已有的 REALITY 节点使用 IP 地址。
            var outbounds = List(active, "outbounds");
            var outbound = outbounds.Count == 0 ? null : outbounds[0] as Dictionary<string, object>;
            var relaySettings = Object(outbound, "settings");
            var stream = Object(outbound, "streamSettings");
            var sockopt = Object(stream, "sockopt");
            IPAddress peer;
            if (Text(outbound, "tag") != "proxy" || Text(outbound, "protocol") != "vless" ||
                !IPAddress.TryParse(Text(relaySettings, "address"), out peer) || IPAddress.IsLoopback(peer) ||
                Text(outbound, "proxySettings").Length != 0 || Text(sockopt, "dialerProxy").Length != 0)
                throw new InvalidOperationException("严格代理需要一个使用 IP 地址的单跳 Xray VLESS 节点。");

            if (List(Object(active, "routing"), "rules").Cast<object>().Select(item => item as Dictionary<string, object>)
                .Any(IsGlobalDirectRule))
                throw new InvalidOperationException("v2rayN 已切到全局直连。");

            string url = Text(Object(gui, "SpeedTestItem"), "SpeedPingTestUrl");
            if (!Uri.TryCreate(url, UriKind.Absolute, out probe) || probe.Scheme != Uri.UriSchemeHttps)
                probe = new Uri("https://www.gstatic.com/generate_204");
            var config = new
            {
                log = new { loglevel = "none" },
                inbounds = new[] { new { tag = "strict", listen = "127.0.0.1", port = Port, protocol = "http" } },
                outbounds = new[] { outbound },
                routing = new { domainStrategy = "AsIs" }
            };
            return new JavaScriptSerializer().Serialize(config);
        }

        static bool IsGlobalDirectRule(Dictionary<string, object> rule)
        {
            if (Text(rule, "outboundTag") != "direct") return false;
            if (rule.Keys.All(key => key == "type" || key == "outboundTag" || key == "ruleTag" || key == "network" || key == "port"))
            {
                string port = Text(rule, "port");
                return port == "" || port == "0-65535" || port == "1-65535";
            }
            return false;
        }

        static void CheckTunMode(string path)
        {
            var clash = Object(Object(LoadJson(path), "experimental"), "clash_api");
            Uri url;
            if (!Uri.TryCreate("http://" + Text(clash, "external_controller") + "/configs", UriKind.Absolute, out url) ||
                url.Host != "127.0.0.1" || !url.IsLoopback || url.UserInfo.Length != 0 || url.AbsolutePath != "/configs")
                throw new InvalidOperationException("无法核对 TUN 的当前路由模式。");
            var request = Request(url, null, 900);
            string secret = Text(clash, "secret");
            if (secret.Length != 0) request.Headers[HttpRequestHeader.Authorization] = "Bearer " + secret;
            string mode;
            using (var result = request.GetResponse())
            using (var reader = new StreamReader(result.GetResponseStream()))
                mode = Text(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd()), "mode");
            if (mode.Equals("direct", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("TUN 已切到全局直连。");
            if (!mode.Equals("rule", StringComparison.OrdinalIgnoreCase) && !mode.Equals("global", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("无法核对 TUN 的当前路由模式。");
        }

        static Dictionary<string, object> LoadJson(string path)
        {
            try
            {
                return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }
                    .Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (ArgumentException) { throw new IOException("无法读取 v2rayN 当前配置。"); }
            catch (InvalidOperationException) { throw new IOException("无法读取 v2rayN 当前配置。"); }
        }

        static object Value(Dictionary<string, object> obj, string key)
        {
            object value;
            return obj != null && obj.TryGetValue(key, out value) ? value : null;
        }

        static Dictionary<string, object> Object(Dictionary<string, object> obj, string key)
        {
            return Value(obj, key) as Dictionary<string, object>;
        }

        static IList List(Dictionary<string, object> obj, string key)
        {
            return (IList)Value(obj, key) ?? new object[0];
        }

        static string Text(Dictionary<string, object> obj, string key)
        {
            return Convert.ToString(Value(obj, key)) ?? "";
        }

        void StartCore(string configuration, StrictMode.Policy policy)
        {
            bool clash = !string.IsNullOrEmpty(policy.Clash);
            string dir = clash ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "aliangTools", "strict-mihomo") : StrictMode.InstallDir;
            if (clash) Directory.CreateDirectory(dir);
            var start = new ProcessStartInfo(StrictMode.RelayFor(policy), clash ? "-d \"" + dir + "\" -f -" : "run -c stdin:")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" })
                start.EnvironmentVariables.Remove(name);
            core = Process.Start(start);
            core.BeginOutputReadLine();
            core.BeginErrorReadLine();
            byte[] bytes = Encoding.UTF8.GetBytes(configuration);
            core.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            core.StandardInput.Close();
            loadedConfig = configuration;
            nextProbe = 0;
            for (int i = 0; i < 30; i++)
            {
                if (core.WaitForExit(100)) break;
                if (ProxyPort.Listener(Port) == core.Id) return;
            }
            throw new InvalidOperationException("专用内核启动失败或未监听指定端口。");
        }

        static HttpWebRequest Request(Uri url, IWebProxy proxy, int timeout)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Proxy = proxy;
            request.Timeout = request.ReadWriteTimeout = timeout;
            request.KeepAlive = false;
            request.AllowAutoRedirect = false;
            return request;
        }

        static void CheckRelay(Uri url)
        {
            try
            {
                using (Request(url, new WebProxy(Endpoint), 2500).GetResponse()) { }
            }
            catch (WebException) { throw new InvalidOperationException("当前节点通过专用入口的联网检测失败。"); }
        }

        void StopCore()
        {
            if (ready != null) { ready.Dispose(); ready = null; }
            if (core == null) return;
            try { if (!core.HasExited) { core.Kill(); core.WaitForExit(1500); } }
            catch (InvalidOperationException) { }
            finally { core.Dispose(); core = null; loadedConfig = null; }
        }

        public void Dispose()
        {
            quit.Set();
            if (worker.Join(12000)) quit.Dispose();
        }
    }
}
