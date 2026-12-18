using System;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace AliangTools
{
    sealed class MemoConfig
    {
        public const string Section = "DesktopMemo";
        public static readonly Color DefaultColor = Color.FromArgb(255, 241, 184);
        public bool Enabled, AutoStart, ClickThrough, ShortcutDrag, Topmost;
        public Color Paper;
        public string Picture, Modifier;

        public MemoConfig(Settings s)
        {
            Enabled = s.GetBool(Section, "Enabled", false);
            AutoStart = s.GetBool(Section, "AutoStart", true); // 旧版本启用便签就会在登录时显示
            ClickThrough = s.GetBool(Section, "ClickThrough", false);
            ShortcutDrag = s.GetBool(Section, "ShortcutDrag", true);
            Topmost = s.GetBool(Section, "Topmost", true);
            int rgb;
            string hex = s.Get(Section, "Color", "").TrimStart('#');
            Paper = hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)
                ? Color.FromArgb(255, Color.FromArgb(rgb)) : DefaultColor;
            Picture = s.Get(Section, "Picture", "");
            Modifier = s.Get(Section, "Modifier", "Alt");
            if (Modifier != "Ctrl" && Modifier != "Shift") Modifier = "Alt";
        }

        public void Write(Settings s)
        {
            s.Set(Section, "Enabled", Enabled);
            s.Set(Section, "AutoStart", AutoStart);
            s.Set(Section, "ClickThrough", ClickThrough);
            s.Set(Section, "ShortcutDrag", ShortcutDrag);
            s.Set(Section, "Topmost", Topmost);
            s.Set(Section, "Color", string.Format("#{0:X2}{1:X2}{2:X2}", Paper.R, Paper.G, Paper.B));
            s.Set(Section, "Picture", Picture);
            s.Set(Section, "Modifier", Modifier);
        }

        public static Color Ink(Color paper)
        {
            return (paper.R * 299 + paper.G * 587 + paper.B * 114) >= 145000
                ? Color.FromArgb(48, 44, 40) : Color.White;
        }

        public static string DataFolder
        {
            get
            {
                return App.IsDefaultConfig ? Path.Combine(App.Dir, "桌面备忘录") : App.ConfigPath + ".桌面备忘录";
            }
        }
    }
}
