using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace quickHide
{
    // 保留原生下拉选择和键盘操作，统一输入框、箭头和列表的深色样式。
    class FlatComboBox : ComboBox
    {
        bool hot;

        public FlatComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.Panel;
            ForeColor = Theme.Fg;
            Font = Theme.FontBody;
            ItemHeight = Font.Height + 12;
            IntegralHeight = false;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ThemeList();
        }

        void ThemeList()
        {
            var info = new COMBOBOXINFO();
            info.cbSize = Marshal.SizeOf(info);
            if (GetComboBoxInfo(Handle, ref info)) Win32.EnableDarkScrollbars(info.hwndList);
        }

        protected override void OnDropDown(EventArgs e)
        {
            ThemeList();
            base.OnDropDown(e);
            Invalidate();
        }

        protected override void OnDropDownClosed(EventArgs e)
        {
            base.OnDropDownClosed(e);
            Invalidate();
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot = false; Invalidate(); }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color back = selected ? Theme.Btn : Theme.Panel;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index < 0) return;
            var rect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 20), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, rect,
                Enabled ? Theme.Fg : Theme.FgDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        // 原生 ComboBox 不支持 UserPaint；在系统绘制后覆盖收起状态的白边和按钮。
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F && m.Msg != 0x0318) return; // WM_PAINT / WM_PRINTCLIENT
            IntPtr dc = m.Msg == 0x0318 ? m.WParam : GetDC(Handle);
            if (dc == IntPtr.Zero) return;
            try
            {
                using (var g = Graphics.FromHdc(dc)) PaintField(g);
            }
            finally { if (m.Msg == 0x000F) ReleaseDC(Handle, dc); }
        }

        void PaintField(Graphics g)
        {
            g.Clear(BackColor);
            int arrowWidth = Math.Max(28, Font.Height + 12);
            var button = new Rectangle(Math.Max(0, Width - arrowWidth), 1, arrowWidth - 1, Math.Max(0, Height - 2));
            using (var brush = new SolidBrush(hot || DroppedDown ? Theme.Btn : Theme.Panel))
                g.FillRectangle(brush, button);
            using (var pen = new Pen(Enabled && (Focused || DroppedDown) ? Theme.Accent : Theme.Border))
                g.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            string text = SelectedIndex >= 0 ? GetItemText(SelectedItem) : "请选择运行中的进程";
            TextRenderer.DrawText(g, text, Font,
                new Rectangle(10, 1, Math.Max(0, Width - arrowWidth - 14), Math.Max(0, Height - 2)),
                Enabled && SelectedIndex >= 0 ? ForeColor : Theme.FgDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            int x = button.Left + button.Width / 2, y = Height / 2;
            using (var pen = new Pen(Enabled ? Theme.Fg : Theme.FgDim, 1.5F))
                g.DrawLines(pen, new Point[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
        }

        [StructLayout(LayoutKind.Sequential)]
        struct COMBOBOXINFO
        {
            public int cbSize;
            public RECT rcItem, rcButton;
            public int stateButton;
            public IntPtr hwndCombo, hwndItem, hwndList;
        }

        [DllImport("user32.dll")]
        static extern bool GetComboBoxInfo(IntPtr hwnd, ref COMBOBOXINFO info);
        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    }
}
