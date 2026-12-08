using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace quickHide
{
    // 使用 CheckBox 保留键盘操作与辅助功能语义，自绘与深色设置页一致的开关。
    class ToggleSwitch : CheckBox
    {
        bool hovered;
        bool pressed;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Size = new Size(42, 24);
            Cursor = Cursors.Hand;
            TabStop = true;
            Text = "";
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode != Keys.Enter) return;
            OnClick(EventArgs.Empty);
            e.Handled = e.SuppressKeyPress = true;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) pressed = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressed = false;
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = Height / 28F;
            var track = new RectangleF(2 * scale, 3 * scale, Width - 4 * scale, Height - 6 * scale);
            if (track.Width < track.Height || track.Height <= 0) return;
            Color fill = Enabled ? (Checked ? Theme.Accent : Theme.Lighten(Theme.Btn, 8)) : Theme.Panel;
            if (Enabled && hovered) fill = Theme.Lighten(fill, pressed ? 2 : 10);
            using (var path = Capsule(track))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                using (var pen = new Pen(Checked ? fill : Theme.Lighten(Theme.Border, 12), Math.Max(1, scale)))
                    g.DrawPath(pen, path);
            }

            float diameter = track.Height - 4 * scale;
            float x = Checked ? track.Right - diameter - 2 * scale : track.Left + 2 * scale;
            float y = track.Top + 2 * scale;
            using (var shadow = new SolidBrush(Color.FromArgb(40, Color.Black)))
                g.FillEllipse(shadow, x, y + scale, diameter, diameter);
            using (var brush = new SolidBrush(Enabled ? (Checked ? Color.White : Theme.Fg) : Theme.FgDim))
                g.FillEllipse(brush, x, y, diameter, diameter);

            if (Focused && ShowFocusCues)
            {
                track.Inflate(1.5F * scale, 1.5F * scale);
                using (var path = Capsule(track))
                using (var pen = new Pen(Theme.Accent, Math.Max(1, scale))) g.DrawPath(pen, path);
            }
        }

        static GraphicsPath Capsule(RectangleF bounds)
        {
            var path = new GraphicsPath();
            path.AddArc(bounds.Left, bounds.Top, bounds.Height, bounds.Height, 90, 180);
            path.AddArc(bounds.Right - bounds.Height, bounds.Top, bounds.Height, bounds.Height, 270, 180);
            path.CloseFigure();
            return path;
        }
    }
}
