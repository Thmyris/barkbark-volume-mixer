// The mixer window: output device picker on top, the device's own channel on the left, one
// channel per app on the right (scrolling sideways when they do not fit).
using System;
using BarkBark;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BarkBarkMixer
{
    public sealed class MixerForm : Form, IMessageFilter
    {
        public static string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BarkBarkVolumeMixer");
        // Tests: never take the foreground, and keep the window off-screen.
        public static bool TestMode;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessageW(string name);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindowW(string cls, string title);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        // Posted by a second copy of the program to ask this one to come to the front.
        public static readonly int ShowMessage = RegisterWindowMessageW("BarkBarkVolumeMixer.Show.v1");
        // Sent by Explorer when the taskbar is created again (after Explorer restarts).
        static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        static readonly int ProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;

        public const int TickMs = 33;          // levels and meters, about 30 times a second
        const int SessionEvery = 8;     // app list about 4 times a second
        const int DeviceEvery = 30;     // device list about once a second
        const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;
        const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
        const string FallbackDeviceIcon = @"%SystemRoot%\System32\mmres.dll,-3010";

        readonly Mixer mixer;
        readonly IconCache icons = new IconCache();
        Theme theme;
        readonly Timer timer = new Timer();
        // While a locked device is turned down, its watch is checked every 2 s, also while hidden
        // (Mixer.RefreshGains): a device that comes back after being unplugged gets its level again.
        readonly Timer gainTimer = new Timer();
        readonly Timer updateTimer = new Timer();
        ToolStripMenuItem updateItem;
        Updater.Release pendingRelease;   // a newer release found by the daily check, not yet answered
        bool updateBusy;
        int tick;

        readonly Panel topBar = new Panel();
        readonly List<DeviceTile> tiles = new List<DeviceTile>();   // one per output device, in the list's order
        readonly Panel tileStrip = new Panel();   // holds the tiles; they scroll sideways in it when they don't fit
        readonly ScrollArrow leftArrow, rightArrow;   // over the strip's ends while more tiles are that way
        readonly Panel tileDropMark = new Panel();   // where a dragged tile would go
        int tileScroll;   // how far the tiles are scrolled, in pixels
        string tileShownId;   // the device shown when the tiles were last laid out
        readonly LookButton lookButton;
        readonly HiddenButton hiddenButton;
        readonly NamesButton namesButton;
        readonly AutoHideButton autoHideButton;
        readonly RestingButton restingButton;
        bool showResting;   // the recent-apps button is on: apps that aren't playing show, greyed (AppLevels)
        bool autoHide;   // the auto-hide button is on
        int autoHiddenAt = Environment.TickCount - 100000;
        bool eyeShown, namesShown;   // whether those two buttons are in the top bar
        readonly Panel body = new Panel();
        readonly Panel deviceCol = new Panel();
        readonly Label deviceHeader = new Label();
        readonly ChannelStrip deviceStrip;
        readonly Panel separator = new Panel();
        readonly Panel appsCol = new Panel();
        readonly Label appsHeader = new Label();
        readonly Panel viewport = new Panel();
        readonly HScrollBar hbar = new HScrollBar();   // the column look's sideways scroll
        readonly VScrollBar vbar = new VScrollBar();   // the row look's scroll
        readonly ToolTip tips = new ToolTip();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        ToolStripMenuItem startItem;
        int deactivatedAt = Environment.TickCount - 100000;
        bool inFrontAtTrayClick;
        bool loaded;   // shown at least once (Load has run)
        System.Threading.EventWaitHandle exitEvent;
        System.Threading.RegisteredWaitHandle exitWait;

        readonly Dictionary<string, ChannelStrip> strips = new Dictionary<string, ChannelStrip>();
        readonly List<ChannelStrip> order = new List<ChannelStrip>();
        // Rows stay put while the window is open (see SyncStrips): channels that ended keep their
        // greyed row, and each row's order key lets a channel coming back take its row again.
        readonly HashSet<ChannelStrip> ended = new HashSet<ChannelStrip>();
        readonly Dictionary<ChannelStrip, string> stripOrderKey = new Dictionary<ChannelStrip, string>();
        // Rows of apps that aren't playing, shown by the recent-apps button, and every row's app (AppLevels).
        public const int MaxResting = 10;
        readonly HashSet<ChannelStrip> resting = new HashSet<ChannelStrip>();
        readonly Dictionary<ChannelStrip, string> stripAppKey = new Dictionary<ChannelStrip, string>();
        readonly Dictionary<string, string> appKeys = new Dictionary<string, string>();   // Mixer.AppKey by channel key and name
        readonly HashSet<string> lastPlaying = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool restingHiddenAny;   // a hidden app is among the ones that aren't playing
        const string RestingPrefix = "resting:";
        bool arrange = true;     // the next SyncStrips puts the channels in the saved order
        string syncedDevice;     // the device SyncStrips last showed
        readonly LoopbackFilter loopbackFilter = new LoopbackFilter();
        readonly Dictionary<Control, string> tipText = new Dictionary<Control, string>();
        bool rowsLook;   // the row look; saved in settings.txt
        bool userSized;
        bool userMoved;
        bool placing;   // true while the form itself sets Bounds, so OnLocationChanged ignores it
        bool allowClose;   // true only for intentional exits (confirmed Exit, install/update, no taskbar)
        Size sizeAtResizeBegin;

        public int ShowRequests;   // how often another copy asked this one to come forward
        // Started by "Start with Windows" (/tray): only the tray icon shows until it is opened.
        public bool StartHidden;

        public MixerForm()
        {
            mixer = new Mixer();
            theme = Theme.Current();
            deviceStrip = new ChannelStrip(theme);
            lookButton = new LookButton(theme);
            hiddenButton = new HiddenButton(theme);
            namesButton = new NamesButton(theme);
            autoHideButton = new AutoHideButton(theme);
            restingButton = new RestingButton(theme);
            leftArrow = new ScrollArrow(theme, false);
            rightArrow = new ScrollArrow(theme, true);
            rowsLook = Settings.LoadRows();

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Font = SystemFonts.MessageBoxFont;
            Text = App.Name;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            Icon = OwnIcon(0);

            hbar.HandleCreated += delegate { theme.ApplyControl(hbar, "DarkMode_Explorer"); };
            vbar.HandleCreated += delegate { theme.ApplyControl(vbar, "DarkMode_Explorer"); };
            lookButton.Click += delegate { SetLook(!rowsLook); };
            lookButton.TabIndex = 100;
            topBar.Controls.Add(lookButton);
            autoHide = Settings.LoadAutoHide();
            autoHideButton.On = autoHide;
            autoHideButton.TabIndex = 101;
            autoHideButton.Click += delegate { SetAutoHide(!autoHide); };
            topBar.Controls.Add(autoHideButton);
            showResting = Settings.Get("resting") == "on";
            restingButton.On = showResting;
            restingButton.TabIndex = 97;
            restingButton.Click += delegate { SetShowResting(!showResting); };
            topBar.Controls.Add(restingButton);
            hiddenButton.Visible = false;
            hiddenButton.TabIndex = 99;
            hiddenButton.Click += delegate { SetShowHidden(!showHidden); };
            topBar.Controls.Add(hiddenButton);
            namesButton.Visible = false;
            namesButton.TabIndex = 98;
            namesButton.Click += delegate { SetShowOriginalNames(!showOriginal); };
            topBar.Controls.Add(namesButton);
            tileStrip.TabIndex = 0;
            topBar.Controls.Add(tileStrip);
            tileDropMark.Visible = false;
            tileStrip.Controls.Add(tileDropMark);
            foreach (ScrollArrow a in new ScrollArrow[] { leftArrow, rightArrow })
            {
                ScrollArrow arrow = a;
                arrow.Visible = false;
                arrow.Click += delegate { ScrollTiles(arrow.PointsRight ? TilePitch : -TilePitch); };
                topBar.Controls.Add(arrow);
                arrow.BringToFront();
            }
            topBar.Dock = DockStyle.Top;
            topBar.TabIndex = 0;
            topBar.Resize += delegate { LayoutTopBar(); };

            deviceHeader.Text = "Device";
            appsHeader.Text = "Applications";
            foreach (Label h in new Label[] { deviceHeader, appsHeader })
            {
                h.Dock = DockStyle.Top;
                h.TextAlign = ContentAlignment.MiddleLeft;
            }

            deviceStrip.Dock = DockStyle.Fill;
            deviceStrip.VolumeEdited += delegate { mixer.SetMasterVolume(deviceStrip.Percent / 100f); };
            deviceStrip.MuteEdited += delegate { mixer.SetMasterMute(deviceStrip.Muted); };
            deviceStrip.SliderHoverChanged += delegate { ApplyTip(deviceStrip); };
            deviceStrip.TitleChanged += delegate { FitTitles(); };
            deviceCol.Controls.Add(deviceStrip);
            deviceCol.Controls.Add(deviceHeader);
            deviceCol.TabIndex = 1;   // docked left (columns) or on top (rows) by ApplyLook

            separator.Paint += PaintSeparator;

            // The viewport and scroll bar are placed by LayoutStrips, not docked: the bar's coming
            // and going changes the viewport's height inside a layout pass, which docking applies late.
            hbar.Visible = false;
            hbar.ValueChanged += delegate { LayoutStrips(); };
            vbar.Visible = false;
            vbar.ValueChanged += delegate { LayoutStrips(); };
            appsCol.Resize += delegate { LayoutStrips(); };
            appsCol.Controls.Add(viewport);
            dropMark.Visible = false;
            viewport.Controls.Add(dropMark);
            appsCol.Controls.Add(hbar);
            appsCol.Controls.Add(vbar);
            appsCol.Controls.Add(appsHeader);
            appsCol.Dock = DockStyle.Fill;
            appsCol.TabIndex = 2;

            // Docking runs from the last added control to the first.
            body.Controls.Add(appsCol);
            body.Controls.Add(separator);
            body.Controls.Add(deviceCol);
            body.Dock = DockStyle.Fill;
            body.TabIndex = 1;
            Controls.Add(body);
            Controls.Add(topBar);
            SetUpTray();
            deviceStrip.ContextMenuStrip = DeviceMenu(delegate { return mixer.Device != null ? mixer.Device.Id : null; });

            ApplyLook();
            ApplyColors();
            ResumeLayout(true);

            timer.Interval = TickMs;
            timer.Tick += delegate { OnTick(); };
            gainTimer.Interval = 2000;
            gainTimer.Tick += delegate
            {
                if (!mixer.Gains.AnyDown) return;
                try { mixer.RefreshGains(); } catch (Exception ex) { Log.Write(ex); }
            };
            gainTimer.Start();
            // The first look a minute after starting, then every hour whether a day has passed.
            updateTimer.Interval = 60 * 1000;
            updateTimer.Tick += delegate
            {
                updateTimer.Interval = 60 * 60 * 1000;
                AutoCheckForUpdate();
            };
            if (!TestMode) updateTimer.Start();
            tray.BalloonTipClicked += delegate { if (pendingRelease != null) AskAndUpdate(pendingRelease); };
            ExitForUpdate = ForceClose;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            Application.AddMessageFilter(this);

            mixer.PollDevices();
            RefreshDeviceUi();
            SyncStrips();
            UpdateLevels();
        }

        // ---- test and diagnostics access ----

        internal Mixer Mixer { get { return mixer; } }
        internal ChannelStrip DeviceStrip { get { return deviceStrip; } }
        internal List<DeviceTile> DeviceTiles { get { return new List<DeviceTile>(tiles); } }
        internal LookButton LookSwitch { get { return lookButton; } }
        internal NamesButton NamesSwitch { get { return namesButton; } }
        internal bool NamesSwitchShown { get { return namesShown; } }
        internal bool EyeShown { get { return eyeShown; } }
        internal Panel TileStrip { get { return tileStrip; } }
        internal ScrollArrow LeftArrow { get { return leftArrow; } }
        internal ScrollArrow RightArrow { get { return rightArrow; } }
        internal int TileScroll { get { return tileScroll; } }
        internal bool TileDropMarkShown { get { return tileDropMark.Visible; } }
        internal bool RowsLook { get { return rowsLook; } }
        internal VScrollBar RowScrollBar { get { return vbar; } }
        internal List<ChannelStrip> Strips { get { return new List<ChannelStrip>(order); } }
        internal Panel Viewport { get { return viewport; } }
        internal HScrollBar ScrollBar { get { return hbar; } }
        internal NotifyIcon Tray { get { return tray; } }
        internal ContextMenuStrip TrayMenu { get { return trayMenu; } }
        internal bool Polling { get { return timer.Enabled; } }
        internal int Ticks { get { return tick; } }

        internal ChannelStrip StripFor(string key)
        {
            ChannelStrip s;
            return strips.TryGetValue(key, out s) ? s : null;
        }

        // Everything a timer tick does, at once.
        internal void PollNow()
        {
            bool devices = mixer.PollDevices();
            if (devices) RefreshDeviceUi();
            mixer.PollSessions();
            SyncStrips();
            UpdateLevels();
        }

        // Sets the Windows default output device. The tests replace it, so they never change the
        // user's real default.
        internal static Func<string, bool> SetDefaultDevice = CoreAudio.SetDefaultDevice;

        // A click on a device tile: that device becomes the Windows default, as in the taskbar's
        // device list, and is shown. When Windows refuses, it is only shown.
        internal void TilePicked(string id)
        {
            if (mixer.Find(id) == null) return;
            if (id != mixer.DefaultId)
            {
                if (SetDefaultDevice(id))
                    try { mixer.PollDevices(); } catch (Exception ex) { Log.Write(ex); }   // reads the new default
                else Log.Write(new InvalidOperationException("Windows did not make " + id + " the default device"));
            }
            PickDevice(id);
        }

        // Shows a device without changing the Windows default.
        internal void PickDevice(string id)
        {
            if (mixer.Find(id) == null) return;
            try
            {
                mixer.Select(id);
                RefreshDeviceUi();
                SyncStrips();
                UpdateLevels();
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        // ---- sizes and colors ----

        float S { get { return Dpi.Scale; } }
        int Px(float v) { return (int)Math.Round(v * S); }
        int StripWidth { get { return Px(92); } }

        int ColumnsHeight { get { return Px(506); } }   // the column look's window height, less the scroll bar's room

        void ApplySizes()
        {
            topBar.Height = DeviceTile.TileSize().Height + Px(12);
            deviceHeader.Height = appsHeader.Height = Font.Height + Px(10);
            deviceHeader.Padding = appsHeader.Padding = new Padding(Px(8), 0, 0, 0);
            if (rowsLook)
            {
                deviceCol.Height = deviceHeader.Height + ChannelStrip.RowHeight();
                separator.Height = Px(9);
            }
            else
            {
                deviceCol.Width = StripWidth;
                separator.Width = Px(9);
            }
            LayoutTopBar();
            int frameW = Width - ClientSize.Width, frameH = Height - ClientSize.Height;
            MinimumSize = rowsLook
                ? new Size(Px(420) + frameW,   // the device tiles scroll when they don't fit
                           topBar.Height + deviceCol.Height + separator.Height + appsHeader.Height + ChannelStrip.RowHeight() + frameH)
                : new Size(deviceCol.Width + separator.Width + StripWidth + frameW, topBar.Height + Px(286) + frameH);
        }

        // Columns: the device on the left, apps side by side, scrolling sideways. Rows: the device
        // on top, apps one under the other, scrolling down.
        void ApplyLook()
        {
            deviceCol.Dock = rowsLook ? DockStyle.Top : DockStyle.Left;
            separator.Dock = rowsLook ? DockStyle.Top : DockStyle.Left;
            deviceCol.Padding = Padding.Empty;
            deviceStrip.Rows = rowsLook;
            foreach (ChannelStrip s in strips.Values) s.Rows = rowsLook;
            UpdateMoveItems(order);
            lookButton.RowsShown = rowsLook;
            SetTip(lookButton, lookButton.Tip);
            SetTip(autoHideButton, autoHideButton.Tip);
            SetTip(restingButton, restingButton.Tip);
            ApplySizes();
            LayoutStrips();
            separator.Invalidate();
        }

        // The look button: switches the look, keeps the window's centre, and remembers the choice.
        internal void SetLook(bool rows)
        {
            if (rows == rowsLook) return;
            rowsLook = rows;
            Settings.SaveRows(rows);
            ApplyLook();
            userSized = false;
            Refit();
        }

        void ApplyColors()
        {
            BackColor = theme.Back;
            ForeColor = theme.Text;
            foreach (Control c in new Control[] { topBar, body, deviceCol, appsCol, viewport, separator })
                c.BackColor = theme.Back;
            deviceHeader.ForeColor = appsHeader.ForeColor = theme.SubText;
            deviceStrip.SetTheme(theme);
            foreach (ChannelStrip s in strips.Values) s.SetTheme(theme);
            foreach (DeviceTile t in tiles) t.SetTheme(theme);
            lookButton.SetTheme(theme);
            hiddenButton.SetTheme(theme);
            namesButton.SetTheme(theme);
            autoHideButton.SetTheme(theme);
            restingButton.SetTheme(theme);
            leftArrow.SetTheme(theme);
            rightArrow.SetTheme(theme);
            tileStrip.BackColor = theme.Back;
            trayMenu.Renderer = theme.MenuRenderer();
            foreach (ToolStripItem i in trayMenu.Items) i.ForeColor = theme.Text;
            foreach (ContextMenuStrip m in menus) ColorMenu(m);
            if (IsHandleCreated) theme.ApplyTitleBar(Handle);
            theme.ApplyControl(hbar, "DarkMode_Explorer");
            theme.ApplyControl(vbar, "DarkMode_Explorer");
            separator.Invalidate();
        }

        void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    theme = Theme.Current();
                    ApplyColors();
                    Invalidate(true);
                });
            }
            catch (InvalidOperationException) { }   // closing
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            theme.ApplyTitleBar(Handle);
            if (exitEvent == null) ListenForExitRequest();
            if (watch == null) StartSessionWatch();
        }

        // A hidden start still makes the window's handle, so a second start (ShowMessage), Explorer's
        // TaskbarCreated and the exit request all reach it. Load runs on the first real show.
        protected override void SetVisibleCore(bool value)
        {
            if (value && StartHidden)
            {
                StartHidden = false;
                if (!IsHandleCreated) CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override bool ShowWithoutActivation { get { return TestMode; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (TestMode) cp.ExStyle |= 0x08000000 | 0x80;   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
                return cp;
            }
        }

        List<Control> TopBarButtons()
        {
            List<Control> btns = new List<Control>(5);
            if (namesShown) btns.Add(namesButton);
            if (eyeShown) btns.Add(hiddenButton);
            btns.Add(restingButton);
            btns.Add(lookButton);
            btns.Add(autoHideButton);
            return btns;
        }

        // The buttons sit at the right end in a 2x3 grid; the tiles fill the rest, scrolling sideways
        // when they don't fit (the arrows over the strip's ends, the wheel over the tiles, or Tab to a tile).
        void LayoutTopBar()
        {
            Size ts = DeviceTile.TileSize();
            int y = (topBar.Height - ts.Height) / 2;
            List<Control> btns = TopBarButtons();
            int btnW = lookButton.Width, btnH = lookButton.Height, gap = Px(4);
            int cols = Math.Min(3, (btns.Count + 1) / 2);
            int gridW = cols * btnW + (cols - 1) * gap;
            int gridH = 2 * btnH + gap;
            int gridX = topBar.ClientSize.Width - Px(8) - gridW;
            int gridY = (topBar.Height - gridH) / 2;
            int topCount = Math.Min(cols, btns.Count);
            int botCount = btns.Count - topCount;
            for (int i = 0; i < topCount; i++)
                btns[i].Location = new Point(gridX + i * (btnW + gap), gridY);
            for (int i = 0; i < botCount; i++)
                btns[topCount + i].Location = new Point(gridX + (cols - botCount + i) * (btnW + gap), gridY + btnH + gap);
            tileStrip.SetBounds(Px(8), y, Math.Max(0, gridX - Px(16)), ts.Height);
            tileScroll = Math.Max(0, Math.Min(MaxTileScroll, tileScroll));
            for (int i = 0; i < tiles.Count; i++) tiles[i].SetBounds(i * TilePitch - tileScroll, 0, ts.Width, ts.Height);
            int aw = ScrollArrow.ArrowWidth();
            leftArrow.SetBounds(tileStrip.Left, y, aw, ts.Height);
            rightArrow.SetBounds(tileStrip.Right - aw, y, aw, ts.Height);
            leftArrow.Visible = tileScroll > 0;
            rightArrow.Visible = tileScroll < MaxTileScroll;
        }

        int TilePitch { get { return DeviceTile.TileSize().Width + Px(4); } }
        int MaxTileScroll { get { return Math.Max(0, tiles.Count * TilePitch - Px(4) - tileStrip.Width); } }

        void ScrollTiles(int d)
        {
            int to = Math.Max(0, Math.Min(MaxTileScroll, tileScroll + d));
            if (to == tileScroll) return;
            tileScroll = to;
            LayoutTopBar();
        }

        // Scrolls the tiles so this one is clear of the arrows.
        void ScrollTileIntoView(DeviceTile t)
        {
            int aw = ScrollArrow.ArrowWidth();
            int lo = t.Left - aw, hi = t.Right + aw - tileStrip.Width;
            if (lo < 0) ScrollTiles(lo);
            else if (hi > 0) ScrollTiles(hi);
        }

        // The width the top bar needs to show every device tile, and the buttons.
        int TopBarWidth()
        {
            int count = 3 + (eyeShown ? 1 : 0) + (namesShown ? 1 : 0);
            int cols = Math.Min(3, (count + 1) / 2);
            int gridW = cols * lookButton.Width + (cols - 1) * Px(4);
            return Px(8) + tiles.Count * TilePitch + Px(8) + gridW + Px(8);
        }

        void PaintSeparator(object sender, PaintEventArgs e)
        {
            using (Pen p = new Pen(theme.Separator))
            {
                if (rowsLook) e.Graphics.DrawLine(p, Px(8), separator.Height / 2, separator.Width - Px(8), separator.Height / 2);
                else e.Graphics.DrawLine(p, separator.Width / 2, Px(8), separator.Width / 2, separator.Height - Px(8));
            }
        }

        // ---- window placement ----
        // Every time it opens, the window is sized to fit its channels and put in the middle of the
        // screen the pointer is on. While open it keeps fitting as apps come and go, around its
        // centre, until the user resizes it; the next open fits it again.

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplySizes();
            FitAndCenter();
            loaded = true;
            timer.Start();
        }

        void Place(Rectangle bounds)
        {
            bool was = placing;
            placing = true;
            try { Bounds = bounds; }
            finally { placing = was; }
        }

        void FitAndCenter()
        {
            userSized = false;
            userMoved = false;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size size = FitSize(wa);
            if (TestMode)
            {
                Place(new Rectangle(SystemInformation.VirtualScreen.Right + 200, 0, size.Width, size.Height));
                return;
            }
            Place(new Rectangle(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2, size.Width, size.Height));
            KeepOnScreen();
        }

        // The window grows to show this many app channels; more than that scroll.
        internal const int FittedChannels = 10;

        // Columns: wide enough for the channels (up to FittedChannels), up to 90% of the screen.
        // Rows: tall enough for them, up to 90% of the screen.
        Size FitSize(Rectangle wa)
        {
            int frameW = Width - ClientSize.Width, frameH = Height - ClientSize.Height;
            int fitted = Math.Max(1, Math.Min(FittedChannels, order.Count));
            if (rowsLook)
            {
                int content = topBar.Height + deviceCol.Height + separator.Height + appsHeader.Height +
                              fitted * ChannelStrip.RowHeight() + Px(4);
                int w = Math.Min(Math.Max(Px(560) + SystemInformation.VerticalScrollBarWidth, TopBarWidth()) + frameW, wa.Width * 9 / 10);
                int h = Math.Min(content + frameH, wa.Height * 9 / 10);
                return new Size(Math.Max(MinimumSize.Width, w), Math.Max(MinimumSize.Height, h));
            }
            int fixedW = deviceCol.Width + separator.Width + Px(4);
            int contentW = fixedW + fitted * StripWidth;
            int width = Math.Max(MinimumSize.Width, Math.Min(Math.Max(contentW, TopBarWidth()) + frameW, wa.Width * 9 / 10));
            // The room for the scroll bar under the channels is always there (see LayoutStrips), so
            // the window does not change height, and nothing moves, when the bar comes or goes.
            int height = ColumnsHeight + SystemInformation.HorizontalScrollBarHeight;
            return new Size(width, Math.Max(MinimumSize.Height, height));
        }

        void KeepOnScreen()
        {
            if (TestMode) return;
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            Rectangle b = Bounds;
            if (b.Width > wa.Width) b.Width = wa.Width;
            if (b.Height > wa.Height) b.Height = wa.Height;
            if (b.Right > wa.Right) b.X = wa.Right - b.Width;
            if (b.Bottom > wa.Bottom) b.Y = wa.Bottom - b.Height;
            if (b.X < wa.X) b.X = wa.X;
            if (b.Y < wa.Y) b.Y = wa.Y;
            Place(b);
        }

        // Grows or shrinks the window to fit, keeping its centre (or its top-left corner once moved),
        // unless the user resized it.
        internal void Refit() { Refit(false); }

        // keepCorner: keeps the top left corner instead, so the rows already there stay put on the
        // screen when a new one is added at the end, or when the device changes / user moved the window.
        void Refit(bool keepCorner)
        {
            if (userSized || WindowState != FormWindowState.Normal || !Visible) return;
            Size size = FitSize(Screen.FromRectangle(Bounds).WorkingArea);
            if (size == Size) return;
            Point c = new Point(Left + Width / 2, Top + Height / 2);
            Place((keepCorner || userMoved) ? new Rectangle(Left, Top, size.Width, size.Height)
                                            : new Rectangle(c.X - size.Width / 2, c.Y - size.Height / 2, size.Width, size.Height));
            KeepOnScreen();
        }

        protected override void OnLocationChanged(EventArgs e)
        {
            base.OnLocationChanged(e);
            if (loaded && Visible && !placing && WindowState == FormWindowState.Normal) userMoved = true;
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            base.OnResizeBegin(e);
            sizeAtResizeBegin = Size;
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (Size != sizeAtResizeBegin) userSized = true;
        }

        void ForceClose()
        {
            allowClose = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!allowClose && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                CloseToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            if (exitWait != null) exitWait.Unregister(null);
            if (exitEvent != null) exitEvent.Dispose();
            tray.Dispose();   // takes the icon off the taskbar now, not when the pointer next passes it
            Application.RemoveMessageFilter(this);
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            scanTimer.Stop();
            pendingScans.Clear();
            if (watch != null) { watch.Dispose(); watch = null; }
            if (scanner != null) { scanner.Dispose(); scanner = null; }
            mixer.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                timer.Dispose();
                gainTimer.Dispose();
                updateTimer.Dispose();
                scanTimer.Dispose();
                tips.Dispose();
                tray.Dispose();
                trayMenu.Dispose();
                foreach (ContextMenuStrip m in menus) m.Dispose();
                icons.Dispose();   // after the strips that draw these bitmaps
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && e.Modifiers == Keys.None && renameBox == null)   // while renaming, Esc cancels that
            {
                e.Handled = true;
                CloseToTray();
            }
        }

        // ---- tray icon ----
        // The X button, Alt+F4 and Esc hide the window and keep the program in the tray. Exit in
        // the tray menu ends it. WM_CLOSE from elsewhere (Task Manager, Windows shutting down)
        // still ends it.

        // ---- updates (Updater has the GitHub side) ----
        // The daily check, while the mixer runs (also in the tray), says so with a tray notification
        // rather than a window over whatever the user is doing; clicking it, or the tray menu's
        // "Update to version X", opens the offer. "Check for updates" asks at once. The tests answer
        // and record through these hooks instead of dialogs, and never close or update themselves.

        internal static Func<Updater.Release, string> AskUpdate = null;   // null: the update dialog
        internal static Action<string> Tell = delegate(string text) { MessageBox.Show(text, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Information); };
        internal static Func<string, bool> Confirm = delegate(string text)
        {
            return MessageBox.Show(text, App.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
        };
        internal static Func<string, bool> ConfirmExit = delegate(string text)
        {
            return MessageBox.Show(text, App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        };
        internal static Action<string> RunHelper = Updater.LaunchHelper;
        internal static string UpdateAppDir = Application.StartupPath;
        internal static bool RelaunchAfterUpdate = true, HelperVisible = true;
        internal Action ExitForUpdate;
        internal Updater.Release PendingRelease { get { return pendingRelease; } }
        internal ToolStripMenuItem UpdateItem { get { return updateItem; } }

        void AutoCheckForUpdate()
        {
            if (Updater.InSourceTree(UpdateAppDir) || Settings.Get("update.auto") == "off") return;
            long last;
            if (long.TryParse(Settings.Get("update.checked"), NumberStyles.Integer, CultureInfo.InvariantCulture, out last) &&
                DateTime.UtcNow.Ticks - last >= 0 && DateTime.UtcNow.Ticks - last < Updater.CheckEvery.Ticks) return;
            CheckForUpdate(false);
        }

        // manual: from the tray menu; says when there is nothing newer, or why it could not look.
        internal void CheckForUpdate(bool manual)
        {
            if (updateBusy)
            {
                if (manual) Tell("Already checking for an update.");
                return;
            }
            if (manual && Updater.InSourceTree(UpdateAppDir))
            {
                Tell("This copy runs from its source folder. Update it with git pull and build.ps1.");
                return;
            }
            updateBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                Updater.Release r = null;
                Exception error = null;
                try { r = Updater.FetchLatest(); }
                catch (Exception ex) { error = ex; }
                try { BeginInvoke((MethodInvoker)delegate { CheckDone(r, error, manual); }); }
                catch (InvalidOperationException) { }   // closing
            });
        }

        void CheckDone(Updater.Release r, Exception error, bool manual)
        {
            updateBusy = false;
            if (error != null)
            {
                if (manual) Tell("Could not check for updates:\n" + error.Message);
                else Log.Write(error);
                return;
            }
            Settings.Set("update.checked", DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
            if (!Updater.IsNewer(r.Tag, App.Version))
            {
                if (manual) Tell("You have the latest version (" + App.Version + ").");
                return;
            }
            if (manual) { AskAndUpdate(r); return; }
            if (Settings.Get("update.skipped") == r.Tag) return;
            pendingRelease = r;
            updateItem.Text = "Update to version " + r.Version;
            if (tray.Visible) tray.ShowBalloonTip(10000, App.Name, "Version " + r.Version + " is available. Click to see what's new.", ToolTipIcon.Info);
        }

        internal void AskAndUpdate(Updater.Release r)
        {
            string choice = AskUpdate != null ? AskUpdate(r) : AskWithDialog(r);
            if (choice == "later") return;
            pendingRelease = null;
            updateItem.Text = "Check for updates";
            if (choice == "skip") Settings.Set("update.skipped", r.Tag);
            else if (choice == "update") StartUpdate(r);
        }

        string AskWithDialog(Updater.Release r)
        {
            using (UpdateDialog d = new UpdateDialog(theme, r, Settings.Get("update.auto") != "off"))
            {
                d.Icon = Icon;
                d.ShowDialog(Visible ? this : null);
                Settings.Set("update.auto", d.AutoCheck ? "on" : "off");
                return d.Choice;
            }
        }

        // Downloads the installer (installed copy) or the new exe (standalone copy) in the background.
        // The release has no portable zip: a standalone copy is the one exe.
        void StartUpdate(Updater.Release r)
        {
            bool installed = Updater.Installed(UpdateAppDir);
            string name = installed ? Updater.SetupAsset : Updater.ExeName;
            Updater.Asset a = r.Find(name);
            if (a == null) { Tell("Version " + r.Version + " has no " + name + " to download."); return; }
            if (!installed && !Writable(UpdateAppDir))
            {
                Tell("The mixer cannot write to its own folder (" + UpdateAppDir + "), so it cannot update itself there.");
                return;
            }
            updateBusy = true;
            tray.Text = "Downloading version " + r.Version + "...";
            string folder = Updater.UpdateFolder;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                MethodInvoker done;
                try
                {
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
                    string path = Updater.Download(a, installed ? folder : Path.Combine(folder, "new"), null);
                    string newExe = installed ? null : path;
                    done = delegate { InstallUpdate(r, folder, installed ? path : null, newExe); };
                }
                catch (Exception ex)
                {
                    done = delegate
                    {
                        updateBusy = false;
                        tray.Text = App.Name;
                        Tell("Could not download version " + r.Version + ":\n" + ex.Message);
                    };
                }
                try { BeginInvoke(done); } catch (InvalidOperationException) { }
            });
        }

        // Downloaded: once agreed to, the helper starts and the mixer closes.
        void InstallUpdate(Updater.Release r, string folder, string setup, string newExe)
        {
            updateBusy = false;
            tray.Text = App.Name;
            string ask = "Version " + r.Version + " is downloaded.\n\nThe mixer will close, update itself and start again." +
                         (setup != null ? "\nWindows will ask you to allow the installer." : "");
            if (!Confirm(ask))
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
                return;
            }
            try
            {
                string script = Path.Combine(folder, "update.ps1");
                File.WriteAllText(script, Updater.HelperScript(ProcessId, UpdateAppDir, setup, newExe, r.Version, RelaunchAfterUpdate, HelperVisible),
                                  new System.Text.UTF8Encoding(true));
                RunHelper(script);
            }
            catch (Exception ex)
            {
                Tell("Could not start the update:\n" + ex.Message);
                return;
            }
            ExitForUpdate();
        }

        static bool Writable(string folder)
        {
            try
            {
                string probe = Path.Combine(folder, ".write-test-" + ProcessId);
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch (Exception) { return false; }
        }

        // ---- right-click menus ----
        // As in SndVol, they open Windows' own dialogs: a device's Properties (where it is renamed,
        // on the General tab), the Sound control panel, and its Sounds tab for System Sounds.

        readonly List<ContextMenuStrip> menus = new List<ContextMenuStrip>();

        // Starts "rundll32 shell32.dll,Control_RunDLL <args>", the way SndVol opens these dialogs.
        // The tests replace it, so they never open a dialog on the user's screen.
        internal static Action<string> OpenControlPanel = delegate(string args)
        {
            try { System.Diagnostics.Process.Start(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), "shell32.dll,Control_RunDLL " + args).Dispose(); }
            catch (Exception ex) { Log.Write(ex); }
        };

        internal static string DevicePropertiesArgs(string deviceId) { return "mmsys.cpl,," + deviceId + ",general"; }

        // id gives the device when the menu is used (the device channel follows the shown device).
        // A tile's menu also moves the tile.
        ContextMenuStrip DeviceMenu(Func<string> id) { return DeviceMenu(id, false); }

        ContextMenuStrip DeviceMenu(Func<string> id, bool tile)
        {
            ToolStripMenuItem props = new ToolStripMenuItem("Properties", null, delegate
            {
                string d = id();
                if (!string.IsNullOrEmpty(d)) OpenControlPanel(DevicePropertiesArgs(d));
            });
            props.Font = new Font(props.Font, FontStyle.Bold);
            ToolStripMenuItem hide = new ToolStripMenuItem("Hide", null, delegate
            {
                string d = id();
                if (!string.IsNullOrEmpty(d)) SetDeviceHidden(d, !HiddenDevices().Contains(d));
            });
            hide.Name = "hide";
            List<ToolStripItem> items = new List<ToolStripItem>();
            items.Add(props);
            items.Add(new ToolStripMenuItem("Sound control panel", null, delegate { OpenControlPanel("mmsys.cpl"); }));
            items.Add(new ToolStripSeparator());
            if (tile)
            {
                ToolStripMenuItem back = new ToolStripMenuItem("Move left", null, delegate { string d = id(); MoveDevice(d, TileIndex(d) - 1); });
                back.Name = "moveback";
                ToolStripMenuItem next = new ToolStripMenuItem("Move right", null, delegate { string d = id(); MoveDevice(d, TileIndex(d) + 1); });
                next.Name = "movenext";
                items.Add(back);
                items.Add(next);
            }
            items.Add(hide);
            ContextMenuStrip m = NewMenu(items.ToArray());
            m.Opening += delegate
            {
                string d = id();
                hide.Text = d != null && HiddenDevices().Contains(d) ? "Show" : "Hide";
            };
            return m;
        }

        // ---- hidden devices and apps ----
        // A device can be hidden from the tiles here while Windows keeps it enabled; the list is
        // kept in settings.txt ("hidden.devices", ids separated by ";"). A hidden device that is the
        // Windows default still has its apps shown; only its tile is gone. An app's channel can be
        // hidden too ("hide.<app>|<role>", Mixer.HideKey). The eye button in the top bar, there
        // while something is hidden, shows the hidden ones dimmed, with "Show" in their menus.

        bool showHidden;   // the eye button is on
        internal bool ShowingHidden { get { return showHidden; } }
        internal HiddenButton HiddenSwitch { get { return hiddenButton; } }

        HashSet<string> HiddenDevices()
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string v = Settings.Get("hidden.devices");
            if (!string.IsNullOrEmpty(v)) foreach (string id in v.Split(';')) if (id.Length > 0) set.Add(id);
            return set;
        }

        internal void SetDeviceHidden(string id, bool hide)
        {
            HashSet<string> set = HiddenDevices();
            if (hide ? !set.Add(id) : !set.Remove(id)) return;
            List<string> ids = new List<string>(set);
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            Settings.Set("hidden.devices", string.Join(";", ids.ToArray()));
            RefreshDeviceUi();
            UpdateHiddenButton();
            Refit();
        }

        // ---- the order of the devices ----
        // A tile is moved by dragging it, or with "Move left/right" in its menu. The order is kept
        // in settings.txt ("device.order", ids separated by tabs), also for devices not connected
        // now; a device never moved goes after the ones that were, in Windows' order.

        int edgeScrollAt = Environment.TickCount - 100000;

        static List<string> SavedDeviceOrder()
        {
            List<string> ids = new List<string>();
            string v = Settings.Get("device.order");
            if (!string.IsNullOrEmpty(v)) foreach (string id in v.Split('\t')) if (id.Length > 0 && !ids.Contains(id)) ids.Add(id);
            return ids;
        }

        // Every device (hidden ones too) in the saved order.
        List<DeviceInfo> OrderedDevices()
        {
            List<string> saved = SavedDeviceOrder();
            List<DeviceInfo> known = new List<DeviceInfo>(), rest = new List<DeviceInfo>();
            foreach (DeviceInfo d in mixer.Devices) (saved.Contains(d.Id) ? known : rest).Add(d);
            known.Sort(delegate(DeviceInfo a, DeviceInfo b) { return saved.IndexOf(a.Id).CompareTo(saved.IndexOf(b.Id)); });
            known.AddRange(rest);
            return known;
        }

        int TileIndex(string id) { return tiles.FindIndex(delegate(DeviceTile t) { return t.DeviceId == id; }); }

        // Moves the tile to place "to" among the tiles shown, and keeps the new order.
        internal void MoveDevice(string id, int to)
        {
            List<string> shown = new List<string>();
            foreach (DeviceTile t in tiles) shown.Add(t.DeviceId);
            int from = shown.IndexOf(id);
            if (from < 0 || to < 0 || to >= shown.Count || to == from) return;
            shown.RemoveAt(from);
            shown.Insert(to, id);
            // Hidden devices keep their places; the shown ones fill the places shown ones had.
            List<string> all = new List<string>();
            foreach (DeviceInfo d in OrderedDevices()) all.Add(d.Id);
            int k = 0;
            for (int i = 0; i < all.Count; i++)
                if (shown.Contains(all[i])) all[i] = shown[k++];
            // Devices not connected now keep their places too: each goes after the one it followed before.
            List<string> saved = SavedDeviceOrder();
            for (int i = 0; i < saved.Count; i++)
            {
                if (all.Contains(saved[i])) continue;
                int after = -1;
                for (int j = i - 1; j >= 0 && after < 0; j--) after = all.IndexOf(saved[j]);
                all.Insert(after + 1, saved[i]);
            }
            Settings.Set("device.order", string.Join("\t", all.ToArray()));
            RefreshDeviceUi();
            int at = TileIndex(id);
            if (at >= 0)
            {
                tiles[at].Focus();
                ScrollTileIntoView(tiles[at]);
            }
        }

        void UpdateTileMoveItems()
        {
            for (int i = 0; i < tiles.Count; i++)
            {
                ContextMenuStrip m = tiles[i].ContextMenuStrip;
                if (m == null) continue;
                ToolStripItem back = m.Items["moveback"], next = m.Items["movenext"];
                if (back != null) back.Enabled = i > 0;
                if (next != null) next.Enabled = i < tiles.Count - 1;
            }
        }

        // The insertion place (0 to the number of tiles) nearest the screen point.
        int TileDropIndex(Point screen)
        {
            if (tiles.Count == 0) return 0;
            Point p = tileStrip.PointToClient(screen);
            double at = (p.X - tiles[0].Left + Px(2)) / (double)TilePitch;
            return Math.Max(0, Math.Min(tiles.Count, (int)Math.Floor(at + 0.5)));
        }

        // Shows where the dragged tile would go. Near an end of the strip with more tiles that way,
        // the tiles scroll, a tile at a time.
        void ShowTileDropPlace(DeviceTile t, Point screen)
        {
            if (tiles.Count == 0) return;
            Point p = tileStrip.PointToClient(screen);
            int aw = ScrollArrow.ArrowWidth();
            if (unchecked(Environment.TickCount - edgeScrollAt) > 300)
            {
                int before = tileScroll;
                if (p.X < aw) ScrollTiles(-TilePitch);
                else if (p.X > tileStrip.Width - aw) ScrollTiles(TilePitch);
                if (tileScroll != before) edgeScrollAt = Environment.TickCount;
            }
            int at = TileDropIndex(screen), w = Px(3);
            int x = tiles[0].Left + at * TilePitch - Px(2) - w / 2;   // in the gap before tile "at"
            tileDropMark.BackColor = theme.Accent;
            tileDropMark.Bounds = new Rectangle(x, 0, w, tileStrip.Height);
            tileDropMark.Visible = true;
            tileDropMark.BringToFront();
        }

        // ---- the order of the apps ----
        // A channel is moved by dragging its icon or name, or with "Move left/right" ("up/down" in
        // rows) in its menu. The order is kept by Mixer (settings.txt "order").

        readonly Panel dropMark = new Panel();   // where a dragged channel would go
        internal bool DropMarkShown { get { return dropMark.Visible; } }

        // The insertion place (0 to the number of channels) nearest the screen point.
        int DropIndex(Point screen)
        {
            if (order.Count == 0) return 0;
            Point p = viewport.PointToClient(screen);
            double at = rowsLook ? (p.Y - order[0].Top) / (double)ChannelStrip.RowHeight()
                                 : (p.X - order[0].Left) / (double)StripWidth;
            return Math.Max(0, Math.Min(order.Count, (int)Math.Floor(at + 0.5)));
        }

        void ShowDropPlace(ChannelStrip s, Point screen)
        {
            int at = DropIndex(screen), w = Px(3);
            if (order.Count == 0) return;
            Rectangle r = rowsLook
                ? new Rectangle(0, order[0].Top + at * ChannelStrip.RowHeight() - w / 2, viewport.ClientSize.Width, w)
                : new Rectangle(order[0].Left + at * StripWidth - w / 2, 0, w, viewport.ClientSize.Height);
            dropMark.BackColor = theme.Accent;
            dropMark.Bounds = r;
            dropMark.Visible = true;
            dropMark.BringToFront();
        }

        // Moves the channel to place "to" among the rows shown, and keeps the new order. Rows of
        // channels that ended go then, as everything takes its saved place.
        internal void MoveChannel(ChannelStrip s, int to)
        {
            int from = order.IndexOf(s);
            if (from < 0 || to < 0 || to >= order.Count || to == from || ended.Contains(s)) return;
            List<ChannelStrip> rows = new List<ChannelStrip>(order);
            rows.RemoveAt(from);
            rows.Insert(to, s);
            List<AppGroup> shown = new List<AppGroup>();
            foreach (ChannelStrip x in rows) if (!ended.Contains(x)) shown.Add(GroupFor(x));
            if (shown.Contains(null)) return;
            // Hidden channels keep their places; the shown ones fill the places shown ones had.
            List<AppGroup> all = new List<AppGroup>(mixer.Groups);
            int k = 0;
            for (int i = 0; i < all.Count; i++)
                if (shown.Contains(all[i])) all[i] = shown[k++];
            List<string> keys = new List<string>();
            foreach (AppGroup g in all) if (!keys.Contains(Mixer.OrderKey(g))) keys.Add(Mixer.OrderKey(g));
            // Apps not running now keep their places too: each goes after the key it followed before.
            List<string> saved = Mixer.SavedOrder();
            for (int i = 0; i < saved.Count; i++)
            {
                if (keys.Contains(saved[i])) continue;
                int after = -1;
                for (int j = i - 1; j >= 0 && after < 0; j--) after = keys.IndexOf(saved[j]);
                keys.Insert(after + 1, saved[i]);
            }
            Settings.Set("order", string.Join("\t", keys.ToArray()));
            arrange = true;
            try { PollNow(); } catch (Exception ex) { Log.Write(ex); }
            s.Focus();
            ScrollIntoView(s);
        }

        // Move up / Move down: past the next row of a channel still playing.
        void MoveBy(ChannelStrip s, int step)
        {
            int i = order.IndexOf(s);
            if (i < 0) return;
            for (int j = i + step; j >= 0 && j < order.Count; j += step)
                if (!ended.Contains(order[j])) { MoveChannel(s, j); return; }
        }

        void UpdateMoveItems(List<ChannelStrip> rows)
        {
            List<ChannelStrip> shown = rows.FindAll(delegate(ChannelStrip x) { return !ended.Contains(x); });
            for (int i = 0; i < shown.Count; i++)
            {
                ContextMenuStrip m = shown[i].ContextMenuStrip;
                if (m == null) continue;
                ToolStripItem back = m.Items["moveback"], next = m.Items["movenext"];
                if (back == null || next == null) continue;
                back.Text = rowsLook ? "Move up" : "Move left";
                next.Text = rowsLook ? "Move down" : "Move right";
                back.Enabled = i > 0;
                next.Enabled = i < shown.Count - 1;
            }
        }

        internal void SetAppHidden(ChannelStrip s, bool hide)
        {
            AppGroup g = GroupFor(s);
            if (g == null) return;
            if (hide) Settings.Set(Mixer.HideKey(g), "1");
            else Settings.Remove(Mixer.HideKey(g));
            arrange = true;
            try { PollNow(); } catch (Exception ex) { Log.Write(ex); }
            UpdateHiddenButton();
        }

        // The eye button: there while something is hidden; it turns itself off when nothing is.
        void UpdateHiddenButton()
        {
            bool any = restingHiddenAny || mixer.Groups.Exists(delegate(AppGroup g) { return g.Hidden; });
            HashSet<string> devices = HiddenDevices();
            foreach (DeviceInfo d in mixer.Devices) any |= devices.Contains(d.Id);
            if (!any && showHidden) SetShowHidden(false);
            hiddenButton.On = showHidden;
            SetTip(hiddenButton, hiddenButton.Tip);
            if (eyeShown != any)
            {
                eyeShown = hiddenButton.Visible = any;
                LayoutTopBar();
            }
        }

        // ---- original names ----
        // The tag button, there while a channel shown has a name you gave it, shows every channel
        // under its original name until it is pressed again. Nothing is renamed by it.

        bool showOriginal;   // the tag button is on
        internal bool ShowingOriginalNames { get { return showOriginal; } }

        // anyRenamed: a channel shown has a name of yours. The button turns itself off when none has.
        void UpdateNamesButton(bool anyRenamed)
        {
            if (!anyRenamed && showOriginal) SetShowOriginalNames(false);
            namesButton.On = showOriginal;
            SetTip(namesButton, namesButton.Tip);
            if (namesShown != anyRenamed)
            {
                namesShown = namesButton.Visible = anyRenamed;
                LayoutTopBar();
            }
        }

        internal void SetShowOriginalNames(bool on)
        {
            if (on == showOriginal) return;
            showOriginal = on;
            namesButton.On = on;
            SetTip(namesButton, namesButton.Tip);
            SyncStrips();
        }

        // The recent-apps button: remembered.
        internal void SetShowResting(bool on)
        {
            if (on == showResting) return;
            showResting = on;
            restingButton.On = on;
            SetTip(restingButton, restingButton.Tip);
            Settings.Set("resting", on ? "on" : "off");
            arrange = true;
            SyncStrips();
            Refit();
        }

        internal bool ShowResting { get { return showResting; } }
        internal RestingButton RestingSwitch { get { return restingButton; } }
        internal bool Resting(ChannelStrip s) { return resting.Contains(s); }
        internal string AppKeyOfStrip(ChannelStrip s) { string k; return stripAppKey.TryGetValue(s, out k) ? k : null; }

        // "Forget": the app and its saved level go; its greyed row too.
        internal void ForgetApp(ChannelStrip s)
        {
            string app;
            if (!s.NotPlaying || !stripAppKey.TryGetValue(s, out app)) return;
            AppLevels.Forget(app);
            string key = s.Tag as string;
            if (key != null && strips.ContainsKey(key) && ReferenceEquals(strips[key], s)) RemoveStrip(key);
            order.Remove(s);
            for (int i = 0; i < order.Count; i++) order[i].TabIndex = i;
            SyncStrips();
            LayoutStrips();
            Refit(true);
        }

        internal void SetShowHidden(bool on)
        {
            if (on == showHidden) return;
            showHidden = on;
            hiddenButton.On = on;
            SetTip(hiddenButton, hiddenButton.Tip);
            RefreshDeviceUi();
            arrange = true;
            SyncStrips();
            Refit();
        }

        ContextMenuStrip NewMenu(params ToolStripItem[] items)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.ShowImageMargin = false;
            m.Items.AddRange(items);
            ColorMenu(m);
            menus.Add(m);
            return m;
        }

        void DropMenu(Control c)
        {
            ContextMenuStrip m = c.ContextMenuStrip;
            if (m == null) return;
            c.ContextMenuStrip = null;
            menus.Remove(m);
            m.Dispose();
        }

        void ColorMenu(ContextMenuStrip m)
        {
            m.Renderer = theme.MenuRenderer();
            foreach (ToolStripItem i in m.Items) i.ForeColor = theme.Text;
        }

        // The exe's own icon (assets\app.ico) at that size (0: the default); SndVol's when the exe
        // has none (the test programs).
        static Icon OwnIcon(int size)
        {
            foreach (string file in new string[] { Application.ExecutablePath, Path.Combine(Environment.SystemDirectory, "SndVol.exe") })
            {
                try
                {
                    Icon ic = size > 0 ? IconCache.LoadIcon(file, 0, size) : Icon.ExtractAssociatedIcon(file);
                    if (ic != null && IconCache.HasIcon(file)) return ic;
                    if (ic != null) ic.Dispose();
                }
                catch { }
            }
            return SystemIcons.Application;
        }

        void SetUpTray()
        {
            ToolStripMenuItem open = new ToolStripMenuItem("Open Volume Mixer", null, delegate { ShowMixer(); });
            updateItem = new ToolStripMenuItem("Check for updates", null, delegate
            {
                if (pendingRelease != null) AskAndUpdate(pendingRelease);
                else CheckForUpdate(true);
            });
            open.Font = new Font(trayMenu.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            startItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartWithWindows(); });
            trayMenu.Items.Add(startItem);
            trayMenu.Items.Add(updateItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { AskExit(); }));
            trayMenu.ShowImageMargin = false;
            trayMenu.ShowCheckMargin = true;
            trayMenu.Opening += delegate { UpdateTrayMenu(); };
            tray.ContextMenuStrip = trayMenu;
            tray.Text = App.Name;
            int size = SystemInformation.SmallIconSize.Width;
            tray.Icon = OwnIcon(size);
            // Clicking the tray icon makes the taskbar the foreground window before the click
            // arrives, so "was the mixer in front" is judged by how recently it lost the foreground.
            tray.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                inFrontAtTrayClick = InFrontAtTrayClick();
            };
            tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) TrayClicked(inFrontAtTrayClick);
            };
            ShowTrayIcon();
        }

        // Tests never put an icon on the user's taskbar. With no taskbar (Explorer not running, or
        // a desktop that has none) there is nothing to show it in; TaskbarCreated tries again.
        void ShowTrayIcon()
        {
            tray.Visible = !TestMode && TaskbarPresent();
        }

        static bool TaskbarPresent() { return FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero; }

        // Read each time the menu opens: Task Manager can switch it off meanwhile.
        internal void UpdateTrayMenu()
        {
            try { startItem.Checked = Startup.IsOn(Application.ExecutablePath); }
            catch (Exception ex) { Log.Write(ex); }
        }

        void ToggleStartWithWindows()
        {
            try { Startup.Set(Application.ExecutablePath, !Startup.IsOn(Application.ExecutablePath)); }
            catch (Exception ex) { Log.Write(ex); }
            UpdateTrayMenu();
        }

        void AskExit()
        {
            if (ConfirmExit("Exit " + App.Name + "?\n\nSaved app levels and locked device volumes won't be applied while it isn't running."))
                ForceClose();
        }

        // A left click opens the mixer, or hides it when it was already in front.
        internal void TrayClicked(bool mixerWasInFront)
        {
            if (mixerWasInFront) CloseToTray();
            else ShowMixer();
        }

        // With no taskbar to keep the icon in, closing really closes.
        internal void CloseToTray()
        {
            if (!TaskbarPresent())
            {
                ForceClose();
                return;
            }
            timer.Stop();
            Hide();
            deviceStrip.ClearPeak();
            foreach (ChannelStrip s in order) s.ClearPeak();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            deactivatedAt = Environment.TickCount;
            // Judged once the new window is in front; Deactivate comes before that.
            if (autoHide) BeginInvoke((MethodInvoker)delegate { AutoHideCheck(GetForegroundWindow()); });
        }

        // The auto-hide button: remembered.
        internal void SetAutoHide(bool on)
        {
            autoHide = on;
            autoHideButton.On = on;
            SetTip(autoHideButton, autoHideButton.Tip);
            Settings.SaveAutoHide(on);
        }

        internal bool AutoHide { get { return autoHide; } }
        internal AutoHideButton AutoHideButton { get { return autoHideButton; } }

        // Whether a tray click starting now finds the mixer in front, so the click hides it. A
        // mixer that just auto-hid because of this click counts: the click must not open it again.
        internal bool InFrontAtTrayClick()
        {
            return Visible && WindowState != FormWindowState.Minimized &&
                   (ActiveForm == this || unchecked(Environment.TickCount - deactivatedAt) < 500) ||
                   unchecked(Environment.TickCount - autoHiddenAt) < 500;
        }

        // With auto-hide on, goes to the tray when a window of another program is in front. Its own
        // windows (menus, message boxes) leave it open.
        internal void AutoHideCheck(IntPtr foreground)
        {
            if (!autoHide || !Visible || WindowState == FormWindowState.Minimized || ActiveForm == this) return;
            int pid = 0;
            if (foreground != IntPtr.Zero) GetWindowThreadProcessId(foreground, out pid);
            if (pid == ProcessId) return;
            autoHiddenAt = Environment.TickCount;
            CloseToTray();
        }

        // ---- saved levels, put on an app the moment it starts playing (AppLevels) ----
        // Windows says when any app opens a session on any output device (SessionWatch); the window
        // then lists that device's channels the way it shows them (a Mixer of its own, so the shown
        // device is left alone), notes every app it meets, and gives the new session its app's saved
        // level. It works the same while the window is in the tray: nothing polls, Windows calls in.
        // An app may name its session just after opening it, which can change which app it is, so
        // a new session without a name is looked at again a few times.

        SessionWatch watch;
        Mixer scanner;
        readonly Timer scanTimer = new Timer { Interval = 10 };
        sealed class PendingScan { public string Device, Session; public long Since; public int Tries, Due; }
        readonly List<PendingScan> pendingScans = new List<PendingScan>();
        static readonly int[] LookAgainMs = { 10, 20, 40, 80, 250, 1000 };

        // For the tests: how long the last saved level took to reach its session, from Windows'
        // call, and how many sessions got one.
        internal double LastLevelMs = -1, LastScanMs = -1;
        internal int LevelsApplied;
        internal SessionWatch SessionWatcher { get { return watch; } }

        void StartSessionWatch()
        {
            try
            {
                watch = new SessionWatch(
                    delegate(string device, string session)
                    {
                        long since = System.Diagnostics.Stopwatch.GetTimestamp();
                        OnUi(delegate { SessionCreated(device, session, since); });
                    },
                    delegate { OnUi(delegate { if (watch != null) watch.Sync(); }); });
                watch.Sync();
                scanTimer.Tick += delegate { RunScans(); };
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        // Runs on the window's thread; dropped while it closes.
        void OnUi(MethodInvoker m)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(m); }
            catch (InvalidOperationException) { }
        }

        void SessionCreated(string device, string session, long since)
        {
            if (watch == null) return;
            pendingScans.Add(new PendingScan { Device = device, Session = session, Since = since, Due = Environment.TickCount });
            RunScans();
        }

        void RunScans()
        {
            int now = Environment.TickCount;
            foreach (PendingScan p in pendingScans.ToArray())
            {
                if (unchecked(p.Due - now) > 0) continue;
                pendingScans.Remove(p);
                bool again;
                try { again = Scan(p); }
                catch (Exception ex) { Log.Write(ex); again = false; }
                if (again && p.Tries < LookAgainMs.Length)
                {
                    p.Due = Environment.TickCount + LookAgainMs[p.Tries++];
                    pendingScans.Add(p);
                }
            }
            scanTimer.Enabled = pendingScans.Count > 0 && watch != null;
        }

        // True when the session should be looked at again.
        bool Scan(PendingScan p)
        {
            if (watch == null) return false;
            if (scanner == null) scanner = new Mixer(true);
            System.Diagnostics.Stopwatch took = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                bool again = true;
                foreach (AppGroup g in scanner.Scan(p.Device))
                {
                    string app = Mixer.AppKey(g);
                    Session s = g.Sessions.Find(delegate(Session x) { return x.InstanceId == p.Session; });
                    if (s == null)
                    {
                        if (app != null) AppLevels.Remember(app, g.Original, g.IconSource, -1f, false);
                        continue;
                    }
                    float level;
                    bool mute;
                    if (app != null && AppLevels.TryGet(app, out level))
                    {
                        s.SetVolume(level);
                        LastLevelMs = (System.Diagnostics.Stopwatch.GetTimestamp() - p.Since) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        LevelsApplied++;
                        AppLevels.Remember(app, g.Original, g.IconSource, level, true);
                        return false;
                    }
                    if (app != null) AppLevels.Remember(app, g.Original, g.IconSource, s.Read(out level, out mute) ? level : -1f, true);
                    again = s.DisplayName.Length == 0;   // a name may still come
                }
                return again;   // not listed yet, or no name yet
            }
            finally
            {
                scanner.CloseScan();
                LastScanMs = took.Elapsed.TotalMilliseconds;
            }
        }

        // ---- requests from other copies, the install scripts and Explorer ----

        // install.ps1 and uninstall.ps1 set this event to make the copy with that process id exit.
        // Unlike a window message it also reaches a copy on another desktop (the tests run one there).
        public static string ExitEventName(int pid)
        {
            return @"Local\BarkBarkVolumeMixer.Exit." + pid.ToString(CultureInfo.InvariantCulture);
        }

        void ListenForExitRequest()
        {
            try
            {
                exitEvent = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, ExitEventName(ProcessId));
                exitWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(exitEvent, delegate
                {
                    try { BeginInvoke((MethodInvoker)ForceClose); } catch (InvalidOperationException) { }   // already closing
                }, null, System.Threading.Timeout.Infinite, true);
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == ShowMessage && ShowMessage != 0)
            {
                BringUp();
                return;
            }
            if (m.Msg == WM_SYSCOMMAND && (m.WParam.ToInt64() & 0xFFF0) == SC_CLOSE)
            {
                CloseToTray();
                return;
            }
            if (m.Msg == TaskbarCreated && TaskbarCreated != 0) ShowTrayIcon();
            base.WndProc(ref m);
        }

        void BringUp()
        {
            ShowRequests++;
            ShowMixer();
        }

        // Shows the window with the app list as it is now, fitted and centred when it was hidden,
        // and starts polling again.
        void ShowMixer()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            try { PollNow(); } catch (Exception ex) { Log.Write(ex); }
            if (!Visible)
            {
                if (loaded) FitAndCenter();   // the first show does it in OnLoad
                Show();
            }
            timer.Start();
            if (TestMode) return;
            Activate();
            SetForegroundWindow(Handle);
        }

        // ---- polling ----

        void OnTick()
        {
            tick++;
            try
            {
                bool devices = false;
                if (tick % DeviceEvery == 0)
                {
                    devices = mixer.PollDevices();
                    if (devices) RefreshDeviceUi();
                }
                if (devices || tick % SessionEvery == 0)
                {
                    mixer.PollSessions();
                    SyncStrips();
                }
                if (WindowState != FormWindowState.Minimized) UpdateLevels();
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        void RefreshDeviceUi()
        {
            HashSet<string> hidden = HiddenDevices();
            List<DeviceInfo> shown = new List<DeviceInfo>();
            foreach (DeviceInfo d in OrderedDevices()) if (showHidden || !hidden.Contains(d.Id)) shown.Add(d);
            while (tiles.Count > shown.Count)
            {
                DeviceTile t = tiles[tiles.Count - 1];
                tiles.RemoveAt(tiles.Count - 1);
                tileStrip.Controls.Remove(t);
                DropMenu(t);
                tipText.Remove(t);
                tips.SetToolTip(t, null);
                t.Dispose();
            }
            while (tiles.Count < shown.Count)
            {
                DeviceTile t = new DeviceTile(theme);
                t.Picked += delegate { TilePicked(t.DeviceId); };
                t.ContextMenuStrip = DeviceMenu(delegate { return t.DeviceId; }, true);
                t.TabIndex = tiles.Count;
                t.Enter += delegate { ScrollTileIntoView(t); };
                t.ReorderMove += ShowTileDropPlace;
                t.ReorderDrop += delegate(DeviceTile x, Point p)
                {
                    tileDropMark.Visible = false;
                    int from = tiles.IndexOf(x), at = TileDropIndex(p);
                    if (from >= 0) MoveDevice(x.DeviceId, at > from ? at - 1 : at);
                };
                t.ReorderCancel += delegate { tileDropMark.Visible = false; };
                tileStrip.Controls.Add(t);
                tiles.Add(t);
            }
            for (int i = 0; i < tiles.Count; i++)
            {
                DeviceInfo d = shown[i];
                bool isDefault = d.Id == mixer.DefaultId;
                Image img = icons.Get(d.IconPath.Length > 0 ? d.IconPath : FallbackDeviceIcon, DeviceTile.IconSize());
                tiles[i].Set(d, img, isDefault, mixer.Device != null && d.Id == mixer.Device.Id);
                tiles[i].Dimmed = hidden.Contains(d.Id);
                ToolStripItem hideItem = tiles[i].ContextMenuStrip != null ? tiles[i].ContextMenuStrip.Items["hide"] : null;
                if (hideItem != null) hideItem.Text = tiles[i].Dimmed ? "Show" : "Hide";
                SetTip(tiles[i], d.Name + (isDefault ? "\nDefault device" : ""));
            }
            UpdateTileMoveItems();
            LayoutTopBar();
            // A newly shown device's tile is scrolled into view.
            string shownId = mixer.Device != null ? mixer.Device.Id : null;
            if (shownId != tileShownId)
            {
                tileShownId = shownId;
                DeviceTile sel = tiles.Find(delegate(DeviceTile x) { return x.Selected; });
                if (sel != null) ScrollTileIntoView(sel);
            }

            DeviceInfo dev = mixer.Device;
            deviceStrip.Enabled = dev != null && mixer.HasDevice;
            deviceStrip.LevelLocked = false;   // a locked device gets the mixer's own volume (DeviceGains)
            deviceStrip.SetTitle(dev != null ? dev.Description : "No output device");
            int iconSize = ChannelStrip.IconSize();
            deviceStrip.SetIcon(icons.Get(dev != null && dev.IconPath.Length > 0 ? dev.IconPath : FallbackDeviceIcon, iconSize));
            string tip = dev == null ? "No output device is connected"
                : mixer.MasterLocked ? dev.Name + "\nThe device's own volume is on its dial. This slider is the mixer's volume for it." : dev.Name;
            SetTip(deviceStrip, tip);
            Text = dev != null ? App.Name + " - " + dev.Name : App.Name;
            deviceStrip.AccessibleDescription = "Device volume";
        }

        // Makes the channels match mixer.Groups: adds, removes, reorders, renames.
        // While the window is open, no row moves when channels come and go: a new channel goes at
        // the end, and one that ends keeps its row, greyed, which it takes again if it comes back.
        // Everything takes its saved place when the window opens again, and when you move, hide or
        // show a channel, or show another device.
        void SyncStrips()
        {
            int iconSize = ChannelStrip.IconSize();
            string device = mixer.Device != null ? mixer.Device.Id : "";
            bool keep = !arrange && Visible && WindowState != FormWindowState.Minimized && device == syncedDevice;
            arrange = false;
            syncedDevice = device;
            HashSet<string> live = new HashSet<string>();
            List<ChannelStrip> next = new List<ChannelStrip>();
            HashSet<string> playing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool anyRenamed = false;
            foreach (AppGroup g in mixer.Groups)
            {
                string app = AppKeyOf(g);
                if (app != null)
                {
                    playing.Add(app);
                    AppLevels.Remember(app, g.Original, g.IconSource, -1f, !lastPlaying.Contains(app));
                }
                if (g.Hidden && !showHidden) continue;
                live.Add(g.Key);
                ChannelStrip s;
                if (!strips.TryGetValue(g.Key, out s))
                {
                    // The row it had: greyed since it ended, or shown by the recent-apps button.
                    s = keep ? EndedRowOf(Mixer.OrderKey(g)) : null;
                    if (s == null && app != null) s = RestingRowOf(app);
                    if (s != null) strips.Remove((string)s.Tag);
                    else s = NewStrip(g.Key);
                    s.Tag = g.Key;
                    strips[g.Key] = s;
                }
                ended.Remove(s);
                resting.Remove(s);
                s.Enabled = true;
                s.NotPlaying = false;
                s.Reorderable = true;
                if (app != null) stripAppKey[s] = app;
                else stripAppKey.Remove(s);
                stripOrderKey[s] = Mixer.OrderKey(g);
                anyRenamed |= g.Name != g.Original;
                s.SetTitle(showOriginal ? g.Original : g.Name);
                if (s.ContextMenuStrip == null) s.ContextMenuStrip = ChannelMenu(s, g.IsSystem);
                ToolStripItem reset = s.ContextMenuStrip.Items["original"];
                if (reset != null) reset.Enabled = g.Name != g.Original;
                ToolStripItem hideApp = s.ContextMenuStrip.Items["hide"];
                if (hideApp != null) hideApp.Text = g.Hidden ? "Show" : "Hide";
                s.Dimmed = g.Hidden;
                s.SetIcon(icons.Get(g.IconSource, iconSize));
                SetTip(s, g.Detail);
                next.Add(s);
            }

            lastPlaying.Clear();
            foreach (string a in playing) lastPlaying.Add(a);

            // The recent-apps button: up to 10 most recently seen apps that aren't playing, greyed, after the ones playing.
            restingHiddenAny = false;
            if (showResting)
            {
                HashSet<string> taken = new HashSet<string>(playing, StringComparer.OrdinalIgnoreCase);
                // Greyed rows of apps that ended stay only while the rows are kept as they are.
                int shown = 0;
                if (keep) foreach (ChannelStrip e in ended)
                {
                    string k;
                    if (stripAppKey.TryGetValue(e, out k))
                    {
                        taken.Add(k);
                        shown++;
                    }
                }
                foreach (AppLevels.Known k in AppLevels.All())
                {
                    if (taken.Contains(k.Key)) continue;
                    bool hidden = Settings.Get("hide." + k.Key) != null;
                    if (hidden && !showHidden)
                    {
                        if (shown < MaxResting) restingHiddenAny = true;
                        continue;
                    }
                    if (shown >= MaxResting) break;
                    shown++;
                    restingHiddenAny |= hidden;
                    string key = RestingPrefix + k.Key;
                    live.Add(key);
                    ChannelStrip s;
                    if (!strips.TryGetValue(key, out s))
                    {
                        s = NewStrip(key);
                        strips[key] = s;
                    }
                    resting.Add(s);
                    stripAppKey[s] = k.Key;
                    stripOrderKey[s] = k.Name;
                    s.Enabled = true;
                    s.NotPlaying = true;
                    s.Reorderable = false;
                    s.Dimmed = hidden;
                    string custom = Settings.Get("name." + k.Key);
                    bool renamed = !string.IsNullOrEmpty(custom);
                    anyRenamed |= renamed;
                    string title = showOriginal || !renamed ? k.Name : custom;
                    s.SetTitle(title);
                    if (s.ContextMenuStrip == null) s.ContextMenuStrip = ChannelMenu(s, false);
                    s.SetIcon(icons.Get(k.Icon.Length > 0 ? k.Icon : "exe:", iconSize));
                    SetTip(s, RestingTip(title));
                    s.SetState(Pct(AppLevels.Shown(k.Key)), false);
                    next.Add(s);
                }
            }

            List<string> gone = new List<string>();
            foreach (KeyValuePair<string, ChannelStrip> kv in strips) if (!live.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (string key in gone)
            {
                ChannelStrip s = strips[key];
                bool wasResting = resting.Contains(s);
                string app;
                bool hasApp = stripAppKey.TryGetValue(s, out app);
                // A playing app's last level is the one it is shown with while it isn't playing.
                if (!wasResting && !ended.Contains(s) && hasApp) AppLevels.RememberLevel(app, s.Percent / 100f);
                if (!wasResting && keep && order.Contains(s))
                {
                    // Ended: the row stays, greyed, until the rows are arranged. Its slider still
                    // works: it sets the level the app gets when it plays again.
                    if (ended.Add(s))
                    {
                        if (renaming == s) EndRename(false);
                        s.NotPlaying = true;
                        s.Reorderable = false;
                        SetTip(s, RestingTip(s.Title));
                    }
                    continue;
                }
                RemoveStrip(key);
            }

            if (keep)
            {
                // The rows in the places they had, then the new ones at the end.
                List<ChannelStrip> rows = new List<ChannelStrip>();
                foreach (ChannelStrip s in order) if (!s.IsDisposed) rows.Add(s);
                foreach (ChannelStrip s in next) if (!rows.Contains(s)) rows.Add(s);
                next = rows;
            }

            UpdateHiddenButton();   // a hidden app may have come or gone
            UpdateNamesButton(anyRenamed);
            UpdateMoveItems(next);

            bool changed = next.Count != order.Count;
            for (int i = 0; !changed && i < next.Count; i++) changed = !ReferenceEquals(next[i], order[i]);
            if (!changed) return;

            order.Clear();
            order.AddRange(next);
            for (int i = 0; i < order.Count; i++) order[i].TabIndex = i;
            LayoutStrips();
            Refit(keep || (Visible && WindowState != FormWindowState.Minimized));
        }

        void RemoveStrip(string key)
        {
            ChannelStrip s = strips[key];
            strips.Remove(key);
            ended.Remove(s);
            resting.Remove(s);
            stripOrderKey.Remove(s);
            stripAppKey.Remove(s);
            tipText.Remove(s);
            tips.SetToolTip(s, null);
            viewport.Controls.Remove(s);
            DropMenu(s);
            s.Dispose();
        }

        static string RestingTip(string name) { return name + "\nNot playing. It gets this level when it plays."; }

        // Mixer.AppKey, worked out once per channel and name (it may read the process's modules).
        string AppKeyOf(AppGroup g)
        {
            string k = g.Key + "\n" + g.BaseName, app;
            if (appKeys.TryGetValue(k, out app)) return app;
            if (appKeys.Count >= 512) appKeys.Clear();
            return appKeys[k] = Mixer.AppKey(g);
        }

        // The row the recent-apps button shows for this app while it isn't playing.
        ChannelStrip RestingRowOf(string app)
        {
            foreach (ChannelStrip s in resting)
            {
                string k;
                if (stripAppKey.TryGetValue(s, out k) && string.Equals(k, app, StringComparison.OrdinalIgnoreCase)) return s;
            }
            return null;
        }

        // The first greyed row of a channel that ended with this order key.
        ChannelStrip EndedRowOf(string key)
        {
            foreach (ChannelStrip s in order)
            {
                string k;
                if (ended.Contains(s) && stripOrderKey.TryGetValue(s, out k) && k == key) return s;
            }
            return null;
        }

        // Puts every channel in its saved place now, as when the window opens.
        internal void ArrangeRows()
        {
            arrange = true;
            SyncStrips();
        }

        internal bool Ended(ChannelStrip s) { return ended.Contains(s); }

        // An app channel's menu: Rename, Use original name, and for System Sounds the Sounds tab.
        ContextMenuStrip ChannelMenu(ChannelStrip s, bool system)
        {
            List<ToolStripItem> items = new List<ToolStripItem>();
            items.Add(new ToolStripMenuItem("Rename", null, delegate { BeginRename(s); }));
            ToolStripMenuItem original = new ToolStripMenuItem("Use original name", null, delegate { RenameChannel(s, null); });
            original.Name = "original";
            items.Add(original);
            items.Add(new ToolStripSeparator());
            ToolStripMenuItem back = new ToolStripMenuItem("Move left", null, delegate { MoveBy(s, -1); });
            back.Name = "moveback";
            ToolStripMenuItem next = new ToolStripMenuItem("Move right", null, delegate { MoveBy(s, 1); });
            next.Name = "movenext";
            items.Add(back);
            items.Add(next);
            ToolStripMenuItem hide = new ToolStripMenuItem("Hide", null, delegate
            {
                AppGroup g = GroupFor(s);
                if (g != null) SetAppHidden(s, !g.Hidden);
            });
            hide.Name = "hide";
            items.Add(hide);
            if (system)
            {
                items.Add(new ToolStripSeparator());
                items.Add(new ToolStripMenuItem("Windows sounds", null, delegate { OpenControlPanel("mmsys.cpl,,sounds"); }));
            }
            // An app that isn't playing has only this.
            ToolStripMenuItem forget = new ToolStripMenuItem("Forget this app", null, delegate { ForgetApp(s); });
            forget.Name = "forget";
            forget.ToolTipText = "Removes it from here, with its saved level";
            items.Add(forget);
            ContextMenuStrip m = NewMenu(items.ToArray());
            m.Opening += delegate { MenuFor(s); };
            return m;
        }

        // A channel's menu as it opens: an app that isn't playing has only "Forget this app".
        // Returns the items it shows.
        internal List<string> MenuFor(ChannelStrip s)
        {
            List<string> shown = new List<string>();
            if (s.ContextMenuStrip == null) return shown;
            bool idle = s.NotPlaying;
            foreach (ToolStripItem i in s.ContextMenuStrip.Items)
            {
                i.Available = (i.Name == "forget") == idle;
                if (i.Available && !(i is ToolStripSeparator)) shown.Add(i.Text);
            }
            return shown;
        }

        // ---- renaming a channel ----
        // A box over the channel's name: Enter (or clicking elsewhere) keeps the new name, Esc
        // cancels, an empty name goes back to the original. Names are kept in settings.txt
        // (Mixer.NameKey), so they last across restarts and app updates.

        TextBox renameBox;
        ChannelStrip renaming;

        internal void BeginRename(ChannelStrip s)
        {
            AppGroup g = GroupFor(s);
            if (g == null) return;
            EndRename(false);
            renaming = s;
            renameBox = new TextBox();
            renameBox.BorderStyle = BorderStyle.FixedSingle;
            renameBox.BackColor = theme.Hover;
            renameBox.ForeColor = theme.Text;
            renameBox.Font = s.Font;
            renameBox.Text = g.Name;
            Rectangle t = s.TitleBounds;
            int h = renameBox.PreferredHeight;
            renameBox.SetBounds(t.X, s.Rows ? t.Y + (t.Height - h) / 2 : t.Y, t.Width, h);
            renameBox.KeyDown += delegate(object o, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EndRename(true); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndRename(false); }
            };
            renameBox.LostFocus += delegate { EndRename(true); };
            s.Controls.Add(renameBox);
            s.Editing = true;
            renameBox.SelectAll();
            renameBox.Focus();
        }

        internal TextBox RenameBox { get { return renameBox; } }

        // keep: save the box's text as the name.
        internal void EndRename(bool keep)
        {
            TextBox box = renameBox;
            ChannelStrip s = renaming;
            if (box == null) return;
            renameBox = null;
            renaming = null;
            string text = box.Text.Trim();
            if (s != null) { s.Controls.Remove(box); s.Editing = false; }
            box.Dispose();
            if (keep && s != null) RenameChannel(s, text);
            if (s != null && !s.IsDisposed) s.Focus();
        }

        // name: the new name; null or empty goes back to the original one.
        internal void RenameChannel(ChannelStrip s, string name)
        {
            AppGroup g = GroupFor(s);
            if (g == null) return;
            string key = Mixer.NameKey(g);
            if (string.IsNullOrEmpty(name) || name == g.Original) Settings.Remove(key);
            else Settings.Set(key, name.Replace("\r", " ").Replace("\n", " "));
            try { PollNow(); } catch (Exception ex) { Log.Write(ex); }
        }

        ChannelStrip NewStrip(string key)
        {
            ChannelStrip s = new ChannelStrip(theme);
            s.Rows = rowsLook;
            s.Tag = key;
            s.VolumeEdited += delegate
            {
                float level = s.Percent / 100f;
                string app;
                bool known = stripAppKey.TryGetValue(s, out app);
                if (s.NotPlaying)
                {
                    // Not playing: the level it gets every time it plays.
                    if (known) AppLevels.Set(app, level);
                    return;
                }
                AppGroup g = GroupFor(s);
                if (g == null) return;
                g.SetVolume(level);
                if (known && AppLevels.Has(app)) AppLevels.Set(app, level);   // a saved level follows the slider
            };
            s.MuteEdited += delegate
            {
                if (s.NotPlaying) return;
                AppGroup g = GroupFor(s);
                if (g != null) g.SetMute(s.Muted);
            };
            s.Enter += delegate { ScrollIntoView(s); };
            s.SliderHoverChanged += delegate { ApplyTip(s); };
            s.TitleChanged += delegate { FitTitles(); };
            s.Reorderable = true;
            s.ReorderMove += ShowDropPlace;
            s.ReorderDrop += delegate(ChannelStrip x, Point p)
            {
                dropMark.Visible = false;
                int from = order.IndexOf(x), at = DropIndex(p);
                if (from >= 0) MoveChannel(x, at > from ? at - 1 : at);
            };
            s.ReorderCancel += delegate { dropMark.Visible = false; };
            s.DoubleClicked += OpenApp;
            viewport.Controls.Add(s);
            return s;
        }

        // A double-click on an app's channel brings the app's window to the front, moved onto the
        // mixer's screen when it is on another. Apps without a window (System Sounds, services) do nothing.
        internal static Action<IntPtr, Screen> BringWindow = delegate(IntPtr w, Screen to) { AppWindow.Bring(w, to, true); };

        void OpenApp(ChannelStrip s)
        {
            AppGroup g = GroupFor(s);
            if (g == null || g.IsSystem) return;
            try
            {
                IntPtr w = AppWindow.Find(g);
                if (w != IntPtr.Zero) BringWindow(w, Screen.FromControl(this));
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        AppGroup GroupFor(ChannelStrip s)
        {
            string key = s.Tag as string;
            foreach (AppGroup g in mixer.Groups) if (g.Key == key) return g;
            return null;
        }

        void SetTip(Control c, string text)
        {
            string old;
            if (tipText.TryGetValue(c, out old) && old == text) return;
            tipText[c] = text;
            ApplyTip(c);
        }

        // A channel's tooltip stays away while the pointer is on its slider: it would cover the
        // number and the slider being set.
        void ApplyTip(Control c)
        {
            string text;
            tipText.TryGetValue(c, out text);
            ChannelStrip s = c as ChannelStrip;
            if (s != null && s.PointerOnSlider)
            {
                tips.SetToolTip(c, null);
                tips.Hide(c);
            }
            else tips.SetToolTip(c, text);
        }

        internal string TipShownFor(Control c) { return tips.GetToolTip(c); }

        static int Pct(float v) { return (int)Math.Round(v * 100f); }

        // A level that cannot be read leaves the channel as it was (see Mixer.ReadMaster, AppGroup.Read).
        // Meters show each channel's audio regardless of its own slider (pre-fader): Windows already
        // meters sessions before their own volume, and on the device we undo DeviceGains / fallback
        // to the unmuted sessions so lowering or muting the system volume does not hide the meter.
        // LoopbackFilter strips mirrored endpoint peaks from loopback-capture sessions (such as
        // Discord voice's AEC / Screen Share stream) when other apps explain the endpoint audio.
        internal void UpdateLevels()
        {
            float level;
            bool mute;
            float epBefore = mixer.HasDevice ? mixer.MasterPeak : 0f;
            IList<AppGroup> groups = mixer.Groups;
            List<LoopbackFilter.Sample> samples = new List<LoopbackFilter.Sample>(groups.Count);
            ChannelStrip[] groupStrips = new ChannelStrip[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                AppGroup g = groups[i];
                ChannelStrip s;
                bool hasStrip = strips.TryGetValue(g.Key, out s);
                groupStrips[i] = hasStrip ? s : null;
                if (g.Read(out level, out mute))
                {
                    if (hasStrip) s.SetState(Pct(level), mute);
                }
                else
                {
                    level = hasStrip ? s.Percent / 100f : 1f;
                    mute = hasStrip && s.Muted;
                }
                samples.Add(new LoopbackFilter.Sample
                {
                    Key = g.Key,
                    Voice = g.Role == "voice",
                    Peak = g.Peak,
                    Level = level,
                    Muted = mute
                });
            }
            float epAfter = mixer.HasDevice ? mixer.MasterPeak : 0f;
            float gain = mixer.MasterLocked && mixer.Device != null ? mixer.Gains.Get(mixer.Device.Id) : 1f;
            float[] filtered = loopbackFilter.Filter(mixer.Device != null ? mixer.Device.Id : "", epBefore, epAfter, gain, samples);
            float maxWeighted = 0f;
            for (int i = 0; i < samples.Count; i++)
            {
                float peak = filtered[i];
                if (groupStrips[i] != null) groupStrips[i].SetPeak(peak);
                if (!samples[i].Muted)
                {
                    float w = peak * samples[i].Level;
                    if (w > maxWeighted) maxWeighted = w;
                }
            }
            if (mixer.HasDevice)
            {
                if (mixer.ReadMaster(out level, out mute)) deviceStrip.SetState(Pct(level), mute);
                float masterPeak = epAfter;
                if (mixer.MasterLocked && mixer.Device != null && gain > 0.001f)
                    masterPeak = Math.Min(1f, masterPeak / gain);
                deviceStrip.SetPeak(Math.Max(masterPeak, maxWeighted));
            }
        }

        // ---- the scrolling row (or column) of app channels ----

        // Rows: the name column is as wide as the longest name shown (device's included, so every
        // slider starts at the same place), at least 150 and at most 320 at 100%, and never more
        // than two fifths of the row, so the slider keeps its room.
        internal void FitTitles()
        {
            if (deviceStrip == null) return;
            int want = deviceStrip.TitleTextWidth();
            foreach (ChannelStrip s in order) want = Math.Max(want, s.TitleTextWidth());
            int most = Math.Min(Px(320), Math.Max(Px(150), deviceStrip.Width * 2 / 5));
            int w = Math.Max(Px(150), Math.Min(most, want + Px(2)));
            deviceStrip.RowTitleWidth = w;
            foreach (ChannelStrip s in strips.Values) s.RowTitleWidth = w;
        }

        void LayoutStrips()
        {
            int top = appsHeader.Bottom;
            int fullW = appsCol.ClientSize.Width, fullH = Math.Max(0, appsCol.ClientSize.Height - top);
            if (rowsLook)
            {
                FitTitles();
                int rh = ChannelStrip.RowHeight();
                int content = order.Count * rh;
                bool needBar = content > fullH && fullH > 0;
                // The bar's room is kept whether it shows or not, so nothing moves when it comes or goes.
                int barW = SystemInformation.VerticalScrollBarWidth;
                int w = Math.Max(0, fullW - barW);
                Rectangle vr = new Rectangle(0, top, w, fullH);
                if (viewport.Bounds != vr) viewport.Bounds = vr;
                if (hbar.Visible) hbar.Visible = false;
                if (needBar) vbar.SetBounds(w, top, barW, fullH);
                if (vbar.Visible != needBar) vbar.Visible = needBar;
                // The device's slider keeps in line with the apps', which leave room for the bar beside them.
                Padding pad = new Padding(0, 0, barW, 0);
                if (deviceCol.Padding != pad) deviceCol.Padding = pad;
                if (needBar)
                {
                    vbar.Minimum = 0;
                    vbar.Maximum = content - 1;
                    vbar.LargeChange = Math.Max(1, fullH);
                    vbar.SmallChange = rh;
                    int max = content - fullH;
                    if (vbar.Value > max) vbar.Value = max;
                }
                int y0 = needBar ? -vbar.Value : 0;
                for (int i = 0; i < order.Count; i++)
                {
                    Rectangle r = new Rectangle(0, y0 + i * rh, w, rh);
                    if (order[i].Bounds != r) order[i].Bounds = r;
                }
                return;
            }

            int sw = StripWidth;
            int contentW = order.Count * sw;
            bool needH = contentW > fullW && fullW > 0;
            int barH = SystemInformation.HorizontalScrollBarHeight;   // kept whether the bar shows or not, as above
            int h = Math.Max(0, fullH - barH);
            Rectangle hr = new Rectangle(0, top, fullW, h);
            if (viewport.Bounds != hr) viewport.Bounds = hr;
            if (vbar.Visible) vbar.Visible = false;
            if (needH) hbar.SetBounds(0, top + h, fullW, barH);
            if (hbar.Visible != needH) hbar.Visible = needH;
            // The device's slider keeps level with the apps', which leave room for the bar under them.
            Padding hpad = new Padding(0, 0, 0, barH);
            if (deviceCol.Padding != hpad) deviceCol.Padding = hpad;
            if (needH)
            {
                hbar.Minimum = 0;
                hbar.Maximum = contentW - 1;
                hbar.LargeChange = Math.Max(1, fullW);
                hbar.SmallChange = sw;
                int max = contentW - fullW;
                if (hbar.Value > max) hbar.Value = max;
            }
            int x0 = needH ? -hbar.Value : 0;
            for (int i = 0; i < order.Count; i++)
            {
                Rectangle r = new Rectangle(x0 + i * sw, 0, sw, h);
                if (order[i].Bounds != r) order[i].Bounds = r;
            }
        }

        ScrollBar ActiveBar { get { return rowsLook ? (ScrollBar)vbar : hbar; } }
        int ChannelStep { get { return rowsLook ? ChannelStrip.RowHeight() : StripWidth; } }

        void ScrollBy(int d)
        {
            ScrollBar b = ActiveBar;
            if (!b.Visible) return;
            int max = b.Maximum - b.LargeChange + 1;
            b.Value = Math.Max(0, Math.Min(max, b.Value + d));
        }

        void ScrollIntoView(ChannelStrip s)
        {
            ScrollBar b = ActiveBar;
            if (!b.Visible) return;
            int i = order.IndexOf(s);
            if (i < 0) return;
            int step = ChannelStep, start = i * step, end = start + step;
            int view = rowsLook ? viewport.ClientSize.Height : viewport.ClientSize.Width;
            if (start < b.Value) ScrollBy(start - b.Value);
            else if (end > b.Value + view) ScrollBy(end - (b.Value + view));
        }

        // The wheel never changes a level; anywhere over the app row, sliders included, it scrolls
        // the row when it does not fit.
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL && m.Msg != WM_MOUSEHWHEEL) return false;
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            Point pt = new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));

            Control c = Control.FromChildHandle(WindowFromPoint(pt));
            if (c == null || c.FindForm() != this) c = Control.FromChildHandle(m.HWnd);
            if (c == null || c.FindForm() != this) return false;

            // Over the device tiles (or their arrows) the wheel scrolls them sideways: up or tilting
            // left goes left.
            if (c == tileStrip || c is DeviceTile || c is ScrollArrow)
            {
                ScrollTiles((m.Msg == WM_MOUSEHWHEEL ? 1 : -1) * Math.Sign(delta) * TilePitch);
                return true;
            }

            ChannelStrip strip = c as ChannelStrip;
            bool inApps = c == viewport || c == hbar || c == vbar || c == appsCol || c == appsHeader || (strip != null && strip != deviceStrip);
            if (!inApps || (rowsLook && m.Msg == WM_MOUSEHWHEEL)) return false;
            // Wheel up scrolls left (columns) or up (rows); tilting right scrolls right.
            int dir = m.Msg == WM_MOUSEHWHEEL ? 1 : -1;
            ScrollBy(dir * Math.Sign(delta) * ChannelStep);
            return true;
        }
    }

    // Unexpected errors go to errors.log in the data folder, each distinct one once per run.
    public static class Log
    {
        static readonly HashSet<string> written = new HashSet<string>();

        public static void Write(Exception ex)
        {
            try
            {
                string text = ex.GetType().Name + ": " + ex.Message;
                if (!written.Add(text)) return;
                Directory.CreateDirectory(MixerForm.DataDir);
                string file = Path.Combine(MixerForm.DataDir, "errors.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1 << 20) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + ex + Environment.NewLine);
            }
            catch { }
        }
    }
}
