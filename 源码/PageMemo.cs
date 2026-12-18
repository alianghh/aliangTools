using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AliangTools
{
    sealed class PageMemo : Page
    {
        readonly CheckBox enabled, autoStart, topmost, through, drag;
        readonly ComboBox modifier = new ComboBox();
        readonly Button colorButton = UiUtil.MakeButton("选择颜色…", false);
        readonly Button removeImage = UiUtil.MakeButton("移除底图", false);
        readonly Label pictureName = UiUtil.InlineLabel("");
        readonly MemoConfig options;

        public override string NavTitle { get { return "备忘录"; } }
        public override string NavGlyph { get { return "\uE70B"; } }

        public PageMemo() : base("备忘录", "在便签上直接写字或按 Ctrl + V 粘贴图片。便签随内容调整大小，并自动保存。")
        {
            Loading = true;
            options = new MemoConfig(Settings.Load());
            enabled = AddCheck("显示桌面便签", 0);
            enabled.Checked = options.Enabled;
            autoStart = AddCheck("开机时显示备忘录", 20);
            autoStart.Checked = options.AutoStart;
            autoStart.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { autoStart.Enabled = enabled.Checked; };
            AddNote("勾选后，登录 Windows 时自动显示。取消后，可以通过打开工具箱显示便签。", 20);
            AddSection("纸张外观");
            colorButton.UseVisualStyleBackColor = false;
            colorButton.FlatStyle = FlatStyle.Flat;
            colorButton.FlatAppearance.BorderColor = Theme.Border;
            colorButton.Click += delegate { ChooseColor(); };
            Add(UiUtil.Row(-1, new Padding(0, 0, 0, 4), UiUtil.InlineLabel("背景颜色"), colorButton));
            var chooseImage = UiUtil.MakeButton("选择图片…", false);
            chooseImage.Click += delegate { ChooseImage(); };
            removeImage.Click += delegate { options.Picture = ""; UpdatePaper(); Changed(); };
            pictureName.AutoEllipsis = true;
            pictureName.AutoSize = false;
            pictureName.Dock = DockStyle.Fill;
            pictureName.TextAlign = ContentAlignment.MiddleLeft;
            Add(UiUtil.Row(3, new Padding(0, 0, 0, 4), UiUtil.InlineLabel("背景图片"), chooseImage, removeImage, pictureName));
            UpdatePaper();
            topmost = AddCheck("保持在其他窗口上方", 0);
            topmost.Checked = options.Topmost;
            AddSection("鼠标与拖动");
            through = AddCheck("鼠标穿透便签，点击下方窗口", 0);
            through.Checked = options.ClickThrough;
            AddNote("按住 Alt 单击正文即可临时编辑，松开 Alt 后继续输入。点击便签外自动恢复穿透。", 20);
            drag = AddCheck("按住快捷键，可从便签任意位置拖动", 0);
            drag.Checked = options.ShortcutDrag;
            modifier.DropDownStyle = ComboBoxStyle.DropDownList;
            modifier.Width = 76;
            modifier.Items.AddRange(new object[] { "Alt", "Ctrl", "Shift" });
            modifier.SelectedItem = options.Modifier;
            modifier.Enabled = drag.Checked;
            drag.CheckedChanged += delegate { modifier.Enabled = drag.Checked; };
            modifier.SelectedIndexChanged += delegate { Changed(); };
            Add(UiUtil.Row(-1, new Padding(20, 0, 0, 5), modifier, UiUtil.InlineLabel("+ 鼠标左键拖动（穿透时也可用）")));
            AddNote("可编辑时，也可以直接拖动便签顶部的空白处。", 20);
            AddSaveButton();
            Loading = false;
            MarkClean("");
        }

        void UpdatePaper()
        {
            colorButton.BackColor = options.Paper;
            colorButton.ForeColor = MemoConfig.Ink(options.Paper);
            bool hasPicture = options.Picture.Length > 0;
            pictureName.Text = hasPicture ? Path.GetFileName(options.Picture) : "纯色背景";
            removeImage.Enabled = hasPicture;
        }

        void ChooseColor()
        {
            using (var dialog = new ColorDialog { Color = options.Paper, FullOpen = true })
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                {
                    options.Paper = dialog.Color;
                    UpdatePaper();
                    Changed();
                }
        }

        void ChooseImage()
        {
            using (var dialog = new OpenFileDialog { Title = "选择便签底图", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
                try { MemoImages.FromFile(dialog.FileName, 160); }
                catch (Exception ex) { Log.Error(Log.Memo, "读取底图失败：" + ex.GetType().Name); Ask("无法读取图片：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                options.Picture = dialog.FileName;
                UpdatePaper();
                Changed();
            }
        }

        public override bool Save()
        {
            options.Enabled = enabled.Checked;
            options.AutoStart = autoStart.Checked;
            options.Topmost = topmost.Checked;
            options.ClickThrough = through.Checked;
            options.ShortcutDrag = drag.Checked;
            options.Modifier = (string)modifier.SelectedItem;
            try
            {
                Settings s = Settings.Load();
                options.Write(s);
                s.Save();
                string error;
                if (!Manager.ApplyBackground(s, out error)) throw new InvalidOperationException(error);
                Log.Write(Log.Memo, "设置已保存，" + (options.Enabled ? "显示" : "隐藏") + "便签，登录显示" +
                    (options.AutoStart ? "开" : "关") + "，置顶" + (options.Topmost ? "开" : "关") +
                    "，鼠标穿透" + (options.ClickThrough ? "开" : "关"));
                MarkClean(options.Enabled ? "已保存，桌面便签已启用" : "已保存，桌面便签已隐藏");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(Log.Memo, "应用设置失败：" + ex.Message);
                Ask("应用便签设置失败：" + ex.Message, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
    }
}
