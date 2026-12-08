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
    // 颜色层级：Bg（窗体底） < ListBg（列表底） < Panel（卡片/输入框） < Btn（按钮）
    public static readonly Color Bg = Color.FromArgb(24, 24, 36);        // 窗体背景
    public static readonly Color Panel = Color.FromArgb(32, 32, 48);     // 面板/输入框
    public static readonly Color ListBg = Color.FromArgb(20, 20, 30);    // 列表背景
    public static readonly Color RowAlt = Color.FromArgb(27, 27, 41);    // 隔行
    public static readonly Color RowHidden = Color.FromArgb(43, 36, 27); // 已隐藏行
    public static readonly Color Fg = Color.FromArgb(226, 226, 234);     // 主文字
    public static readonly Color FgDim = Color.FromArgb(140, 140, 162);  // 次要文字
    public static readonly Color Accent = Color.FromArgb(122, 162, 247); // 强调蓝
    public static readonly Color Border = Color.FromArgb(64, 64, 88);
    public static readonly Color Ok = Color.FromArgb(152, 195, 121);     // 绿：显示中
    public static readonly Color Warn = Color.FromArgb(229, 192, 123);   // 琥珀：已隐藏
    public static readonly Color Btn = Color.FromArgb(44, 44, 64);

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

    public static Button MakeButton(string text, bool primary)
    {
        var b = new Button();
        b.Text = text;
        b.AutoSize = true;
        b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        b.MinimumSize = new Size(72, 30);
        b.FlatStyle = FlatStyle.Flat;
        b.Font = FontBody;
        b.Padding = new Padding(10, 3, 10, 3);
        b.Margin = new Padding(4, 6, 4, 3);
        b.Cursor = Cursors.Hand;
        b.UseVisualStyleBackColor = false;
        if (primary)
        {
            b.BackColor = Accent;
            b.ForeColor = Color.FromArgb(18, 24, 40);
            b.FlatAppearance.BorderColor = Accent;
        }
        else
        {
            b.BackColor = Btn;
            b.ForeColor = Fg;
            b.FlatAppearance.BorderColor = Border;
        }
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = Lighten(b.BackColor, 14);
        b.FlatAppearance.MouseDownBackColor = Darken(b.BackColor, 12);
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

// 深色托盘菜单配色
class DarkMenuColors : ProfessionalColorTable
{
    public override Color MenuItemSelected { get { return Theme.Lighten(Theme.Btn, 6); } }
    public override Color MenuItemSelectedGradientBegin { get { return Theme.Lighten(Theme.Btn, 6); } }
    public override Color MenuItemSelectedGradientEnd { get { return Theme.Lighten(Theme.Btn, 6); } }
    public override Color MenuItemPressedGradientBegin { get { return Theme.Btn; } }
    public override Color MenuItemPressedGradientEnd { get { return Theme.Btn; } }
    public override Color MenuItemBorder { get { return Theme.Border; } }
    public override Color MenuBorder { get { return Theme.Border; } }
    public override Color ToolStripDropDownBackground { get { return Theme.Panel; } }
    public override Color ImageMarginGradientBegin { get { return Theme.Panel; } }
    public override Color ImageMarginGradientMiddle { get { return Theme.Panel; } }
    public override Color ImageMarginGradientEnd { get { return Theme.Panel; } }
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
    }

    void DrawHeaderItem(NMCUSTOMDRAW cd)
    {
        try
        {
            int index = (int)cd.dwItemSpec;
            var rect = new Rectangle(cd.rc.left, cd.rc.top, cd.rc.right - cd.rc.left, cd.rc.bottom - cd.rc.top);
            using (var g = Graphics.FromHdc(cd.hdc))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillRectangle(b, rect);
                using (var pen = new Pen(Theme.Border))
                {
                    g.DrawLine(pen, rect.Right - 1, rect.Top + 6, rect.Right - 1, rect.Bottom - 6);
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
                sel ? Color.White : Theme.FgDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
}
