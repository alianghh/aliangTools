// 窗口、后台、提权进程和脚本命令共用一份按时间追加的本地记录。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace AliangTools
{
    static class Log
    {
        public const string All = "全部", General = "程序", Startup = "代理自启", Switch = "代理切换",
            Guard = "代理守卫", Strict = "严格代理", Memo = "备忘录", Script = "自动脚本", Errors = "异常";
        public static readonly string[] Filters = { All, General, Startup, Switch, Guard, Strict, Memo, Script, Errors };
        public const int PageSize = 500;
        const long MaxBytes = 512 * 1024;
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static readonly Regex Header = new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d(?:\.\d{3})?) +(?:\[([^\]]+)\] +)?");

        // 同目录的不同配置也可能共用日志。轮换、清空和追加须跨进程互斥。
        static void WithFileLock(string path, Action action)
        {
            using (var mutex = new Mutex(false, @"Local\AliangTools.Log." + App.PathKey(path)))
            {
                try { if (!mutex.WaitOne(1000)) throw new IOException("运行记录正忙，请稍后再试。"); }
                catch (AbandonedMutexException) { } // 前一进程异常结束，当前线程已获得互斥量
                try { action(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        public static void Error(string category, string message) { Write(category, message, true); }

        public static void Write(string category, string message, bool error = false)
        {
            try
            {
                WithFileLock(App.LogPath, delegate
                {
                    var info = new FileInfo(App.LogPath);
                    if (!info.Exists) info.Directory.Create();
                    else if (info.Length >= MaxBytes)
                    {
                        string old = App.LogPath + ".old";
                        if (File.Exists(old)) File.Replace(App.LogPath, old, null);
                        else File.Move(App.LogPath, old);
                    }
                    string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                    string line = message.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n\n", "\n")
                        .Replace("\n", " | ").Replace('\0', ' ');
                    File.AppendAllText(App.LogPath, time + " [" + category + "] " +
                        (error ? "[异常] " : "") + line + Environment.NewLine, Utf8);
                });
            }
            catch { } // 记录失败不能中断守卫、保存或进程退出
        }

        // 严格过滤守卫从 Program Files 内的受保护副本运行。仅合并读取，不让
        // 管理员进程以高权限向便携目录写入，也不从测试配置访问正式记录。
        static string FilterLog
        {
            get
            {
                if (!App.IsDefaultConfig || App.SamePath(App.Dir, StrictMode.InstallDir)) return null;
                return Path.Combine(StrictMode.InstallDir, "运行记录.log");
            }
        }

        static string Stamp(string path)
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length + "/" + info.LastWriteTimeUtc.Ticks : "-";
        }

        public static string Stamp()
        {
            string other = FilterLog;
            return Stamp(App.LogPath) + ":" + Stamp(App.LogPath + ".old") +
                (other == null ? "" : ":" + Stamp(other) + ":" + Stamp(other + ".old") + ":" + Stamp(App.LogPath + ".since"));
        }

        public static bool HasFilterLog
        {
            get { return FilterLog != null && (File.Exists(FilterLog) || File.Exists(FilterLog + ".old")); }
        }

        public static void Clear()
        {
            WithFileLock(App.LogPath, delegate
            {
                if (HasFilterLog)
                    File.WriteAllText(App.LogPath + ".since", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), Utf8);
                File.Delete(App.LogPath + ".old");
                if (File.Exists(App.LogPath)) File.WriteAllText(App.LogPath, "", Utf8);
            });
        }

        // 仅在读取 1.4 及以前的无标签记录时推断来源，原文件保持不变。
        static string LegacyCategory(string text)
        {
            if (text.Contains("备忘录") || text.Contains("便签")) return Memo;
            if (text.StartsWith("切换") || text.StartsWith("开始切换") || text.StartsWith("已切换")) return Switch;
            if (text.StartsWith("严格代理")) return Strict;
            if (text.Contains("开机自启")) return Startup;
            if (text.StartsWith("后台") || text.StartsWith("程序出错") || text.StartsWith("窗口出错") ||
                text.StartsWith("管理员操作") || text.StartsWith("读取设置") || text.Contains("后台退出") ||
                text.StartsWith("应用后台")) return General;
            return Guard;
        }

        static string ReadFile(string path)
        {
            return File.Exists(path) ? File.ReadAllText(path, Utf8) : "";
        }

        static IEnumerable<string> Entries(string text, string filter, string since)
        {
            string current = null;
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Match match = Header.Match(line);
                    if (!match.Success)
                    {
                        // 旧版异常堆栈和回退说明归入上一条，不能在筛选时拆开。
                        if (current != null) current += Environment.NewLine + line;
                        continue;
                    }
                    if (current != null) yield return current;
                    current = null;
                    string time = match.Groups[1].Value;
                    if (since != null && string.CompareOrdinal(time, since) <= 0) continue;
                    string category = match.Groups[2].Value;
                    string body = line.Substring(match.Length);
                    bool error = body.StartsWith("[异常] ", StringComparison.Ordinal);
                    if (category.Length == 0)
                    {
                        category = since == null ? LegacyCategory(body) : Strict;
                        error = body.Contains("失败") || body.Contains("出错") || body.Contains("不可用") ||
                            body.StartsWith("代理断开") || body.Contains("还没起来");
                        line = time + " [" + category + "] " + (error ? "[异常] " : "") + body;
                    }
                    if (filter == All || filter == category || (filter == Errors && error)) current = line;
                }
            }
            if (current != null) yield return current;
        }

        static string ReadPair(string path)
        {
            string text = null;
            WithFileLock(path, delegate { text = ReadFile(path + ".old") + "\n" + ReadFile(path); });
            return text;
        }

        public static string ReadTail(string filter, int limit, out int total)
        {
            var records = Entries(ReadPair(App.LogPath), filter, null);
            if ((filter == All || filter == Strict || filter == Errors) && HasFilterLog)
            {
                var extra = Entries(ReadPair(FilterLog), filter, ReadFile(App.LogPath + ".since").Trim());
                records = records.Concat(extra).OrderBy(line => line.Substring(0, line[19] == '.' ? 23 : 19), StringComparer.Ordinal);
            }
            var lines = records.ToArray();
            total = lines.Length;
            return string.Join(Environment.NewLine, lines, Math.Max(0, total - limit), Math.Min(total, limit));
        }
    }
}
