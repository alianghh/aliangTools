// aliangTools —— 自动脚本页面。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AliangTools
{
    sealed class PageScripts : Page
    {
        readonly ComboBox scripts = new ComboBox();
        readonly NumericUpDown interval = new NumericUpDown();
        readonly TextBox status = new TextBox();
        readonly Label description, catalogNote;
        readonly TableLayoutPanel intervalRow;
        readonly Button start, stop, once, check, reports, reload;
        DateTime nextRefresh;
        bool busy, refreshing;
        int revision;

        public override string NavTitle { get { return "自动脚本"; } }
        public override string NavGlyph { get { return ""; } }

        public PageScripts() : base("自动脚本", "集中查看、启动和停止本机脚本。")
        {
            AddSection("脚本");
            scripts.DropDownStyle = ComboBoxStyle.DropDownList;
            scripts.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            scripts.Margin = new Padding(0, 0, 0, 8);
            Add(scripts);
            description = AddNote("", 0);
            catalogNote = AddNote("", 0);
            catalogNote.ForeColor = Theme.Warn;

            interval.Minimum = ScriptCatalog.MinimumInterval;
            interval.Maximum = ScriptCatalog.MaximumInterval;
            interval.Value = ScriptCatalog.DefaultInterval;
            interval.Width = 70;
            interval.AccessibleName = "采样间隔（秒）";
            intervalRow = UiUtil.Row(-1, new Padding(0, 4, 0, 5), new Label { Text = "采样间隔", AutoSize = true, Margin = new Padding(0, 6, 8, 0) },
                interval, new Label { Text = "秒（启动时生效）", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(8, 6, 0, 0) });
            Add(intervalRow);

            start = UiUtil.MakeButton("启动", true);
            stop = UiUtil.MakeButton("停止", false);
            once = UiUtil.MakeButton("立即检测", false);
            check = UiUtil.MakeButton("查询状态", false);
            Add(UiUtil.Row(-1, new Padding(0, 6, 0, 4), start, stop, once, check));
            start.Click += delegate { RunAction("start"); };
            stop.Click += delegate { RunAction("stop"); };
            once.Click += delegate { RunAction("once"); };
            check.Click += delegate { RunAction("status"); };

            AddSection("状态与结果");
            status.Multiline = true;
            status.ReadOnly = true;
            status.ScrollBars = ScrollBars.Vertical;
            status.WordWrap = true;
            status.Height = 160;
            status.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            status.BackColor = Theme.CardBack;
            status.ForeColor = Theme.Text;
            status.BorderStyle = BorderStyle.FixedSingle;
            status.AccessibleName = "脚本状态与结果";
            Add(status);

            AddFooterButton("脚本目录", false, delegate { OpenFolder(ScriptCatalog.Folder); });
            reload = AddFooterButton("刷新列表", false, delegate { LoadCatalog(true); RefreshStatus(); });
            reports = AddFooterButton("打开报告", false, delegate
            {
                ScriptDefinition item = Selected;
                if (item != null) OpenFolder(item.ReportFolder);
            });
            scripts.SelectedIndexChanged += delegate
            {
                UpdateActions();
                status.Text = "可查询此脚本的运行状态。";
                nextRefresh = DateTime.MinValue;
                if (Visible && IsHandleCreated) RefreshStatus();
            };
            LoadCatalog();
        }

        ScriptDefinition Selected { get { return scripts.SelectedItem as ScriptDefinition; } }

        void LoadCatalog(bool manual = false)
        {
            string selected = Selected == null ? null : Selected.Id;
            try
            {
                List<string> issues;
                List<ScriptDefinition> entries = ScriptCatalog.Read(out issues);
                scripts.BeginUpdate();
                try
                {
                    scripts.Items.Clear();
                    foreach (ScriptDefinition item in entries) scripts.Items.Add(item);
                    int previous = entries.FindIndex(item => item.Id.Equals(selected, StringComparison.OrdinalIgnoreCase));
                    scripts.SelectedIndex = entries.Count == 0 ? -1 : Math.Max(0, previous);
                    if (entries.Count == 0) status.Text = "暂无脚本。请在脚本目录添加脚本后刷新列表。";
                }
                finally { scripts.EndUpdate(); }
                catalogNote.Text = string.Join(Environment.NewLine, issues);
                catalogNote.Visible = issues.Count > 0;
                if (manual || issues.Count > 0)
                    Log.Write(Log.Script, "脚本列表：" + entries.Count + " 个可用，" + issues.Count + " 个加载失败。", issues.Count > 0);
            }
            catch (Exception ex)
            {
                status.Text = "读取脚本目录失败。 " + ex.Message;
                Log.Error(Log.Script, status.Text);
            }
            UpdateActions();
        }

        void UpdateActions()
        {
            ScriptDefinition item = Selected;
            bool available = item != null && !busy;
            description.Text = item == null ? "" : item.Description ?? "";
            intervalRow.Visible = item != null && item.BuiltIn;
            interval.Enabled = available;
            scripts.Enabled = !busy;
            reload.Enabled = !busy;
            start.Enabled = available;
            stop.Enabled = available;
            check.Enabled = available;
            once.Visible = item != null && item.RunOnce;
            once.Enabled = available;
            reports.Enabled = item != null;
            reports.Text = item != null && !item.BuiltIn ? "打开数据目录" : "打开报告";
        }

        public override void PageShown()
        {
            nextRefresh = DateTime.MinValue;
            base.PageShown();
        }

        public override void RefreshStatus()
        {
            ScriptDefinition item = Selected;
            if (item != null && item.BuiltIn && !busy && DateTime.UtcNow >= nextRefresh)
                RunAction("status", false);
        }

        bool pollFailed;

        void RecordPoll(bool failed)
        {
            if (failed == pollFailed) return;
            pollFailed = failed;
            Log.Write(Log.Script, failed ? "zl 自动查询状态失败。" : "zl 自动查询已恢复。", failed);
        }

        async void RunAction(string action, bool showProgress = true)
        {
            ScriptDefinition item = Selected;
            if (item == null || busy || (!showProgress && refreshing)) return;
            if (showProgress)
            {
                busy = true;
                revision++;
                status.Text = "正在执行，请稍候…";
                UpdateActions();
            }
            else refreshing = true;

            int current = revision;
            int seconds = (int)interval.Value;
            try
            {
                ScriptResult result = await Task.Run(() => ScriptCatalog.Run(item, action, seconds, !showProgress));
                if (!showProgress) RecordPoll(result.ExitCode != 0);
                if (!IsDisposed && Selected == item && current == revision)
                    status.Text = result.ExitCode == 0 ? result.Text : "操作失败" + Environment.NewLine + result.Text;
            }
            catch (Exception ex)
            {
                if (!showProgress) RecordPoll(true);
                if (!IsDisposed && Selected == item && current == revision)
                    status.Text = "操作失败" + Environment.NewLine + ex.Message;
            }
            finally
            {
                if (showProgress)
                {
                    busy = false;
                    if (!IsDisposed) UpdateActions();
                }
                else refreshing = false;
                if (current == revision) nextRefresh = DateTime.UtcNow.AddSeconds(showProgress ? 20 : 8);
            }
        }

        void OpenFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
            }
            catch (Exception ex) { Log.Error(Log.Script, "打开目录失败：" + ex.Message); Ask("打开文件夹失败。 " + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}

