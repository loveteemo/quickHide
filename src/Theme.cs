// Theme.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
// 统一视觉基线：颜色、字体、按钮、链接、分组标题、列表/标签页自绘。
// 所有界面元素都从这里取样式，避免各窗体各写一套导致间距/字号/配色漂移。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace quickHide
{
// ---------- UI 主题 ----------

static class Theme
{
    // 浅色玻璃风（取自 glisse 的 --lg-* 浅色 token，半透明值已按白底预合成为不透明色，
    // WinForms 子控件不支持真正的 alpha 叠加）。
    // 层级：Bg（窗体底） < Card（磨砂卡片/列表） < Panel（卡片内输入框）
    public static readonly Color Bg = Color.FromArgb(242, 242, 247);      // 窗体背景
    public static readonly Color Card = Color.FromArgb(252, 252, 253);    // --lg-glass / --lg-surface
    public static readonly Color Panel = Color.FromArgb(236, 236, 240);   // --lg-segment-track：输入框底
    public static readonly Color ListBg = Card;                           // 列表背景
    public static readonly Color RowAlt = Color.FromArgb(247, 247, 250);  // 隔行
    public static readonly Color RowHidden = Color.FromArgb(255, 243, 224); // 已隐藏行
    public static readonly Color Fg = Color.FromArgb(31, 31, 31);         // --lg-foreground rgb(0 0 0 / .88)
    public static readonly Color FgDim = Color.FromArgb(138, 138, 142);   // --lg-muted rgb(60 60 67 / .6)
    public static readonly Color Accent = Color.FromArgb(0, 136, 255);    // --lg-fill #0088ff
    public static readonly Color Border = Color.FromArgb(224, 224, 228);  // --lg-separator / --lg-edge
    public static readonly Color Ok = Color.FromArgb(36, 160, 70);        // 绿：显示中（文字用，比开关绿深一档保证对比度）
    public static readonly Color Warn = Color.FromArgb(214, 122, 0);      // 琥珀：已隐藏
    public static readonly Color Btn = Color.FromArgb(229, 229, 234);     // 次级填充 / 悬停
    public static readonly Color On = Color.FromArgb(52, 199, 89);        // --lg-on #34c759：开关打开
    public static readonly Color Destructive = Color.FromArgb(255, 56, 60); // --lg-destructive
    public const int CardRadius = 12;

    // 字体只创建一次：早期版本在 OnPaint 里 new Font，每帧泄漏一个 GDI 句柄
    public static readonly Font FontBody = new Font("Microsoft YaHei UI", 9F);
    public static readonly Font FontStrong = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
    public static readonly Font FontSmall = new Font("Microsoft YaHei UI", 8F);
    public static readonly Font FontInput = new Font("Microsoft YaHei UI", 9.5F);
    public static readonly Font FontTab = new Font("Microsoft YaHei UI", 9.5F);
    public static readonly Font FontTabSelected = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
    public static readonly Font FontTitle = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
    public static readonly Font FontMono = new Font("Consolas", 8F);

    public static Color Lighten(Color c, int d) { return Color.FromArgb(Math.Min(255, c.R + d), Math.Min(255, c.G + d), Math.Min(255, c.B + d)); }
    public static Color Darken(Color c, int d) { return Color.FromArgb(Math.Max(0, c.R - d), Math.Max(0, c.G - d), Math.Max(0, c.B - d)); }

    // 把 overlay 以 alpha 叠到 back 上（模拟 CSS 的 rgb(... / a)）
    public static Color Blend(Color back, Color overlay, float alpha)
    {
        return Color.FromArgb(
            (int)Math.Round(back.R + (overlay.R - back.R) * alpha),
            (int)Math.Round(back.G + (overlay.G - back.G) * alpha),
            (int)Math.Round(back.B + (overlay.B - back.B) * alpha));
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public const int FieldRadius = 8;

    // 圆角输入框底（--lg-field-glass）：未聚焦无描边，聚焦时 --lg-fill 细环
    public static void PaintField(Graphics g, Rectangle bounds, Color parentBack, Color fill, bool focused)
    {
        g.Clear(parentBack);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(bounds.X + 0.5f, bounds.Y + 0.5f, bounds.Width - 1.5f, bounds.Height - 1.5f);
        using (var path = RoundRect(r, FieldRadius))
        {
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (focused)
                using (var pen = new Pen(Accent, 1.5f)) g.DrawPath(pen, path);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    // 磨砂卡片底：圆角半透明白 + 1px 细边 + 柔和投影（--lg-surface / --lg-surface-edge / --lg-shadow）
    public static void PaintCard(Graphics g, Control c)
    {
        g.Clear(c.Parent != null ? c.Parent.BackColor : Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, c.Width - 1.5f, c.Height - 3f);
        var shadow = r;
        shadow.Offset(0, 1.5f);
        using (var path = RoundRect(shadow, CardRadius))
        using (var brush = new SolidBrush(Color.FromArgb(14, 25, 25, 35)))
            g.FillPath(brush, path);
        using (var path = RoundRect(r, CardRadius))
        {
            using (var brush = new SolidBrush(c.BackColor)) g.FillPath(brush, path);
            using (var pen = new Pen(Color.FromArgb(20, 0, 0, 0))) g.DrawPath(pen, path);
        }
        g.SmoothingMode = SmoothingMode.Default;
    }

    public static void RoundTip(Control popup)
    {
        using (var path = RoundRect(popup.ClientRectangle, CardRadius))
            popup.Region = new Region(path);
    }

    public static void PaintTip(Graphics g, Size size, Color accent, bool rounded)
    {
        g.Clear(Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Border))
        {
            if (rounded)
            {
                using (var path = RoundRect(new RectangleF(.5f, .5f, size.Width - 1, size.Height - 1), CardRadius))
                    g.DrawPath(pen, path);
            }
            else g.DrawRectangle(pen, 0, 0, size.Width - 1, size.Height - 1);
        }
        using (var bar = RoundRect(new Rectangle(10, 12, 3, size.Height - 24), 1.5f))
        using (var brush = new SolidBrush(accent)) g.FillPath(brush, bar);
    }

    public static ToolTip MemoryTip()
    {
        var tip = new ToolTip { AutoPopDelay = 20000, OwnerDraw = true };
        const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        tip.Popup += (s, e) =>
        {
            var size = TextRenderer.MeasureText(tip.GetToolTip(e.AssociatedControl), FontBody,
                new Size(420, int.MaxValue), flags);
            e.ToolTipSize = new Size(size.Width + 38, size.Height + 24);
        };
        tip.Draw += (s, e) =>
        {
            PaintTip(e.Graphics, e.Bounds.Size, Accent, false);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, FontBody,
                new Rectangle(22, 12, e.Bounds.Width - 38, e.Bounds.Height - 24), Fg, flags);
        };
        return tip;
    }

    public static Button MakeButton(string text, bool primary)
    {
        var b = new PillButton { Primary = primary };
        b.Text = text;
        b.AutoSize = true;
        b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        b.MinimumSize = new Size(72, 30);
        b.Font = FontBody;
        b.Padding = new Padding(12, 3, 12, 3);
        b.Margin = new Padding(4, 6, 4, 3);
        return b;
    }

    // 文本链接：统一配色与手型光标（各面板不再各写一份 LinkLabel 属性）
    public static LinkLabel MakeLink(string text)
    {
        return new LinkLabel
        {
            Text = text,
            AutoSize = true,
            LinkColor = Accent,
            ActiveLinkColor = Fg,
            VisitedLinkColor = Accent,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Cursor = Cursors.Hand,
            Font = FontBody,
            Margin = new Padding(0),
        };
    }

    // 分组标题：小号加粗 + 下方 1px 分隔线，用于把长表单切成可扫读的区块
    public static Label MakeSectionLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = FgDim,
            Font = FontStrong,
            Margin = new Padding(2, 0, 0, 2),
        };
    }

    public static Panel MakeSeparator()
    {
        var p = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = Border, Margin = new Padding(0, 4, 0, 8) };
        return p;
    }

    static Icon iconSmall, iconLarge;

    // 程序图标：优先取 exe 内嵌的 app.ico（多尺寸，按 DPI 选最清晰的一张）。
    // 旧版本这里直接返回系统盾牌图标 —— 那是"临时借用"的系统图标，桌面快捷方式
    // 拿不到它，且程序本身没有图标资源时会显示空白图标。
    public static Icon AppIcon { get { return LoadAppIcon(ref iconSmall, SystemInformation.SmallIconSize.Width + 4); } }

    // 关于页/大图标位用 32px，避免把 16px 图标拉伸成马赛克
    public static Icon AppIconLarge { get { return LoadAppIcon(ref iconLarge, 32); } }

    static Icon LoadAppIcon(ref Icon cache, int size)
    {
        if (cache != null) return cache;
        try
        {
            var asm = typeof(Theme).Assembly;
            using (var s = asm.GetManifestResourceStream("QuickHide.app.ico"))
            {
                if (s != null)
                {
                    using (var raw = new MemoryStream())
                    {
                        s.CopyTo(raw);
                        cache = new Icon(new MemoryStream(raw.ToArray()), new Size(size, size));
                    }
                }
            }
        }
        catch { }
        if (cache == null)
        {
            // 回落一：exe 的 Win32 图标资源（托管资源缺失时仍然正确）
            try
            {
                using (var src = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                    if (src != null) cache = new Icon(src, new Size(size, size));
            }
            catch { }
        }
        if (cache == null)
        {
            // 回落二：系统盾牌（只有开发期临时构建才会走到这里）
            cache = (Icon)SystemIcons.Shield.Clone();
        }
        return cache;
    }
}

// 胶囊按钮：圆角 = 高度一半；次级按钮是叠在父容器底色上的半透明灰（--lg-within），
// 主按钮实心 --lg-fill。保留 Button 基类以继承键盘、AcceptButton 与辅助功能语义。
class PillButton : Button
{
    bool hovered, pressed;
    public bool Primary;

    public PillButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Color back = Parent != null ? Parent.BackColor : Theme.Bg;
        g.Clear(back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color fill, text;
        if (Primary)
        {
            fill = !Enabled ? Theme.Blend(back, Theme.Accent, 0.35f)
                 : pressed ? Theme.Darken(Theme.Accent, 22)
                 : hovered ? Theme.Lighten(Theme.Accent, 18) : Theme.Accent;
            text = Color.White;
        }
        else
        {
            float a = !Enabled ? 0.04f : pressed ? 0.14f : hovered ? 0.10f : 0.06f;
            fill = Theme.Blend(back, Color.Black, a);
            text = Enabled ? Theme.Fg : Theme.FgDim;
        }
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundRect(r, r.Height / 2))
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        if (Focused && ShowFocusCues)
        {
            r.Inflate(-1, -1);
            using (var path = Theme.RoundRect(r, r.Height / 2))
            using (var pen = new Pen(Theme.Blend(back, Theme.Accent, 0.6f), 1.5f))
                g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

// 磨砂卡片容器。子控件需留出 Padding ≥ 半径的 0.3 倍，方形子控件的角才不会盖住圆角。
class GlassCard : Panel
{
    public GlassCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        Padding = new Padding(4, 4, 4, 6);
    }

    protected override void OnPaintBackground(PaintEventArgs e) { Theme.PaintCard(e.Graphics, this); }
}

// 卡片式表单（iOS 分组列表）：行与行之间画缩进的细分隔线（--lg-separator）
class CardTable : TableLayoutPanel
{
    public CardTable()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16, 6, 16, 8);
        Margin = new Padding(0, 0, 0, 18);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        // 同组控件一起显隐，只测量一次行高和列宽。
        SuspendLayout();
        try { base.OnVisibleChanged(e); }
        finally { ResumeLayout(Visible); }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Theme.PaintCard(e.Graphics, this);
        int[] heights = GetRowHeights();
        int y = Padding.Top;
        using (var pen = new Pen(Theme.Border))
            for (int i = 0; i < heights.Length - 1; i++)
            {
                y += heights[i];
                if (heights[i] > 0 && heights[i + 1] > 0)
                    e.Graphics.DrawLine(pen, Padding.Left, y, Width - Padding.Right + 8, y);
            }
    }
}

// 托盘/右键菜单配色（随主题色板）
class DarkMenuColors : ProfessionalColorTable
{
    public override Color MenuItemSelected { get { return Theme.Btn; } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.Btn; } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.Btn; } }
    public override Color MenuItemPressedGradientBegin { get { return Theme.Darken(Theme.Btn, 8); } }
    public override Color MenuItemPressedGradientEnd { get { return Theme.Darken(Theme.Btn, 8); } }
    public override Color MenuItemBorder { get { return Theme.Btn; } }
    public override Color MenuBorder { get { return Theme.Border; } }
    public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
    public override Color ToolStripBorder { get { return Theme.Border; } }
    public override Color SeparatorDark { get { return Theme.Border; } }
    public override Color SeparatorLight { get { return Theme.Border; } }
}

// 双缓冲列表 + 深色列头
// 系统列头固定浅色，和深色列表拼在一起非常割裂；这里自绘列头（背景/文字/分隔线）统一到主题。
class BufferedListView : ListView
{
    const int WM_NOTIFY = 0x004E;
    const int LVM_GETHEADER = 0x1000 + 31;
    const int HDM_SETITEMHEIGHT = 0x1200 + 24;
    const int NM_CUSTOMDRAW = -12;
    const int CDDS_PREPAINT = 0x00000001;
    const int CDDS_ITEMPREPAINT = 0x00010001;
    const int CDRF_DODEFAULT = 0x00000000;
    const int CDRF_NOTIFYITEMDRAW = 0x00000020;
    const int CDRF_SKIPDEFAULT = 0x00000004;

    IntPtr header;
    public int HeaderHeight = 30;

    public BufferedListView() { DoubleBuffered = true; }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        if (header != IntPtr.Zero && HeaderHeight > 0)
            SendMessage(header, HDM_SETITEMHEIGHT, IntPtr.Zero, (IntPtr)HeaderHeight);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        header = IntPtr.Zero;
        base.OnHandleDestroyed(e);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NMHDR { public IntPtr hwndFrom; public IntPtr idFrom; public int code; }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct NMCUSTOMDRAW
    {
        public NMHDR hdr;
        public int dwDrawStage;
        public IntPtr hdc;
        public RECT rc;
        public IntPtr dwItemSpec;
        public int uItemState;
        public IntPtr lItemlParam;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NOTIFY && header != IntPtr.Zero)
        {
            var hdr = (NMHDR)Marshal.PtrToStructure(m.LParam, typeof(NMHDR));
            if (hdr.hwndFrom == header && hdr.code == NM_CUSTOMDRAW)
            {
                var cd = (NMCUSTOMDRAW)Marshal.PtrToStructure(m.LParam, typeof(NMCUSTOMDRAW));
                if (cd.dwDrawStage == CDDS_PREPAINT)
                {
                    m.Result = (IntPtr)CDRF_NOTIFYITEMDRAW;
                    return;
                }
                if (cd.dwDrawStage == CDDS_ITEMPREPAINT)
                {
                    DrawHeaderItem(cd);
                    m.Result = (IntPtr)(CDRF_SKIPDEFAULT | CDRF_NOTIFYITEMDRAW);
                    return;
                }
            }
        }
        base.WndProc(ref m);
        if (ScrollMaybeChanged != null && OverlayScrollBar.AffectsScroll(m.Msg)) ScrollMaybeChanged();
    }

    public Action ScrollMaybeChanged;

    void DrawHeaderItem(NMCUSTOMDRAW cd)
    {
        try
        {
            int index = (int)cd.dwItemSpec;
            var rect = new Rectangle(cd.rc.left, cd.rc.top, cd.rc.right - cd.rc.left, cd.rc.bottom - cd.rc.top);
            using (var g = Graphics.FromHdc(cd.hdc))
            {
                using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, rect);
                using (var pen = new Pen(Theme.Border))
                {
                    g.DrawLine(pen, rect.Right - 1, rect.Top + 8, rect.Right - 1, rect.Bottom - 8);
                    g.DrawLine(pen, rect.Left, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
                }
                string text = index >= 0 && index < Columns.Count ? Columns[index].Text : "";
                // 文本对齐跟随列对齐（"大小%" 是右对齐列，表头也要右对齐）
                var align = index >= 0 && index < Columns.Count ? Columns[index].TextAlign : HorizontalAlignment.Left;
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
                flags |= align == HorizontalAlignment.Right ? TextFormatFlags.Right
                       : (align == HorizontalAlignment.Center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
                int padLeft = align == HorizontalAlignment.Right ? 2 : 6;
                var textRect = new Rectangle(rect.Left + padLeft, rect.Top, Math.Max(0, rect.Width - padLeft - 8), rect.Height);
                TextRenderer.DrawText(g, text, Theme.FontBody, textRect, Theme.FgDim, flags);
            }
        }
        catch { }
    }

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

// 全自绘深色 TabControl（默认控件标签条是浅灰色，与深色主题不搭）
class DarkTabControl : TabControl
{
    int hotIndex = -1;

    public DarkTabControl()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.Opaque |
            ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = HitTestIndex(e.Location);
        if (idx == hotIndex) return;
        hotIndex = idx;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hotIndex == -1) return;
        hotIndex = -1;
        Invalidate();
    }

    int HitTestIndex(Point p)
    {
        for (int i = 0; i < TabCount; i++)
            if (GetTabRect(i).Contains(p)) return i;
        return -1;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
        // 标签条与内容区之间画一条分隔线，明确"页签在上、内容在下"的层级
        if (TabCount > 0)
        {
            Rectangle last = GetTabRect(TabCount - 1);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawLine(pen, 0, last.Bottom, Width, last.Bottom);
        }
        for (int i = 0; i < TabCount; i++)
        {
            Rectangle r = GetTabRect(i);
            bool sel = i == SelectedIndex;
            Color back = sel ? Theme.Panel : (i == hotIndex ? Theme.Lighten(Theme.Bg, 8) : Theme.Bg);
            using (var b = new SolidBrush(back))
                e.Graphics.FillRectangle(b, r);
            if (sel)
                using (var b = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(b, r.X, r.Bottom - 3, r.Width, 3);
            var textRect = new Rectangle(r.X, r.Y + (r.Height - 3) / 2 - 8, r.Width, 20);
            TextRenderer.DrawText(
                e.Graphics,
                TabPages[i].Text,
                sel ? Theme.FontTabSelected : Theme.FontTab,
                textRect,
                sel ? Theme.Fg : Theme.FgDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
}
