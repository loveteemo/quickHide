// ToastWindow.cs —— 应用内 toast 浮层（右下角、不抢焦点、自动淡出）
// 不用托盘气泡：Win11 勿扰/通知设置会静默吞掉 NotifyIcon 气泡，自绘浮层保证可见
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace quickHide
{
    // 提示类别：决定左侧色条颜色（成功=绿、常规=蓝、受阻=琥珀）
    enum ToastKind { Info, Ok, Warn }

    class ToastWindow : Form
    {
        const int LifeMs = 2400;   // 完整显示时长
        const int FadeStepMs = 70; // 淡出步进间隔
        const int StripeW = 4;     // 左侧色条宽度
        const int PadX = 16;       // 文本左右留白

        static ToastWindow current; // 连续提示时替换前一个

        readonly Action onClick;
        readonly ToastKind kind;
        bool clicked;
        readonly Timer life = new Timer { Interval = LifeMs };
        readonly Timer fade = new Timer { Interval = FadeStepMs };
        readonly Font textFont;

        // UI 线程调用（TrayContext.ShowToast 已做 marshaling）
        public static void Show(string text, Action click)
        {
            Show(text, click, ToastKind.Info);
        }

        public static void Show(string text, Action click, ToastKind kind)
        {
            if (current != null) { try { current.Close(); } catch { } current = null; }
            if (string.IsNullOrEmpty(text)) return;
            current = new ToastWindow(text, click, kind);
            current.Show();
        }

        ToastWindow(string text, Action click, ToastKind kind)
        {
            onClick = click;
            this.kind = kind;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Theme.Panel;
            ForeColor = Theme.Fg;
            ShowWithoutActivationGuard(); // 不抢焦点，热键录入/游戏操作不被打断

            // 字体挂在字段上，OnFormClosed 才释放——Label 绘制时不能拿着已释放的 Font
            // （曾因 using 提前 dispose 导致首次绘制抛 GDI+ 异常，整窗变 DWM 红叉占位图）
            textFont = new Font("Microsoft YaHei UI", 9.5F);
            Size constrained = TextRenderer.MeasureText(text, textFont,
                new Size(420, int.MaxValue), TextFormatFlags.WordBreak);
            int w = Math.Min(constrained.Width + StripeW + PadX + 18, 460);
            int h = Math.Max(44, constrained.Height + 22);
            var lbl = new Label
            {
                Text = text,
                Font = textFont,
                ForeColor = Theme.Fg,
                BackColor = Theme.Panel,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = new Rectangle(StripeW + PadX, 0, w - StripeW - PadX - 10, h),
            };
            lbl.Click += (s, e) => HandleClick();
            Controls.Add(lbl);
            Size = new Size(w, h);

            // 工作区（排除任务栏）右下角
            Rectangle wa = SystemInformation.WorkingArea;
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 18);

            life.Tick += delegate { life.Stop(); fade.Start(); };
            fade.Tick += delegate
            {
                alpha -= 22;
                if (alpha <= 15) { Close(); return; }
                SetAlpha();
            };
        }

        Color StripeColor
        {
            get
            {
                if (kind == ToastKind.Ok) return Theme.Ok;
                if (kind == ToastKind.Warn) return Theme.Warn;
                return Theme.Accent;
            }
        }

        // 不激活窗口地显示
        protected override bool ShowWithoutActivation { get { return true; } }

        // 分层透明度直接走 SetLayeredWindowAttributes：WinForms 的 Opacity 在
        // “句柄被提前强制创建”的场景下不会应用分层属性，窗口会变成 DWM 红叉占位图
        int alpha = 245;
        void SetAlpha()
        {
            SetLayeredWindowAttributes(Handle, 0, (byte)alpha, LWA_ALPHA);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            SetAlpha();
            life.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            // 左侧 4px 色条：一眼分清是"成功回执"还是"受阻提示"
            using (var b = new SolidBrush(StripeColor))
                e.Graphics.FillRectangle(b, 0, 0, StripeW, Height);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            HandleClick();
        }

        void HandleClick()
        {
            if (clicked || IsDisposed || Disposing) return;
            clicked = true;
            Close();
            if (onClick != null) onClick();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (current == this) current = null;
            life.Dispose();
            fade.Dispose();
            textFont.Dispose();
        }

        const int GWL_EXSTYLE = -20;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_LAYERED = 0x00080000;
        const uint LWA_ALPHA = 2;

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint crKey, byte alpha, uint flags);

        void ShowWithoutActivationGuard()
        {
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            SetWindowLong(Handle, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED);
        }
    }
}
