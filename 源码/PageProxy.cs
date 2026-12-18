// aliangTools —— 页面：代理开机自启
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace AliangTools
{
    class PageProxy : Page
    {
        readonly StatusLine stTask = new StatusLine(), stRun = new StatusLine();
        readonly CheckBox chkAuto, chkAdmin;
        readonly TextBox txtPath = new TextBox();
        readonly NumericUpDown numDelay = new NumericUpDown();
        readonly Button btnBrowse, btnFind, btnSwitch;
        internal bool Switching { get; private set; }
        ProxyClient destination;
        readonly Card hints;
        readonly Label hintText = new Label();
        readonly ComboBox clients = new ComboBox();
        readonly Label adminNote;
        ProxyClient client;
        Settings drafts;
        int searchId;
        int refreshCount;

        public override string NavTitle { get { return "代理开机自启"; } }
        public override string NavGlyph { get { return ""; } }

        public PageProxy() : base("代理开机自启", "选择登录后启动的客户端。代理守卫也会使用这个选择。")
        {
            Card card = AddCard();
            card.Controls.Add(stTask);
            card.Controls.Add(stRun);
            stRun.Link.LinkClicked += delegate { StartClient(); };

            clients.DropDownStyle = ComboBoxStyle.DropDownList;
            clients.Width = 175;
            clients.AccessibleName = "代理客户端";
            clients.Items.AddRange(new object[] { ProxyClient.V2, ProxyClient.Clash });
            clients.SelectedIndexChanged += delegate { if (!Loading) SwitchClient(); };
            Add(UiUtil.Row(-1, new Padding(0, 0, 0, 8), UiUtil.InlineLabel("代理客户端"), clients));
            btnSwitch = UiUtil.MakeButton("一键切换", true);
            btnSwitch.Margin = new Padding(0, 0, 10, 0);
            btnSwitch.Click += delegate { SwitchNow(); };
            Add(UiUtil.Row(-1, new Padding(0, 0, 0, 8), btnSwitch, UiUtil.InlineLabel("自动退出旧代理，同步守卫和自启")));
            chkAuto = AddCheck("登录 Windows 后自动启动所选客户端", 0);
            chkAuto.CheckedChanged += delegate { UpdateEnabled(); };

            AddText("程序位置", Theme.Body, Theme.Text, 12, 4, 0);
            txtPath.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtPath.Margin = new Padding(0, 0, 8, 0);
            txtPath.TextChanged += delegate { Changed(); };
            btnBrowse = UiUtil.MakeButton("浏览…", false);
            btnBrowse.Margin = new Padding(0, 0, 8, 0);
            btnBrowse.Click += delegate { Browse(); };
            btnFind = UiUtil.MakeButton("自动查找", false);
            btnFind.Margin = new Padding(0);
            btnFind.Click += delegate { BeginSearch(true); };
            Add(UiUtil.Row(0, new Padding(0, 0, 0, 0), txtPath, btnBrowse, btnFind));
            AddNote("「保存」只更新设置。切换时网络会短暂中断，严格模式会关闭受保护软件。", 0);

            numDelay.Minimum = 0;
            numDelay.Maximum = 3600;
            numDelay.Width = 64;
            numDelay.Anchor = AnchorStyles.Left;
            numDelay.Margin = new Padding(0, 0, 6, 0);
            numDelay.ValueChanged += delegate { Changed(); };
            numDelay.KeyUp += delegate { Changed(); };
            Add(UiUtil.Row(-1, new Padding(0, 12, 0, 0),
                UiUtil.InlineLabel("登录后等"), numDelay, UiUtil.InlineLabel("秒再启动（等网络和桌面准备好）")));

            chkAdmin = AddCheck("以管理员身份启动", 0);
            chkAdmin.Margin = new Padding(0, 12, 0, 0);
            adminNote = AddNote("", 18);

            hints = Add(new Card(Theme.HintBack, Theme.HintBorder));
            hints.Margin = new Padding(0, 16, 0, 0);
            hintText.AutoSize = true;
            hintText.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            hintText.ForeColor = Theme.HintText;
            hintText.Margin = new Padding(0, 2, 0, 2);
            hints.Controls.Add(hintText);
            hints.Visible = false;

            AddFooterButton("现在打开", false, delegate { StartClient(); });
            AddSaveButton();
            LoadFromState();
        }

        void LoadFromState()
        {
            Loading = true;
            try
            {
                drafts = Settings.Load();
                client = ProxyClient.Selected(drafts);
                clients.SelectedItem = client;
                TaskInfo task = Tasks.TryGet(client.TaskName);
                chkAuto.Checked = task.Exists ? task.Enabled : drafts.GetBool(client.Key, "AutoStart", false);
                if (task.Exists)
                {
                    drafts.Set(client.Key, "DelaySeconds", task.DelaySeconds);
                    drafts.Set(client.Key, "RunAsAdmin", task.Highest);
                }
                ShowClient();
            }
            finally { Loading = false; }
            MarkClean(null);
        }

        void RememberClient()
        {
            drafts.Set(client.Key, "Path", txtPath.Text.Trim().Trim('"'));
            drafts.Set(client.Key, "DelaySeconds", (int)numDelay.Value);
            drafts.Set(client.Key, "RunAsAdmin", chkAdmin.Checked);
        }

        void ShowClient()
        {
            searchId++;
            btnFind.Enabled = true;
            btnFind.Text = "自动查找";
            txtPath.Text = client.FindQuick(drafts);
            numDelay.Value = drafts.GetInt(client.Key, "DelaySeconds", 10, 0, 3600);
            chkAdmin.Checked = drafts.GetBool(client.Key, "RunAsAdmin", false);
            UpdateDestination();
            adminNote.Text = client.IsClash ? "通常可用普通权限启动。请在 Clash Verge 中自行设置系统代理或 TUN。"
                : "v2rayN 的 TUN 模式需要管理员权限。保存时 Windows 可能会弹窗确认。";
            UpdateEnabled();
        }

        void UpdateDestination()
        {
            try { destination = ProxySwitch.Source().Client.Other; }
            catch { destination = ProxyClient.Selected(drafts).Other; }
            btnSwitch.Text = "一键切换到 " + destination.Name;
        }

        void SwitchClient()
        {
            RememberClient();
            client = (ProxyClient)clients.SelectedItem;
            Loading = true;
            try { ShowClient(); }
            finally { Loading = false; }
            Changed();
            refreshCount = 0;
            RefreshStatus();
            if (txtPath.Text.Length == 0) BeginSearch(false);
        }

        void UpdateEnabled()
        {
            numDelay.Enabled = chkAuto.Checked;
            chkAdmin.Enabled = chkAuto.Checked;
        }

        public override void PageShown()
        {
            refreshCount = 0;
            base.PageShown();
            if (btnFind.Enabled && txtPath.Text.Trim().Length == 0 && !IsDirty) BeginSearch(false);   // 第一次用：自动找一下
        }

        public override void RefreshStatus()
        {
            if (Switching) return;
            TaskInfo t = Tasks.TryGet(client.TaskName);
            TaskInfo other = Tasks.TryGet(client.Other.TaskName);
            if (t.Error != null || other.Error != null) stTask.Set(Theme.Warn, "开机自启：读不到任务状态（" + (t.Error ?? other.Error) + "）");
            else if (other.Enabled && t.Enabled) stTask.Set(Theme.Warn, "两个自启任务均开启，请选择一个客户端后保存");
            else if (other.Enabled) stTask.Set(Theme.Warn, "开机自启：当前为 " + client.Other.Name + "，保存后生效");
            else if (!t.Exists) stTask.Set(Theme.Off, "开机自启：没有开启");
            else if (!t.Enabled) stTask.Set(Theme.Warn, "开机自启：任务被禁用了，勾选后保存即可恢复");
            else if (!File.Exists(t.Exe)) stTask.Set(Theme.Bad, "开机自启：找不到程序，请重新选择位置后保存");
            else stTask.Set(Theme.Good, "开机自启：" + client.Name + "，登录后 " + t.DelaySeconds + " 秒启动（" + (t.Highest ? "管理员权限" : "普通权限") + "）");

            bool running = client.RunningPath() != null;
            stRun.Set(running ? Theme.Good : Theme.Off, client.Name + (running ? "：正在运行" : "：未运行"));
            stRun.SetLink(running ? null : "现在打开");
            if (refreshCount++ % 4 == 0) { UpdateDestination(); UpdateHints(t); }
        }

        string PortConflict()
        {
            Settings s = Settings.Load();
            s.Set("Proxy", "Client", client.Key);
            s.Set(client.Key, "Path", txtPath.Text.Trim().Trim('"'));
            GuardConfig guard = GuardConfig.From(s);
            ProxyStatus state = guard.Inspect();
            if (!state.Conflict) return null;
            if (client == destination)
            {
                ProxyStatus source = ProxySwitch.Source().Inspect();
                if (source.Up && source.Owner == state.Owner)
                    return state.PortText() + "。请用「一键切换」自动退出旧代理。";
            }
            return state.PortText() + "。请先退出占用端口的程序，再启动 " + client.Name + "。" +
                (guard.Enabled && guard.CloseWhenProxyStops ? "切换时守卫可能关闭受保护的软件，请先保存工作。" : "");
        }

        void UpdateHints(TaskInfo t)
        {
            var lines = new List<string>();
            bool ours = t.Exists && t.Enabled;
            try
            {
                string conflict = PortConflict();
                if (conflict != null) lines.Add(conflict);
            }
            catch (Exception ex) { lines.Add("无法检查端口：" + ex.Message); }
            if (client.IsClash && ProxyClient.ClashRoutingOff())
                lines.Add("Clash Verge 配置中系统代理和 TUN 均已关闭。需要走 Clash 的软件请单独设置代理，或在 Clash Verge 中开启相应模式。");
            if (App.IsDefaultConfig && StrictMode.Enabled)
                lines.Add("严格代理切换期间保留 Windows 过滤，并关闭受保护的软件。请先保存工作。");
            if (chkAuto.Checked && client.Other.BuiltinAutoRunOn())
                lines.Add(client.Other.Name + " 自带的开机启动仍然开启，请在该客户端中关闭。");
            if (client.IsClash && chkAuto.Checked && client.BuiltinAutoRunOn())
                lines.Add("请关闭 Clash Verge 自带的开机启动，避免重复启动。");
            if (!client.IsClash && ours && client.BuiltinAutoRunOn())
                lines.Add("v2rayN 自带的「开机自动启动」也开着，登录时会启动两次（后启动的会自动退出）" +
                    (t.Highest ? "；而且它是先用普通权限启动的，TUN 模式会用不了" : "") +
                    "。建议在 v2rayN 的「设置 → 参数设置 → v2rayN设置」里取消「开机自动启动」。");
            string exe = txtPath.Text.Trim().Trim('"');
            V2rayN.GuiSettings g = !client.IsClash && File.Exists(exe) ? V2rayN.ReadGuiSettings(exe) : null;
            if (g != null && g.Found)
            {
                if (g.EnableTun && !chkAdmin.Checked)
                    lines.Add("v2rayN 开着 TUN 模式，TUN 需要管理员权限，建议勾选「以管理员身份启动」。");
                if (ours && !g.AutoHideStartup)
                    lines.Add("登录后会弹出 v2rayN 的主窗口。想让它安静地待在托盘，在 v2rayN 的「设置 → 参数设置 → v2rayN设置」里勾选「启动后隐藏窗口」。");
            }
            string text = lines.Count == 0 ? "" : "• " + string.Join("\n• ", lines.ToArray());
            if (hintText.Text != text) hintText.Text = text;
            hints.Visible = lines.Count > 0;
        }

        void Browse()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "选择 " + client.ExeName;
                dialog.Filter = client.ExeName + "|" + client.ExeName;
                string current = txtPath.Text.Trim().Trim('"');
                try { if (File.Exists(current)) dialog.InitialDirectory = Path.GetDirectoryName(current); } catch { }
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK) txtPath.Text = dialog.FileName;
            }
        }

        // 在后台线程里找，找的时候界面不卡
        void BeginSearch(bool userAsked)
        {
            int request = ++searchId;
            ProxyClient target = client;
            string original = txtPath.Text;
            btnFind.Enabled = false;
            btnFind.Text = "查找中…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string found = null;
                try { found = target.RunningPath() ?? target.InstalledPath() ?? target.Search(); } catch { }
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (request != searchId) return;
                        btnFind.Enabled = true;
                        btnFind.Text = "自动查找";
                        if (txtPath.Text != original) return;
                        if (userAsked) Log.Write(Log.Startup, "自动查找 " + target.Name + (found == null ? "，未找到程序。" : "，已找到程序。"), found == null);
                        if (found != null)
                        {
                            if (!string.Equals(found, txtPath.Text.Trim(), StringComparison.OrdinalIgnoreCase)) txtPath.Text = found;
                            else if (userAsked) Ask("找到的就是现在填的这个：\n" + found, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                        else if (userAsked)
                            Ask("在常见位置没找到 " + target.ExeName + "，请点「浏览…」手动选择。", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }));
                }
                catch { }
            });
        }

        bool ValidatePath(string exe)
        {
            if (File.Exists(exe) && client.ExeName.Equals(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)) return true;
            Ask("请先选择 " + client.ExeName + " 的位置。", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        void StartClient()
        {
            string exe = txtPath.Text.Trim().Trim('"');
            if (!ValidatePath(exe)) return;
            if (client.RunningPath() != null)
            {
                Ask(client.Name + " 已经在运行了，请查看托盘图标。", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                string conflict = PortConflict();
                if (conflict != null) { Log.Error(Log.Startup, conflict); Ask(conflict, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                client.Start(exe, chkAdmin.Checked);
                Log.Write(Log.Startup, "已请求手动启动 " + client.Name);
            }
            catch (Exception ex)
            {
                string message = "打开 " + client.Name + " 失败：" + ex.Message;
                Log.Error(Log.Startup, message);
                Ask(message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            RefreshStatus();
        }

        async void SwitchNow()
        {
            if (Switching) return;
            RememberClient();
            Settings next = Settings.Load();
            ProxyClient target = destination;
            string path = target.FindQuick(drafts);
            if (target == client) path = txtPath.Text.Trim().Trim('"');
            if (!File.Exists(path) || !target.ExeName.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
            {
                Log.Error(Log.Switch, "未能切换到 " + target.Name + "，客户端路径无效。");
                Ask("请在下拉框选择 " + target.Name + "，并指定 " + target.ExeName + "。", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            next.Set("Proxy", "Client", target.Key);
            foreach (ProxyClient c in new[] { target, target.Other })
            {
                next.Set(c.Key, "Path", c == target ? path : c.FindQuick(drafts));
                next.Set(c.Key, "RunAsAdmin", drafts.GetBool(c.Key, "RunAsAdmin", false));
                next.Set(c.Key, "DelaySeconds", drafts.GetInt(c.Key, "DelaySeconds", 10, 0, 3600));
                next.Set(c.Key, "AutoStart", c == target && chkAuto.Checked);
            }
            var form = FindForm();
            Switching = true;
            searchId++;
            form.Enabled = false;
            try
            {
                await System.Threading.Tasks.Task.Run(() => ProxySwitch.Run(next, text =>
                {
                    Log.Write(Log.Switch, text);
                    BeginInvoke(new MethodInvoker(delegate { FooterNote.Text = text; }));
                }));
                LoadFromState();
                MarkClean("已切换到 " + target.Name);
            }
            catch (Exception ex)
            {
                Log.Error(Log.Switch, "切换到 " + target.Name + " 失败：" + ex.Message);
                LoadFromState();
                form.Enabled = true;
                Ask("切换没有完成。\n\n" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Switching = false;
                form.Enabled = true;
                refreshCount = 0;
                RefreshStatus();
            }
        }

        public override bool Save()
        {
            string exe = txtPath.Text.Trim().Trim('"');
            if (!chkAuto.Checked && !File.Exists(exe)) exe = "";
            if ((chkAuto.Checked || exe.Length > 0) && !ValidatePath(exe)) return false;
            Settings s = Settings.Load();
            s.Set("Proxy", "Client", client.Key);
            s.Set(client.Key, "Path", exe);
            s.Set(client.Key, "AutoStart", chkAuto.Checked);
            s.Set(client.Key, "DelaySeconds", (int)numDelay.Value);
            s.Set(client.Key, "RunAsAdmin", chkAdmin.Checked);
            s.Set(client.Other.Key, "AutoStart", false);
            // 切走前保留旧客户端路径，zl 独立测试仍需读取 v2rayN 的数据库。
            if (s.Get(client.Other.Key, "Path", "").Length == 0)
                s.Set(client.Other.Key, "Path", client.Other.FindQuick(s));

            string error;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (!Manager.ApplyProxy(s, out error))
                {
                    Ask("开机自启没有设置成功：" + error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    RefreshStatus();
                    return false;
                }
                try { s.Save(); }
                catch (Exception ex)
                {
                    bool restored = Manager.ApplyProxy(Settings.Load(), out error);
                    Log.Error(Log.Startup, "保存设置失败：" + ex.Message + (restored ? "，原任务已恢复。" : "，恢复原任务失败：" + error));
                    Ask("保存设置文件失败：" + ex.Message + (restored ? "" : "\n恢复原任务失败：" + error),
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
            finally { Cursor = Cursors.Default; }
            Manager.ReloadBackground();
            LoadFromState();
            MarkClean("已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）");
            refreshCount = 0;
            RefreshStatus();
            return true;
        }
    }
}
