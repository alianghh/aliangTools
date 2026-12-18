// aliangTools —— 界面用的颜色、字体和几个小控件；每个功能页面都继承 Page
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace AliangTools
{
    static class Theme
    {
        public static readonly Color Window = Color.White;
        public static readonly Color NavBack = Color.FromArgb(243, 244, 246);
        public static readonly Color NavHover = Color.FromArgb(229, 231, 235);
        public static readonly Color NavSelected = Color.FromArgb(219, 234, 254);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentDown = Color.FromArgb(30, 64, 175);
        public static readonly Color Disabled = Color.FromArgb(229, 231, 235);
        public static readonly Color Text = Color.FromArgb(31, 41, 55);
        public static readonly Color Muted = Color.FromArgb(107, 114, 128);
        public static readonly Color Border = Color.FromArgb(229, 231, 235);
        public static readonly Color CardBack = Color.FromArgb(248, 250, 252);
        public static readonly Color Good = Color.FromArgb(22, 163, 74);
        public static readonly Color Warn = Color.FromArgb(217, 119, 6);
        public static readonly Color Bad = Color.FromArgb(220, 38, 38);
        public static readonly Color Off = Color.FromArgb(156, 163, 175);
        public static readonly Color HintBack = Color.FromArgb(255, 247, 237);
        public static readonly Color HintBorder = Color.FromArgb(254, 215, 170);
        public static readonly Color HintText = Color.FromArgb(154, 52, 18);

        const string UiFont = "Microsoft YaHei UI";
        public static readonly Font Body = new Font(UiFont, 9F);
        public static readonly Font Bold = new Font(UiFont, 9F, FontStyle.Bold);
        public static readonly Font Small = new Font(UiFont, 8.5F);
        public static readonly Font Section = new Font(UiFont, 10.5F, FontStyle.Bold);
        public static readonly Font Title = new Font(UiFont, 16F, FontStyle.Bold);
        public static readonly Font Nav = new Font(UiFont, 10F);
        public static readonly Font NavBold = new Font(UiFont, 10F, FontStyle.Bold);
        public static readonly Font Brand = new Font(UiFont, 12F, FontStyle.Bold);
        public static readonly Font Icons = IconFont(12F);

        static Font IconFont(float size)
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                var f = new Font(name, size);
                if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return f;
                f.Dispose();
            }
            return new Font(UiFont, size);
        }

        // 程序图标（编译时作为资源嵌进 exe）
        public static Icon AppIcon(int size)
        {
            try
            {
                using (Stream s = typeof(Theme).Assembly.GetManifestResourceStream("App.ico"))
                    return s == null ? null : (size > 0 ? new Icon(s, size, size) : new Icon(s));
            }
            catch { return null; }
        }
    }

    static class UiUtil
    {
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Button MakeButton(string text, bool primary)
        {
            var b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowOnly;
            b.MinimumSize = new Size(88, 32);
            b.Padding = new Padding(10, 0, 10, 0);
            b.Cursor = Cursors.Hand;
            if (primary)
            {
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.AccentHover;
                b.FlatAppearance.MouseDownBackColor = Theme.AccentDown;
                b.BackColor = Theme.Accent;
                b.ForeColor = Color.White;
                b.EnabledChanged += delegate { b.BackColor = b.Enabled ? Theme.Accent : Theme.Disabled; };
            }
            else b.UseVisualStyleBackColor = true;
            return b;
        }

        public static Label InlineLabel(string text)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            l.Margin = new Padding(0, 0, 6, 0);
            return l;
        }

        // 一行横排几个控件；stretch 是占满剩余宽度的那一列（-1 表示都不占，靠左排）
        public static TableLayoutPanel Row(int stretch, Padding margin, params Control[] controls)
        {
            var row = new TableLayoutPanel();
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.ColumnCount = controls.Length + (stretch < 0 ? 1 : 0);
            row.RowCount = 1;
            row.Margin = margin;
            row.Padding = new Padding(0);
            row.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            for (int i = 0; i < controls.Length; i++)
                row.ColumnStyles.Add(i == stretch ? new ColumnStyle(SizeType.Percent, 100F) : new ColumnStyle(SizeType.AutoSize));
            if (stretch < 0) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < controls.Length; i++) row.Controls.Add(controls[i], i, 0);
            return row;
        }
    }

    // 左侧导航按钮
    class NavButton : Control
    {
        readonly string glyph;
        bool selected, hover;

        public NavButton(string glyph, string text)
        {
            this.glyph = glyph;
            Text = text;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.NavBack;
        }

        public bool Selected
        {
            get { return selected; }
            set { selected = value; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        public void PerformClick() { OnClick(EventArgs.Empty); }

        // 让读屏软件和自动化工具也能认出、点到它
        protected override AccessibleObject CreateAccessibilityInstance() { return new NavAccessible(this); }

        class NavAccessible : ControlAccessibleObject
        {
            readonly NavButton owner;
            public NavAccessible(NavButton owner) : base(owner) { this.owner = owner; }
            public override string Name { get { return owner.Text; } }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override string DefaultAction { get { return "打开"; } }
            public override AccessibleStates State
            {
                get { return base.State | AccessibleStates.Focusable | (owner.Selected ? AccessibleStates.Selected : AccessibleStates.None); }
            }
            public override void DoDefaultAction() { owner.PerformClick(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = g.DpiX / 96f;
            g.Clear(Theme.NavBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (selected || hover)
                using (GraphicsPath path = UiUtil.RoundRect(new RectangleF(0, 0, Width - 1, Height - 1), 6 * s))
                using (var brush = new SolidBrush(selected ? Theme.NavSelected : Theme.NavHover))
                    g.FillPath(brush, path);
            if (selected)
                using (GraphicsPath bar = UiUtil.RoundRect(new RectangleF(0, Height * 0.28f, 3.5f * s, Height * 0.44f), 1.75f * s))
                using (var brush = new SolidBrush(Theme.Accent))
                    g.FillPath(brush, bar);
            Color fore = selected ? Theme.Accent : Theme.Text;
            TextRenderer.DrawText(g, glyph, Theme.Icons, new Rectangle((int)(12 * s), 0, (int)(24 * s), Height), fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Text, selected ? Theme.NavBold : Theme.Nav, new Rectangle((int)(44 * s), 0, Width - (int)(48 * s), Height), fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    // 状态前面的小圆点
    class Dot : Control
    {
        Color color = Theme.Off;

        public Dot()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(10, 10);
            Margin = new Padding(0, 0, 8, 0);
            Anchor = AnchorStyles.Left;
        }

        public Color DotColor
        {
            get { return color; }
            set { if (color != value) { color = value; Invalidate(); } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(color)) e.Graphics.FillEllipse(brush, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        }
    }

    // 一行状态：圆点 + 文字 + 可选的链接
    class StatusLine : TableLayoutPanel
    {
        readonly Dot dot = new Dot();
        readonly Label label = new Label();
        public readonly LinkLabel Link = new LinkLabel();

        public StatusLine()
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ColumnCount = 3;
            RowCount = 1;
            Margin = new Padding(0, 3, 0, 3);
            Anchor = AnchorStyles.Left;
            BackColor = Color.Transparent;
            for (int i = 0; i < 3; i++) ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0);
            Link.AutoSize = true;
            Link.Anchor = AnchorStyles.Left;
            Link.Margin = new Padding(10, 0, 0, 0);
            Link.Visible = false;
            Link.LinkColor = Theme.Accent;
            Link.ActiveLinkColor = Theme.AccentDown;
            Link.LinkBehavior = LinkBehavior.HoverUnderline;
            Controls.Add(dot, 0, 0);
            Controls.Add(label, 1, 0);
            Controls.Add(Link, 2, 0);
        }

        public void Set(Color color, string text)
        {
            dot.DotColor = color;
            if (label.Text != text) label.Text = text;
        }

        public void SetLink(string text)
        {
            if (text == null) { Link.Visible = false; return; }
            if (Link.Text != text) Link.Text = text;
            Link.Visible = true;
        }
    }

    // 圆角卡片（状态区、提示区）
    class Card : TableLayoutPanel
    {
        readonly Color border;

        public Card(Color back, Color border)
        {
            this.border = border;
            BackColor = back;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ColumnCount = 1;
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Padding = new Padding(16, 10, 16, 10);
            Margin = new Padding(0, 2, 0, 12);
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Window);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = UiUtil.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8 * g.DpiX / 96f))
            using (var brush = new SolidBrush(BackColor))
            using (var pen = new Pen(border))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }
    }

    // 功能页面的基类：上面是可以滚动的内容（一行一行往下排），下面是按钮栏
    abstract class Page : UserControl
    {
        protected readonly Panel Scroller;
        protected readonly TableLayoutPanel Stack;
        protected readonly FlowLayoutPanel FooterButtons;
        protected readonly Label FooterNote;
        protected Button SaveButton;
        protected bool Loading;
        bool dirty;
        string savedNote = "";

        public abstract string NavTitle { get; }
        public abstract string NavGlyph { get; }
        public bool IsDirty { get { return dirty; } }

        protected Page(string title, string subtitle)
        {
            BackColor = Theme.Window;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Dock = DockStyle.Fill;

            Scroller = new Panel();
            Scroller.Dock = DockStyle.Fill;
            Scroller.AutoScroll = true;
            Scroller.Padding = new Padding(32, 22, 32, 16);
            Stack = new TableLayoutPanel();
            Stack.Dock = DockStyle.Top;
            Stack.AutoSize = true;
            Stack.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Stack.ColumnCount = 1;
            Stack.GrowStyle = TableLayoutPanelGrowStyle.AddRows;
            Stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            Scroller.Controls.Add(Stack);

            var footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = 60;
            footer.Padding = new Padding(32, 13, 32, 13);
            footer.Paint += (s, e) => { using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
            FooterButtons = new FlowLayoutPanel();
            FooterButtons.Dock = DockStyle.Right;
            FooterButtons.AutoSize = true;
            FooterButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            FooterButtons.WrapContents = false;
            FooterButtons.Padding = new Padding(0);
            FooterButtons.Margin = new Padding(0);
            FooterNote = new Label();
            FooterNote.Dock = DockStyle.Fill;
            FooterNote.TextAlign = ContentAlignment.MiddleLeft;
            FooterNote.ForeColor = Theme.Muted;
            FooterNote.AutoEllipsis = true;
            footer.Controls.Add(FooterNote);
            footer.Controls.Add(FooterButtons);

            Controls.Add(Scroller);
            Controls.Add(footer);

            AddText(title, Theme.Title, Theme.Text, 0, 2, 0);
            AddText(subtitle, Theme.Body, Theme.Muted, 0, 14, 0);
        }

        // ---- 往内容区加一行 ----

        protected T Add<T>(T control) where T : Control
        {
            Stack.Controls.Add(control);
            return control;
        }

        protected Label AddText(string text, Font font, Color color, int top, int bottom, int indent)
        {
            var l = new Label();
            l.Text = text;
            l.Font = font;
            l.ForeColor = color;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left | AnchorStyles.Right;   // 在表格里会按宽度自动换行
            l.Margin = new Padding(indent, top, 0, bottom);
            return Add(l);
        }

        protected Label AddSection(string text) { return AddText(text, Theme.Section, Theme.Text, 16, 6, 0); }
        protected Label AddNote(string text, int indent) { return AddText(text, Theme.Small, Theme.Muted, 0, 6, indent); }

        protected CheckBox AddCheck(string text, int indent)
        {
            var c = new CheckBox();
            c.Text = text;
            c.AutoSize = true;
            c.Anchor = AnchorStyles.Left;
            c.Margin = new Padding(indent, 4, 0, 4);
            c.CheckedChanged += delegate { Changed(); };
            return Add(c);
        }

        protected RadioButton AddRadio(string text, int indent)
        {
            var r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            r.Anchor = AnchorStyles.Left;
            r.Margin = new Padding(indent, 3, 0, 3);
            r.CheckedChanged += delegate { if (r.Checked) Changed(); };
            return Add(r);
        }

        protected Card AddCard()
        {
            return Add(new Card(Theme.CardBack, Theme.Border));
        }

        // ---- 按钮栏 ----

        protected Button AddFooterButton(string text, bool primary, EventHandler click)
        {
            Button b = UiUtil.MakeButton(text, primary);
            b.Click += click;
            b.Margin = new Padding(10, 0, 0, 0);
            FooterButtons.Controls.Add(b);
            return b;
        }

        protected void AddSaveButton()
        {
            SaveButton = AddFooterButton("保存", true, delegate { Save(); });
            SaveButton.Enabled = false;
        }

        // ---- 改动和保存 ----

        protected void Changed()
        {
            if (Loading || dirty) return;
            dirty = true;
            UpdateFooter();
        }

        protected void MarkClean(string note)
        {
            dirty = false;
            if (note != null) savedNote = note;
            UpdateFooter();
        }

        void UpdateFooter()
        {
            if (SaveButton != null) SaveButton.Enabled = dirty;
            FooterNote.ForeColor = dirty ? Theme.Warn : Theme.Muted;
            FooterNote.Text = dirty ? "有改动还没保存" : savedNote;
        }

        protected DialogResult Ask(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return MessageBox.Show(FindForm(), text, App.Name, buttons, icon);
        }

        public virtual bool Save() { return true; }

        // 定时刷新状态（只刷新当前显示的页面）
        public virtual void RefreshStatus() { }

        // 切换到这个页面时
        public virtual void PageShown() { RefreshStatus(); }

        // 开发截图用：内容超出一屏时滚到底，返回是否滚动了
        public bool ScrollToEnd()
        {
            if (!Scroller.VerticalScroll.Visible) return false;
            Scroller.AutoScrollPosition = new Point(0, Stack.Height);
            return true;
        }
    }
}
