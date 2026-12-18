// aliangTools —— 页面：运行记录、关于
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AliangTools
{
    class PageLog : Page
    {
        readonly TextBox box = new TextBox();
        readonly Button copy;
        readonly FlowLayoutPanel tabs;
        string filter = Log.All;
        string lastStamp;
        int matchCount;

        public override string NavTitle { get { return "运行记录"; } }
        public override string NavGlyph { get { return ""; } }

        public PageLog() : base("运行记录", "选择一个分类查看最近的记录。「异常」汇总所有功能的异常。")
        {
            tabs = Add(new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 6),
                AccessibleName = "记录分类"
            });
            foreach (string name in Log.Filters)
            {
                var tab = new RadioButton
                {
                    Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat,
                    Text = name, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand,
                    Width = 22 + 12 * name.Length, Height = 30, Margin = new Padding(0, 0, 5, 4),
                    BackColor = Theme.NavBack, ForeColor = name == Log.Errors ? Theme.Bad : Theme.Text
                };
                tab.FlatAppearance.BorderSize = 0;
                tab.FlatAppearance.CheckedBackColor = Theme.NavSelected;
                tab.FlatAppearance.MouseOverBackColor = Theme.NavHover;
                tab.CheckedChanged += delegate
                {
                    tab.ForeColor = tab.Checked ? Theme.Accent : name == Log.Errors ? Theme.Bad : Theme.Text;
                    tab.Font = tab.Checked ? Theme.Bold : Theme.Body;
                    if (!tab.Checked || filter == name) return;
                    filter = name;
                    lastStamp = null;
                    RefreshStatus();
                };
                tabs.Controls.Add(tab);
                tab.Checked = name == Log.All;
            }
            box.AccessibleName = "运行记录内容";
            box.ForeColor = Theme.Text;
            box.Multiline = true;
            box.ReadOnly = true;
            box.ScrollBars = ScrollBars.Vertical;
            box.WordWrap = true;
            box.Dock = DockStyle.Fill;
            box.BackColor = Theme.CardBack;
            box.BorderStyle = BorderStyle.FixedSingle;
            Scroller.AutoScroll = false;
            Scroller.Controls.Add(box);
            box.BringToFront();   // 先排上面的标题，剩下的空间都给记录

            copy = AddFooterButton("复制当前记录", false, delegate
            {
                try { Clipboard.SetText(box.Text); FooterNote.Text = "已复制 " + Math.Min(Log.PageSize, matchCount) + " 条"; }
                catch (Exception ex) { Ask("复制失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            });
            AddFooterButton("打开主日志", false, delegate { OpenFile(); });
            AddFooterButton("清空全部", false, delegate { ClearLog(); });
        }

        public void SelectFilter(string name)
        {
            foreach (RadioButton tab in tabs.Controls)
                if (tab.Text == name) { tab.Checked = true; return; }
        }

        public override void PageShown()
        {
            lastStamp = null;
            base.PageShown();
        }

        public override void RefreshStatus()
        {
            try
            {
                string stamp = Log.Stamp();
                if (stamp == lastStamp) return;
                string text = Log.ReadTail(filter, Log.PageSize, out matchCount);
                copy.Enabled = matchCount > 0;
                FooterNote.Text = matchCount > Log.PageSize ? "最近 " + Log.PageSize + " / " + matchCount
                    : "共 " + matchCount + " 条";
                if (matchCount == 0) text = filter == Log.All ? "暂无运行记录" : "暂无「" + filter + "」记录";
                // 其他分类的追加不打断当前阅读或选择。
                if (lastStamp == null || box.Text != text)
                {
                    box.Text = text;
                    box.Select(box.TextLength, 0);
                    box.ScrollToCaret();
                }
                lastStamp = stamp;
            }
            catch (Exception ex)
            {
                lastStamp = null;
                copy.Enabled = false;
                FooterNote.Text = "读取失败，将自动重试";
                box.Text = ex.Message;
            }
        }

        void OpenFile()
        {
            if (!File.Exists(App.LogPath))
            {
                Ask("还没有记录。", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try { using (Process.Start(new ProcessStartInfo("notepad.exe", "\"" + App.LogPath + "\"") { UseShellExecute = true })) { } }
            catch (Exception ex) { Ask("打开失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ClearLog()
        {
            string message = "确定清空所有分类的运行记录和上一份归档吗？此操作无法撤销。";
            if (Log.HasFilterLog) message += "\n管理员目录中的严格代理历史记录将从查询结果中隐藏，原文件保留。";
            if (Ask(message, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try { Log.Clear(); }
            catch (Exception ex) { Ask("清空失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            lastStamp = null;
            RefreshStatus();
        }
    }

    class PageAbout : Page
    {
        public override string NavTitle { get { return "关于"; } }
        public override string NavGlyph { get { return ""; } }

        public PageAbout() : base("关于", App.Name + " " + App.Version + " —— 把常用的小功能放在一起，以后还可以继续往里加。")
        {
            Card card = AddCard();
            var table = new TableLayoutPanel();
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 3;
            table.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            table.Margin = new Padding(0);
            table.BackColor = Color.Transparent;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            string src = Path.Combine(App.Dir, "源码");
            AddInfo(table, "程序位置", App.Dir, "打开文件夹", delegate { Open("explorer.exe", "\"" + App.Dir + "\""); });
            AddInfo(table, "设置文件", App.ConfigPath, "用记事本打开", delegate
            {
                if (File.Exists(App.ConfigPath)) Open("notepad.exe", "\"" + App.ConfigPath + "\"");
                else Ask("还没有保存过设置。", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            AddInfo(table, "源码", src, "打开文件夹", delegate { Open("explorer.exe", "\"" + src + "\""); });
            AddInfo(table, "开机任务", App.V2rayNTaskName + "、" + App.ClashTaskName + "、" + App.BackgroundTaskName, "任务计划程序", delegate { Open("taskschd.msc", ""); });
            card.Controls.Add(table);

            AddSection("以后加新功能");
            AddText("源码都在「源码」文件夹里，每个功能是一个页面（Page 开头的 .cs 文件）。加好以后双击「源码\\编译.bat」，" +
                "会重新生成 aliangTools.exe（编译前先关掉这个窗口）。详细说明见「源码\\说明.md」。", Theme.Body, Theme.Text, 0, 6, 0);

            AddSection("不想用了");
            AddText("停止正在运行的脚本，关闭「代理开机自启」「代理守卫」和「备忘录」并保存，" +
                "然后关掉这个窗口，删除整个「" + Path.GetFileName(App.Dir) + "」文件夹即可。", Theme.Body, Theme.Text, 0, 6, 0);
        }

        static void AddInfo(TableLayoutPanel table, string name, string value, string action, LinkLabelLinkClickedEventHandler click)
        {
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var l1 = new Label();
            l1.Text = name;
            l1.AutoSize = true;
            l1.ForeColor = Theme.Muted;
            l1.Anchor = AnchorStyles.Left;
            l1.Margin = new Padding(0, 5, 16, 5);
            var l2 = new Label();
            l2.Text = value;
            l2.AutoSize = true;
            l2.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            l2.Margin = new Padding(0, 5, 12, 5);
            var link = new LinkLabel();
            link.Text = action;
            link.AutoSize = true;
            link.Anchor = AnchorStyles.Right;
            link.Margin = new Padding(0, 5, 0, 5);
            link.LinkColor = Theme.Accent;
            link.ActiveLinkColor = Theme.AccentDown;
            link.LinkBehavior = LinkBehavior.HoverUnderline;
            link.LinkClicked += click;
            table.Controls.Add(l1, 0, row);
            table.Controls.Add(l2, 1, row);
            table.Controls.Add(link, 2, row);
        }

        void Open(string file, string args)
        {
            try { using (Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true })) { } }
            catch (Exception ex)
            {
                Log.Error(Log.General, "从关于页打开 " + file + " 失败：" + ex.Message);
                Ask("打开失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
