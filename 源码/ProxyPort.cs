// 本机混合代理入口。后台只查监听表和所属 PID，手动检测才向回环地址发送 SOCKS5 握手。
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace AliangTools
{
    sealed class ProxyPort
    {
        public readonly int Manual;
        readonly bool clash;
        readonly string file;
        DateTime lastWrite;
        int knownPort;

        public ProxyPort(ProxyClient client, string exe, int manual)
        {
            Manual = manual;
            clash = client.IsClash;
            if (clash)
                file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "io.github.clash-verge-rev.clash-verge-rev", "verge.yaml");
            else if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                file = Path.Combine(Path.GetDirectoryName(exe), "guiConfigs", "guiNConfig.json");
        }

        // 客户端会重写自己的配置文件。只在文件发生变化时读取，写入中沿用上次有效端口。
        public int Resolve()
        {
            if (Manual > 0) return Manual;
            lock (this)
            {
                try
                {
                    if (file != null && File.Exists(file))
                    {
                        DateTime stamp = File.GetLastWriteTimeUtc(file);
                        if (knownPort == 0 || stamp != lastWrite)
                        {
                            int value = ReadPort();
                            if (value > 0 && value <= 65535) { knownPort = value; lastWrite = stamp; }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                return knownPort;
            }
        }

        int ReadPort()
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                if (clash)
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Match m = Regex.Match(line, @"^verge_mixed_port:\s*(\d{1,5})\s*(?:#.*)?$");
                        if (m.Success) return int.Parse(m.Groups[1].Value);
                    }
                }
                else
                {
                    var json = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    object value;
                    if (json != null && json.TryGetValue("Inbound", out value) && value is object[])
                        foreach (object item in (object[])value)
                        {
                            var inbound = item as Dictionary<string, object>;
                            int port;
                            if (inbound != null && inbound.TryGetValue("LocalPort", out value) &&
                                int.TryParse(Convert.ToString(value), out port) && port > 0 && port <= 65535) return port;
                        }
                }
            }
            return 0;
        }

        [DllImport("iphlpapi.dll")]
        static extern int GetExtendedTcpTable(IntPtr table, ref int length, bool sort, int family, int kind, int reserved);

        // TCP_TABLE_OWNER_PID_LISTENER。只接受 IPv4 回环或通配监听，优先匹配具体回环地址。
        public static int Listener(int port)
        {
            int size = 4096;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                IntPtr table = Marshal.AllocHGlobal(size);
                try
                {
                    int error = GetExtendedTcpTable(table, ref size, false, 2, 3, 0);
                    if (error == 122) continue;
                    if (error != 0) throw new Win32Exception(error);
                    int count = Marshal.ReadInt32(table), wildcard = 0;
                    for (int i = 0; i < count; i++)
                    {
                        int row = 4 + 24 * i;
                        if (Marshal.ReadByte(table, row + 8) * 256 + Marshal.ReadByte(table, row + 9) != port) continue;
                        int addr = Marshal.ReadInt32(table, row + 4);
                        int pid = Marshal.ReadInt32(table, row + 20);
                        if (addr == 0x0100007F) return pid;
                        if (addr == 0) wildcard = pid;
                    }
                    return wildcard;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
            throw new IOException("读取 TCP 监听表失败");
        }

        public static bool HandshakeOK(int port, int owner)
        {
            bool success;
            Handshake(port, owner, out success);
            return success;
        }

        public static string Handshake(int port, int owner, out bool success)
        {
            success = false;
            using (var tcp = new TcpClient(AddressFamily.InterNetwork))
            {
                tcp.ReceiveTimeout = tcp.SendTimeout = 1200;
                var result = tcp.BeginConnect(IPAddress.Loopback, port, null, null);
                using (var wait = result.AsyncWaitHandle)
                    if (!wait.WaitOne(1200)) return "连接本机端口超时。";
                tcp.EndConnect(result);
                if (Listener(port) != owner) return "监听进程已变化，请重新检测。";
                using (var stream = tcp.GetStream())
                {
                    stream.Write(new byte[] { 5, 1, 0 }, 0, 3);
                    int version = stream.ReadByte(), method = stream.ReadByte();
                    if (version == 5 && method == 0) { success = true; return "SOCKS5 握手成功。"; }
                    if (version == 5 && method == 255) return "SOCKS5 拒绝匿名连接，请检查认证设置。";
                    return "TCP 已连接，未收到预期的 SOCKS5 响应。";
                }
            }
        }

        static void CheckLocal(List<string> mismatches, string label, string address, int port)
        {
            if (string.IsNullOrWhiteSpace(address)) return;
            Uri u;
            if (!Uri.TryCreate(address.Contains("://") ? address : "http://" + address, UriKind.Absolute, out u)
                || !u.IsLoopback || u.Port <= 0 || u.Port == port) return;
            mismatches.Add(label + " " + u.Port);
        }

        public static string Mismatches(int port)
        {
            if (port <= 0) return "";
            var items = new List<string>();
            foreach (string name in new[] { "HTTP_PROXY", "HTTPS_PROXY" })
                CheckLocal(items, name, Environment.GetEnvironmentVariable(name), port);
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (key != null && Convert.ToString(key.GetValue("ProxyEnable")) == "1")
                    foreach (string entry in Convert.ToString(key.GetValue("ProxyServer")).Split(';'))
                    {
                        int split = entry.IndexOf('=');
                        CheckLocal(items, split < 0 ? "系统代理" : "系统 " + entry.Substring(0, split),
                            entry.Substring(split + 1), port);
                    }
            }
            return items.Count == 0 ? "" : "端口不一致：" + string.Join("、", items);
        }
    }
}
