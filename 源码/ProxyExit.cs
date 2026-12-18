using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace AliangTools
{
    // 两款客户端关闭主窗口通常只会最小化到托盘。只操作目标 PID 自己弹出的退出菜单。
    static class ProxyExit
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        public static ProcInfo Running(ProxyClient client, string exe)
        {
            foreach (ProcInfo p in Native.Snapshot().Values)
                if (client.ExeName.Equals(p.Name, StringComparison.OrdinalIgnoreCase) && App.SamePath(Native.ImagePath(p.Pid), exe))
                    return p;
            return null;
        }

        public static void Stop(GuardConfig cfg, ProcInfo original)
        {
            if (original == null) return;
            ProcInfo current = Running(cfg.Client, cfg.ClientPath);
            if (current == null) return;
            if (current.Pid != original.Pid || current.Created != original.Created)
                throw new InvalidOperationException("客户端进程已经更换，已取消退出操作。");
            using (var process = Process.GetProcessById(current.Pid))
            {
                if (!App.IsDefaultConfig)
                {
                    // 测试模式只允许关闭隔离目录下的模拟窗口。
                    if (!ProxySwitch.IsFixture(cfg.ClientPath) || !process.CloseMainWindow())
                        throw new InvalidOperationException("无法正常关闭测试窗口。");
                }
                else if (!App.IsElevated() && (cfg.RunAsAdmin || !CanControl(current.Pid)))
                {
                    string error;
                    if (!Tasks.RunElevated("exit-client " + cfg.Client.Key + " " + current.Pid + " " + current.Created, out error))
                        throw new InvalidOperationException(error);
                }
                else ExitMenu(cfg.Client, current.Pid);
                // 普通权限不一定能取得管理员进程的同步句柄。用 PID 和创建时间确认原实例已退出。
                for (int i = 0; i < 80; i++)
                {
                    ProcInfo found;
                    if (!Native.Snapshot().TryGetValue(current.Pid, out found) || found.Created != current.Created) return;
                    Thread.Sleep(100);
                }
                throw new InvalidOperationException(cfg.Client.Name + " 尚未退出，已停止切换。");
            }
        }

        static bool CanControl(int pid)
        {
            IntPtr handle = Native.OpenProcess(Native.PROCESS_TERMINATE, false, pid);
            if (handle == IntPtr.Zero) return false;
            Native.CloseHandle(handle);
            return true;
        }

        public static int ElevatedExit(string key, int pid, long created)
        {
            if (!App.IsDefaultConfig || !App.IsElevated()) return 3;
            ProxyClient client = key == "Clash" ? ProxyClient.Clash : ProxyClient.V2;
            ProcInfo p = Running(client, client.FindQuick(Settings.Load()));
            if (p == null || p.Pid != pid || p.Created != created) return 3;
            ExitMenu(client, pid);
            return 0;
        }

        static AutomationElement[] Children(AutomationElement from, TreeScope scope)
        {
            return from.FindAll(scope, Condition.TrueCondition).Cast<AutomationElement>().ToArray();
        }

        static AutomationElement Icon(AutomationElement parent, ProxyClient client)
        {
            foreach (var element in Children(parent, TreeScope.Descendants))
            {
                var info = element.Current;
                if (info.IsOffscreen || (info.AutomationId != "NotifyItemIcon" && info.ClassName != "SystemTray.NormalButton")) continue;
                if (info.Name.IndexOf(client.Name, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (!client.IsClash && Regex.IsMatch(info.Name, @"\[(vless|vmess|ss|socks|trojan|socks5|hysteria2|tuic|shadowsocks|wireguard|自定义|custom)\]",RegexOptions.IgnoreCase)))
                    return element;
            }
            return null;
        }

        static AutomationElement OverflowIcon(ProxyClient client)
        {
            foreach (var win in Children(AutomationElement.RootElement, TreeScope.Children))
                if (win.Current.ClassName.Contains("Overflow") && !win.Current.IsOffscreen)
                {
                    var result = Icon(win, client);
                    if (result != null) return result;
                }
            return null;
        }

        static void ExitMenu(ProxyClient client, int pid)
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero) throw new InvalidOperationException("未找到 Windows 托盘。");
            var tray = AutomationElement.FromHandle(taskbar);
            var icon = Icon(tray, client) ?? OverflowIcon(client);
            if (icon == null)
            {
                var arrow = Children(tray, TreeScope.Descendants).FirstOrDefault(e =>
                    Regex.IsMatch(e.Current.Name, "显示隐藏的图标|显示隐藏图标|Show hidden icons|Show hidden app icons", RegexOptions.IgnoreCase));
                if (arrow != null)
                {
                    ((InvokePattern)arrow.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    for (int i = 0; icon == null && i < 10; i++) { Thread.Sleep(120); icon = OverflowIcon(client); }
                }
            }
            if (icon == null) throw new InvalidOperationException("找不到 " + client.Name + " 托盘图标，请确认它已启动。");
            SetForegroundWindow(taskbar);
            icon.SetFocus();
            Thread.Sleep(100);
            if (!Automation.Compare(icon, AutomationElement.FocusedElement))
                throw new InvalidOperationException("托盘焦点发生变化，已取消退出操作。");
            SendKeys.SendWait("+{F10}");
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(120);
                IntPtr hwnd = GetForegroundWindow();
                int foregroundPid;
                GetWindowThreadProcessId(hwnd, out foregroundPid);
                foreach (var win in Children(AutomationElement.RootElement, TreeScope.Children))
                {
                    var info = win.Current;
                    if (info.ProcessId != pid || info.IsOffscreen ||
                        !(info.ClassName == "#32768" || info.ClassName.StartsWith("HwndWrapper[") || info.ControlType == ControlType.Menu)) continue;
                    foreach (var item in Children(win, TreeScope.Descendants))
                    {
                        var menu = item.Current;
                        if (menu.ControlType != ControlType.MenuItem || menu.ProcessId != pid || !menu.IsEnabled || menu.IsOffscreen) continue;
                        if ((client.IsClash || menu.AutomationId != "menuExit") && !Regex.IsMatch(menu.Name.Replace("&","").Replace("_","").Trim(),
                            @"^(退出|退出程序|退出应用|Exit|Quit)(\s+(Clash Verge|v2rayN))?(\s*\([A-Za-z]\))?$",RegexOptions.IgnoreCase)) continue;
                        if (foregroundPid != pid && info.ClassName != "#32768") continue;
                        object action;
                        if (!item.TryGetCurrentPattern(InvokePattern.Pattern, out action)) continue;
                        try { ((InvokePattern)action).Invoke(); }
                        catch (ElementNotAvailableException) { }
                        return;
                    }
                }
            }
            throw new InvalidOperationException("未能核对 " + client.Name + " 的托盘退出命令，未强制结束进程。");
        }
    }
}
