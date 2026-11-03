// The mixer window: output device picker on top, the device's own channel on the left, one
// channel per app on the right (scrolling sideways when they do not fit).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BetterMixer
{
    public sealed class MixerForm : Form, IMessageFilter
    {
        public static string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterVolumeMixer");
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

        // Posted by a second copy of the program to ask this one to come to the front.
        public static readonly int ShowMessage = RegisterWindowMessageW("BetterVolumeMixer.Show.v1");
        // Sent by Explorer when the taskbar is created again (after Explorer restarts).
        static readonly int TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        static readonly int ProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;

        const int TickMs = 33;          // levels and meters, about 30 times a second
        const int SessionEvery = 8;     // app list about 4 times a second
        const int DeviceEvery = 30;     // device list about once a second
        const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;
        const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
        const string FallbackDeviceIcon = @"%SystemRoot%\System32\mmres.dll,-3010";

        readonly Mixer mixer;
        readonly IconCache icons = new IconCache();
        Theme theme;
        readonly Timer timer = new Timer();
        int tick;

        readonly Panel topBar = new Panel();
        readonly Label deviceLabel = new Label();
        readonly ComboBox deviceBox = new ComboBox();
        readonly Panel body = new Panel();
        readonly Panel deviceCol = new Panel();
        readonly Label deviceHeader = new Label();
        readonly ChannelStrip deviceStrip;
        readonly Panel separator = new Panel();
        readonly Panel appsCol = new Panel();
        readonly Label appsHeader = new Label();
        readonly Panel viewport = new Panel();
        readonly HScrollBar hbar = new HScrollBar();
        readonly ToolTip tips = new ToolTip();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        ToolStripMenuItem startItem;
        int deactivatedAt = Environment.TickCount - 100000;
        bool inFrontAtTrayClick;
        bool loaded;   // shown at least once, so it has a real position to save
        System.Threading.EventWaitHandle exitEvent;
        System.Threading.RegisteredWaitHandle exitWait;

        readonly Dictionary<string, ChannelStrip> strips = new Dictionary<string, ChannelStrip>();
        readonly List<ChannelStrip> order = new List<ChannelStrip>();
        readonly Dictionary<Control, string> tipText = new Dictionary<Control, string>();
        bool updatingDeviceBox;
        bool userSized;
        Size sizeAtResizeBegin;

        public int ShowRequests;   // how often another copy asked this one to come forward
        // Started by "Start with Windows" (/tray): only the tray icon shows until it is opened.
        public bool StartHidden;

        public MixerForm()
        {
            mixer = new Mixer();
            theme = Theme.Current();
            deviceStrip = new ChannelStrip(theme);

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Font = SystemFonts.MessageBoxFont;
            Text = "Volume Mixer";
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Path.Combine(Environment.SystemDirectory, "SndVol.exe")); } catch { }

            deviceLabel.Text = "Output device";
            deviceLabel.AutoSize = true;
            deviceBox.DropDownStyle = ComboBoxStyle.DropDownList;
            deviceBox.DrawMode = DrawMode.OwnerDrawFixed;   // items in theme colors; frame and arrow from the Windows theme
            deviceBox.DrawItem += DrawDeviceItem;
            deviceBox.SelectionChangeCommitted += delegate { OnDevicePicked(); };
            deviceBox.HandleCreated += delegate { theme.ApplyControl(deviceBox, "DarkMode_CFD"); };
            hbar.HandleCreated += delegate { theme.ApplyControl(hbar, "DarkMode_Explorer"); };
            deviceBox.TabIndex = 0;
            tips.SetToolTip(deviceBox, "Which output device to show");
            topBar.Controls.Add(deviceLabel);
            topBar.Controls.Add(deviceBox);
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
            deviceCol.Controls.Add(deviceStrip);
            deviceCol.Controls.Add(deviceHeader);
            deviceCol.Dock = DockStyle.Left;
            deviceCol.TabIndex = 1;

            separator.Dock = DockStyle.Left;
            separator.Paint += PaintSeparator;

            // The viewport and scroll bar are placed by LayoutStrips, not docked: the bar's coming
            // and going changes the viewport's height inside a layout pass, which docking applies late.
            hbar.Visible = false;
            hbar.ValueChanged += delegate { LayoutStrips(); };
            appsCol.Resize += delegate { LayoutStrips(); };
            appsCol.Controls.Add(viewport);
            appsCol.Controls.Add(hbar);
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

            ApplySizes();
            ApplyColors();
            ResumeLayout(true);

            timer.Interval = TickMs;
            timer.Tick += delegate { OnTick(); };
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
        internal ComboBox DeviceBox { get { return deviceBox; } }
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

        // The same as picking the device in the list.
        internal void PickDevice(string id)
        {
            for (int i = 0; i < deviceBox.Items.Count; i++)
                if (((DeviceInfo)deviceBox.Items[i]).Id == id)
                {
                    deviceBox.SelectedIndex = i;
                    OnDevicePicked();
                    return;
                }
        }

        // ---- sizes and colors ----

        float S { get { return Dpi.Scale; } }
        int Px(float v) { return (int)Math.Round(v * S); }
        int StripWidth { get { return Px(92); } }

        void ApplySizes()
        {
            topBar.Height = Px(44);
            deviceHeader.Height = appsHeader.Height = Font.Height + Px(10);
            deviceHeader.Padding = appsHeader.Padding = new Padding(Px(8), 0, 0, 0);
            deviceCol.Width = StripWidth;
            separator.Width = Px(9);
            LayoutTopBar();
            int frameW = Width - ClientSize.Width, frameH = Height - ClientSize.Height;
            MinimumSize = new Size(deviceCol.Width + separator.Width + StripWidth + frameW, Px(330) + frameH);
        }

        void ApplyColors()
        {
            BackColor = theme.Back;
            ForeColor = theme.Text;
            foreach (Control c in new Control[] { topBar, body, deviceCol, appsCol, viewport, separator })
                c.BackColor = theme.Back;
            deviceLabel.ForeColor = theme.Text;
            deviceHeader.ForeColor = appsHeader.ForeColor = theme.SubText;
            deviceBox.BackColor = theme.Back;
            deviceBox.ForeColor = theme.Text;
            deviceStrip.SetTheme(theme);
            foreach (ChannelStrip s in order) s.SetTheme(theme);
            trayMenu.Renderer = theme.MenuRenderer();
            foreach (ToolStripItem i in trayMenu.Items) i.ForeColor = theme.Text;
            if (IsHandleCreated) theme.ApplyTitleBar(Handle);
            theme.ApplyControl(deviceBox, "DarkMode_CFD");
            theme.ApplyControl(hbar, "DarkMode_Explorer");
            separator.Invalidate();
            deviceBox.Invalidate();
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

        void LayoutTopBar()
        {
            int x = Px(12);
            deviceLabel.Location = new Point(x, (topBar.Height - deviceLabel.Height) / 2);
            int bx = deviceLabel.Right + Px(8);
            int want = Px(220);
            foreach (object o in deviceBox.Items)
                want = Math.Max(want, TextRenderer.MeasureText(ItemText((DeviceInfo)o), deviceBox.Font).Width + Px(36));
            int room = Math.Max(Px(120), topBar.ClientSize.Width - bx - Px(12));
            deviceBox.SetBounds(bx, (topBar.Height - deviceBox.Height) / 2, Math.Min(want, room), deviceBox.Height);
            deviceBox.DropDownWidth = Math.Max(deviceBox.Width, Math.Min(want, Px(600)));
        }

        void PaintSeparator(object sender, PaintEventArgs e)
        {
            int x = separator.Width / 2;
            using (Pen p = new Pen(theme.Separator)) e.Graphics.DrawLine(p, x, Px(8), x, separator.Height - Px(8));
        }

        string ItemText(DeviceInfo d)
        {
            return d.Id == mixer.DefaultId ? d.Name + "  (default)" : d.Name;
        }

        void DrawDeviceItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            Color back = selected ? theme.Accent : theme.Back;
            Color fore = selected ? Color.White : theme.Text;
            using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle r = new Rectangle(e.Bounds.X + Px(4), e.Bounds.Y, e.Bounds.Width - Px(4), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, ItemText((DeviceInfo)deviceBox.Items[e.Index]), deviceBox.Font, r, fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // ---- window placement ----

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplySizes();
            Rectangle saved = LoadPlacement();
            int width = FitWidth();
            if (TestMode)
            {
                Bounds = new Rectangle(SystemInformation.VirtualScreen.Right + 200, 0, width, Px(470));
            }
            else if (saved != Rectangle.Empty)
            {
                Bounds = new Rectangle(saved.X, saved.Y, width, Math.Max(MinimumSize.Height, saved.Height));
            }
            else
            {
                Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
                int h = Math.Max(MinimumSize.Height, Px(470));
                Bounds = new Rectangle(wa.X + (wa.Width - width) / 2, wa.Y + (wa.Height - h) / 2, width, h);
            }
            KeepOnScreen();
            loaded = true;
            timer.Start();
        }

        // Wide enough for every channel, up to 90% of the screen.
        int FitWidth()
        {
            int frame = Width - ClientSize.Width;
            int content = deviceCol.Width + separator.Width + Math.Max(1, order.Count) * StripWidth + Px(4);
            int topNeed = deviceBox.Right + Px(12);
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            return Math.Max(MinimumSize.Width, Math.Min(Math.Max(content, topNeed) + frame, wa.Width * 9 / 10));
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
            Bounds = b;
        }

        // Grows the window when apps are added, until the user resizes it themselves.
        void GrowToFit()
        {
            if (userSized || WindowState != FormWindowState.Normal || !Visible) return;
            int w = FitWidth();
            if (w <= Width) return;
            Width = w;
            KeepOnScreen();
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

        string PlacementFile { get { return Path.Combine(DataDir, "window.txt"); } }

        // "left top height", or Rectangle.Empty when there is none or it is off every screen.
        Rectangle LoadPlacement()
        {
            try
            {
                if (!File.Exists(PlacementFile)) return Rectangle.Empty;
                string[] p = File.ReadAllText(PlacementFile).Trim().Split(' ');
                if (p.Length != 3) return Rectangle.Empty;
                Rectangle r = new Rectangle(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture),
                    Px(200), int.Parse(p[2], CultureInfo.InvariantCulture));
                Rectangle titleBar = new Rectangle(r.X, r.Y, r.Width, Px(30));
                foreach (Screen s in Screen.AllScreens)
                    if (s.WorkingArea.IntersectsWith(titleBar)) return r;
            }
            catch (Exception ex) { Log.Write(ex); }
            return Rectangle.Empty;
        }

        void SavePlacement()
        {
            if (!loaded) return;   // started hidden and never opened: keep the saved position
            try
            {
                Rectangle b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(PlacementFile, string.Format(CultureInfo.InvariantCulture, "{0} {1} {2}", b.X, b.Y, b.Height));
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel) SavePlacement();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            if (exitWait != null) exitWait.Unregister(null);
            if (exitEvent != null) exitEvent.Dispose();
            tray.Dispose();   // takes the icon off the taskbar now, not when the pointer next passes it
            Application.RemoveMessageFilter(this);
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            mixer.Dispose();
            base.OnFormClosed(e);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                timer.Dispose();
                tips.Dispose();
                tray.Dispose();
                trayMenu.Dispose();
                icons.Dispose();   // after the strips that draw these bitmaps
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape && e.Modifiers == Keys.None && !deviceBox.DroppedDown)
            {
                e.Handled = true;
                CloseToTray();
            }
        }

        // ---- tray icon ----
        // The X button, Alt+F4 and Esc hide the window and keep the program in the tray. Exit in
        // the tray menu ends it. WM_CLOSE from elsewhere (Task Manager, Windows shutting down)
        // still ends it.

        void SetUpTray()
        {
            ToolStripMenuItem open = new ToolStripMenuItem("Open Volume Mixer", null, delegate { ShowMixer(); });
            open.Font = new Font(trayMenu.Font, FontStyle.Bold);
            trayMenu.Items.Add(open);
            startItem = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartWithWindows(); });
            trayMenu.Items.Add(startItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("Exit", null, delegate { Close(); }));
            trayMenu.ShowImageMargin = false;
            trayMenu.ShowCheckMargin = true;
            trayMenu.Opening += delegate { UpdateTrayMenu(); };
            tray.ContextMenuStrip = trayMenu;
            tray.Text = "Volume Mixer";
            int size = SystemInformation.SmallIconSize.Width;
            tray.Icon = IconCache.LoadIcon(Path.Combine(Environment.SystemDirectory, "SndVol.exe"), 0, size) ?? SystemIcons.Application;
            // Clicking the tray icon makes the taskbar the foreground window before the click
            // arrives, so "was the mixer in front" is judged by how recently it lost the foreground.
            tray.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                inFrontAtTrayClick = Visible && WindowState != FormWindowState.Minimized &&
                    (ActiveForm == this || unchecked(Environment.TickCount - deactivatedAt) < 500);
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
                Close();
                return;
            }
            SavePlacement();
            timer.Stop();
            Hide();
            deviceStrip.ClearPeak();
            foreach (ChannelStrip s in order) s.ClearPeak();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            deactivatedAt = Environment.TickCount;
        }

        // ---- requests from other copies, the install scripts and Explorer ----

        // install.ps1 and uninstall.ps1 set this event to make the copy with that process id exit.
        // Unlike a window message it also reaches a copy on another desktop (the tests run one there).
        public static string ExitEventName(int pid)
        {
            return @"Local\BetterVolumeMixer.Exit." + pid.ToString(CultureInfo.InvariantCulture);
        }

        void ListenForExitRequest()
        {
            try
            {
                exitEvent = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, ExitEventName(ProcessId));
                exitWait = System.Threading.ThreadPool.RegisterWaitForSingleObject(exitEvent, delegate
                {
                    try { BeginInvoke((MethodInvoker)Close); } catch (InvalidOperationException) { }   // already closing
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

        // Shows the window with the app list as it is now, and starts polling again.
        void ShowMixer()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (!Visible) Show();
            try { PollNow(); } catch (Exception ex) { Log.Write(ex); }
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
            updatingDeviceBox = true;
            try
            {
                deviceBox.BeginUpdate();
                deviceBox.Items.Clear();
                foreach (DeviceInfo d in mixer.Devices)
                {
                    int i = deviceBox.Items.Add(d);
                    if (mixer.Device != null && d.Id == mixer.Device.Id) deviceBox.SelectedIndex = i;
                }
                deviceBox.EndUpdate();
            }
            finally { updatingDeviceBox = false; }
            LayoutTopBar();

            DeviceInfo dev = mixer.Device;
            deviceStrip.Enabled = dev != null && mixer.HasDevice;
            deviceStrip.LevelLocked = mixer.MasterLocked;
            deviceStrip.SetTitle(dev != null ? dev.Description : "No output device");
            int iconSize = ChannelStrip.IconSize();
            deviceStrip.SetIcon(icons.Get(dev != null && dev.IconPath.Length > 0 ? dev.IconPath : FallbackDeviceIcon, iconSize));
            string tip = dev == null ? "No output device is connected"
                : mixer.MasterLocked ? dev.Name + "\nThis device's volume is set on the device itself." : dev.Name;
            SetTip(deviceStrip, tip);
            Text = dev != null ? "Volume Mixer - " + dev.Name : "Volume Mixer";
            deviceStrip.AccessibleDescription = "Device volume";
        }

        void OnDevicePicked()
        {
            if (updatingDeviceBox) return;
            DeviceInfo d = deviceBox.SelectedItem as DeviceInfo;
            if (d == null) return;
            try
            {
                mixer.Select(d.Id);
                RefreshDeviceUi();
                SyncStrips();
                UpdateLevels();
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        // Makes the channels match mixer.Groups: adds, removes, reorders, renames.
        void SyncStrips()
        {
            int iconSize = ChannelStrip.IconSize();
            HashSet<string> live = new HashSet<string>();
            List<ChannelStrip> next = new List<ChannelStrip>();
            foreach (AppGroup g in mixer.Groups)
            {
                live.Add(g.Key);
                ChannelStrip s;
                if (!strips.TryGetValue(g.Key, out s))
                {
                    s = NewStrip(g.Key);
                    strips[g.Key] = s;
                }
                s.SetTitle(g.Name);
                s.SetIcon(icons.Get(g.IconSource, iconSize));
                SetTip(s, g.Detail);
                next.Add(s);
            }

            List<string> gone = new List<string>();
            foreach (KeyValuePair<string, ChannelStrip> kv in strips) if (!live.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (string key in gone)
            {
                ChannelStrip s = strips[key];
                strips.Remove(key);
                tipText.Remove(s);
                tips.SetToolTip(s, null);
                viewport.Controls.Remove(s);
                s.Dispose();
            }

            bool changed = next.Count != order.Count;
            for (int i = 0; !changed && i < next.Count; i++) changed = !ReferenceEquals(next[i], order[i]);
            if (!changed) return;

            order.Clear();
            order.AddRange(next);
            for (int i = 0; i < order.Count; i++) order[i].TabIndex = i;
            LayoutStrips();
            GrowToFit();
        }

        ChannelStrip NewStrip(string key)
        {
            ChannelStrip s = new ChannelStrip(theme);
            s.Tag = key;
            s.VolumeEdited += delegate
            {
                AppGroup g = GroupFor(s);
                if (g != null) g.SetVolume(s.Percent / 100f);
            };
            s.MuteEdited += delegate
            {
                AppGroup g = GroupFor(s);
                if (g != null) g.SetMute(s.Muted);
            };
            s.Enter += delegate { ScrollIntoView(s); };
            viewport.Controls.Add(s);
            return s;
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
            tips.SetToolTip(c, text);
        }

        static int Pct(float v) { return (int)Math.Round(v * 100f); }

        // A level that cannot be read leaves the channel as it was (see Mixer.ReadMaster, AppGroup.Read).
        internal void UpdateLevels()
        {
            float level;
            bool mute;
            if (mixer.HasDevice)
            {
                if (mixer.ReadMaster(out level, out mute)) deviceStrip.SetState(Pct(level), mute);
                deviceStrip.SetPeak(mixer.MasterPeak);
            }
            foreach (AppGroup g in mixer.Groups)
            {
                ChannelStrip s;
                if (!strips.TryGetValue(g.Key, out s)) continue;
                if (g.Read(out level, out mute)) s.SetState(Pct(level), mute);
                s.SetPeak(g.Peak);
            }
        }

        // ---- the scrolling row of app channels ----

        void LayoutStrips()
        {
            int w = StripWidth;
            int content = order.Count * w;
            int top = appsHeader.Bottom;
            int view = appsCol.ClientSize.Width;
            bool needBar = content > view && view > 0;
            int barH = needBar ? SystemInformation.HorizontalScrollBarHeight : 0;
            int h = Math.Max(0, appsCol.ClientSize.Height - top - barH);
            Rectangle vr = new Rectangle(0, top, view, h);
            if (viewport.Bounds != vr) viewport.Bounds = vr;
            if (needBar) hbar.SetBounds(0, top + h, view, barH);
            if (hbar.Visible != needBar) hbar.Visible = needBar;
            // The device's slider keeps level with the apps' while the bar takes room under them.
            if (deviceCol.Padding.Bottom != barH) deviceCol.Padding = new Padding(0, 0, 0, barH);
            if (needBar)
            {
                hbar.Minimum = 0;
                hbar.Maximum = content - 1;
                hbar.LargeChange = Math.Max(1, view);
                hbar.SmallChange = w;
                int max = content - view;
                if (hbar.Value > max) hbar.Value = max;
            }
            int x0 = needBar ? -hbar.Value : 0;
            for (int i = 0; i < order.Count; i++)
            {
                Rectangle r = new Rectangle(x0 + i * w, 0, w, h);
                if (order[i].Bounds != r) order[i].Bounds = r;
            }
        }

        void ScrollBy(int dx)
        {
            if (!hbar.Visible) return;
            int max = hbar.Maximum - hbar.LargeChange + 1;
            hbar.Value = Math.Max(0, Math.Min(max, hbar.Value + dx));
        }

        void ScrollIntoView(ChannelStrip s)
        {
            if (!hbar.Visible) return;
            int i = order.IndexOf(s);
            if (i < 0) return;
            int left = i * StripWidth, right = left + StripWidth, view = viewport.ClientSize.Width;
            if (left < hbar.Value) ScrollBy(left - hbar.Value);
            else if (right > hbar.Value + view) ScrollBy(right - (hbar.Value + view));
        }

        // The wheel always acts on what is under the pointer: a channel's level, or (with Shift,
        // or over empty space in the app row) the sideways scroll.
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL && m.Msg != WM_MOUSEHWHEEL) return false;
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            Point pt = new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF));

            Control c = Control.FromChildHandle(WindowFromPoint(pt));
            if (c == null || c.FindForm() != this) c = Control.FromChildHandle(m.HWnd);
            if (c == null || c.FindForm() != this) return false;

            ChannelStrip strip = c as ChannelStrip;
            bool inApps = c == viewport || c == hbar || c == appsCol || c == appsHeader || (strip != null && strip != deviceStrip);
            bool shift = (Control.ModifierKeys & Keys.Shift) != 0;

            if (m.Msg == WM_MOUSEHWHEEL || (inApps && (shift || strip == null)))
            {
                if (!inApps) return false;
                int dir = m.Msg == WM_MOUSEHWHEEL ? 1 : -1;   // wheel up scrolls left; tilt right scrolls right
                ScrollBy(dir * Math.Sign(delta) * StripWidth);
                return true;
            }
            if (strip != null)
            {
                strip.Wheel(delta);
                return true;
            }
            return false;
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
