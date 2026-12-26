using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace quickHide
{
    // 使用 CheckBox 保留键盘操作与辅助功能语义，自绘 iOS 风格开关：
    // 关 = 浅灰轨道（--lg-segment-track），开 = 绿色（--lg-on），白色圆钮带投影，
    // 切换时圆钮滑动、轨道颜色渐变，按下时圆钮横向拉长（iOS 的"果冻"手感）。
    class ToggleSwitch : CheckBox
    {
        const int DurationMs = 180;

        bool hovered;
        bool pressed;
        float progress;      // 0 = 关，1 = 开（动画中间值）
        float pressAmount;   // 0..1，按下时圆钮拉长
        float fromProgress, toProgress;
        DateTime animStart;
        readonly Timer anim = new Timer { Interval = 15 };

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Size = new Size(46, 28);
            Cursor = Cursors.Hand;
            TabStop = true;
            Text = "";
            anim.Tick += (s, e) => Step();
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            float target = Checked ? 1f : 0f;
            // 句柄未建好（构造/回填配置时）直接跳到终态，不做动画
            if (!IsHandleCreated || !Visible)
            {
                anim.Stop();
                progress = target;
                Invalidate();
                return;
            }
            fromProgress = progress;
            toProgress = target;
            animStart = DateTime.UtcNow;
            anim.Start();
        }

        void Step()
        {
            float t = (float)((DateTime.UtcNow - animStart).TotalMilliseconds / DurationMs);
            if (t >= 1f) { t = 1f; anim.Stop(); }
            // ease-out cubic，与 --lg-ease 的收尾手感接近
            float eased = 1f - (float)Math.Pow(1f - t, 3);
            progress = fromProgress + (toProgress - fromProgress) * eased;
            float press = pressed ? 1f : 0f;
            pressAmount += (press - pressAmount) * 0.45f;
            if (Math.Abs(press - pressAmount) > 0.01f && !anim.Enabled) anim.Start();
            Invalidate();
        }

        void Kick()
        {
            if (!anim.Enabled) { fromProgress = toProgress = progress; animStart = DateTime.UtcNow.AddMilliseconds(-DurationMs); anim.Start(); }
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
            Kick();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) pressed = true;
            Kick();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressed = false;
            Kick();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) anim.Dispose();
            base.Dispose(disposing);
        }

        static Color Lerp(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color back = Parent != null ? Parent.BackColor : BackColor;
            g.Clear(back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = Height / 28F;
            var track = new RectangleF(1.5f * scale, 2 * scale, Width - 3 * scale, Height - 4 * scale);
            if (track.Width < track.Height || track.Height <= 0) return;

            // 关：rgb(120 120 128 / .16) 叠在底色上；开：#34c759
            Color off = Theme.Blend(back, Color.FromArgb(120, 120, 128), hovered ? 0.24f : 0.18f);
            Color fill = Lerp(off, Theme.On, progress);
            if (!Enabled) fill = Theme.Blend(back, fill, 0.45f);
            using (var path = Theme.RoundRect(track, track.Height / 2))
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, path);

            float inset = 2 * scale;
            float diameter = track.Height - inset * 2;
            float knobWidth = diameter + diameter * 0.28f * pressAmount;
            float travel = track.Width - inset * 2 - knobWidth;
            float x = track.Left + inset + travel * progress;
            float y = track.Top + inset;
            var knob = new RectangleF(x, y, knobWidth, diameter);

            // 双层柔和投影：贴近 iOS 圆钮的悬浮感
            var s1 = knob; s1.Offset(0, 1.5f * scale);
            using (var path = Theme.RoundRect(s1, diameter / 2))
            using (var brush = new SolidBrush(Color.FromArgb(Enabled ? 30 : 12, 0, 0, 0)))
                g.FillPath(brush, path);
            var s2 = knob; s2.Inflate(0.5f * scale, 0.5f * scale);
            using (var path = Theme.RoundRect(s2, s2.Height / 2))
            using (var brush = new SolidBrush(Color.FromArgb(Enabled ? 14 : 6, 0, 0, 0)))
                g.FillPath(brush, path);
            using (var path = Theme.RoundRect(knob, diameter / 2))
            using (var brush = new SolidBrush(Enabled ? Color.White : Theme.Blend(back, Color.White, 0.8f)))
                g.FillPath(brush, path);

            if (Focused && ShowFocusCues)
            {
                var ring = track;
                ring.Inflate(-0.5f, -0.5f);
                using (var path = Theme.RoundRect(ring, ring.Height / 2))
                using (var pen = new Pen(Color.FromArgb(150, Theme.Accent), 1.5f * scale)) g.DrawPath(pen, path);
            }
        }
    }
}
