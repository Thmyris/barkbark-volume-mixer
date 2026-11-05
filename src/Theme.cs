// Colors that follow the Windows app theme (light or dark) and accent color.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BarkBarkMixer
{
    // The DPI that sizes are scaled by. Control.DeviceDpi is no use here: in .NET Framework it
    // stays 96 unless the app opts into WinForms' own high-DPI mode, while the fonts already
    // follow the real DPI. This is the system DPI the process sees (the real one once
    // SetProcessDPIAware has been called).
    public static class Dpi
    {
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
        const int LOGPIXELSX = 88;

        static int value;

        public static int Value
        {
            get
            {
                if (value == 0)
                {
                    IntPtr dc = GetDC(IntPtr.Zero);
                    value = dc != IntPtr.Zero ? GetDeviceCaps(dc, LOGPIXELSX) : 96;
                    if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc);
                    if (value <= 0) value = 96;
                }
                return value;
            }
        }

        public static float Scale { get { return Value / 96f; } }
    }

    public sealed class Theme
    {
        public bool Dark;
        public Color Back, Hover, Text, SubText, Track, Accent, Meter, MeterCap, MeterOff, Muted, Separator, Focus;

        public static Theme Current()
        {
            Theme t = new Theme();
            t.Dark = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0;
            Color accent = ReadAccent();
            if (t.Dark)
            {
                t.Back = Color.FromArgb(32, 32, 32);
                t.Hover = Color.FromArgb(45, 45, 45);
                t.Text = Color.FromArgb(240, 240, 240);
                t.SubText = Color.FromArgb(160, 160, 160);
                t.Track = Color.FromArgb(80, 80, 80);
                t.Separator = Color.FromArgb(60, 60, 60);
                t.Focus = Color.FromArgb(200, 200, 200);
                t.Muted = Color.FromArgb(255, 110, 110);
                t.Meter = Color.FromArgb(80, 200, 120);
                t.MeterCap = Color.FromArgb(175, 240, 195);   // the peak cap, lighter than the bar
                t.MeterOff = Color.FromArgb(52, 52, 52);
                t.Accent = Lift(accent, 0.35f);
            }
            else
            {
                t.Back = Color.FromArgb(249, 249, 249);
                t.Hover = Color.FromArgb(236, 236, 236);
                t.Text = Color.FromArgb(25, 25, 25);
                t.SubText = Color.FromArgb(100, 100, 100);
                t.Track = Color.FromArgb(200, 200, 200);
                t.Separator = Color.FromArgb(220, 220, 220);
                t.Focus = Color.FromArgb(40, 40, 40);
                t.Muted = Color.FromArgb(200, 30, 30);
                t.Meter = Color.FromArgb(30, 160, 80);
                t.MeterCap = Color.FromArgb(10, 95, 45);      // the peak cap, darker than the bar
                t.MeterOff = Color.FromArgb(228, 228, 228);
                t.Accent = accent;
            }
            return t;
        }

        // HKCU\Software\Microsoft\Windows\DWM\AccentColor is 0xAABBGGRR.
        static Color ReadAccent()
        {
            int v = ReadDword(@"Software\Microsoft\Windows\DWM", "AccentColor", -1);
            if (v == -1) return Color.FromArgb(0, 120, 215);
            return Color.FromArgb(v & 0xFF, (v >> 8) & 0xFF, (v >> 16) & 0xFF);
        }

        static int ReadDword(string key, string name, int fallback)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
                {
                    object o = k != null ? k.GetValue(name) : null;
                    return o is int ? (int)o : fallback;
                }
            }
            catch { return fallback; }
        }

        // Mixes a dark accent toward white so it stands out on a dark background.
        static Color Lift(Color c, float amount)
        {
            float lum = (0.299f * c.R + 0.587f * c.G + 0.114f * c.B) / 255f;
            if (lum >= 0.5f) return c;
            return Color.FromArgb(
                (int)(c.R + (255 - c.R) * amount),
                (int)(c.G + (255 - c.G) * amount),
                (int)(c.B + (255 - c.B) * amount));
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        // Dark or light title bar (attribute 20 on Windows 10 20H1 and later, 19 before).
        public void ApplyTitleBar(IntPtr hwnd)
        {
            int on = Dark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
        }

        // Dark or light scroll bars and combo boxes.
        public void ApplyControl(Control c, string darkTheme)
        {
            if (c.IsHandleCreated) SetWindowTheme(c.Handle, Dark ? darkTheme : "Explorer", null);
        }

        // Draws menus (the tray icon's) in these colors.
        public ToolStripRenderer MenuRenderer() { return new MenuPainter(this); }

        sealed class MenuPainter : ToolStripProfessionalRenderer
        {
            readonly Theme t;
            public MenuPainter(Theme t) : base(new MenuColors(t)) { this.t = t; RoundedEdges = false; }

            // The stock check mark is a black picture, which would vanish on the dark menu.
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                using (Font f = new Font("Segoe MDL2 Assets", e.Item.Font.SizeInPoints))
                    TextRenderer.DrawText(e.Graphics, "", f, e.ImageRectangle, t.Text,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        sealed class MenuColors : ProfessionalColorTable
        {
            readonly Theme t;
            public MenuColors(Theme t) { this.t = t; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return t.Back; } }
            public override Color ImageMarginGradientBegin { get { return t.Back; } }
            public override Color ImageMarginGradientMiddle { get { return t.Back; } }
            public override Color ImageMarginGradientEnd { get { return t.Back; } }
            public override Color MenuBorder { get { return t.Separator; } }
            public override Color MenuItemBorder { get { return t.Hover; } }
            public override Color MenuItemSelected { get { return t.Hover; } }
            public override Color SeparatorDark { get { return t.Separator; } }
            public override Color SeparatorLight { get { return t.Separator; } }
        }
    }
}
