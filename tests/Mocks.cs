// C# 5 mocks. This file replaces the production Win32, TaskbarList,
// AudioMuter and Program files; no native API, COM, audio or app code is linked.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace quickHide
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length, flags, showCmd;
        public POINT ptMinPosition, ptMaxPosition;
        public RECT rcNormalPosition;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    // Namespace lookup also replaces System.Diagnostics.Process. Target selection
    // and process-start identity must not depend on the machine running the tests.
    sealed class Process : IDisposable
    {
        internal static readonly Dictionary<int, Process> Table = new Dictionary<int, Process>();
        public int Id { get; private set; }
        public string ProcessName { get; private set; }
        public DateTime StartTime { get; private set; }
        public MockModule MainModule { get { return null; } }
        internal static void Reset()
        {
            Table.Clear();
            Add(999, "regression-harness");
            Add(101, "target");
            Add(202, "other");
        }
        internal static void Add(int id, string name)
        {
            Table[id] = new Process { Id = id, ProcessName = name,
                StartTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(id) };
        }
        public static Process GetCurrentProcess() { return GetProcessById(999); }
        public static Process GetProcessById(int id)
        {
            Process p;
            if (!Table.TryGetValue(id, out p)) throw new ArgumentException("Mock PID not found: " + id);
            return p;
        }
        public static Process[] GetProcesses()
        {
            var ids = new List<int>(Table.Keys);
            ids.Sort();
            return ids.ConvertAll(id => Table[id]).ToArray();
        }
        public void Dispose() { }
    }
    sealed class MockModule { public string FileName { get { return null; } } }

    // Every blocking point has an explicit entered/release handshake. The timeout
    // is only a deadlock guard, never the evidence that an operation was serialized.
    sealed class BlockingCall : IDisposable
    {
        readonly ManualResetEvent entered = new ManualResetEvent(false);
        readonly ManualResetEvent release = new ManualResetEvent(false);
        public void Invoke()
        {
            entered.Set();
            if (!release.WaitOne(5000)) throw new TimeoutException("Mock call was not released");
        }
        public void WaitEntered()
        {
            if (!entered.WaitOne(3000)) throw new Exception("Operation never reached blocking mock");
        }
        public void Release() { release.Set(); }
        public void Dispose() { entered.Dispose(); release.Dispose(); }
    }

    sealed class MockWindow
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Class;
        public bool Visible = true;
        public bool Cloaked = false;
        public bool FailPlacement, FailShow;
        public bool PlacementLeavesHidden = false;
        // 改尺寸后窗口自行隐身：模拟游戏/反作弊窗口被 SetWindowPos 后"看不见了"
        public bool HideWhenResized = false;
        public bool Zoomed = false;
        public RECT Rect = new RECT { left = 40, top = 50, right = 840, bottom = 650 };
        public WINDOWPLACEMENT Placement;
    }

    // 生产代码里只有受保护进程才需要这条兜底；测试里统一当作"取不到路径"
    static class ProcessPath
    {
        public static string Get(uint pid) { return null; }
    }

    static class Win32
    {
        public const int SW_HIDE = 0, SW_SHOW = 5, SW_SHOWMAXIMIZED = 3,
            SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_RESTORE = 9;
        public const uint SWP_NOZORDER = 4, SWP_NOACTIVATE = 16, SWP_ASYNCWINDOWPOS = 0x4000,
            SWP_SHOWWINDOW = 0x40;
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        // 主屏 0..1920，副屏 1920..3840（与真实双屏虚拟桌面一致）
        static readonly RECT PrimaryMon = new RECT { left = 0, top = 0, right = 1920, bottom = 1080 };
        static readonly RECT SecondaryMon = new RECT { left = 1920, top = 0, right = 3840, bottom = 1080 };
        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr arg);
        internal static readonly Dictionary<IntPtr, MockWindow> Windows = new Dictionary<IntPtr, MockWindow>();
        internal static readonly List<string> Calls = new List<string>();
        internal static BlockingCall BlockHide, BlockPlacement;
        internal static int HideCalls, PlacementCalls, EnumCalls;

        internal static void Reset()
        {
            Windows.Clear(); Calls.Clear();
            BlockHide = null; BlockPlacement = null;
            HideCalls = PlacementCalls = EnumCalls = 0;
        }
        internal static MockWindow Add(int handle, uint pid, string cls)
        {
            var w = new MockWindow { Hwnd = new IntPtr(handle), Pid = pid, Class = cls };
            w.Placement = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)),
                showCmd = SW_SHOWNORMAL, rcNormalPosition = w.Rect };
            Windows[w.Hwnd] = w;
            return w;
        }
        static MockWindow Window(IntPtr h)
        {
            MockWindow w;
            if (!Windows.TryGetValue(h, out w)) throw new Exception("Unexpected mock HWND: " + h);
            return w;
        }
        public static bool EnumWindows(EnumWindowsProc callback, IntPtr arg)
        {
            EnumCalls++;
            var handles = new List<IntPtr>(Windows.Keys);
            handles.Sort((a, b) => a.ToInt64().CompareTo(b.ToInt64()));
            foreach (var h in handles) if (!callback(h, arg)) break;
            return true;
        }
        public static uint GetWindowThreadProcessId(IntPtr h, out uint pid)
        {
            MockWindow w;
            pid = Windows.TryGetValue(h, out w) ? w.Pid : 0;
            return pid == 0 ? 0u : 1u;
        }
        public static int GetClassName(IntPtr h, StringBuilder text, int max)
        {
            MockWindow w;
            if (!Windows.TryGetValue(h, out w)) return 0;
            text.Append(w.Class); return w.Class.Length;
        }
        public static int GetWindowText(IntPtr h, StringBuilder text, int max)
        {
            text.Append("Mock window"); return text.Length;
        }
        public static bool IsWindow(IntPtr h) { return Windows.ContainsKey(h); }
        public static bool IsWindowVisible(IntPtr h)
        {
            MockWindow w; return Windows.TryGetValue(h, out w) && w.Visible;
        }
        public static bool IsCloaked(IntPtr h) { return Window(h).Cloaked; }
        public static bool IsZoomed(IntPtr h) { return Window(h).Zoomed; }
        public static bool IsIconic(IntPtr h) { return false; }
        public static IntPtr MonitorFromRect(ref RECT r, uint flags)
        {
            int cx = (r.left + r.right) / 2;
            return new IntPtr(cx >= SecondaryMon.left ? 2 : 1);
        }
        public static IntPtr MonitorFromWindow(IntPtr hwnd, uint flags)
        {
            RECT r = Window(hwnd).Rect;
            return MonitorFromRect(ref r, flags);
        }
        public static bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO mi)
        {
            RECT mon = hMonitor.ToInt32() == 2 ? SecondaryMon : PrimaryMon;
            mi.rcMonitor = mon;
            mi.rcWork = mon;
            mi.dwFlags = hMonitor.ToInt32() == 1 ? 1u : 0u;
            return true;
        }
        public static bool TryGetMonitorRect(RECT probe, out RECT monitor, out RECT work)
        {
            IntPtr h = MonitorFromRect(ref probe, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(h, ref mi)) { monitor = default(RECT); work = default(RECT); return false; }
            monitor = mi.rcMonitor;
            work = mi.rcWork;
            return true;
        }
        // 与生产一致：存在 + 可见 + 未最小化 + 未被 DWM 隐身
        public static bool IsUsableWindow(IntPtr h)
        {
            return IsWindow(h) && IsWindowVisible(h) && !IsIconic(h) && !IsCloaked(h);
        }
        public static bool GetWindowRect(IntPtr h, out RECT r) { r = Window(h).Rect; return true; }
        public static bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p)
        {
            p = Window(h).Placement; return true;
        }
        public static bool ShowWindowAsync(IntPtr h, int cmd)
        {
            Calls.Add("show:" + h + ":" + cmd);
            if (cmd == SW_HIDE)
            {
                HideCalls++;
                if (BlockHide != null) BlockHide.Invoke();
            }
            var w = Window(h);
            if (cmd != SW_HIDE && w.FailShow) return false;
            w.Visible = cmd != SW_HIDE;
            if (cmd == SW_SHOWMAXIMIZED)
            {
                w.Zoomed = true;
                RECT probe = w.Placement.rcNormalPosition;
                IntPtr mon = MonitorFromRect(ref probe, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO();
                GetMonitorInfo(mon, ref mi);
                w.Rect = mi.rcMonitor;
                w.Placement.showCmd = SW_SHOWMAXIMIZED;
            }
            else if (cmd == SW_RESTORE || cmd == SW_SHOWNORMAL || cmd == SW_SHOW)
            {
                w.Zoomed = false;
                if (cmd != SW_HIDE) w.Rect = w.Placement.rcNormalPosition;
            }
            return true;
        }
        public static bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p)
        {
            Calls.Add("placement:" + h); PlacementCalls++;
            if (BlockPlacement != null) BlockPlacement.Invoke();
            var w = Window(h);
            if (w.FailPlacement) return false;
            w.Placement = p;
            if (p.showCmd == SW_SHOWMAXIMIZED)
            {
                w.Zoomed = true;
                IntPtr mon = MonitorFromRect(ref p.rcNormalPosition, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO();
                GetMonitorInfo(mon, ref mi);
                w.Rect = mi.rcMonitor;
            }
            else
            {
                w.Zoomed = false;
                w.Rect = p.rcNormalPosition;
            }
            if (!w.PlacementLeavesHidden) w.Visible = p.showCmd != SW_HIDE;
            return true;
        }
        public static bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags)
        {
            Calls.Add("position:" + h);
            var w = Window(h);
            bool resized = width != (w.Rect.right - w.Rect.left) || height != (w.Rect.bottom - w.Rect.top);
            w.Rect = new RECT { left = x, top = y, right = x + width, bottom = y + height };
            if (resized && w.HideWhenResized) w.Visible = false;
            return true;
        }
    }

    static class TaskbarList
    {
        internal static bool FailHide, FailShow;
        internal static readonly List<IntPtr> HideCalls = new List<IntPtr>();
        internal static readonly List<IntPtr> ShowCalls = new List<IntPtr>();
        internal static readonly HashSet<IntPtr> Hidden = new HashSet<IntPtr>();
        internal static void Reset()
        {
            FailHide = FailShow = false;
            HideCalls.Clear(); ShowCalls.Clear(); Hidden.Clear();
        }
        public static bool HideTab(IntPtr h)
        {
            HideCalls.Add(h);
            if (FailHide) return false;
            Hidden.Add(h); return true;
        }
        public static bool ShowTab(IntPtr h)
        {
            ShowCalls.Add(h);
            if (FailShow) return false;
            Hidden.Remove(h); return true;
        }
    }

    static class AudioMuter
    {
        internal static readonly HashSet<uint> Suspended = new HashSet<uint>();
        internal static readonly HashSet<uint> Muted = new HashSet<uint>();
        internal static int ApplyCalls, ResumeCalls, RestoreMuteCalls;
        internal static BlockingCall BlockResume, BlockRestoreMutes;
        public static int PendingSuspendCount { get { return Suspended.Count; } }
        internal static void Reset()
        {
            Suspended.Clear(); Muted.Clear();
            ApplyCalls = ResumeCalls = RestoreMuteCalls = 0;
            BlockResume = BlockRestoreMutes = null;
        }
        public static void SuspendTargets(HashSet<uint> pids)
        {
            ApplyCalls++; Suspended.UnionWith(pids);
        }
        public static void MuteProcesses(HashSet<uint> pids, bool allowSuspendFallback = true)
        {
            ApplyCalls++; Muted.UnionWith(pids);
        }
        public static void ResumePid(uint pid) { Suspended.Remove(pid); }
        public static void ResumeAllSuspended()
        {
            ResumeCalls++;
            if (BlockResume != null) BlockResume.Invoke();
            Suspended.Clear();
        }
        public static void RestoreAllMutes()
        {
            RestoreMuteCalls++;
            if (BlockRestoreMutes != null) BlockRestoreMutes.Invoke();
            Muted.Clear();
        }
    }

    static class Program
    {
        internal static string DataRoot;
        internal static readonly List<string> Logs = new List<string>();
        internal static int RecoveryWrites;
        public static void LogText(string text) { Logs.Add(text); }
        public static void LogRun(string text) { Logs.Add(text); }
        public static void WriteRecoveryFile(string path, string text, Encoding encoding)
        {
            // Only persist engine recovery state inside this test's scratch directory.
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(Path.GetFullPath(DataRoot) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)) throw new Exception("Recovery write escaped test directory");
            RecoveryWrites++;
            File.WriteAllText(full, text, encoding);
        }
    }
}
