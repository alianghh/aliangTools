// aliangTools —— 程序入口
//
//   aliangTools.exe                       打开窗口
//   aliangTools.exe --background          后台运行（开机任务用这个）
//   aliangTools.exe --apply               按设置文件更新开机任务和后台（编译、迁移后用）
//   aliangTools.exe --quit-background     让后台退出（编译前用）
//   aliangTools.exe --snapshot <文件夹>   把每个页面画成图片（开发时检查界面用）
//   以上都可以再加 --config <设置文件>，用另一份设置（测试用；开机任务名会带「测试」后缀，互不影响）
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AliangTools
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string config = null;
            var rest = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) config = args[++i];
                else rest.Add(args[i]);
            }
            App.Init(config);
            string command = rest.Count > 0 ? rest[0].ToLowerInvariant() : "";
            try
            {
                switch (command)
                {
                    case "--background": return Background.Run();
                    case "--memo-settings": return Gui.Run(true);
                    case "--quit-background": return Manager.QuitBackground(8000) ? 0 : 2;
                    case "--apply": return ApplyAll();
                    case "--elevated-task": return Tasks.ElevatedMain(rest);
                    case "--strict-filter": return StrictMode.RunFilter();
                    case "--snapshot": return Gui.Snapshot(rest.Count > 1 ? rest[1] : App.Dir);
                    case "--zl-event":
                        // 只接收内置监测的固定事件，不转存输出或报告内容。
                        if (rest.Count != 2) return 2;
                        switch (rest[1])
                        {
                            case "failure": Log.Error(Log.Script, "zl 网络监测失败，已生成异常报告。"); break;
                            case "recovery": Log.Write(Log.Script, "zl 网络监测已恢复。"); break;
                            case "error": Log.Error(Log.Script, "zl 监测异常退出，详情见脚本状态。"); break;
                            default: return 2;
                        }
                        return 0;
                    case "--logs": return ReadLogs(rest);
                    case "--script": return RunScript(rest);
                    default: return Gui.Run();
                }
            }
            catch (Exception ex)
            {
                Log.Error(command == "--strict-filter" ? Log.Strict : Log.General, "程序出错：" + ex);
                return 1;
            }
        }

        // 只读查询，不把排查操作写回记录。标准输出与 --script 一致，使用 UTF-8。
        static int ReadLogs(List<string> args)
        {
            string filter = args.Count > 1 ? args[1] : Log.All;
            int limit = Log.PageSize;
            var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
            if (args.Count > 3 || Array.IndexOf(Log.Filters, filter) < 0 ||
                (args.Count == 3 && (!int.TryParse(args[2], out limit) || limit < 1)))
            {
                stderr.WriteLine("用法：--logs [" + string.Join("|", Log.Filters) + "] [条数]");
                return 2;
            }
            try
            {
                int total;
                string text = Log.ReadTail(filter, limit, out total);
                if (total > 0)
                    using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
                        output.WriteLine(text);
                return 0;
            }
            catch (Exception ex) { stderr.WriteLine(ex.Message); return 1; }
        }

        static int RunScript(List<string> args)
        {
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
            int interval = ScriptCatalog.DefaultInterval;
            if (args.Count < 3 || args.Count > 4 || (args.Count == 4 && !int.TryParse(args[3], out interval)))
            {
                stderr.WriteLine("用法：--script <脚本目录名> <start|stop|status|once> [间隔秒]");
                return 2;
            }
            try
            {
                List<string> issues;
                ScriptDefinition item = ScriptCatalog.Read(out issues).Find(
                    script => script.Id.Equals(args[1], StringComparison.OrdinalIgnoreCase));
                if (item == null)
                {
                    Log.Error(Log.Script, "命令行操作失败，未找到指定脚本。");
                    stderr.WriteLine("未找到该脚本。 " + string.Join("；", issues));
                    return 2;
                }
                ScriptResult result = ScriptCatalog.Run(item, args[2].ToLowerInvariant(), interval);
                stdout.WriteLine(result.Text);
                return result.ExitCode;
            }
            catch (Exception ex)
            {
                stderr.WriteLine(ex.Message);
                return 1;
            }
        }

        static int ApplyAll()
        {
            Settings s = Settings.Load();
            string e1, e2;
            bool ok1 = Manager.ApplyProxy(s, out e1);
            bool ok2 = Manager.ApplyBackground(s, out e2);
            Log.Write(Log.General, ok2 ? "已应用后台设置。" : "应用后台设置失败：" + e2, !ok2);
            return ok1 && ok2 ? 0 : 1;
        }
    }
}
