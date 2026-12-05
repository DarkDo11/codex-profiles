using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexProfileSwitcher
{
    internal static class UiStyle
    {
        internal static readonly Color Ink = Color.FromArgb(29, 41, 57);
        internal static readonly Color Muted = Color.FromArgb(75, 92, 113);
        internal static readonly Color Accent = Color.FromArgb(23, 105, 84);
        internal static readonly Color Danger = Color.FromArgb(163, 45, 50);
        private static readonly Color DarkMuted = Color.FromArgb(177, 190, 207);
        private static readonly Color DarkAccent = Color.FromArgb(118, 219, 180);
        private static readonly Color DarkDanger = Color.FromArgb(255, 158, 158);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr handle, string app, string idList);

        internal static Color Background(bool dark) { return dark ? Color.FromArgb(24, 31, 41) : Color.FromArgb(248, 250, 252); }
        internal static Color Surface(bool dark) { return dark ? Color.FromArgb(32, 42, 55) : Color.White; }
        internal static Color TextColor(bool dark) { return dark ? Color.FromArgb(233, 239, 247) : Ink; }
        internal static Color Secondary(bool dark) { return dark ? DarkMuted : Muted; }
        internal static Color Selection(bool dark) { return dark ? Color.FromArgb(43, 75, 98) : Color.FromArgb(213, 233, 243); }
        private static Color Border(bool dark) { return dark ? Color.FromArgb(82, 102, 122) : Color.FromArgb(176, 190, 203); }

        public static Button Button(string text, bool primary)
        {
            return new StyledButton(primary) { Text = text, AutoSize = false, Size = new Size(200, 38), FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand, Margin = new Padding(0, 0, 10, 10), UseVisualStyleBackColor = false };
        }

        public static Label Label(string text, float size, Color color)
        {
            return new Label { Text = text, AutoSize = true, Font = new Font("Segoe UI", size), ForeColor = color };
        }

        public static void Apply(Control control, bool dark)
        {
            if (control is Form)
            {
                ((Form)control).Icon = AppBranding.Icon;
                int enabled = dark ? 1 : 0;
                if (Environment.OSVersion.Version.Major >= 6 &&
                    DwmSetWindowAttribute(control.Handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(control.Handle, 19, ref enabled, sizeof(int));
                control.BackColor = Background(dark);
                control.ForeColor = TextColor(dark);
            }
            else if (control is Label)
            {
                Color existing = control.ForeColor;
                if (existing == Muted || existing == DarkMuted) control.ForeColor = Secondary(dark);
                else if (existing == Accent || existing == DarkAccent) control.ForeColor = dark ? DarkAccent : Accent;
                else if (existing == Danger || existing == DarkDanger) control.ForeColor = dark ? DarkDanger : Danger;
                else control.ForeColor = TextColor(dark);
            }
            else if (control is Button)
            {
                Button button = (Button)control;
                StyledButton styled = button as StyledButton;
                bool primary = styled != null && styled.Primary;
                if (styled != null) styled.Dark = dark;
                bool danger = button.ForeColor == Danger || button.ForeColor == DarkDanger;
                Color primaryColor = dark ? Color.FromArgb(35, 115, 93) : Accent;
                button.BackColor = primary ? primaryColor : Surface(dark);
                button.ForeColor = primary ? Color.White : danger ? (dark ? DarkDanger : Danger) : TextColor(dark);
                button.FlatAppearance.BorderColor = primary ? primaryColor : Border(dark);
                button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(20, 92, 75) : Selection(dark);
                button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(16, 76, 62) : Selection(dark);
            }
            else if (control is TextBoxBase || control is ComboBox || control is ListBox || control is ListView || control is TreeView)
            {
                control.BackColor = Surface(dark);
                control.ForeColor = TextColor(dark);
                SetWindowTheme(control.Handle, dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            else if (control is Panel || control is GroupBox)
            {
                control.BackColor = control.Name == "Sidebar" || control.Name == "LimitsPanel" ? Surface(dark) : Background(dark);
                control.ForeColor = TextColor(dark);
            }

            Control[] children = new Control[control.Controls.Count];
            control.Controls.CopyTo(children, 0);
            foreach (Control child in children) Apply(child, dark);
            control.Invalidate();
        }

        internal static ComboBox Choice(string name)
        {
            ComboBox combo = new StyledComboBox { Name = name, DropDownStyle = ComboBoxStyle.DropDownList,
                DrawMode = DrawMode.OwnerDrawFixed, FlatStyle = FlatStyle.Flat, ItemHeight = 24 };
            combo.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                bool dark = combo.BackColor == Surface(true);
                using (SolidBrush brush = new SolidBrush(selected ? Selection(dark) : combo.BackColor))
                    e.Graphics.FillRectangle(brush, e.Bounds);
                TextRenderer.DrawText(e.Graphics, combo.GetItemText(combo.Items[e.Index]), combo.Font, e.Bounds,
                    combo.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                e.DrawFocusRectangle();
            };
            return combo;
        }

        private sealed class StyledButton : Button
        {
            internal readonly bool Primary;
            internal bool Dark;
            internal StyledButton(bool primary) { Primary = primary; }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled) { base.OnPaint(e); return; }
                Rectangle bounds = ClientRectangle;
                using (SolidBrush background = new SolidBrush(Surface(Dark))) e.Graphics.FillRectangle(background, bounds);
                ControlPaint.DrawBorder(e.Graphics, bounds, Border(Dark), ButtonBorderStyle.Solid);
                Color text = Dark ? Color.FromArgb(151, 168, 189) : Color.FromArgb(94, 111, 130);
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private sealed class StyledComboBox : ComboBox
        {
            private const int PaintMessage = 0x000F;
            private const int PrintClientMessage = 0x0318;

            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                if (BackColor != Surface(true) || !IsHandleCreated || Width <= 0 ||
                    (message.Msg != PaintMessage && message.Msg != PrintClientMessage)) return;
                using (Graphics graphics = message.Msg == PrintClientMessage && message.WParam != IntPtr.Zero
                    ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle))
                {
                    int width = SystemInformation.VerticalScrollBarWidth;
                    Rectangle button = new Rectangle(Width - width - 1, 1, width, Height - 2);
                    using (SolidBrush background = new SolidBrush(Background(true))) graphics.FillRectangle(background, button);
                    int x = button.Left + button.Width / 2;
                    int y = Height / 2;
                    using (Pen pen = new Pen(Secondary(true), 1.5f))
                        graphics.DrawLines(pen, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
                }
            }
        }
    }
}
