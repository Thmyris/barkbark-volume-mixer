/// One channel: icon, name, volume slider with a peak meter beside it, the level in percent, and
// a mute button. Drawn as a column (the default) or as a row (Rows).
//
// Mouse: click or drag on the slider sets the level (the wheel does not), the button mutes. Keyboard (when focused): the arrows along the slider 1, PageUp/PageDown 10, Home 100,
// End 0, Space or M mute; the other arrows move to the neighbouring channel.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BarkBarkMixer
{
    public sealed class ChannelStrip : Control
    {
        const float MeterFloorDb = -60f;   // the meter's bottom; 0 dB is its top
        const float MeterFallPerTick = 0.04f;
        // The bar stays at a new peak for 50 ms before it falls. Updates come every 33 ms
        // (MixerForm.TickMs), so it falls on the first one at least 50 ms after the peak (66 ms).
        const int BarHoldMs = 50;
        public const int BarHoldTicks = (BarHoldMs + MixerForm.TickMs - 1) / MixerForm.TickMs - 1;
        // The peak cap: one segment left at the highest recent peak. It holds there, then falls
        // slowly and gathers speed, like the peak caps of old players' visualizations (foobar2000).
        const int CapHoldTicks = 0;             // no hold: gravity's slow start is the only pause
        const float CapGravityPerTick = 0.0006f;   // its fall speed grows by this each tick

        Theme theme;
        readonly Font glyphFont = new Font("Segoe MDL2 Assets", 12f);
        Image icon;
        string title = "";
        int percent;
        bool muted;
        float shownPeak;                    // 0-1 on the meter's dB scale, with fall-off
        int barHold;                        // ticks left before the bar starts to fall
        float capPeak, capSpeed;            // the peak cap, on the same scale, and its fall speed
        int capHold;                        // ticks left before the cap starts to fall
        bool dragging, pressingMute, hoverMute, hover;
        bool levelLocked;
        bool rows;                          // the row-by-row look (see Rows)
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
        public float CapPeak { get { return capPeak; } }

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
            if (TitleChanged != null) TitleChanged(this, EventArgs.Empty);
        }

        public event EventHandler TitleChanged;

        // Rows: the name column's width in pixels, the same for every channel so the sliders line
        // up (MixerForm.FitTitles). 0 means the default, 150 at 100%.
        public int RowTitleWidth
        {
            get { return rowTitleWidth > 0 ? rowTitleWidth : Px(150); }
            set
            {
                if (value == rowTitleWidth) return;
                rowTitleWidth = value;
                if (rows) Invalidate();
            }
        }
        int rowTitleWidth;

        // The width the title needs on one line, as drawn.
        public int TitleTextWidth()
        {
            return TextRenderer.MeasureText(title, Font, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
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
            float next;
            if (v >= shownPeak) { next = v; barHold = BarHoldTicks; }
            else if (barHold > 0) { next = shownPeak; barHold--; }
            else next = Math.Max(v, shownPeak - MeterFallPerTick);
            float cap = capPeak;
            if (next >= cap)
            {
                cap = next;
                capHold = CapHoldTicks;
                capSpeed = 0f;
            }
            else if (capHold > 0) capHold--;
            else
            {
                capSpeed += CapGravityPerTick;
                cap = Math.Max(next, cap - capSpeed);
            }
            bool changed = Math.Abs(next - shownPeak) >= 0.001f || CapSegment(cap) != CapSegment(capPeak) || (cap == 0f) != (capPeak == 0f);
            shownPeak = next;
            capPeak = cap;
            if (changed) Invalidate(MeterRect());
        }

        // Empties the meter at once, so a reopened window does not show an old level falling.
        public void ClearPeak()
        {
            if (shownPeak == 0f && capPeak == 0f) return;
            shownPeak = capPeak = capSpeed = 0f;
            capHold = barHold = 0;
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
            if (notPlaying) return;
            muted = !muted;
            Invalidate();
            if (MuteEdited != null) MuteEdited(this, EventArgs.Empty);
        }

        // ---- layout ----
        // Columns (the default): icon and name on top, a vertical slider with its meter beside it,
        // the number and the mute button at the bottom. Rows: one line of icon, name, horizontal
        // slider with its meter under it, the number and the mute button.

        public bool Rows
        {
            get { return rows; }
            set
            {
                if (value == rows) return;
                rows = value;
                fitTitle = null;
                Invalidate();
            }
        }

        public static int RowHeight() { return (int)Math.Round(56 * Dpi.Scale); }

        Rectangle IconRect()
        {
            int size = IconSize();
            return rows ? new Rectangle(Px(10), (Height - size) / 2, size, size)
                        : new Rectangle((Width - size) / 2, Px(10), size, size);
        }

        public static int IconSize() { return (int)Math.Round(32 * Dpi.Scale); }

        Rectangle TitleRect()
        {
            Rectangle ic = IconRect();
            if (rows) return new Rectangle(ic.Right + Px(10), 0, RowTitleWidth, Height);
            int lineH = Font.Height;
            return new Rectangle(Px(4), ic.Bottom + Px(6), Width - Px(8), lineH * 2);
        }

        Rectangle MuteRect()
        {
            int size = Px(32);
            return rows ? new Rectangle(Width - Px(8) - size, (Height - size) / 2, size, size)
                        : new Rectangle((Width - size) / 2, Height - Px(8) - size, size, size);
        }

        Rectangle PercentRect()
        {
            Rectangle m = MuteRect();
            if (rows) return new Rectangle(m.Left - Px(4) - Px(36), 0, Px(36), Height);
            int h = Font.Height;
            return new Rectangle(0, m.Top - Px(4) - h, Width, h);
        }

        int ThumbSize { get { return Px(16); } }

        // Where the track starts (0%) and ends (100%) along the slider, and where it sits across it.
        int TrackStart
        {
            get
            {
                if (rows) return TitleRect().Right + Px(12) + ThumbSize / 2;
                return Math.Max(SliderTop + Px(20), PercentRect().Top - Px(6)) - ThumbSize / 2;
            }
        }

        int TrackEnd
        {
            get
            {
                if (rows) return Math.Max(TrackStart + Px(20), PercentRect().Left - Px(8) - ThumbSize / 2);
                return SliderTop + ThumbSize / 2;
            }
        }

        int SliderTop { get { return TitleRect().Bottom + Px(8); } }
        int TrackAcross { get { return rows ? Height / 2 - Px(3) : Width / 2 - Px(6); } }   // the track's centre line
        int TrackLength { get { return Math.Max(1, Math.Abs(TrackEnd - TrackStart)); } }

        // Columns: a column beside the track. Rows: a strip under the track.
        public Rectangle MeterRect()
        {
            int a = Math.Min(TrackStart, TrackEnd);
            if (rows) return new Rectangle(a, TrackAcross + Px(8), TrackLength, Px(6));
            return new Rectangle(TrackAcross + Px(10), a, Px(6), TrackLength);
        }

        // The meter is a line of segments, so it cannot be taken for a second slider track.
        int SegmentHeight { get { return Math.Max(2, Px(3)); } }
        int SegmentGap { get { return Math.Max(1, Px(2)); } }
        public int MeterSegments { get { return Math.Max(1, (TrackLength + SegmentGap) / (SegmentHeight + SegmentGap)); } }
        public int LitSegments { get { return (int)Math.Round(MeterSegments * shownPeak); } }
        // The segment the cap is drawn on (counted from the meter's start), -1 when there is none.
        // It is never below the bar's top segment, since the cap never falls below the bar.
        int CapSegment(float cap) { return cap <= 0f ? -1 : Math.Max(0, (int)Math.Round(MeterSegments * cap) - 1); }
        public int CapSegmentShown { get { return CapSegment(capPeak); } }

        // The thumb's position along the slider for a level.
        int PosForPercent(int pct)
        {
            return TrackStart + (int)Math.Round((TrackEnd - TrackStart) * pct / 100.0);
        }

        public int PercentAt(Point p)
        {
            double v = ((rows ? p.X : p.Y) - TrackStart) / (double)(TrackEnd - TrackStart);
            return Math.Max(0, Math.Min(100, (int)Math.Round(v * 100)));
        }

        public Point SliderPoint(int pct)
        {
            return rows ? new Point(PosForPercent(pct), TrackAcross) : new Point(TrackAcross, PosForPercent(pct));
        }

        // An app that isn't playing (AppLevels): its icon and name greyed, no meter, the mute button
        // off; the slider still works and sets the level the app gets when it plays.
        public bool NotPlaying
        {
            get { return notPlaying; }
            set
            {
                if (value == notPlaying) return;
                notPlaying = value;
                if (value) { pressingMute = hoverMute = false; ClearPeak(); }
                Invalidate();
            }
        }
        bool notPlaying;

        // A hidden item shown by the eye button: faded towards the background.
        public bool Dimmed { get { return dimmed; } set { if (value == dimmed) return; dimmed = value; Invalidate(); } }
        bool dimmed;

        void Dim(Graphics g)
        {
            if (dimmed) using (SolidBrush b = new SolidBrush(Color.FromArgb(150, theme.Back))) g.FillRectangle(b, ClientRectangle);
        }

        // ---- dragging the channel to another place ----
        // Pressing on the icon or the name and moving starts it; the window shows where it will go
        // (ReorderMove) and moves it on release (ReorderDrop). Points are on the screen.
        public bool Reorderable;
        public event Action<ChannelStrip, Point> ReorderMove, ReorderDrop;
        public event Action<ChannelStrip> ReorderCancel;
        bool pressingHeader, reordering, hoverHeader;
        Point pressAt;

        bool OnHeader(Point p) { return IconRect().Contains(p) || TitleRect().Contains(p); }

        // The cue that a channel can be dragged: six faint dots, above the icon in columns and at the
        // left edge in rows, shown while the pointer is on the channel and a little brighter on the
        // icon or name, where the move cursor shows too.
        Rectangle GripRect()
        {
            int dot = Px(2), pitch = Px(4);
            int longSide = 2 * pitch + dot, shortSide = pitch + dot;
            return rows ? new Rectangle(Px(2), (Height - longSide) / 2, shortSide, longSide)
                        : new Rectangle((Width - longSide) / 2, Px(2), longSide, shortSide);
        }

        public bool GripShown { get { return Reorderable && Enabled && (hover || reordering); } }
        public bool GripBright { get { return GripShown && (hoverHeader || reordering); } }

        void DrawGrip(Graphics g)
        {
            if (!GripShown) return;
            Rectangle r = GripRect();
            int dot = Px(2), pitch = Px(4);
            Color c = GripBright ? theme.SubText : Color.FromArgb(110, theme.SubText);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;   // crisp squares, not blurred dots
            using (SolidBrush b = new SolidBrush(c))
                for (int x = r.Left; x + dot <= r.Right; x += pitch)
                    for (int y = r.Top; y + dot <= r.Bottom; y += pitch)
                        g.FillRectangle(b, x, y, dot, dot);
            g.SmoothingMode = old;
        }

        void SetHoverHeader(bool on)
        {
            if (on == hoverHeader) return;
            hoverHeader = on;
            Cursor = on ? Cursors.SizeAll : Cursors.Default;
            Invalidate(GripRect());
        }

        // Where the name is drawn, for the box that edits it.
        public Rectangle TitleBounds { get { return TitleRect(); } }

        // The name is being edited in a box over it, so it is not drawn.
        public bool Editing { get { return editing; } set { if (value == editing) return; editing = value; Invalidate(); } }
        bool editing;

        public Point MuteButtonCenter() { Rectangle r = MuteRect(); return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }

        bool OnSlider(Point p)
        {
            int half = Math.Max(Px(20), ThumbSize);
            int lo = Math.Min(TrackStart, TrackEnd) - ThumbSize, hi = Math.Max(TrackStart, TrackEnd) + ThumbSize;
            int along = rows ? p.X : p.Y, across = rows ? p.Y : p.X;
            return along >= lo && along <= hi && Math.Abs(across - TrackAcross) <= half + Px(8);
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
                if (Enabled && !notPlaying) g.DrawImage(icon, ir);
                else DrawGreyed(g, icon, ir);
            }

            // Columns: two lines, broken between words. A word too long for a line would be split
            // mid-word, so such a title gets one line with "..." instead. Rows: one line.
            Rectangle tr = TitleRect();
            TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            if (rows) flags |= TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            else
            {
                flags |= TextFormatFlags.HorizontalCenter | TextFormatFlags.Top;
                flags |= WordsFit(tr.Width) ? TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl : TextFormatFlags.SingleLine;
            }
            if (!Editing) TextRenderer.DrawText(g, title, Font, tr, Enabled && !notPlaying ? theme.Text : theme.SubText, flags);
            DrawGrip(g);

            if (!Enabled) { Dim(g); return; }

            int tw = Px(4), across = TrackAcross, start = TrackStart, end = TrackEnd;
            int pos = PosForPercent(percent);
            Color fill = muted || levelLocked ? theme.SubText : theme.Accent;
            Rectangle track = rows ? new Rectangle(start, across - tw / 2, end - start, tw)
                                   : new Rectangle(across - tw / 2, end, tw, start - end);
            Rectangle filled = rows ? new Rectangle(start, across - tw / 2, pos - start, tw)
                                    : new Rectangle(across - tw / 2, pos, tw, start - pos);
            using (SolidBrush b = new SolidBrush(theme.Track)) FillRound(g, b, track, tw / 2);
            using (SolidBrush b = new SolidBrush(fill)) FillRound(g, b, filled, tw / 2);

            // The segments are drawn crisp: anti-aliased, their edges would spill half a pixel outside
            // MeterRect, which is all a meter update repaints, and a segment going dark would leave
            // a slit of its old color there.
            Rectangle mr = MeterRect();
            int lit = LitSegments, capAt = CapSegmentShown, sh = SegmentHeight, pitch = sh + SegmentGap;
            g.SmoothingMode = SmoothingMode.None;
            using (SolidBrush on = new SolidBrush(muted ? theme.SubText : theme.Meter))
            using (SolidBrush capBrush = new SolidBrush(muted ? theme.Text : theme.MeterCap))
            using (SolidBrush off = new SolidBrush(theme.MeterOff))
                for (int i = 0; i < MeterSegments; i++)
                {
                    SolidBrush b = i == capAt ? capBrush : i < lit ? on : off;
                    if (rows) g.FillRectangle(b, mr.X + i * pitch, mr.Y, sh, mr.Height);
                    else g.FillRectangle(b, mr.X, mr.Bottom - i * pitch - sh, mr.Width, sh);
                }
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath thumb = ThumbPath(SliderPoint(percent)))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, thumb);
                using (Pen p = new Pen(hover || Focused ? theme.Hover : theme.Back, 1f)) g.DrawPath(p, thumb);
            }

            TextRenderer.DrawText(g, percent.ToString(), Font, PercentRect(), muted || levelLocked ? theme.SubText : theme.Text,
                (rows ? TextFormatFlags.Right : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            Rectangle mute = MuteRect();
            if (notPlaying)
            {
                TextRenderer.DrawText(g, Glyph(), glyphFont, mute, Color.FromArgb(110, theme.SubText),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                Dim(g);
                DrawFocusCue(g);
                return;
            }
            if (hoverMute || pressingMute)
                using (SolidBrush b = new SolidBrush(pressingMute ? theme.Track : Blend(theme.Hover, theme.Track)))
                    FillRound(g, b, mute, Px(4));
            TextRenderer.DrawText(g, Glyph(), glyphFont, mute, muted ? theme.Muted : theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

            Dim(g);
            DrawFocusCue(g);
        }

        void DrawFocusCue(Graphics g)
        {
            if (!Focused || !ShowFocusCues) return;
            Rectangle fr = new Rectangle(Px(2), Px(2), Width - Px(4) - 1, Height - Px(4) - 1);
            using (Pen p = new Pen(theme.Focus, 1f) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, fr);
        }

        // The icon faded towards the background, as a disabled control's.
        void DrawGreyed(Graphics g, Image img, Rectangle r)
        {
            using (System.Drawing.Imaging.ImageAttributes a = new System.Drawing.Imaging.ImageAttributes())
            {
                float[][] m = {
                    new float[] { 0.3f, 0.3f, 0.3f, 0, 0 }, new float[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                    new float[] { 0.11f, 0.11f, 0.11f, 0, 0 }, new float[] { 0, 0, 0, 0.45f, 0 }, new float[] { 0, 0, 0, 0, 1 } };
                a.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(m));
                g.DrawImage(img, r, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, a);
            }
        }

        // The thumb, like the Windows trackbar's: a flat bar across the track with a pointed end
        // aimed at the meter (right in columns, down in rows), centred on the level's position c.
        GraphicsPath ThumbPath(Point c)
        {
            float back = Px(9), body = Px(4), tip = Px(9), half = Px(5);   // across: back edge, body end, tip; along: half width
            PointF[] across = { new PointF(-back, -half), new PointF(body, -half), new PointF(tip, 0), new PointF(body, half), new PointF(-back, half) };
            PointF[] pts = new PointF[across.Length];
            for (int i = 0; i < across.Length; i++)
                pts[i] = rows ? new PointF(c.X + across[i].Y, c.Y + across[i].X) : new PointF(c.X + across[i].X, c.Y + across[i].Y);
            GraphicsPath path = new GraphicsPath();
            path.AddPolygon(pts);
            return path;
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

        // A double-click anywhere but on the slider and the mute button (the window brings the app
        // forward). Counted here, since quick clicks on the slider and mute must each count as one.
        public event Action<ChannelStrip> DoubleClicked;
        int lastClickAt;
        Point lastClickPoint;
        bool clickPending;

        bool SecondClick(Point p)
        {
            Size d = SystemInformation.DoubleClickSize;
            bool second = clickPending && unchecked(Environment.TickCount - lastClickAt) <= SystemInformation.DoubleClickTime &&
                          Math.Abs(p.X - lastClickPoint.X) <= d.Width / 2 && Math.Abs(p.Y - lastClickPoint.Y) <= d.Height / 2;
            clickPending = !second;
            lastClickAt = Environment.TickCount;
            lastClickPoint = p;
            return second;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Enabled) return;
            if (CanFocus) Focus();
            bool onControl = MuteRect().Contains(e.Location) || (!levelLocked && OnSlider(e.Location));
            if (onControl) clickPending = false;
            else if (SecondClick(e.Location) && DoubleClicked != null)
            {
                DoubleClicked(this);
                return;
            }
            if (MuteRect().Contains(e.Location))
            {
                pressingMute = true;
                Capture = true;
                Invalidate(MuteRect());
                return;
            }
            if (Reorderable && OnHeader(e.Location))
            {
                pressingHeader = true;
                pressAt = e.Location;
                Capture = true;
                return;
            }
            if (!levelLocked && OnSlider(e.Location))
            {
                dragging = true;
                Capture = true;
                PointerAt(e.Location);
                UserSetPercent(PercentAt(e.Location));
            }
        }

        // The pointer is on the slider, or dragging it: the window keeps the tooltip away meanwhile.
        public bool PointerOnSlider { get { return pointerOnSlider; } }
        public event EventHandler SliderHoverChanged;
        bool pointerOnSlider;

        internal void PointerAt(Point p)
        {
            bool on = dragging || (!pressingHeader && ClientRectangle.Contains(p) && !levelLocked && OnSlider(p));
            if (on == pointerOnSlider) return;
            pointerOnSlider = on;
            if (SliderHoverChanged != null) SliderHoverChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointerAt(e.Location);
            if (pressingHeader)
            {
                Size d = SystemInformation.DragSize;
                if (!reordering && (Math.Abs(e.X - pressAt.X) > d.Width || Math.Abs(e.Y - pressAt.Y) > d.Height))
                {
                    reordering = true;
                    Cursor = Cursors.SizeAll;
                    Invalidate(GripRect());
                }
                if (reordering && ReorderMove != null) ReorderMove(this, PointToScreen(e.Location));
                return;
            }
            if (dragging)
            {
                int pct = PercentAt(e.Location);
                if (pct != percent) UserSetPercent(pct);
                return;
            }
            SetHoverHeader(Reorderable && Enabled && !Editing && OnHeader(e.Location));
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
            if (pressingHeader)
            {
                bool moved = reordering;
                pressingHeader = reordering = false;
                Capture = false;
                hoverHeader = false;
                Cursor = Cursors.Default;
                Invalidate();
                if (moved) clickPending = false;   // a drag is not the first half of a double-click
                if (moved && ReorderDrop != null) ReorderDrop(this, PointToScreen(e.Location));
                return;
            }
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
            PointerAt(e.Location);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                if (pressingHeader)
                {
                    bool moved = reordering;
                    pressingHeader = reordering = false;
                    hoverHeader = false;
                    Cursor = Cursors.Default;
                    Invalidate();
                    if (moved && ReorderCancel != null) ReorderCancel(this);
                }
                dragging = false;
                if (pressingMute) { pressingMute = false; Invalidate(MuteRect()); }
                PointerAt(PointToClient(Cursor.Position));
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
            SetHoverHeader(false);
            PointerAt(new Point(-1, -1));
            Invalidate();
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
            // The arrows along the slider change the level; the others move between channels.
            Keys up = rows ? Keys.Right : Keys.Up, down = rows ? Keys.Left : Keys.Down;
            Keys back = rows ? Keys.Up : Keys.Left, next = rows ? Keys.Down : Keys.Right;
            if (e.KeyCode == up) UserSetPercent(percent + 1);
            else if (e.KeyCode == down) UserSetPercent(percent - 1);
            else if (e.KeyCode == back) { if (Parent != null) Parent.SelectNextControl(this, false, true, true, false); }
            else if (e.KeyCode == next) { if (Parent != null) Parent.SelectNextControl(this, true, true, true, false); }
            else switch (e.KeyCode)
            {
                case Keys.PageUp: UserSetPercent(percent + 10); break;
                case Keys.PageDown: UserSetPercent(percent - 10); break;
                case Keys.Home: UserSetPercent(100); break;
                case Keys.End: UserSetPercent(0); break;
                case Keys.Space: case Keys.M: UserToggleMute(); break;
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
