// Win32.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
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
// ---------- Win32 ----------

[StructLayout(LayoutKind.Sequential)]
public struct WINDOWPLACEMENT
{
    public int length;
    public int flags;
    public int showCmd;
    public POINT ptMinPosition;
    public POINT ptMaxPosition;
    public RECT rcNormalPosition;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINT { public int x, y; }

[StructLayout(LayoutKind.Sequential)]
public struct RECT { public int left, top, right, bottom; }

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
public struct MONITORINFO
{
    public int cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
}

static class Win32
{
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const int SW_HIDE = 0;
    public const int SW_SHOW = 5;
    public const int SW_SHOWMAXIMIZED = 3;
    public const int SW_SHOWNORMAL = 1;
    public const int SW_SHOWMINIMIZED = 2;
    public const int SW_RESTORE = 9;

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);

    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_ASYNCWINDOWPOS = 0x4000;
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int val, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
    const int DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35;

    static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

    // Win11 原生硬件圆角（DWM 合成，非 Region 裁剪，边缘抗锯齿且带系统阴影）；
    // Win10 及以下返回 false，调用方保留自绘 1px 边框兜底。
    public static bool TryRoundCorners(IntPtr hwnd)
    {
        try
        {
            int pref = DWMWCP_ROUND;
            if (DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4) != 0) return false;
            int border = ColorRef(Theme.Border);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, 4);
            return true;
        }
        catch { return false; }
    }

    // 对话框窗口外观：Win11 圆角 + 标题栏染成窗体底色，与浅色内容区连成一体
    public static void ApplyWindowChrome(IntPtr hwnd)
    {
        if (!TryRoundCorners(hwnd)) return;
        int caption = ColorRef(Theme.Bg);
        try { DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, 4); } catch { }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hWnd, string subAppName, string subIdList);

    // 原生滚动条/列表跟随 Explorer 浅色主题（Win11 下为细圆角样式）
    public static void ApplyScrollbarTheme(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { SetWindowTheme(hwnd, "Explorer", null); } catch { }
    }

    const int DWMWA_CLOAKED = 14;

    public static bool IsCloaked(IntPtr hwnd)
    {
        int v;
        if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out v, 4) == 0 && v != 0) return true;
        return false;
    }

    // 用户能真正看到并操作的窗口：存在 + 可见 + 没最小化 + 没被 DWM 隐身。
    // 缩放后用它做守卫，避免把窗口改成"看不见"的状态。
    public static bool IsUsableWindow(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd)
            && !IsIconic(hwnd) && !IsCloaked(hwnd);
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromRect(ref RECT lprc, uint flags);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    // 用探测矩形找到所在显示器的整屏与工作区（双屏还原用）
    public static bool TryGetMonitorRect(RECT probe, out RECT monitor, out RECT work)
    {
        monitor = default(RECT);
        work = default(RECT);
        IntPtr h = MonitorFromRect(ref probe, MONITOR_DEFAULTTONEAREST);
        if (h == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
        if (!GetMonitorInfo(h, ref mi)) return false;
        monitor = mi.rcMonitor;
        work = mi.rcWork;
        return true;
    }
}

// ---------- 进程路径 ----------

// 带反作弊的受保护进程（如 DNF 的 TenProtect）会拒绝 PROCESS_QUERY_INFORMATION | VM_READ，
// 于是 Process.MainModule 直接抛异常，常规写法拿不到 exe 路径 —— 列表里的"软件地址"、
// 图标和友好名都会缺失。改用 PROCESS_QUERY_LIMITED_INFORMATION + QueryFullProcessImageName，
// 这条通道对受保护进程通常是放行的（实测 DNF.exe 可以取到）。
static class ProcessPath
{
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr h, uint flags, StringBuilder sb, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    // 取进程 exe 全路径；取不到返回 null（不抛异常，扫描线程可以放心调用）
    public static string Get(uint pid)
    {
        if (pid == 0) return null;
        // 1) 普通进程：MainModule 最快也最准
        try
        {
            using (var p = Process.GetProcessById((int)pid))
            {
                var mm = p.MainModule;
                if (mm != null && !string.IsNullOrEmpty(mm.FileName)) return mm.FileName;
            }
        }
        catch { } // 受保护进程在这里失败，继续走下面的兜底

        // 2) 受保护进程：limited 权限 + QueryFullProcessImageName
        IntPtr h = IntPtr.Zero;
        try
        {
            h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (!QueryFullProcessImageName(h, 0, sb, ref size)) return null;
            string path = sb.ToString();
            return string.IsNullOrEmpty(path) ? null : path;
        }
        catch { return null; }
        finally { if (h != IntPtr.Zero) CloseHandle(h); }
    }
}

// Windows 任务栏按钮控制：DeleteTab 精确移除单个窗口的按钮，AddTab 恢复
// 比修改 WS_EX_TOOLWINDOW 更干净（不需要隐藏/显示窗口，也不会改变窗口外观）
static class TaskbarList
{
    static ITaskbarList list;
    static bool failed;
    static readonly object gate = new object();

    static ITaskbarList Get()
    {
        lock (gate)
        {
            if (failed) return null;
            if (list != null) return list;
            try
            {
                list = (ITaskbarList)new TaskbarListCoClass();
                list.HrInit();
                return list;
            }
            catch
            {
                failed = true;
                return null;
            }
        }
    }

    public static bool HideTab(IntPtr hwnd)
    {
        var l = Get();
        if (l == null) return false;
        try { l.DeleteTab(hwnd); return true; }
        catch { return false; }
    }

    public static bool ShowTab(IntPtr hwnd)
    {
        var l = Get();
        if (l == null) return false;
        try { l.AddTab(hwnd); return true; }
        catch { return false; }
    }
}

[ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
class TaskbarListCoClass { }

[Guid("56FDF342-FD6D-11D0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ITaskbarList
{
    void HrInit();
    void AddTab(IntPtr hwnd);
    void DeleteTab(IntPtr hwnd);
    void ActivateTab(IntPtr hwnd);
    void SetActiveAlt(IntPtr hwnd);
}
}
