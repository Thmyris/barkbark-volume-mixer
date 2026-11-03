// One vertical channel: icon, name, volume slider with a peak meter beside it, the level in
// percent, and a mute button.
//
// Mouse: click or drag on the slider sets the level, the wheel moves it 2 per notch, the button
// mutes. Keyboard (when focused): Up/Down 1, PageUp/PageDown 10, Home 100, End 0, Space or M mute,
// Left/Right move to the neighbouring channel.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BetterMixer
{
    public sealed class ChannelStrip : Control
    {
        public const int WheelStep = 2;
        const float MeterFloorDb = -60f;   // the meter's bottom; 0 dB is its top
        const float MeterFallPerTick = 0.04f;

        Theme theme;
        readonly Font glyphFont = new Font("Segoe MDL2 Assets", 12f);
        Image icon;
        string title = "";
        int percent;
        bool muted;
        float shownPeak;                    // 0-1 on the meter's dB scale, with fall-off
        bool dragging, pressingMute, hoverMute, hover;
        bool levelLocked;
        int wheelRest;
        string fitTitle;                    // the title and width the word check below was made for
        int fitWidth;
        bool wordsFit;

        // The user changed the level (0-100) or mute. Not raised for changes made by code.
        public event EventHandler VolumeEdited;
        public event EventHandler MuteEdited;

        public ChannelStrip(Theme theme)
        {
            this.theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            SetStyle(ControlStyles.StandardDoubleClick, false);
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            Font = SystemFonts.MessageBoxFont;
        }

        float S { get { return Dpi.Scale; } }
        int Px(float v) { return (int)Math.Round(v * S); }

        public int Percent { get { return percent; } }
        public bool Muted { get { return muted; } }
        public bool Dragging { get { return dragging; } }
        public string Title { get { return title; } }
        public float ShownPeak { get { return shownPeak; } }

        public void SetTheme(Theme t) { theme = t; Invalidate(); }

        // The level cannot be changed (shown greyed, input ignored); mute still works.
        public bool LevelLocked
        {
            get { return levelLocked; }
            set
            {
                if (value == levelLocked) return;
                levelLocked = value;
                if (value) dragging = false;
                Invalidate();
            }
        }

        public void SetTitle(string t)
        {
            t = t ?? "";
            if (t == title) return;
            title = t;
            AccessibleName = t;
            Invalidate();
        }

        public void SetIcon(Image img)
        {
            if (ReferenceEquals(img, icon)) return;
            icon = img;
            Invalidate();
        }

        // Level and mute as Windows reports them. Ignored for the level while the user drags.
        public void SetState(int pct, bool mute)
        {
            pct = Math.Max(0, Math.Min(100, pct));
            bool changed = false;
            if (!dragging && pct != percent) { percent = pct; changed = true; }
            if (mute != muted) { muted = mute; changed = true; }
            if (changed) Invalidate();
        }

        // Raw peak amplitude 0-1. Shown on a dB scale; rises at once, falls gradually.
        public void SetPeak(float peak)
        {
            float v = 0f;
            if (peak > 0.000001f)
            {
                float db = 20f * (float)Math.Log10(peak);
                v = Math.Max(0f, Math.Min(1f, 1f - db / MeterFloorDb));
            }
            float next = v >= shownPeak ? v : Math.Max(v, shownPeak - MeterFallPerTick);
            if (Math.Abs(next - shownPeak) < 0.001f) return;
            shownPeak = next;
            Invalidate(MeterRect());
        }

        // Empties the meter at once, so a reopened window does not show an old level falling.
        public void ClearPeak()
        {
            if (shownPeak == 0f) return;
            shownPeak = 0f;
            Invalidate(MeterRect());
        }

        // The same path as a mouse or key change: updates the slider and raises VolumeEdited.
        public void UserSetPercent(int pct)
        {
            if (levelLocked) return;
            pct = Math.Max(0, Math.Min(100, pct));
            if (pct == percent) return;
            percent = pct;
            Invalidate();
            if (VolumeEdited != null) VolumeEdited(this, EventArgs.Empty);
        }

        public void UserToggleMute()
        {
            muted = !muted;
            Invalidate();
            if (MuteEdited != null) MuteEdited(this, EventArgs.Empty);
        }

        // ---- layout ----

        Rectangle IconRect()
        {
            int size = IconSize();
            return new Rectangle((Width - size) / 2, Px(10), size, size);
        }

        public static int IconSize() { return (int)Math.Round(32 * Dpi.Scale); }

        Rectangle TitleRect()
        {
            Rectangle ic = IconRect();
            int lineH = Font.Height;
            return new Rectangle(Px(4), ic.Bottom + Px(6), Width - Px(8), lineH * 2);
        }

        Rectangle MuteRect()
        {
            int size = Px(32);
            return new Rectangle((Width - size) / 2, Height - Px(8) - size, size, size);
        }

        Rectangle PercentRect()
        {
            Rectangle m = MuteRect();
            int h = Font.Height;
            return new Rectangle(0, m.Top - Px(4) - h, Width, h);
        }

        // The area the slider thumb travels in, including half a thumb above and below the track.
        Rectangle SliderArea()
        {
            int top = TitleRect().Bottom + Px(8);
            int bottom = PercentRect().Top - Px(6);
            if (bottom < top + Px(20)) bottom = top + Px(20);
            return new Rectangle(0, top, Width, bottom - top);
        }

        int ThumbSize { get { return Px(16); } }
        int TrackX { get { return Width / 2 - Px(6); } }    // centre of the track
        int TrackTop { get { return SliderArea().Top + ThumbSize / 2; } }
        int TrackBottom { get { return SliderArea().Bottom - ThumbSize / 2; } }

        public Rectangle MeterRect()
        {
            int w = Px(6);
            int x = TrackX + Px(10);
            return new Rectangle(x, TrackTop, w, Math.Max(1, TrackBottom - TrackTop));
        }

        // The meter is a column of segments, so it cannot be taken for a second slider track.
        int SegmentHeight { get { return Math.Max(2, Px(3)); } }
        int SegmentGap { get { return Math.Max(1, Px(2)); } }
        public int MeterSegments { get { return Math.Max(1, (MeterRect().Height + SegmentGap) / (SegmentHeight + SegmentGap)); } }
        public int LitSegments { get { return (int)Math.Round(MeterSegments * shownPeak); } }

        public int YForPercent(int pct)
        {
            int len = Math.Max(1, TrackBottom - TrackTop);
            return TrackBottom - (int)Math.Round(len * pct / 100.0);
        }

        public int PercentAtY(int y)
        {
            int len = Math.Max(1, TrackBottom - TrackTop);
            double v = (TrackBottom - y) / (double)len;
            return Math.Max(0, Math.Min(100, (int)Math.Round(v * 100)));
        }

        public Point SliderPoint(int pct) { return new Point(TrackX, YForPercent(pct)); }
        public Point MuteButtonCenter() { Rectangle r = MuteRect(); return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

        bool OnSlider(Point p)
        {
            Rectangle area = SliderArea();
            int half = Math.Max(Px(20), ThumbSize);
            return p.Y >= area.Top && p.Y <= area.Bottom && Math.Abs(p.X - TrackX) <= half + Px(8);
        }

        // ---- painting ----

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(hover || Focused ? theme.Hover : theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (icon != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                Rectangle ir = IconRect();
                if (Enabled) g.DrawImage(icon, ir);
                else ControlPaint.DrawImageDisabled(g, icon, ir.X, ir.Y, theme.Back);
            }

            // Two lines, broken between words. A word too long for a line would be split mid-word,
            // so such a title gets one line with "..." instead.
            Rectangle tr = TitleRect();
            TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            flags |= WordsFit(tr.Width) ? TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl : TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, title, Font, tr, Enabled ? theme.Text : theme.SubText, flags);

            if (!Enabled) return;

            int top = TrackTop, bottom = TrackBottom, x = TrackX;
            int tw = Px(4);
            int y = YForPercent(percent);
            Color fill = muted || levelLocked ? theme.SubText : theme.Accent;
            using (SolidBrush b = new SolidBrush(theme.Track)) FillRound(g, b, new Rectangle(x - tw / 2, top, tw, bottom - top), tw / 2);
            using (SolidBrush b = new SolidBrush(fill)) FillRound(g, b, new Rectangle(x - tw / 2, y, tw, bottom - y), tw / 2);

            Rectangle mr = MeterRect();
            int lit = LitSegments, sh = SegmentHeight, pitch = sh + SegmentGap;
            using (SolidBrush on = new SolidBrush(muted ? theme.SubText : theme.Meter))
            using (SolidBrush off = new SolidBrush(theme.MeterOff))
                for (int i = 0; i < MeterSegments; i++)
                    g.FillRectangle(i < lit ? on : off, mr.X, mr.Bottom - i * pitch - sh, mr.Width, sh);

            int ts = ThumbSize;
            Rectangle thumb = new Rectangle(x - ts / 2, y - ts / 2, ts, ts);
            using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, thumb);
            using (Pen p = new Pen(theme.Back, Math.Max(1, Px(2)))) g.DrawEllipse(p, thumb);

            TextRenderer.DrawText(g, percent.ToString(), Font, PercentRect(), muted || levelLocked ? theme.SubText : theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            Rectangle mute = MuteRect();
            if (hoverMute || pressingMute)
                using (SolidBrush b = new SolidBrush(pressingMute ? theme.Track : Blend(theme.Hover, theme.Track)))
                    FillRound(g, b, mute, Px(4));
            TextRenderer.DrawText(g, Glyph(), glyphFont, mute, muted ? theme.Muted : theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            if (Focused && ShowFocusCues)
            {
                Rectangle fr = new Rectangle(Px(2), Px(2), Width - Px(4) - 1, Height - Px(4) - 1);
                using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, fr);
            }
        }

        bool WordsFit(int width)
        {
            if (title == fitTitle && width == fitWidth) return wordsFit;
            fitTitle = title;
            fitWidth = width;
            wordsFit = true;
            foreach (string word in title.Split(' '))
                if (word.Length > 0 && TextRenderer.MeasureText(word, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width > width)
                {
                    wordsFit = false;
                    break;
                }
            return wordsFit;
        }

        string Glyph()
        {
            if (muted) return "";          // Mute
            if (percent == 0) return "";   // Volume0
            if (percent < 34) return "";   // Volume1
            if (percent < 67) return "";   // Volume2
            return "";                     // Volume3
        }

        static Color Blend(Color a, Color b)
        {
            return Color.FromArgb((a.R + b.R) / 2, (a.G + b.G) / 2, (a.B + b.B) / 2);
        }

        static void FillRound(Graphics g, Brush b, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 1) { g.FillRectangle(b, r); return; }
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        // ---- input ----

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            if (CanFocus) Focus();
            if (MuteRect().Contains(e.Location))
            {
                pressingMute = true;
                Capture = true;
                Invalidate(MuteRect());
                return;
            }
            if (!levelLocked && OnSlider(e.Location))
            {
                dragging = true;
                Capture = true;
                UserSetPercent(PercentAtY(e.Y));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging)
            {
                int pct = PercentAtY(e.Y);
                if (pct != percent) UserSetPercent(pct);
                return;
            }
            bool overMute = MuteRect().Contains(e.Location);
            if (overMute != hoverMute)
            {
                hoverMute = overMute;
                Invalidate(MuteRect());
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (pressingMute)
            {
                pressingMute = false;
                Capture = false;
                Invalidate(MuteRect());
                if (MuteRect().Contains(e.Location)) UserToggleMute();
            }
            if (dragging)
            {
                dragging = false;
                Capture = false;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                dragging = false;
                if (pressingMute) { pressingMute = false; Invalidate(MuteRect()); }
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = false;
            hoverMute = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Wheel(e.Delta);
        }

        // Wheel deltas smaller than a notch (precision touchpads) add up until they make one.
        public void Wheel(int delta)
        {
            if (!Enabled) return;
            wheelRest += delta;
            int notches = wheelRest / 120;
            if (notches == 0) return;
            wheelRest -= notches * 120;
            UserSetPercent(percent + notches * WheelStep);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Enabled || e.Modifiers != Keys.None) return;
            switch (e.KeyCode)
            {
                case Keys.Up: UserSetPercent(percent + 1); break;
                case Keys.Down: UserSetPercent(percent - 1); break;
                case Keys.PageUp: UserSetPercent(percent + 10); break;
                case Keys.PageDown: UserSetPercent(percent - 10); break;
                case Keys.Home: UserSetPercent(100); break;
                case Keys.End: UserSetPercent(0); break;
                case Keys.Space: case Keys.M: UserToggleMute(); break;
                case Keys.Left: if (Parent != null) Parent.SelectNextControl(this, false, true, true, false); break;
                case Keys.Right: if (Parent != null) Parent.SelectNextControl(this, true, true, true, false); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) glyphFont.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override AccessibleObject CreateAccessibilityInstance() { return new StripAccessible(this); }

        sealed class StripAccessible : ControlAccessibleObject
        {
            readonly ChannelStrip strip;
            public StripAccessible(ChannelStrip s) : base(s) { strip = s; }
            public override string Value
            {
                get { return strip.muted ? strip.percent + "%, muted" : strip.percent + "%"; }
                set { }
            }
        }
    }
}
