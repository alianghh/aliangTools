// 仅读取本机 Verge 配置和它自己拥有的控制管道。只给专用内核一个确定的代理出站。
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace AliangTools
{
    static class ClashStrict
    {
        static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "io.github.clash-verge-rev.clash-verge-rev");

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

        static string Field(Map m, string key)
        {
            object value;
            return m != null && m.TryGetValue(key, out value) ? Convert.ToString(value) : "";
        }

        static string Scalar(string text)
        {
            text = text.Trim();
            if (text.Length >= 2 && text[0] == '\'' && text.EndsWith("'"))
                return text.Substring(1, text.Length - 2).Replace("''", "'");
            if (text.StartsWith("\"")) return new JavaScriptSerializer().Deserialize<string>(text);
            return text;
        }

        static string Setting(string yaml, string key)
        {
            return Scalar(Regex.Match(yaml, "^" + key + @":[ \t]*(.*)$", RegexOptions.Multiline).Groups[1].Value);
        }

        // 查询超时关闭本次管道，避免控制端无响应时一直保留旧入口。
        static Map Get(string pipe, int owner, string resource)
        {
            using (var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification))
            {
                client.Connect(450);
                uint pid;
                if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out pid) || pid != owner)
                    throw new InvalidOperationException("Clash 控制管道与端口的所属进程不一致。");
                var job = Task.Run(() =>
                {
                    byte[] request = Encoding.ASCII.GetBytes("GET /" + resource + " HTTP/1.0\r\nHost: localhost\r\nConnection: close\r\n\r\n");
                    client.Write(request, 0, request.Length);
                    using (var data = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = client.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (data.Length + n > 4194304) throw new IOException();
                            data.Write(buf, 0, n);
                        }
                        return Encoding.UTF8.GetString(data.ToArray());
                    }
                });
                if (!job.Wait(1000)) throw new TimeoutException();
                string response = job.Result;
                int split = response.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (split < 0 || !Regex.IsMatch(response, @"^HTTP/1\.[01] 200 "))
                    throw new InvalidOperationException("Clash 控制接口未返回有效状态。");
                return new JavaScriptSerializer { MaxJsonLength = 4194304 }.Deserialize<Map>(response.Substring(split + 4));
            }
        }

        public static string Configuration(StrictMode.Policy policy)
        {
            try
            {
                Settings s = Settings.Load();
                s.Set("Proxy", "Client", "Clash");
                s.Set("Clash", "Path", policy.Clash);
                s.Set(GuardConfig.Section, ProxyClient.Clash.ProxiesKey, ProxyClient.Clash.DefaultProxies);
                var state = GuardConfig.From(s).Inspect();
                if (!state.Up) throw new InvalidOperationException("Clash 未就绪：" + state.PortText());
                return ReadLive(Root, state.Owner, StrictProxy.Port);
            }
            catch (InvalidOperationException ex)
            {
                if (ex.Message.StartsWith("Clash ") || ex.Message.StartsWith("严格代理")) throw;
                throw new InvalidOperationException("Clash 当前配置无法解析。");
            }
            catch (Exception) { throw new InvalidOperationException("Clash 控制管道或节点配置不可用，已停止专用入口。"); }
        }

        internal static string ReadLive(string root, int owner, int port)
        {
            string yaml = File.ReadAllText(Path.Combine(root, "clash-verge.yaml"), Encoding.UTF8);
            string address = Setting(yaml, "external-controller-pipe");
            const string prefix = @"\\.\pipe\";
            if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || address.Length <= prefix.Length)
                throw new InvalidOperationException("Clash 未提供本机控制管道。");
            string pipe = address.Substring(prefix.Length);
            string mode = Field(Get(pipe, owner, "configs"), "mode");
            string target = "";
            if (mode == "global") target = "GLOBAL";
            else if (mode == "rule")
            {
                var rules = Get(pipe, owner, "rules")["rules"] as IList;
                foreach (Map rule in rules)
                    if (Field(rule, "type").Equals("Match", StringComparison.OrdinalIgnoreCase))
                    { target = Field(rule, "proxy"); break; }
            }
            else throw new InvalidOperationException("Clash 处于直连或未知模式。");
            var proxies = Get(pipe, owner, "proxies")["proxies"] as Map;
            return Build(root, yaml, Resolve(proxies, target), port);
        }

        internal static string Resolve(Map proxies, string target)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            object item;
            while (target.Length != 0 && visited.Count < 16 && visited.Add(target) && proxies.TryGetValue(target, out item))
            {
                Map node = item as Map;
                string type = Field(node, "type").ToLowerInvariant();
                if (type == "vless") return target;
                if (type != "selector" && type != "urltest" && type != "fallback") break;
                target = Field(node, "now");
            }
            throw new InvalidOperationException("严格代理需要选中单跳 VLESS 节点。请检查全局或 MATCH 分组，不能选择直连、拒绝或多跳。");
        }

        // 只接受 Verge 生成的块状映射，转换成新 JSON；不继承规则、DNS、脚本、TUN 或控制器。
        static IEnumerable<Map> Inline(string yaml)
        {
            bool reading = false;
            Map node = null, reality = null;
            foreach (string raw in yaml.Split('\n'))
            {
                string line = raw.TrimEnd();
                if (line == "proxies:") { reading = true; continue; }
                if (!reading || line.Length == 0) continue;
                if (line.StartsWith("- "))
                {
                    if (node != null) yield return node;
                    node = new Map(); reality = null;
                    line = "  " + line.Substring(2);
                }
                if (line[0] != ' ') break;
                if (node == null) continue;
                var m = Regex.Match(line, @"^(  |    )([a-zA-Z0-9-]+): *(.*)$");
                if (!m.Success) { node["unsupported"] = true; continue; }
                string key = m.Groups[2].Value, val = Scalar(m.Groups[3].Value);
                if (m.Groups[1].Length == 4)
                {
                    if (reality != null) reality.Add(key, val);
                    else node["unsupported"] = true;
                }
                else if (key == "reality-opts") node.Add(key, reality = new Map());
                else { reality = null; node.Add(key, val); }
            }
            if (node != null) yield return node;
        }

        static IEnumerable<Map> Providers(string root, string yaml)
        {
            // 仅访问当前配置明确引用的本机缓存，不发起订阅请求。
            string section = Regex.Match(yaml, @"(?m)^proxy-providers:\s*\r?\n((?:[ \t]+[^\n]*\n)*)").Groups[1].Value;
            foreach (Match match in Regex.Matches(section, @"(?m)^    path: +(.+)$"))
            {
                string path = Scalar(match.Groups[1].Value).Replace('\\','/');
                if (!Regex.IsMatch(path, @"^(?:\./)?proxy_providers/[A-Za-z0-9_.-]+\.ya?ml$")) continue;
                string file = Path.Combine(root, path);
                if (!File.Exists(file) || new FileInfo(file).Length > 4194304) continue;
                string content = File.ReadAllText(file, Encoding.UTF8).Trim();
                if (content.StartsWith("proxies:"))
                {
                    foreach (Map entry in Inline(content)) yield return entry;
                    continue;
                }
                if (!content.Contains("://"))
                {
                    content = content.Replace('-', '+').Replace('_', '/');
                    content = Encoding.UTF8.GetString(Convert.FromBase64String(content.PadRight((content.Length + 3) / 4 * 4, '=')));
                }
                foreach (string line in content.Split('\n'))
                {
                    Uri uri;
                    if (!Uri.TryCreate(line.Trim(), UriKind.Absolute, out uri) || uri.Scheme != "vless" || uri.Fragment.Length < 2) continue;
                    var q = new Map();
                    foreach (string pair in uri.Query.TrimStart('?').Split('&'))
                    {
                        int div = pair.IndexOf('=');
                        if (div > 0) q[pair.Substring(0, div)] = Uri.UnescapeDataString(pair.Substring(div + 1));
                    }
                    if (Field(q, "security") != "reality" || Field(q, "type") != "tcp" || q.ContainsKey("dialer-proxy")) continue;
                    yield return new Map {
                        {"name", Uri.UnescapeDataString(uri.Fragment.Substring(1))}, {"type","vless"},
                        {"server",uri.Host}, {"port",uri.Port}, {"uuid",uri.UserInfo}, {"network","tcp"},
                        {"tls",true}, {"servername",Field(q,"sni")}, {"flow",Field(q,"flow")},
                        {"client-fingerprint",Field(q,"fp")}, {"encryption",Field(q,"encryption")},
                        {"reality-opts",new Map {{"public-key",Field(q,"pbk")},{"short-id",Field(q,"sid")},
                            {"support-x25519mlkem768", Field(q,"support-x25519mlkem768") == "true"}}}
                    };
                }
            }
        }

        internal static string Build(string root, string yaml, string target, int port)
        {
            Map selected = null;
            foreach (var group in new[] { Inline(yaml), Providers(root,yaml) })
                foreach (Map entry in group)
                    if (Field(entry, "name") == target)
                    {
                        if (selected != null) throw new InvalidOperationException("Clash 出现同名节点，无法唯一确认出口。");
                        selected = entry;
                    }
            IPAddress address;
            Guid uuid;
            int remote;
            if (selected == null || selected.ContainsKey("unsupported") || selected.ContainsKey("dialer-proxy") ||
                Field(selected,"type") != "vless" || Field(selected,"network") != "tcp" ||
                !Field(selected,"tls").Equals("true",StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(Field(selected,"uuid"), out uuid) || !IPAddress.TryParse(Field(selected,"server"),out address) ||
                IPAddress.IsLoopback(address) || !int.TryParse(Field(selected,"port"), out remote) || remote < 1 || remote > 65535)
                throw new InvalidOperationException("Clash 选中节点未找到或不支持。需要 IP 地址的单跳 VLESS TCP + TLS/REALITY。");
            var node = new Map { {"name","strict-out"}, {"type","vless"}, {"network","tcp"}, {"tls",true},
                {"server",address.ToString()}, {"port",remote}, {"uuid",uuid.ToString()} };
            foreach (string key in new[] {"flow","servername","client-fingerprint","encryption"})
                if (Field(selected,key).Length > 0) node[key] = Field(selected,key);
            if (selected.ContainsKey("reality-opts"))
            {
                var opts = selected["reality-opts"] as Map;
                node["reality-opts"] = new Map { {"public-key",Field(opts,"public-key")},{"short-id",Field(opts,"short-id")},
                    {"support-x25519mlkem768",Field(opts,"support-x25519mlkem768").Equals("true",StringComparison.OrdinalIgnoreCase)} };
            }
            return new JavaScriptSerializer().Serialize(new Map {
                {"port",port},{"allow-lan",false},{"mode","rule"},{"log-level","silent"},
                {"proxies",new[]{node}},{"rules",new[]{"MATCH,strict-out"}}
            });
        }
    }
}
