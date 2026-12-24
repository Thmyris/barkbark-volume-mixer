// The controls along the top of the window: one tile per output device (click to show that
// device, drag to move it), the arrows that scroll the tiles, and the buttons: original names,
// hidden items, and the one that switches between the column look and the row look.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BarkBarkMixer
{
    // One output device: its icon and short name, "Default" under the default device, and a bar
    // in the accent colour under the one shown. Space or Enter picks it, like a click.
    public sealed class DeviceTile : Control
    {
        Theme theme;
        Image icon;
        string label = "";
        bool isDefault, selected, hover;

        // A hidden item shown by the eye button: faded towards the background.
        public bool Dimmed { get { return dimmed; } set { if (value == dimmed) return; dimmed = value; Invalidate(); } }
        bool dimmed;

        void Dim(Graphics g)
        {
            if (dimmed) using (SolidBrush b = new SolidBrush(Color.FromArgb(150, theme.Back))) g.FillRectangle(b, ClientRectangle);
        }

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

        // ---- dragging the tile to another place ----
        // Pressing and moving starts it; the window shows where it will go (ReorderMove) and moves
        // it on release (ReorderDrop). Points are on the screen. A drag is not a click.
        public event Action<DeviceTile, Point> ReorderMove, ReorderDrop;
        public event Action<DeviceTile> ReorderCancel;
        bool pressing, reordering;
        Point pressAt;
        public bool Reordering { get { return reordering; } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            pressing = true;
            pressAt = e.Location;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!pressing) return;
            Size d = SystemInformation.DragSize;
            if (!reordering && (Math.Abs(e.X - pressAt.X) > d.Width || Math.Abs(e.Y - pressAt.Y) > d.Height))
            {
                reordering = true;
                Cursor = Cursors.SizeAll;
            }
            if (reordering && ReorderMove != null) ReorderMove(this, PointToScreen(e.Location));
        }

        // Windows Forms raises Click before MouseUp, so a drag released on the tile is still
        // "reordering" here and does not pick the device.
        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (reordering) return;
            Focus();
            Pick();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !pressing) return;
            bool moved = reordering;
            pressing = reordering = false;
            Capture = false;
            Cursor = Cursors.Default;
            if (moved && ReorderDrop != null) ReorderDrop(this, PointToScreen(e.Location));
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || !pressing) return;
            bool moved = reordering;
            pressing = reordering = false;
            Cursor = Cursors.Default;
            if (moved && ReorderCancel != null) ReorderCancel(this);
        }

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

            Dim(g);
            if (Focused && ShowFocusCues)
                using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, Px(2), Px(2), Width - Px(4) - 1, Height - Px(4) - 1);
        }
    }

    // A square button in the top bar, drawn by the subclass. Space or Enter presses it.
    public abstract class TopButton : Control
    {
        protected Theme theme;
        protected bool hover;

        protected TopButton(Theme theme, AccessibleRole role)
        {
            this.theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            AccessibleRole = role;
            int s = Px(32);
            Size = new Size(s, s);
        }

        protected static int Px(float v) { return (int)Math.Round(v * Dpi.Scale); }

        public abstract string Tip { get; }

        public void SetTheme(Theme t) { theme = t; Invalidate(); }
        public void PerformClick() { OnClick(EventArgs.Empty); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Modifiers == Keys.None && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) { OnClick(EventArgs.Empty); e.Handled = true; }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected void DrawFocus(Graphics g)
        {
            if (Focused && ShowFocusCues)
                using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
        }
    }

    // A top bar button that stays pressed while its mode is on.
    public abstract class ToggleButton : TopButton
    {
        bool on;

        protected ToggleButton(Theme theme) : base(theme, AccessibleRole.CheckButton) { }

        public bool On
        {
            get { return on; }
            set { if (value == on) return; on = value; AccessibleName = Tip; Invalidate(); }
        }

        protected abstract void DrawPicture(Graphics g);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hover || Focused || on ? theme.Hover : theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawPicture(g);
            DrawFocus(g);
        }
    }

    // Shows the hidden apps and devices (dimmed, so they can be shown again) or hides them again.
    // An eye: crossed out while they are hidden, open while they show. Only there when something
    // is hidden.
    public sealed class HiddenButton : ToggleButton
    {
        public HiddenButton(Theme theme) : base(theme) { AccessibleName = Tip; }

        public override string Tip { get { return On ? "Hide them again" : "Show hidden apps and devices"; } }

        protected override void DrawPicture(Graphics g)
        {
            float cx = Width / 2f, cy = Height / 2f, w = Px(22), h = Px(13);
            using (Pen p = new Pen(theme.Text, Math.Max(1.5f, Px(2))))
            using (GraphicsPath eye = new GraphicsPath())
            {
                // Two arcs meeting at the corners: the outline of an eye.
                eye.AddBezier(cx - w / 2, cy, cx - w / 4, cy - h, cx + w / 4, cy - h, cx + w / 2, cy);
                eye.AddBezier(cx + w / 2, cy, cx + w / 4, cy + h, cx - w / 4, cy + h, cx - w / 2, cy);
                g.DrawPath(p, eye);
                float r = Px(3.5f);
                using (SolidBrush b = new SolidBrush(theme.Text)) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
                if (!On) g.DrawLine(p, cx - w / 2 + Px(1), cy + h / 2 + Px(2), cx + w / 2 - Px(1), cy - h / 2 - Px(2));
            }
        }
    }

    // Shows the apps' original names in place of the names you gave them, or your names again.
    // A name tag: an outline while your names show, filled while the original ones do. Only there
    // when a channel has a name of yours.
    public sealed class NamesButton : ToggleButton
    {
        public NamesButton(Theme theme) : base(theme) { AccessibleName = Tip; }

        public override string Tip { get { return On ? "Show your names" : "Show original names"; } }

        protected override void DrawPicture(Graphics g)
        {
            float cx = Width / 2f, cy = Height / 2f, w = Px(22), h = Px(13);
            float x0 = cx - w / 2, x1 = cx + w / 2, tip = h / 2;
            using (GraphicsPath tag = new GraphicsPath())
            using (Pen p = new Pen(theme.Text, Math.Max(1.5f, Px(2))) { LineJoin = LineJoin.Round })
            {
                // A luggage tag: pointed on the left, with a hole near the point.
                tag.AddPolygon(new PointF[] {
                    new PointF(x0, cy), new PointF(x0 + tip, cy - h / 2), new PointF(x1, cy - h / 2),
                    new PointF(x1, cy + h / 2), new PointF(x0 + tip, cy + h / 2) });
                float r = Px(2f), hx = x0 + tip + Px(1);
                if (On)
                {
                    using (SolidBrush b = new SolidBrush(theme.Text)) g.FillPath(b, tag);
                    using (SolidBrush b = new SolidBrush(theme.Hover)) g.FillEllipse(b, hx - r, cy - r, 2 * r, 2 * r);
                }
                else
                {
                    g.DrawPath(p, tag);
                    using (SolidBrush b = new SolidBrush(theme.Text)) g.FillEllipse(b, hx - r, cy - r, 2 * r, 2 * r);
                }
            }
        }
    }

    // Auto-hide: while on, the window works like a right-click menu: it goes to the tray when you
    // click anywhere else. So it shows a menu: a small box of lines, with the mouse pointer at its
    // corner where it opened. While on, the menu's outline is dashed (it goes away), and the button
    // looks pressed like the other toggles.
    public sealed class AutoHideButton : ToggleButton
    {
        public AutoHideButton(Theme theme) : base(theme) { AccessibleName = Tip; }

        public override string Tip { get { return On ? "Stay open when clicking away" : "Hide to tray when clicking away"; } }

        protected override void DrawPicture(Graphics g)
        {
            float cx = Width / 2f, cy = Height / 2f, stroke = Math.Max(1.5f, Px(1.5f));
            // The menu, below and right of where it was opened.
            RectangleF box = new RectangleF(cx - Px(5), cy - Px(6), Px(15), Px(16));
            using (Pen p = new Pen(theme.Text, stroke) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (On)
                {
                    PointF a = new PointF(box.Left, box.Top), b = new PointF(box.Right, box.Top),
                           c = new PointF(box.Right, box.Bottom), d = new PointF(box.Left, box.Bottom);
                    DashedLine(g, p, a, b);
                    DashedLine(g, p, b, c);
                    DashedLine(g, p, d, c);
                    DashedLine(g, p, a, d);
                }
                else g.DrawRectangle(p, box.X, box.Y, box.Width, box.Height);
                for (int i = 0; i < 3; i++)
                {
                    float y = box.Y + Px(4) + i * Px(4);
                    g.DrawLine(p, box.X + Px(3.5f), y, box.Right - Px(3.5f), y);
                }
            }
            // The pointer: an arrow with its tip just outside the menu's top left corner.
            float x0 = cx - Px(11), y0 = cy - Px(12), s = Px(1);
            PointF[] arrow = {
                new PointF(x0, y0), new PointF(x0, y0 + 11 * s), new PointF(x0 + 3 * s, y0 + 8.5f * s),
                new PointF(x0 + 5 * s, y0 + 12.5f * s), new PointF(x0 + 7 * s, y0 + 11.5f * s),
                new PointF(x0 + 5 * s, y0 + 7.5f * s), new PointF(x0 + 8.5f * s, y0 + 7.5f * s) };
            using (SolidBrush b = new SolidBrush(theme.Text)) g.FillPolygon(b, arrow);
            using (Pen edge = new Pen(On || hover || Focused ? theme.Hover : theme.Back, Math.Max(1f, Px(1))) { LineJoin = LineJoin.Round })
                g.DrawPolygon(edge, arrow);
        }

        // Dashes about 3 px long, spaced so that one starts and one ends exactly at the ends: the
        // box's corners stay whole.
        static void DashedLine(Graphics g, Pen p, PointF from, PointF to)
        {
            float dx = to.X - from.X, dy = to.Y - from.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
            float dash = Px(3);
            int n = Math.Max(2, (int)Math.Round((len + dash) / (2 * dash)));
            float step = (len - dash) / (n - 1);
            for (int i = 0; i < n; i++)
            {
                float t0 = i * step / len, t1 = (i * step + dash) / len;
                g.DrawLine(p, from.X + dx * t0, from.Y + dy * t0, from.X + dx * t1, from.Y + dy * t1);
            }
        }
    }

    // Shows recent apps that aren't playing, greyed, with sliders that set the level each app gets
    // when it plays (AppLevels). A history clock: an outline clock with a counterclockwise arrow
    // while they are not shown, and a filled clock while they are.
    public sealed class RestingButton : ToggleButton
    {
        public RestingButton(Theme theme) : base(theme) { AccessibleName = Tip; }

        public override string Tip { get { return On ? "Hide recent apps that aren't playing" : "Show recent apps that aren't playing, to set their level"; } }

        protected override void DrawPicture(Graphics g)
        {
            float cx = Width / 2f, cy = Height / 2f, s = Dpi.Scale;
            float r = Px(8.5f);
            float stroke = Math.Max(1.5f, 1.8f * s);
            if (On)
            {
                using (SolidBrush b = new SolidBrush(theme.Text))
                    g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
                using (Pen hp = new Pen(theme.Hover, Math.Max(1.6f, 1.9f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(hp, new PointF[] {
                        new PointF(cx, cy - 4.5f * s),
                        new PointF(cx, cy),
                        new PointF(cx + 3.5f * s, cy + 2.2f * s) });
            }
            else
            {
                using (Pen p = new Pen(theme.Text, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    // Arc sweeps clockwise from upper-left (212 deg) around to lower-left (154 deg).
                    g.DrawArc(p, cx - r, cy - r, 2 * r, 2 * r, 212f, 302f);
                    // Counterclockwise arrowhead at the upper-left end of the arc.
                    double a = 212.0 * Math.PI / 180.0;
                    float ax = cx + (float)(r * Math.Cos(a));
                    float ay = cy + (float)(r * Math.Sin(a));
                    PointF[] arrow = {
                        new PointF(ax - 1.5f * s, ay + 1.3f * s),
                        new PointF(ax - 0.9f * s, ay - 3.6f * s),
                        new PointF(ax + 3.6f * s, ay - 0.6f * s) };
                    using (SolidBrush b = new SolidBrush(theme.Text)) g.FillPolygon(b, arrow);
                    // Clock hands inside.
                    g.DrawLines(p, new PointF[] {
                        new PointF(cx, cy - 4.2f * s),
                        new PointF(cx, cy),
                        new PointF(cx + 3.4f * s, cy + 2.1f * s) });
                }
            }
        }
    }

    // Switches the look. It shows a small picture of the other look: three rows, or three columns.
    public sealed class LookButton : TopButton
    {
        bool rows;

        public LookButton(Theme theme) : base(theme, AccessibleRole.PushButton) { AccessibleName = Tip; }

        // The look now shown; the picture is of the other one.
        public bool RowsShown
        {
            get { return rows; }
            set { if (value == rows) return; rows = value; AccessibleName = Tip; Invalidate(); }
        }

        public override string Tip { get { return rows ? "Show as columns" : "Show as rows"; } }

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
            DrawFocus(g);
        }
    }

    // A small arrow over one end of the device tiles, there while more tiles are that way. A click
    // scrolls them by one tile. Not a tab stop: the keyboard reaches every tile anyway.
    public sealed class ScrollArrow : Control
    {
        Theme theme;
        bool hover;
        public readonly bool PointsRight;

        public ScrollArrow(Theme theme, bool right)
        {
            this.theme = theme;
            PointsRight = right;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = right ? "More devices to the right" : "More devices to the left";
        }

        static int Px(float v) { return (int)Math.Round(v * Dpi.Scale); }
        public static int ArrowWidth() { return Px(22); }

        public void SetTheme(Theme t) { theme = t; Invalidate(); }
        public void PerformClick() { OnClick(EventArgs.Empty); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hover ? theme.Hover : theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width / 2f, cy = Height / 2f, s = Px(5);
            using (Pen p = new Pen(hover ? theme.Text : theme.SubText, Math.Max(1.5f, Px(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float d = PointsRight ? s / 2 : -s / 2;
                g.DrawLines(p, new PointF[] { new PointF(cx - d, cy - s), new PointF(cx + d, cy), new PointF(cx - d, cy + s) });
            }
        }
    }
}
