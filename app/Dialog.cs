using System;
using System.Drawing;
using System.Media;
using System.Windows.Forms;

namespace ClashGuard
{
    /// <summary>
    /// The app's message box: the calls of MessageBox.Show, drawn in the theme instead of the
    /// system's white box. A state mark and a heading, the text with "• " lines as an indented
    /// list, and the buttons on the dark footer. A caption "ClashGuard · 标题" gives the title
    /// bar "ClashGuard" and the heading "标题"; without one, a short first paragraph becomes the
    /// heading. <paramref name="yes"/> / <paramref name="no"/> rename the first two buttons, so a
    /// question can be answered with verbs (关闭保护 / 先不关) rather than 是 / 否.
    /// The default button is the green one; with a warning whose default is the second button,
    /// the first is drawn as dangerous.
    /// </summary>
    static class Dialog
    {
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons = MessageBoxButtons.OK,
            MessageBoxIcon icon = MessageBoxIcon.None, MessageBoxDefaultButton def = MessageBoxDefaultButton.Button1,
            string yes = null, string no = null)
        {
            return Show(null, text, caption, buttons, icon, def, yes, no);
        }

        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons = MessageBoxButtons.OK,
            MessageBoxIcon icon = MessageBoxIcon.None, MessageBoxDefaultButton def = MessageBoxDefaultButton.Button1,
            string yes = null, string no = null)
        {
            var c = owner as Control;
            if (c != null && !c.IsDisposed && c.IsHandleCreated && c.InvokeRequired)
                return (DialogResult)c.Invoke(new Func<DialogResult>(() => Show(owner, text, caption, buttons, icon, def, yes, no)));
            try
            {
                Form of = c != null && !c.IsDisposed ? c.FindForm() : null;
                if (of != null && (!of.Visible || of.WindowState == FormWindowState.Minimized)) of = null;
                using (var f = new DialogForm(text, caption, buttons, icon, def, yes, no))
                {
                    if (of == null)
                    {
                        // from the tray, or over a hidden window: in front, and findable on the task bar
                        f.StartPosition = FormStartPosition.CenterScreen;
                        f.ShowInTaskbar = true;
                        f.TopMost = true;
                    }
                    return f.ShowDialog(of);
                }
            }
            catch (Exception e)
            {
                App.Log("dialog: " + e.Message);
                return MessageBox.Show(owner, text, caption, buttons, icon, def);
            }
        }
    }

    sealed class DialogForm : Form
    {
        static readonly Font Heading = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);

        readonly string _copy;
        readonly MessageBoxIcon _icon;
        readonly DialogResult _closeResult;
        readonly FlatButton _default;

        public DialogForm(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton def, string yes, string no)
        {
            Theme.Window(this);
            _icon = icon;
            text = (text ?? "").Replace("\r\n", "\n").Trim('\n');
            string title = string.IsNullOrEmpty(caption) ? "ClashGuard" : caption, heading = null;
            _copy = title + "\r\n\r\n" + text.Replace("\n", "\r\n");
            int dot = title.IndexOf(" · ", StringComparison.Ordinal);
            if (dot >= 0)
            {
                heading = title.Substring(dot + 3).Replace("⚠", "").Trim();
                title = title.Substring(0, dot);
            }
            else
            {
                int para = text.IndexOf("\n\n", StringComparison.Ordinal);
                string first = para > 0 ? text.Substring(0, para) : null;
                if (first != null && first.IndexOf('\n') < 0 && first.Length <= 36)
                {
                    heading = first;
                    text = text.Substring(para + 2).Trim('\n');
                }
            }

            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterParent;

            Mark mark;
            switch (icon)
            {
                case MessageBoxIcon.Error: mark = Mark.Fail; break;
                case MessageBoxIcon.Warning: mark = Mark.Warn; break;
                case MessageBoxIcon.Information:
                case MessageBoxIcon.Question: mark = Mark.Info; break;
                default: mark = Mark.None; break;
            }

            // ---- the message
            int pad = Ui.Px(24), markSize = Ui.Px(28), width = Ui.Px(460);
            int x = mark == Mark.None ? pad : pad + markSize + Ui.Px(14), tw = width - x - pad, y = pad;
            var body = new Panel { BackColor = Theme.Bg, Dock = DockStyle.Fill };
            int markY = y;
            if (heading != null)
            {
                int hh = TextRenderer.MeasureText(heading, Heading, new Size(tw, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding).Height;
                int line = TextRenderer.MeasureText("国", Heading, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Height;
                body.Controls.Add(new Label
                {
                    Text = heading, Font = Heading, ForeColor = Theme.Text, UseMnemonic = false, AutoSize = false,
                    Location = new Point(x, y), Size = new Size(tw, hh), BackColor = Color.Transparent,
                });
                markY = y + (line - markSize) / 2;
                y += hh + (text.Length > 0 ? Ui.Px(10) : 0);
            }
            if (text.Length > 0)
            {
                var t = new DialogText { Text = text, ForeColor = heading != null ? Theme.Text2 : Theme.Text, Location = new Point(x, y), Width = tw };
                t.Fit();
                body.Controls.Add(t);
                if (heading == null)
                {
                    int line = TextRenderer.MeasureText("国", t.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Height;
                    markY = y + (line - markSize) / 2;
                }
                y += t.Height;
            }
            y += pad;
            if (mark != Mark.None)
            {
                var m = new MarkBox { Mark = mark, Bounds = new Rectangle(pad, Math.Max(Ui.Px(8), markY), markSize, markSize) };
                body.Controls.Add(m);
                y = Math.Max(y, m.Bottom + pad);
            }

            // ---- the buttons, on the chrome, in the system's order (是 before 否), on the right
            var bar = new Panel { Dock = DockStyle.Bottom, Height = Ui.Px(64), BackColor = Theme.Rail };
            string[] labels;
            DialogResult[] results;
            switch (buttons)
            {
                case MessageBoxButtons.OKCancel: labels = new[] { L.T("确定", "OK"), L.T("取消", "Cancel") }; results = new[] { DialogResult.OK, DialogResult.Cancel }; break;
                case MessageBoxButtons.YesNo: labels = new[] { L.T("是", "Yes"), L.T("否", "No") }; results = new[] { DialogResult.Yes, DialogResult.No }; break;
                case MessageBoxButtons.YesNoCancel: labels = new[] { L.T("是", "Yes"), L.T("否", "No"), L.T("取消", "Cancel") }; results = new[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel }; break;
                case MessageBoxButtons.RetryCancel: labels = new[] { L.T("重试", "Retry"), L.T("取消", "Cancel") }; results = new[] { DialogResult.Retry, DialogResult.Cancel }; break;
                case MessageBoxButtons.AbortRetryIgnore: labels = new[] { L.T("中止", "Abort"), L.T("重试", "Retry"), L.T("忽略", "Ignore") }; results = new[] { DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore }; break;
                default: labels = new[] { L.T("确定", "OK") }; results = new[] { DialogResult.OK }; break;
            }
            if (yes != null) labels[0] = yes;
            if (no != null && labels.Length > 1) labels[1] = no;
            int d = def == MessageBoxDefaultButton.Button3 ? 2 : def == MessageBoxDefaultButton.Button2 ? 1 : 0;
            if (d >= labels.Length) d = 0;
            bool risky = d > 0 && icon == MessageBoxIcon.Warning;

            var made = new FlatButton[labels.Length];
            int bx = width - pad;
            for (int i = labels.Length - 1; i >= 0; i--)
            {
                ButtonKind kind = i == d ? ButtonKind.Primary : i == 0 && risky ? ButtonKind.Danger : ButtonKind.Secondary;
                var b = new FlatButton(labels[i], kind) { MinimumSize = new Size(Ui.Px(84), 0) };
                b.Size = b.GetPreferredSize(Size.Empty);
                b.Location = new Point(bx - b.Width, (bar.Height - b.Height) / 2);
                bx = b.Left - Ui.Px(8);
                DialogResult r = results[i];
                b.Click += (s, e) => { DialogResult = r; Close(); };
                bar.Controls.Add(b);
                made[i] = b;
            }
            _default = made[d];
            AcceptButton = made[d];
            int cancel = Array.IndexOf(results, DialogResult.Cancel);
            if (cancel < 0) cancel = Array.IndexOf(results, DialogResult.No);
            if (cancel < 0) cancel = results.Length == 1 ? 0 : -1;
            CancelButton = cancel >= 0 ? made[cancel] : null;
            _closeResult = cancel >= 0 ? results[cancel] : results[0];
            // the bar never cuts the buttons when the labels are long
            if (bx < pad - Ui.Px(8)) width += pad - Ui.Px(8) - bx;

            Controls.Add(body);
            Controls.Add(bar);
            ClientSize = new Size(width, y + bar.Height);
            if (bx < pad - Ui.Px(8))
                foreach (Control b in bar.Controls) b.Left += pad - Ui.Px(8) - bx;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            _default.Focus();
            switch (_icon)
            {
                case MessageBoxIcon.Error: SystemSounds.Hand.Play(); break;
                case MessageBoxIcon.Warning: SystemSounds.Exclamation.Play(); break;
                case MessageBoxIcon.Information: SystemSounds.Asterisk.Play(); break;
                case MessageBoxIcon.Question: SystemSounds.Question.Play(); break;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            // like the system box: Ctrl+C copies the message (for pasting into a chat)
            if (e.Control && e.KeyCode == Keys.C)
            {
                try { Clipboard.SetText(_copy); } catch { }
                e.Handled = true;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.None) DialogResult = _closeResult; // the title bar's ×
            base.OnFormClosing(e);
        }

        /// <summary>The state mark beside the heading.</summary>
        sealed class MarkBox : Painted
        {
            public Mark Mark;

            protected override void OnPaint(PaintEventArgs e)
            {
                ClearBack(e.Graphics);
                Marks.Draw(e.Graphics, Mark, ClientRectangle);
            }
        }
    }

    /// <summary>A message: lines wrapped to the width, "• " lines as a list with a hanging indent, blank lines as a gap.</summary>
    sealed class DialogText : Wrapping
    {
        protected override int HeightFor(int width) { return Lay(null, width); }

        protected override void OnPaint(PaintEventArgs e)
        {
            ClearBack(e.Graphics);
            Lay(e.Graphics, Width);
        }

        int Lay(Graphics g, int width)
        {
            if (string.IsNullOrEmpty(Text) || width <= 0) return 0;
            int indent = Ui.Px(16), y = 0;
            int line = TextRenderer.MeasureText("国", Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Height;
            bool prevBullet = false;
            foreach (string raw in Text.Split('\n'))
            {
                string s = raw.TrimEnd();
                if (s.Length == 0) { y += Ui.Px(8); prevBullet = false; continue; }
                bool bullet = s.StartsWith("• ", StringComparison.Ordinal);
                string t = bullet ? s.Substring(2) : s;
                int x = bullet ? indent : 0;
                if (bullet && prevBullet) y += Ui.Px(4);
                int h = TextHeight(t, Font, width - x);
                if (g != null)
                {
                    if (bullet)
                    {
                        int dd = Ui.Px(5);
                        var old = g.SmoothingMode;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        using (var b = new SolidBrush(Theme.Faint)) g.FillEllipse(b, Ui.Px(3), y + (line - dd) / 2f, dd, dd);
                        g.SmoothingMode = old;
                    }
                    DrawWrapped(g, t, Font, ForeColor, new Rectangle(x, y, width - x, h + 1));
                }
                y += h;
                prevBullet = bullet;
            }
            return y;
        }
    }
}
