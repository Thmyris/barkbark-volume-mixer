// The update offer: the new version, what's new in it, "Update now", "Later", "Skip this version",
// and the switch for the daily check. In the app's dark or light colors.
using System;
using BarkBark;
using System.Drawing;
using System.Windows.Forms;

namespace BarkBarkMixer
{
    public sealed class UpdateDialog : Form
    {
        public string Choice = "later";   // "update", "later" or "skip"
        readonly CheckBox auto = new CheckBox();

        public bool AutoCheck { get { return auto.Checked; } }

        static int Px(float v) { return (int)Math.Round(v * Dpi.Scale); }

        public UpdateDialog(Theme theme, Updater.Release release, bool autoCheck)
        {
            Text = "Update available";
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = theme.Back;
            ForeColor = theme.Text;
            int w = Px(460), pad = Px(16), y = pad;

            Label title = new Label { Text = "Version " + release.Version + " is available", AutoSize = false, ForeColor = theme.Text,
                                      Font = new Font(Font.FontFamily, Font.SizeInPoints + 3, FontStyle.Bold) };
            title.SetBounds(pad, y, w - 2 * pad, title.Font.Height + Px(4));
            y = title.Bottom + Px(2);
            Label have = new Label { Text = "You have version " + App.Version + ".", AutoSize = false, ForeColor = theme.SubText };
            have.SetBounds(pad, y, w - 2 * pad, Font.Height + Px(2));
            y = have.Bottom + Px(10);
            Controls.Add(title);
            Controls.Add(have);

            if (release.Notes.Length > 0)
            {
                Label head = new Label { Text = "What's new", AutoSize = false, ForeColor = theme.Text, Font = new Font(Font, FontStyle.Bold) };
                head.SetBounds(pad, y, w - 2 * pad, Font.Height + Px(2));
                y = head.Bottom + Px(4);
                TextBox notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
                                              BackColor = theme.Hover, ForeColor = theme.Text, Text = release.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n"),
                                              TabStop = false };
                int lines = Math.Min(12, Math.Max(3, notes.Text.Split('\n').Length + 1));
                notes.SetBounds(pad, y, w - 2 * pad, lines * Font.Height + Px(8));
                y = notes.Bottom + Px(10);
                Controls.Add(head);
                Controls.Add(notes);
            }

            auto.Text = "Check for updates automatically";
            auto.Checked = autoCheck;
            auto.ForeColor = theme.Text;
            auto.AutoSize = true;
            auto.Location = new Point(pad, y);
            Controls.Add(auto);
            y += auto.PreferredSize.Height + Px(12);

            Button now = MakeButton("Update now", theme, "update");
            Button later = MakeButton("Later", theme, "later");
            Button skip = MakeButton("Skip this version", theme, "skip");
            int bh = now.Height;
            later.Location = new Point(w - pad - later.Width, y);
            now.Location = new Point(later.Left - Px(8) - now.Width, y);
            skip.Location = new Point(pad, y);
            Controls.Add(now);
            Controls.Add(later);
            Controls.Add(skip);
            AcceptButton = now;
            CancelButton = later;
            ClientSize = new Size(w, y + bh + pad);
            HandleCreated += delegate { theme.ApplyTitleBar(Handle); };
        }

        Button MakeButton(string text, Theme theme, string choice)
        {
            Button b = new Button { Text = text, FlatStyle = FlatStyle.Flat, BackColor = theme.Hover, ForeColor = theme.Text, AutoSize = true,
                                    Padding = new Padding(Px(8), Px(2), Px(8), Px(2)) };
            b.FlatAppearance.BorderColor = theme.Separator;
            b.Size = b.PreferredSize;
            b.Click += delegate { Choice = choice; Close(); };
            return b;
        }
    }
}
