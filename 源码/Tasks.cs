// aliangTools —— 任务计划程序（开机自启都是「用户登录时」触发的计划任务）
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml;

namespace AliangTools
{
    class TaskInfo
    {
        public bool Exists, Enabled, Highest;
        public int State;                     // 1 已禁用  2 排队  3 就绪  4 正在运行
        public string Exe = "", Args = "", Description = "";
        public int DelaySeconds;
        public string Error;                  // 读取失败时的原因
    }

    static class Tasks
    {
        public static string CurrentUser
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return id.Name; }
        }

        static dynamic RootFolder()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect();
            return service.GetFolder("\\");
        }

        public static TaskInfo Get(string name)
        {
            var info = new TaskInfo();
            dynamic task;
            try { task = RootFolder().GetTask(name); }
            catch (Exception ex)
            {
                if (IsNotFound(ex)) return info;
                throw;
            }
            info.Exists = true;
            info.Enabled = (bool)task.Enabled;
            info.State = (int)task.State;
            dynamic def = task.Definition;
            try { info.Description = (string)def.RegistrationInfo.Description ?? ""; } catch { }
            dynamic actions = def.Actions;
            if ((int)actions.Count > 0)
            {
                dynamic action = actions.Item(1);
                if ((int)action.Type == 0)   // 启动程序
                {
                    info.Exe = ((string)action.Path ?? "").Trim().Trim('"');
                    info.Args = (string)action.Arguments ?? "";
                }
            }
            info.Highest = (int)def.Principal.RunLevel == 1;
            try
            {
                dynamic triggers = def.Triggers;
                if ((int)triggers.Count > 0)
                {
                    string delay = (string)triggers.Item(1).Delay;
                    if (!string.IsNullOrEmpty(delay)) info.DelaySeconds = (int)XmlConvert.ToTimeSpan(delay).TotalSeconds;
                }
            }
            catch { }
            return info;
        }

        // 读不到时不抛异常，原因放在 Error 里
        public static TaskInfo TryGet(string name)
        {
            try { return Get(name); }
            catch (Exception ex)
            {
                var info = new TaskInfo();
                info.Error = Describe(ex);
                return info;
            }
        }

        public static void Register(string name, string xml)
        {
            RootFolder().RegisterTask(name, xml, 6 /* 创建或更新 */, null, null, 3 /* 交互式令牌 */, null);
        }

        public static void Delete(string name)
        {
            try { RootFolder().DeleteTask(name, 0); }
            catch (Exception ex) { if (!IsNotFound(ex)) throw; }
        }

        public static void Run(string name)
        {
            RootFolder().GetTask(name).Run(null);
        }

        public static void Stop(string name)
        {
            try
            {
                dynamic task = RootFolder().GetTask(name);
                if ((int)task.State == 2 || (int)task.State == 4) task.Stop(0);
            }
            catch (Exception ex) { if (!IsNotFound(ex)) throw; }
        }

        public static bool AnyStartsWith(string prefix)
        {
            dynamic tasks = RootFolder().GetTasks(1 /* 包括隐藏的 */);
            int count = (int)tasks.Count;
            for (int i = 1; i <= count; i++)
                if (((string)tasks.Item(i).Name).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // 「用户登录时」启动一个程序的任务。任务计划的默认设置会：用电池时不启动、拔掉电源就结束、
        // 运行 3 天后强制结束、以较低优先级运行 —— 对一直挂着的程序都不合适，这里全部改掉。
        public static string LogonTaskXml(string user, string exe, string args, int delaySeconds, bool highest,
            string description, bool restartOnFailure)
        {
            string u = SecurityElement.Escape(user);
            var sb = new StringBuilder();
            sb.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.Append("<RegistrationInfo><Author>").Append(u).Append("</Author><Description>")
              .Append(SecurityElement.Escape(description)).Append("</Description></RegistrationInfo>");
            sb.Append("<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>").Append(u).Append("</UserId>");
            if (delaySeconds > 0) sb.Append("<Delay>PT").Append(delaySeconds).Append("S</Delay>");
            sb.Append("</LogonTrigger></Triggers>");
            sb.Append("<Principals><Principal id=\"Author\"><UserId>").Append(u)
              .Append("</UserId><LogonType>InteractiveToken</LogonType><RunLevel>")
              .Append(highest ? "HighestAvailable" : "LeastPrivilege").Append("</RunLevel></Principal></Principals>");
            sb.Append("<Settings>");
            sb.Append("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.Append("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.Append("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.Append("<AllowHardTerminate>true</AllowHardTerminate>");
            sb.Append("<StartWhenAvailable>false</StartWhenAvailable>");
            sb.Append("<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.Append("<IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>");
            sb.Append("<AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.Append("<Enabled>true</Enabled>");
            sb.Append("<Hidden>false</Hidden>");
            sb.Append("<RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.Append("<WakeToRun>false</WakeToRun>");
            sb.Append("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.Append("<Priority>5</Priority>");
            if (restartOnFailure) sb.Append("<RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>");
            sb.Append("</Settings>");
            sb.Append("<Actions Context=\"Author\"><Exec><Command>").Append(SecurityElement.Escape(exe)).Append("</Command>");
            if (!string.IsNullOrEmpty(args)) sb.Append("<Arguments>").Append(SecurityElement.Escape(args)).Append("</Arguments>");
            sb.Append("<WorkingDirectory>").Append(SecurityElement.Escape(Path.GetDirectoryName(exe))).Append("</WorkingDirectory>");
            sb.Append("</Exec></Actions></Task>");
            return sb.ToString();
        }

        // ---------------- 需要管理员权限的操作 ----------------

        // 以管理员身份再运行一次本程序，只做这一项操作（会弹出 UAC 确认）
        public static bool RunElevated(string elevatedArgs, out string error)
        {
            error = null;
            try
            {
                var psi = new ProcessStartInfo(App.ExePath, App.ConfigArg() + "--elevated-task " + elevatedArgs);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WorkingDirectory = App.Dir;
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit();
                    if (p.ExitCode == 0) return true;
                    error = "用管理员权限操作时出错（代码 " + p.ExitCode + "），详情见运行记录。";
                    return false;
                }
            }
            catch (Win32Exception ex)
            {
                error = ex.NativeErrorCode == 1223 ? "没有拿到管理员权限（UAC 确认被取消了）。" : ex.Message;
                return false;
            }
        }

        // 管理员进程里执行：
        //   --elevated-task proxy <客户端> <启用> "<程序>" <延迟秒数> <管理员> "<用户>"
        public static int ElevatedMain(List<string> args)
        {
            string what = args.Count > 1 ? args[1].ToLowerInvariant() : "";
            try
            {
                if (what == "exit-client" && args.Count == 5)
                    return ProxyExit.ElevatedExit(args[2], int.Parse(args[3]), long.Parse(args[4]));
                if (what == "strict-off" || (what == "strict-on" && args.Count == 3))
                {
                    StrictMode.ApplyElevated(what == "strict-on", what == "strict-on" ? args[2] : null);
                    return 0;
                }
                if (what == "proxy" && args.Count == 8 && App.IsElevated())
                {
                    ProxyClient client = args[2] == "Clash" ? ProxyClient.Clash : ProxyClient.V2;
                    string error;
                    if (Manager.ApplyProxyTask(client, args[3] == "1", args[4], int.Parse(args[5]), args[6] == "1",
                        args[7], out error)) return 0;
                    Log.Error(Log.Startup, "管理员操作失败：" + error);
                    return 2;
                }
                if (what == "delete" && args.Count >= 3)
                {
                    string target = args[2].ToLowerInvariant();
                    if (target == "v2rayn") Delete(App.V2rayNTaskName);
                    else if (target == "background") Delete(App.BackgroundTaskName);
                    else return 3;
                    return 0;
                }
                return 3;
            }
            catch (Exception ex)
            {
                string category = what == "proxy" ? Log.Startup : what == "exit-client" ? Log.Switch :
                    what == "strict-on" || what == "strict-off" ? Log.Strict : Log.General;
                Log.Error(category, "管理员操作失败：" + Describe(ex));
                return 2;
            }
        }

        // ---------------- 错误处理 ----------------

        static Exception Unwrap(Exception ex)
        {
            while (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }

        public static bool IsAccessDenied(Exception ex)
        {
            ex = Unwrap(ex);
            return ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005);
        }

        static bool IsNotFound(Exception ex)
        {
            ex = Unwrap(ex);
            return ex is FileNotFoundException || ex is DirectoryNotFoundException || ex.HResult == unchecked((int)0x80070002);
        }

        public static string Describe(Exception ex)
        {
            ex = Unwrap(ex);
            if (IsAccessDenied(ex)) return "没有权限（需要管理员权限）";
            return ex.Message;
        }
    }
}
