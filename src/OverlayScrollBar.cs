// OverlayScrollBar.cs —— 4px 超细半透明胶囊滚动条（glisse 风格）
// 系统滚动条无法改宽度与配色，这里把目标控件放进一个裁剪容器并加宽一个滚动条的宽度，
// 让原生滚动条落在可视区外（滚轮、键盘、ScrollControlIntoView 等行为全部保留），
// 再在右缘叠一条自绘滑块，位置直接读原生 SCROLLINFO。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace quickHide
{
    class OverlayScrollBar : Control
    {
        const int WM_SIZE = 0x0005, WM_PAINT = 0x000F, WM_KEYDOWN = 0x0100;
        const int WM_VSCROLL = 0x0115, WM_MOUSEWHEEL = 0x020A;
        const int SB_VERT = 1, SIF_ALL = 0x17;
        const int ThumbWidth = 4, MinThumb = 28;

        public static bool AffectsScroll(int msg)
        {
            return msg == WM_VSCROLL || msg == WM_MOUSEWHEEL || msg == WM_KEYDOWN || msg == WM_PAINT || msg == WM_SIZE;
        }

        readonly Control host, target;
        readonly Action<int> scrollTo;
        int min, max, page, pos;
        bool hovered, dragging;
        int dragStartY, dragStartPos;

        // 顶部让出的高度（列表表头不画滑块）
        public int TopInset;

        // host：裁剪容器（目标外层）；scrollTo：把原生滚动位置设为指定值
        public OverlayScrollBar(Control host, Control target, Action<int> scrollTo)
        {
            this.host = host;
            this.target = target;
            this.scrollTo = scrollTo;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Width = ThumbWidth + 6;
            Visible = false;
            target.Dock = DockStyle.None;
            host.Controls.Add(target);
            host.Controls.Add(this);
            BringToFront();
            host.Resize += (s, e) => Sync();
            target.HandleCreated += (s, e) => Sync();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SCROLLINFO { public int cbSize, fMask, nMin, nMax, nPage, nPos, nTrackPos; }

        [DllImport("user32.dll")]
        static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO si);

        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        bool Scrollable { get { return page > 0 && max - min + 1 > page; } }

        const int LVM_SCROLL = 0x1000 + 20;

        // 详细信息视图的 ListView 滚动单位是"行"，LVM_SCROLL 却按像素
        public static void ScrollListView(ListView lv, int topIndex)
        {
            if (!lv.IsHandleCreated || lv.Items.Count == 0) return;
            int cur = lv.TopItem != null ? lv.TopItem.Index : 0;
            int rowHeight = lv.GetItemRect(0).Height;
            SendMessage(lv.Handle, LVM_SCROLL, IntPtr.Zero, (IntPtr)((topIndex - cur) * rowHeight));
        }

        // 由目标控件在滚动相关消息之后调用；只在状态变化时重绘
        // 合并到消息队列末尾执行：WinForms 滚动时先移动子控件、后写 SCROLLINFO，立即读会读到旧值
        public void Sync()
        {
            if (pending || IsDisposed || host.IsDisposed) return;
            if (!host.IsHandleCreated) { SyncNow(); return; }
            pending = true;
            host.BeginInvoke((Action)delegate { pending = false; SyncNow(); });
        }

        bool pending, syncing;

        void SyncNow()
        {
            if (syncing || IsDisposed || host.IsDisposed) return;
            syncing = true;
            try { SyncCore(); }
            finally { syncing = false; }
        }

        void SyncCore()
        {
            // 目标客户区宽度对齐容器宽度：原生滚动条出现时多出的那一截正好被裁掉。
            // ListView 自行显示滚动条时 WinForms 缓存的 ClientSize 不更新，直接取实时客户区
            int clientWidth = target.ClientSize.Width;
            RECT rc;
            if (target.IsHandleCreated && GetClientRect(target.Handle, out rc)) clientWidth = rc.right - rc.left;
            int w = target.Width + host.ClientSize.Width - clientWidth;
            if (target.Left != 0 || target.Top != 0 || target.Width != w || target.Height != host.ClientSize.Height)
                target.SetBounds(0, 0, w, host.ClientSize.Height);
            SetBounds(host.ClientSize.Width - Width, TopInset, Width, Math.Max(0, host.ClientSize.Height - TopInset));
            int nmin = 0, nmax = 0, npage = 0, npos = 0;
            if (target.IsHandleCreated)
            {
                var si = new SCROLLINFO { cbSize = Marshal.SizeOf(typeof(SCROLLINFO)), fMask = SIF_ALL };
                if (GetScrollInfo(target.Handle, SB_VERT, ref si))
                {
                    nmin = si.nMin; nmax = si.nMax; npage = si.nPage; npos = si.nPos;
                }
            }
            if (nmin == min && nmax == max && npage == page && npos == pos) return;
            min = nmin; max = nmax; page = npage; pos = npos;
            Visible = Scrollable;
            Invalidate();
        }

        Rectangle ThumbRect()
        {
            int range = max - min + 1;
            int track = Height - 4;
            int len = Math.Max(MinThumb, (int)((long)track * page / range));
            int travel = Math.Max(0, track - len);
            int span = Math.Max(1, range - page);
            int y = 2 + (int)((long)travel * (pos - min) / span);
            return new Rectangle(Width - ThumbWidth - 3, y, ThumbWidth, Math.Min(len, track));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(target.BackColor);
            if (!Scrollable) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // --lg-track rgb(59 59 66 / .3)；悬停/拖动时加深
            int alpha = dragging ? 140 : hovered ? 115 : 77;
            using (var path = Theme.RoundRect(ThumbRect(), ThumbWidth / 2f))
            using (var brush = new SolidBrush(Color.FromArgb(alpha, 59, 59, 66)))
                g.FillPath(brush, path);
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Scrollable) return;
            Rectangle thumb = ThumbRect();
            if (e.Y < thumb.Top) ScrollToPos(pos - page);
            else if (e.Y > thumb.Bottom) ScrollToPos(pos + page);
            else
            {
                dragging = true;
                dragStartY = e.Y;
                dragStartPos = pos;
                Capture = true;
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            Rectangle thumb = ThumbRect();
            int travel = Math.Max(1, Height - 4 - thumb.Height);
            int span = max - min + 1 - page;
            ScrollToPos(dragStartPos + (int)((long)(e.Y - dragStartY) * span / travel));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            Capture = false;
            Invalidate();
        }

        void ScrollToPos(int p)
        {
            p = Math.Max(min, Math.Min(max - page + 1, p));
            if (p != pos) scrollTo(p);
            Sync();
        }

        protected override void WndProc(ref Message m)
        {
            // 滑块上滚轮照常滚动目标
            if (m.Msg == WM_MOUSEWHEEL && target.IsHandleCreated)
            {
                SendMessage(target.Handle, m.Msg, m.WParam, m.LParam);
                return;
            }
            base.WndProc(ref m);
        }
    }

    // 带滚动通知的 AutoScroll 面板（配合 OverlayScrollBar）
    class ScrollHostPanel : Panel
    {
        public Action ScrollMaybeChanged;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (ScrollMaybeChanged != null && OverlayScrollBar.AffectsScroll(m.Msg)) ScrollMaybeChanged();
        }
    }
}
