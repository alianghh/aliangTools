// aliangTools —— 页面：代理守卫
using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace AliangTools
{
    class PageGuard : Page
    {
        sealed class CloseDelayInput : NumericUpDown
        {
            protected override void UpdateEditText()
            {
                base.UpdateEditText();
                if (!UserEdit && Value == 0 && Text != "立即")
                {
                    ChangingText = true;
                    Text = "立即";
                }
            }
        }

        readonly StatusLine stGuard = new StatusLine(), stProxy = new StatusLine();
        readonly StatusLine stPort = new StatusLine(), stMismatch = new StatusLine();
        readonly NumericUpDown numPort = new NumericUpDown();
        readonly Dictionary<ProxyClient, int> portEdits = new Dictionary<ProxyClient, int>();
        readonly CheckBox chkEnable, chkClose, chkStrict;
        readonly Dictionary<GuardApp, CheckBox> appChecks = new Dictionary<GuardApp, CheckBox>();
        readonly RadioButton rbAsk, rbAuto, rbBlock, rbSilent;
        readonly CloseDelayInput numCloseDelay = new CloseDelayInput();
        readonly TextBox txtExtra = new TextBox(), txtProxies = new TextBox();
        readonly Label lblCores, strictNote;
        readonly Dictionary<ProxyClient, string> proxyEdits = new Dictionary<ProxyClient, string>();
        readonly Control closeDelayRow;
        readonly Label closeDelayUnit, closeNote;
        readonly ComboBox strictApp = new ComboBox();
        readonly Button strictLaunch;

        // 上次保存（或读取）时的状态，用来显示状态栏
        GuardConfig saved;

        public override string NavTitle { get { return "代理守卫"; } }
        public override string NavGlyph { get { return ""; } }

        public PageGuard() : base("代理守卫",
            "普通模式核对内核和本地端口。端口就绪不代表节点可联网。")
        {
            Card card = AddCard();
            card.Controls.Add(stGuard);
            card.Controls.Add(stProxy);
            card.Controls.Add(stPort);
            card.Controls.Add(stMismatch);
            stMismatch.Visible = false;
            stPort.SetLink("检测端口");
            stPort.Link.LinkClicked += delegate { TestPort(); };
            stGuard.Link.LinkClicked += delegate { StartGuard(); };

            chkEnable = AddCheck("开启守卫（登录 Windows 后自动在后台运行）", 0);

            AddSection("保护哪些软件");
            foreach (GuardApp app in GuardApp.BuiltIn)
            {
                CheckBox check = AddCheck(app.Label, 0);
                check.CheckStateChanged += delegate { Changed(); };
                appChecks.Add(app, check);
            }
            Button btnDetect = UiUtil.MakeButton("检测已选软件", false);
            btnDetect.Margin = new Padding(0);
            btnDetect.Click += delegate { DetectSelectedApps(); };
            Add(UiUtil.Row(-1, new Padding(0, 6, 0, 4), btnDetect));
            txtExtra.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtExtra.Margin = new Padding(0);
            txtExtra.TextChanged += delegate { Changed(); };
            Add(UiUtil.Row(1, new Padding(0, 6, 0, 2), UiUtil.InlineLabel("其他程序"), txtExtra));
            AddNote("填写程序的文件名，多个用逗号隔开。", 0);

            chkStrict = AddCheck("严格代理（拦截绕过专用入口的联网）", 0);
            chkStrict.CheckedChanged += delegate { Changed(); };
            strictNote = AddNote("", 0);
            strictApp.DropDownStyle = ComboBoxStyle.DropDownList;
            strictApp.Width = 140;
            strictApp.Margin = new Padding(0, 0, 8, 0);
            strictLaunch = UiUtil.MakeButton("用严格代理启动", false);
            strictLaunch.Margin = new Padding(0);
            strictLaunch.Click += delegate
            {
                try { StrictMode.Launch(strictApp.SelectedItem as string); }
                catch (Exception ex)
                {
                    Log.Error(Log.Strict, "启动 " + strictApp.Text + " 失败：" + ex.Message);
                    Ask(ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            Add(UiUtil.Row(-1, new Padding(0, 6, 0, 4), strictApp, strictLaunch));

            AddSection("代理未运行时启动所选软件");
            rbAsk = AddRadio("拦截启动，弹窗问是否打开所选客户端（推荐）", 0);
            rbAuto = AddRadio("拦截启动，自动打开所选客户端，代理就绪后重开桌面软件", 0);
            rbBlock = AddRadio("拦截启动，只弹窗提示", 0);
            rbSilent = AddRadio("拦截启动，不提示", 0);

            AddSection("代理断开时");
            chkClose = AddCheck("自动关闭正在运行的受保护软件", 0);
            numCloseDelay.Minimum = 0;
            numCloseDelay.Maximum = 600;
            numCloseDelay.Width = 60;
            numCloseDelay.AccessibleName = "代理断开后的关闭延时";
            numCloseDelay.Anchor = AnchorStyles.Left;
            numCloseDelay.Margin = new Padding(0, 0, 6, 0);
            numCloseDelay.KeyUp += delegate { Changed(); };
            closeDelayUnit = UiUtil.InlineLabel("秒");
            closeDelayRow = Add(UiUtil.Row(-1, new Padding(18, 2, 0, 2),
                UiUtil.InlineLabel("客户端仍在运行时的关闭延时"), numCloseDelay, closeDelayUnit));
            closeNote = AddNote("", 18);
            chkClose.CheckedChanged += delegate { UpdateCloseOptions(); };
            numCloseDelay.ValueChanged += delegate { UpdateCloseOptions(); Changed(); };

            AddSection("高级");
            numPort.Maximum = 65535;
            numPort.Width = 84;
            numPort.AccessibleName = "守卫检测端口";
            numPort.ValueChanged += delegate
            {
                if (!Loading) portEdits[saved.Client] = (int)numPort.Value;
                Changed();
            };
            numPort.KeyUp += delegate { Changed(); };
            Add(UiUtil.Row(-1, new Padding(0, 2, 0, 4), UiUtil.InlineLabel("检测端口"), numPort,
                UiUtil.InlineLabel("0 表示自动读取客户端设置")));
            AddNote("只改变守卫检测的端口，不修改代理软件的端口。保存后生效。", 0);
            AddText("允许监听该端口的代理内核", Theme.Body, Theme.Text, 6, 4, 0);
            txtProxies.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtProxies.Margin = new Padding(0, 0, 8, 0);
            txtProxies.TextChanged += delegate
            {
                if (!Loading) proxyEdits[saved.Client] = txtProxies.Text;
                Changed();
            };
            Button btnDefault = UiUtil.MakeButton("恢复默认", false);
            btnDefault.Margin = new Padding(0);
            btnDefault.Click += delegate { txtProxies.Text = Native.Join(Native.ToSet(saved.Client.DefaultProxies)); };
            Add(UiUtil.Row(0, new Padding(0), txtProxies, btnDefault));
            lblCores = AddNote("", 0);

            AddFooterButton("查看运行记录", false, delegate
            {
                var main = FindForm() as MainForm;
                if (main != null)
                    main.ShowPage<PageLog>().SelectFilter(App.IsDefaultConfig && StrictMode.Enabled ? Log.Strict : Log.Guard);
            });
            AddSaveButton();
            LoadFromSettings();
        }

        void LoadFromSettings()
        {
            Loading = true;
            try
            {
                Settings s = Settings.Load();
                saved = GuardConfig.From(s);
                chkEnable.Checked = saved.Enabled;
                chkStrict.Checked = App.IsDefaultConfig && StrictMode.Enabled;
                rbAsk.Checked = saved.Mode == "ask";
                rbAuto.Checked = saved.Mode == "auto";
                rbBlock.Checked = saved.Mode == "block";
                rbSilent.Checked = saved.Mode == "silent";
                chkClose.Checked = saved.CloseWhenProxyStops;
                numCloseDelay.Value = saved.CloseDelaySeconds;
                var targets = new HashSet<string>(saved.ConfiguredTargets, StringComparer.OrdinalIgnoreCase);
                foreach (GuardApp app in GuardApp.BuiltIn)
                {
                    int count = Array.FindAll(app.Exes, targets.Remove).Length;
                    appChecks[app].CheckState = count == 0 ? CheckState.Unchecked :
                        count == app.Exes.Length ? CheckState.Checked : CheckState.Indeterminate;
                }
                txtExtra.Text = Native.Join(targets);
                strictApp.Items.Clear();
                foreach (GuardApp app in GuardApp.BuiltIn)
                    if (app.IsEnabled(saved.ConfiguredTargets)) strictApp.Items.Add(app.Name);
                if (strictApp.Items.Count > 0) strictApp.SelectedIndex = 0;
                strictApp.Enabled = strictLaunch.Enabled = false;
                proxyEdits.Clear();
                portEdits.Clear();
                ShowClient(s);
            }
            finally { Loading = false; }
            UpdateCloseOptions();
            MarkClean(null);
        }

        void ShowClient(Settings s)
        {
            int port;
            numPort.Value = portEdits.TryGetValue(saved.Client, out port) ? port : saved.Port.Manual;
            string draft;
            txtProxies.Text = proxyEdits.TryGetValue(saved.Client, out draft) ? draft :
                Native.Join(Native.ToSet(s.Get(GuardConfig.Section, saved.Client.ProxiesKey, saved.Client.DefaultProxies)));
            lblCores.Text = saved.Client.IsClash ? "支持普通模式和服务模式。仅打开界面或只运行常驻服务，均不算内核已启动。"
                : saved.Cores.Count > 0 ? "另计入 v2rayN 的内核：" + string.Join("、", saved.Cores.ToArray()) : "";
            lblCores.Visible = lblCores.Text.Length > 0;
            strictNote.Text = (saved.Client.IsClash ? "Clash 使用全局或 MATCH 分组的单跳 VLESS 节点，直连时停止专用入口。" : "v2rayN 使用单跳 Xray VLESS 节点。") +
                "启用时会关闭受保护软件，请保存工作后使用下方按钮重开。";
        }

        public override void PageShown()
        {
            // 在自启页切换客户端后立即更新状态，保留守卫页未保存的编辑。
            Settings s = Settings.Load();
            Loading = true;
            try { saved = GuardConfig.From(s); ShowClient(s); }
            finally { Loading = false; }
            base.PageShown();
        }

        void UpdateCloseOptions()
        {
            closeDelayRow.Enabled = chkClose.Checked;
            closeNote.Enabled = chkClose.Checked;
            bool immediate = numCloseDelay.Value == 0;
            closeDelayUnit.Visible = !immediate;
            closeNote.Text = immediate
                ? "检测到代理断开后会立即关闭受保护的软件，正在进行的对话和命令会中断。"
                : "延时内端口恢复就继续运行。客户端退出且代理不可用时，约 1 秒后关闭受保护的软件。";
        }

        string SelectedMode()
        {
            if (rbAuto.Checked) return "auto";
            if (rbBlock.Checked) return "block";
            if (rbSilent.Checked) return "silent";
            return "ask";
        }

        public override void RefreshStatus()
        {
            bool running = Manager.BackgroundRunning();
            if (saved.Enabled && running) { stGuard.Set(Theme.Good, "守卫：正在后台运行"); stGuard.SetLink(null); }
            else if (saved.Enabled) { stGuard.Set(Theme.Warn, "守卫：已开启，但后台没有在运行"); stGuard.SetLink("现在启动"); }
            else { stGuard.Set(Theme.Off, "守卫：没有开启"); stGuard.SetLink(null); }

            bool strict = App.IsDefaultConfig && StrictMode.Enabled;
            bool strictReady = false;
            try { strictReady = strict && StrictMode.Ready; }
            catch { }
            strictApp.Enabled = strictLaunch.Enabled = strictReady && !ProxySwitch.Active && strictApp.Items.Count > 0;
            stPort.Visible = !strict;
            if (strict) stMismatch.Visible = false;
            if (strict)
            {
                stProxy.Set(strictReady ? Theme.Good : Theme.Warn, strictReady
                    ? "严格代理：" + saved.Client.Name + " 专用入口已就绪（" + StrictProxy.Port + "）"
                    : "严格代理：入口尚未就绪，查看运行记录");
                return;
            }

            try
            {
                ProxyStatus status = saved.Inspect();
                bool blocking = !status.Up && saved.Enabled && running;
                stProxy.Set(status.Pids.Count > 0 ? Theme.Good : blocking ? Theme.Warn : Theme.Off,
                    saved.Client.Name + "：" + status.CoreText());
                stPort.Set(status.Up ? Theme.Good : Theme.Warn,
                    status.PortText() + (blocking ? "，将拦截启动" : ""));
                string mismatch = ProxyPort.Mismatches(status.Port);
                if (mismatch.Length > 0) stMismatch.Set(Theme.Warn, mismatch);
                stMismatch.Visible = mismatch.Length > 0;
            }
            catch (Exception ex)
            {
                stMismatch.Visible = false;
                stProxy.Set(Theme.Warn, saved.Client.Name + "：检测失败");
                stPort.Set(Theme.Warn, ex.Message);
            }
        }

        void TestPort()
        {
            string message;
            bool success = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                ProxyStatus state = saved.Inspect();
                message = saved.Client.Name + "（已保存的设置）\n" + state.Summary();
                if (state.Up)
                    message += "\n\n" + ProxyPort.Handshake(state.Port, state.Owner, out success) + "\n仅测试本机入口，不访问外网。";
                else if (state.Conflict)
                    message += "\n\n请先退出占用端口的程序，再启动所选客户端。";
                string mismatch = ProxyPort.Mismatches(state.Port);
                if (mismatch.Length > 0) success = false;
                if (state.Port > 0) message += "\n\n" + (mismatch.Length == 0 ? "未发现本机代理端口不一致。" : mismatch)
                    + "\n对照范围为 Windows 系统代理和工具箱进程的 HTTP_PROXY、HTTPS_PROXY。";
            }
            catch (Exception ex) { success = false; message = "端口检测失败：" + ex.Message; }
            finally { Cursor = Cursors.Default; }
            RefreshStatus();
            Log.Write(Log.Guard, "检测端口：" + message, !success);
            Ask(message, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void StartGuard()
        {
            string error;
            Cursor = Cursors.WaitCursor;
            bool ok;
            try { ok = Manager.ApplyBackground(Settings.Load(), out error); }
            finally { Cursor = Cursors.Default; }
            Log.Write(Log.Guard, ok ? "已请求启动守卫。" : "守卫启动失败：" + error, !ok);
            if (!ok) Ask("没能启动守卫：" + error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            RefreshStatus();
        }

        HashSet<string> SelectedTargets(bool includeExtra = true)
        {
            var targets = Native.ToSet(includeExtra ? txtExtra.Text : "");
            foreach (GuardApp app in GuardApp.BuiltIn)
            {
                CheckState state = appChecks[app].CheckState;
                if (state == CheckState.Checked) targets.UnionWith(app.Exes);
                // 旧设置只选了软件的部分组件时，保留原来的选项。
                else if (state == CheckState.Indeterminate)
                    targets.UnionWith(Array.FindAll(app.Exes, saved.ConfiguredTargets.Contains));
            }
            return targets;
        }

        HashSet<string> SelectedProxies()
        {
            HashSet<string> proxies = Native.ToSet(txtProxies.Text);
            return proxies.Count > 0 ? proxies : Native.ToSet(saved.Client.DefaultProxies);
        }

        void DetectSelectedApps()
        {
            HashSet<string> targets = SelectedTargets(includeExtra: false);
            if (targets.Count == 0)
            {
                Ask("请先勾选要检测的软件。", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string report;
            bool allRecognized = false;
            UseWaitCursor = true;
            try
            {
                Settings current = Settings.Load();
                current.Set(GuardConfig.Section, "Targets", Native.Join(targets));
                current.Set(GuardConfig.Section, saved.Client.ProxiesKey, Native.Join(SelectedProxies()));
                report = GuardRecognition.Check(GuardConfig.From(current), out allRecognized);
            }
            catch (Exception ex)
            {
                allRecognized = false;
                report = "检测未完成。\n\n" + ex.Message;
            }
            finally { UseWaitCursor = false; }
            Log.Write(Log.Guard, "检测已选软件：" + report, !allRecognized);
            Ask(report, MessageBoxButtons.OK, allRecognized ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        public override bool Save()
        {
            HashSet<string> targets = SelectedTargets();
            if (chkEnable.Checked && targets.Count == 0)
            {
                Ask("至少要选一个要拦截的程序。", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            if (chkStrict.Checked && !chkEnable.Checked)
            {
                Ask("请先开启守卫，再启用严格代理。", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            Settings s = Settings.Load();
            s.Set(GuardConfig.Section, "Enabled", chkEnable.Checked);
            s.Set(GuardConfig.Section, "Mode", SelectedMode());
            s.Set(GuardConfig.Section, "CloseWhenProxyStops", chkClose.Checked);
            s.Set(GuardConfig.Section, "CloseDelaySeconds", (int)numCloseDelay.Value);
            s.Set(GuardConfig.Section, "Targets", Native.Join(targets));
            foreach (var edit in portEdits) s.Set(edit.Key.Key, "GuardPort", edit.Value);
            foreach (var edit in proxyEdits)
            {
                var list = Native.ToSet(edit.Value);
                s.Set(GuardConfig.Section, edit.Key.ProxiesKey, list.Count == 0 ? edit.Key.DefaultProxies : Native.Join(list));
            }
            ProxyClient client = ProxyClient.Selected(s);
            if (s.Get(client.Key, "Path", "").Length == 0)
                s.Set(client.Key, "Path", client.FindQuick(s));
            string error;
            if (chkStrict.Checked || (App.IsDefaultConfig && StrictMode.Enabled))
            {
                if (!StrictMode.Configure(chkStrict.Checked, targets, s, out error))
                {
                    Log.Error(Log.Strict, "设置未能应用：" + error);
                    Ask("严格代理设置未能应用。\n\n" + error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                Log.Write(Log.Strict, chkStrict.Checked ? "已应用严格代理设置：" + client.Name : "已关闭严格代理。");
            }
            try { s.Save(); }
            catch (Exception ex)
            {
                Log.Error(Log.Guard, "保存设置失败：" + ex.Message);
                Ask("保存设置文件失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            bool ok;
            Cursor = Cursors.WaitCursor;
            try { ok = Manager.ApplyBackground(s, out error); }
            finally { Cursor = Cursors.Default; }
            LoadFromSettings();
            Log.Write(Log.Guard, "已保存守卫设置：" + (saved.Enabled ? "开启" : "关闭") +
                (ok ? "" : "，后台应用失败：" + error), !ok);
            if (!ok)
            {
                Ask("设置已保存，但后台没有设置好：" + error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                MarkClean("已保存，但后台有问题");
            }
            else MarkClean("已保存（" + DateTime.Now.ToString("HH:mm:ss") + "）");
            RefreshStatus();
            return ok;
        }
    }
}
