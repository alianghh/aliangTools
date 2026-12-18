using System;
using System.Collections.Generic;
using System.IO;

namespace AliangTools
{
    // 在这里添加内置软件。界面勾选和后台识别共用这份列表。
    sealed class GuardApp
    {
        public static readonly GuardApp[] BuiltIn = {
            new GuardApp("Claude", "Claude（桌面版、Claude Code、Claude Science）",
                new[] { "claude.exe", "claude-science.exe" }, desktopId: "Claude_pzs8sxrjxfjjc!Claude"),
            new GuardApp("Codex", "OpenAI Codex（桌面版、CLI）",
                new[] { "codex.exe" }, "ChatGPT.exe", "OpenAI.Codex_2p2nqsd0c76g0!App"),
            new GuardApp("Antigravity", "Antigravity",
                new[] { "antigravity.exe" }, companionPath: @"resources\bin\language_server.exe",
                desktopId: "electron.app.Antigravity")
        };

        public readonly string Name, Label;
        public readonly string[] Exes;
        public readonly string PackagedExe, AppId;
        readonly string companionPath, companionExe, desktopId, desktopFamily;

        GuardApp(string name, string label, string[] exes, string packagedExe = null, string appId = null,
            string companionPath = null, string desktopId = null)
        {
            Name = name;
            Label = label;
            Exes = exes;
            PackagedExe = packagedExe;
            AppId = appId;
            this.companionPath = companionPath;
            companionExe = Path.GetFileName(companionPath);
            this.desktopId = desktopId ?? appId;
            int separator = this.desktopId == null ? -1 : this.desktopId.IndexOf('!');
            if (separator >= 0) desktopFamily = this.desktopId.Substring(0, separator + 1);
        }

        public static GuardApp Find(string name)
        {
            return Array.Find(BuiltIn, app => app.Name == name);
        }

        public bool Matches(ProcInfo process, HashSet<string> enabledExes)
        {
            if (MatchesExe(process.Name, enabledExes)) return true;

            if (IsPackagedExe(process.Name))
                return IsEnabled(enabledExes) && MatchesIdentity(process.Name, Native.AppUserModelId(process.Pid), enabledExes);

            if (!IsCompanionExe(process.Name) || !IsEnabled(enabledExes)) return false;
            string image = Native.ImagePath(process.Pid);
            if (image == null || !image.EndsWith("\\" + companionPath, StringComparison.OrdinalIgnoreCase)) return false;
            string root = image.Substring(0, image.Length - companionPath.Length);
            return Array.Exists(Exes, exe => enabledExes.Contains(exe) && File.Exists(Path.Combine(root, exe)));
        }

        public bool IsEnabled(HashSet<string> enabledExes)
        {
            return Array.Exists(Exes, enabledExes.Contains);
        }

        bool MatchesExe(string exeName, HashSet<string> enabledExes)
        {
            return enabledExes.Contains(exeName) &&
                Array.Exists(Exes, exe => string.Equals(exe, exeName, StringComparison.OrdinalIgnoreCase));
        }

        public bool MatchesIdentity(string exeName, string id, HashSet<string> enabledExes)
        {
            return MatchesExe(exeName, enabledExes) ||
                (IsPackagedExe(exeName) && IsEnabled(enabledExes) && string.Equals(id, AppId, StringComparison.OrdinalIgnoreCase));
        }

        public bool IsDesktopEntry(string id, string name)
        {
            return string.Equals(id, desktopId, StringComparison.OrdinalIgnoreCase) ||
                (desktopFamily != null && id.StartsWith(desktopFamily, StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(name, Name, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsPackagedExe(string exeName)
        {
            return string.Equals(PackagedExe, exeName, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsCompanionExe(string exeName)
        {
            return string.Equals(companionExe, exeName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
