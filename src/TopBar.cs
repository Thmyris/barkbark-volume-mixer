// The controls along the top of the window: one tile per output device (click to show that
// device), and the button that switches between the column look and the row look.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BetterMixer
{
    // One output device: its icon and short name, "Default" under the default device, and a bar
    // in the accent colour under the one shown. Space or Enter picks it, like a click.
    public sealed class DeviceTile : Control
    {
        Theme theme;
        Image icon;
        string label = "";
        bool isDefault, selected, hover;

        public string DeviceId = "";
        public event EventHandler Picked;

        public DeviceTile(Theme theme)
        {
            this.theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.RadioButton;
            Font = SystemFonts.MessageBoxFont;
            Size = TileSize();
        }

        static int Px(float v) { return (int)Math.Round(v * Dpi.Scale); }
        public static Size TileSize() { return new Size(Px(108), Px(68)); }
        public static int IconSize() { return Px(24); }

        public bool Selected { get { return selected; } }
        public bool IsDefault { get { return isDefault; } }
        public string Label { get { return label; } }

        public void SetTheme(Theme t) { theme = t; Invalidate(); }

        public void Set(DeviceInfo d, Image img, bool isDefaultDevice, bool isSelected)
        {
            bool changed = d.Id != DeviceId || d.Description != label || !ReferenceEquals(img, icon) ||
                           isDefaultDevice != isDefault || isSelected != selected;
            DeviceId = d.Id;
            label = d.Description;
            icon = img;
            isDefault = isDefaultDevice;
            selected = isSelected;
            AccessibleName = d.Name + (isDefault ? ", default" : "");
            AccessibleDescription = selected ? "Shown" : "";
            if (changed) Invalidate();
        }

        public void Pick() { if (Picked != null) Picked(this, EventArgs.Empty); }

        protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); Pick(); }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            return k == Keys.Left || k == Keys.Right || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Modifiers != Keys.None) return;
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) Pick();
            else if (e.KeyCode == Keys.Left && Parent != null) Parent.SelectNextControl(this, false, false, false, false);
            else if (e.KeyCode == Keys.Right && Parent != null) Parent.SelectNextControl(this, true, false, false, false);
            else return;
            e.Handled = true;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (selected || hover)
                using (SolidBrush b = new SolidBrush(theme.Hover)) g.FillRectangle(b, r);
            if (selected)
                using (SolidBrush b = new SolidBrush(theme.Accent)) g.FillRectangle(b, Px(10), Height - Px(3), Width - Px(20), Px(3));

            int size = IconSize();
            if (icon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(icon, new Rectangle((Width - size) / 2, Px(6), size, size));
            }
            int lineH = Font.Height;
            Rectangle name = new Rectangle(Px(4), Px(6) + size + Px(3), Width - Px(8), lineH);
            TextRenderer.DrawText(g, label, Font, name, selected ? theme.Text : theme.SubText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (isDefault)
                using (Font small = new Font(Font.FontFamily, Font.SizeInPoints * 0.85f))
                    TextRenderer.DrawText(g, "Default", small, new Rectangle(name.X, name.Bottom, name.Width, small.Height), theme.SubText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

            if (Focused && ShowFocusCues)
                using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, Px(2), Px(2), Width - Px(4) - 1, Height - Px(4) - 1);
        }
    }

    // Switches the look. It shows a small picture of the other look: three rows, or three columns.
    public sealed class LookButton : Control
    {
        Theme theme;
        bool rows, hover;

        public LookButton(Theme theme)
        {
            this.theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            int s = (int)Math.Round(36 * Dpi.Scale);
            Size = new Size(s, s);
            UpdateName();
        }

        static int Px(float v) { return (int)Math.Round(v * Dpi.Scale); }

        // The look now shown; the picture is of the other one.
        public bool RowsShown
        {
            get { return rows; }
            set { if (value == rows) return; rows = value; UpdateName(); Invalidate(); }
        }

        public string Tip { get { return rows ? "Show as columns" : "Show as rows"; } }

        void UpdateName() { AccessibleName = Tip; }

        public void PerformClick() { OnClick(EventArgs.Empty); }

        public void SetTheme(Theme t) { theme = t; Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Modifiers == Keys.None && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { OnClick(EventArgs.Empty); e.Handled = true; }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hover || Focused ? theme.Hover : theme.Back);
            int box = Px(18), x0 = (Width - box) / 2, y0 = (Height - box) / 2, bar = Px(4), gap = (box - 3 * bar) / 2;
            using (SolidBrush b = new SolidBrush(theme.Text))
                for (int i = 0; i < 3; i++)
                {
                    if (rows) g.FillRectangle(b, x0 + i * (bar + gap), y0, bar, box);   // columns picture
                    else g.FillRectangle(b, x0, y0 + i * (bar + gap), box, bar);       // rows picture
                }
            if (Focused && ShowFocusCues)
                using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }
}
