// aliangTools —— 主窗口：左边是功能列表，右边是当前功能的页面
//
// 加新功能：写一个继承 Page 的类（参考 PageProxy.cs），然后在下面 MainForm 的构造函数里 pages.Add(new 你的页面())。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace AliangTools
{
    static class Gui
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Run(bool openMemo = false)
        {
            var memo = new MemoConfig(Settings.Load());
            if (memo.Enabled && !memo.AutoStart && !Manager.StartBackground())
                Log.Error(Log.Memo, "打开工具箱时未能启动备忘录后台。");
            bool createdNew;
            using (var mutex = new Mutex(true, App.ObjectName("Gui"), out createdNew))
            {
                if (!createdNew)
                {
                    // 已经开着一个窗口了：把它叫到前面来
                    Native.AllowSetForegroundWindow(-1);
                    EventWaitHandle show;
                    if (EventWaitHandle.TryOpenExisting(App.ObjectName(openMemo ? "ShowMemo" : "Show"), out show)) using (show) show.Set();
                    return 0;
                }
                Prepare();
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("Show")))
                using (var memoEvent = new EventWaitHandle(false, EventResetMode.AutoReset, App.ObjectName("ShowMemo")))
                using (var form = new MainForm())
                {
                    if (openMemo) form.Shown += delegate { form.ShowPage<PageMemo>(); };
                    RegisteredWaitHandle memoWait = ThreadPool.RegisterWaitForSingleObject(memoEvent, delegate
                    {
                        try { form.BeginInvoke(new MethodInvoker(delegate { form.ShowPage<PageMemo>(); form.ShowFromOutside(); })); } catch { }
                    }, null, -1, false);
                    RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate
                    {
                        try { form.BeginInvoke(new MethodInvoker(form.ShowFromOutside)); } catch { }
                    }, null, -1, false);
                    Log.Write(Log.General, "打开主窗口，版本 " + App.Version);
                    Application.Run(form);
                    Log.Write(Log.General, "主窗口已关闭");
                    wait.Unregister(null);
                    memoWait.Unregister(null);
                }
            }
            return 0;
        }

        static void Prepare()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) =>
            {
                Log.Error(Log.General, "窗口出错：" + e.Exception);
                MessageBox.Show(e.Exception.Message, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
        }

        // 开发用：把每个页面画成图片，检查排版
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Snapshot(string dir)
        {
            Prepare();
            Directory.CreateDirectory(dir);
            using (var form = new MainForm())
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.ShowInTaskbar = false;
                form.Show();
                for (int i = 0; i < form.PageCount; i++)
                {
                    form.ShowPage(i);
                    Pump(600);
                    Capture(form, Path.Combine(dir, "page" + (i + 1) + ".png"));
                    if (form.ScrollCurrentToEnd())
                    {
                        Pump(300);
                        Capture(form, Path.Combine(dir, "page" + (i + 1) + "-end.png"));
                    }
                }
                form.Close();
            }
            return 0;
        }

        static void Capture(Form form, string file)
        {
            using (var bmp = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                bmp.Save(file, ImageFormat.Png);
            }
        }

        static void Pump(int ms)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(20);
            }
        }
    }

    class MainForm : Form
    {
        readonly List<Page> pages = new List<Page>();
        readonly List<NavButton> navButtons = new List<NavButton>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        int current = -1;

        public MainForm()
        {
            SuspendLayout();
            Text = App.Name + (App.IsDefaultConfig ? "" : "（测试设置）");
            Font = Theme.Body;
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            Icon = Theme.AppIcon(0);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(940, 680);
            MinimumSize = new Size(800, 560);

            // ---- 功能页面：以后加新功能就在这里加一行 ----
            pages.Add(new PageProxy());
            pages.Add(new PageGuard());
            pages.Add(new PageMemo());
            pages.Add(new PageScripts());
            pages.Add(new PageLog());
            pages.Add(new PageAbout());

            var host = new Panel();
            host.Dock = DockStyle.Fill;
            host.BackColor = Theme.Window;
            foreach (Page p in pages)
            {
                p.Visible = false;
                host.Controls.Add(p);
            }

            var nav = new Panel();
            nav.Dock = DockStyle.Left;
            nav.Width = 216;
            nav.BackColor = Theme.NavBack;
            nav.Padding = new Padding(12, 14, 12, 10);
            nav.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, nav.Width - 1, 0, nav.Width - 1, nav.Height); };
            var list = new FlowLayoutPanel();
            list.Dock = DockStyle.Fill;
            list.FlowDirection = FlowDirection.TopDown;
            list.WrapContents = false;
            list.BackColor = Theme.NavBack;
            var brand = new BrandHeader();
            brand.Size = new Size(190, 56);
            brand.Margin = new Padding(0, 0, 0, 12);
            list.Controls.Add(brand);
            for (int i = 0; i < pages.Count; i++)
            {
                var b = new NavButton(pages[i].NavGlyph, pages[i].NavTitle);
                b.Size = new Size(190, 42);
                b.Margin = new Padding(0, 0, 0, 4);
                int index = i;
                b.Click += delegate { ShowPage(index); };
                navButtons.Add(b);
                list.Controls.Add(b);
            }
            var version = new Label();
            version.Text = "版本 " + App.Version;
            version.Dock = DockStyle.Bottom;
            version.Height = 24;
            version.ForeColor = Theme.Muted;
            version.TextAlign = ContentAlignment.MiddleLeft;
            version.Padding = new Padding(8, 0, 0, 0);
            nav.Controls.Add(list);
            nav.Controls.Add(version);

            Controls.Add(host);
            Controls.Add(nav);

            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ResumeLayout(false);
            PerformLayout();

            timer.Interval = 1500;
            timer.Tick += delegate { if (current >= 0) pages[current].RefreshStatus(); };
        }

        public int PageCount { get { return pages.Count; } }

        public void ShowPage(int index)
        {
            if (index == current || index < 0 || index >= pages.Count) return;
            if (current >= 0) pages[current].Visible = false;
            current = index;
            for (int i = 0; i < navButtons.Count; i++) navButtons[i].Selected = i == index;
            pages[index].Visible = true;
            pages[index].PageShown();
        }

        public bool ScrollCurrentToEnd()
        {
            return current >= 0 && pages[current].ScrollToEnd();
        }

        public T ShowPage<T>() where T : Page
        {
            int index = pages.FindIndex(p => p is T);
            ShowPage(index);
            return (T)pages[index];
        }

        public void ShowFromOutside()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // 屏幕小的话缩到能放下
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Math.Min(Width, area.Width), h = Math.Min(Height, area.Height);
            if (w != Width || h != Height) Size = new Size(w, h);
            if (StartPosition == FormStartPosition.CenterScreen)
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            ShowPage(0);
            timer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (pages.Exists(p => p is PageProxy && ((PageProxy)p).Switching)) { e.Cancel = true; return; }
            foreach (Page p in pages)
            {
                if (!p.IsDirty) continue;
                ShowPage(pages.IndexOf(p));
                DialogResult r = MessageBox.Show(this, "「" + p.NavTitle + "」有改动还没保存，要保存吗？", App.Name,
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel || (r == DialogResult.Yes && !p.Save()))
                {
                    e.Cancel = true;
                    return;
                }
            }
            timer.Stop();
            base.OnFormClosing(e);
        }
    }

    // 左上角的图标和程序名
    class BrandHeader : Control
    {
        Icon icon;

        public BrandHeader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw, true);
            BackColor = Theme.NavBack;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.Clear(BackColor);
            int size = (int)Math.Round(32 * s);
            if (icon == null) icon = Theme.AppIcon(size);
            int x = (int)(6 * s);
            if (icon != null) g.DrawIcon(icon, new Rectangle(x, (Height - size) / 2, size, size));
            x += size + (int)(10 * s);
            TextRenderer.DrawText(g, App.Name, Theme.Brand, new Rectangle(x, 0, Width - x, Height), Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}
