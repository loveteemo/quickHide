// HideEngine.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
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
// ---------- 隐藏引擎 ----------

public class HideEntry
{
    public IntPtr Hwnd;
    public uint Pid;
    public long ProcessStartTicks;
    public string Class;
    public string ProcName; // 规范化进程名（还原时按比例缩放窗口用）
    public WINDOWPLACEMENT Placement;
    // 缩放前的基准尺寸（未缩放时 == Placement.rcNormalPosition）
    // 关键：还原时按基准计算，绝不从"已被缩放过的当前尺寸"再乘一次，否则会越缩越小
    public RECT BaseRect;
}

    // 窗口尺寸记忆：记录"缩放前的基准"和"我们上次还原成的实际尺寸"
    // 全部用 GetWindowRect 的真实像素矩形，避开 rcNormalPosition 的换算误差
    class TargetState
    {
        public RECT Base;      // 基准（缩放前）尺寸
        public RECT Applied;   // 上次由我们缩放成的实际尺寸
        public bool HasApplied; // false = 旧版数据，只有基准、不知道上次设过多少
    }

internal sealed class WindowTargetSelection
{
    readonly Dictionary<long, HideEntry> targets = new Dictionary<long, HideEntry>();
    // 用户在窗口模式下手动取消勾选的句柄：刷新时不要被「默认进程」规则再次勾上
    readonly HashSet<long> optOut = new HashSet<long>();

    internal void SetChecked(IntPtr hwnd, bool check)
    {
        long key = hwnd.ToInt64();
        if (!check)
        {
            targets.Remove(key);
            optOut.Add(key);
            return;
        }
        optOut.Remove(key);
        HideEntry identity;
        if (HideEngine.TryGetWindowIdentity(hwnd, out identity)) targets[key] = identity;
    }

    // 按默认进程规则补勾（尊重用户 opt-out）
    internal void EnsureDefault(IntPtr hwnd)
    {
        long key = hwnd.ToInt64();
        if (optOut.Contains(key) || targets.ContainsKey(key)) return;
        HideEntry identity;
        if (HideEngine.TryGetWindowIdentity(hwnd, out identity)) targets[key] = identity;
    }

    internal List<IntPtr> Snapshot()
    {
        var result = new List<IntPtr>();
        foreach (var pair in new List<KeyValuePair<long, HideEntry>>(targets))
        {
            if (HideEngine.IsStale(pair.Value))
            {
                targets.Remove(pair.Key);
                optOut.Remove(pair.Key);
            }
            else if (HideEngine.MatchesIdentity(pair.Value)) result.Add(pair.Value.Hwnd);
        }
        return result;
    }

    internal bool Contains(IntPtr hwnd) { return targets.ContainsKey(hwnd.ToInt64()); }
    internal void Remove(long key) { targets.Remove(key); optOut.Remove(key); }
}

public class HideEngine
{
    readonly Config cfg;
    readonly object operationGate = new object();
    bool stopped;
    bool restoring;
    readonly List<HideEntry> hidden = new List<HideEntry>();
    readonly Dictionary<long, HideEntry> hiddenIndex = new Dictionary<long, HideEntry>(); // hwnd → entry，O(1) 查找
    // 窗口模式隐藏的进程集合（底层绑定：这些 pid 新弹出的窗口自动补藏，聊天窗/弹窗不漏）
    readonly HashSet<uint> winModePids = new HashSet<uint>();
    readonly string stateFile;
    // 缩放基准（"进程名|窗口类" → 基准 + 上次设置的尺寸）：跨 pid、跨重启都有效。
    // 只按 pid 记住的基准在游戏/软件重开后必然丢失，届时"当前尺寸"会被当成原始尺寸，
    // 于是只能越缩越小、按 100% 也放不回去（DNF 就被卡在 534x300）。
    // 反向也要成立：用户自己改过窗口大小（游戏内改分辨率/拖边框）时必须以新尺寸为准，
    // 否则会一直按旧分辨率计算比例（1067x600 的 50% 被算成 1600x900 的 50%）。
    readonly Dictionary<string, TargetState> targets = new Dictionary<string, TargetState>(StringComparer.OrdinalIgnoreCase);
    readonly string baseFile;
    bool baseDirty; // SaveBase 防抖：操作结束再落盘
    // 本会话已做过静音/暂停的 pid；新出现的同名子进程（Chrome 音频进程）立即补
    readonly HashSet<uint> audioCovered = new HashSet<uint>();
    int audioCatchupTicks; // 无新 pid 时约每 5s 补静音新会话
    // 单次操作内缓存进程启动时间，避免 MatchesIdentity 反复 OpenProcess（ThreadStatic 供静态校验复用）
    [ThreadStatic] static Dictionary<uint, long> startTicksCache;
    // 被我们隐藏了任务栏按钮的窗口（缩放时）
    readonly Dictionary<long, HideEntry> taskbarHidden = new Dictionary<long, HideEntry>();

    public bool HasActiveSession { get { return processSession || HiddenCount > 0 || AudioMuter.PendingSuspendCount > 0; } }
    public int HiddenCount { get { lock (hidden) return hidden.Count; } }
    public int LastActionWindowCount { get; private set; }

    public List<HideEntry> Entries { get { lock (hidden) return new List<HideEntry>(hidden); } }

    public event Action<int, bool> ActionDone; // (count, isHide)
    public event Action StateChanged;          // 隐藏集合发生变化（托盘状态刷新用）

    // 进程级隐藏会话进行中：监视器会自动补藏目标进程的新窗口
    volatile bool processSession;

    public HideEngine(Config cfg)
    {
        this.cfg = cfg;
        stateFile = Path.Combine(Path.GetDirectoryName(cfg.Path), "state.txt");
        baseFile = Path.Combine(Path.GetDirectoryName(cfg.Path), "scale_base.txt");
        LoadBase();
        LoadState();
    }

    // 计算"基准尺寸"（缩放前应有的原始大小）。
    // 数据源统一用 GetWindowRect 的真实像素尺寸：窗口可见时永远准确，不受 DPI/非客户区换算影响。
    // 规则（可缩放的游戏窗口随时会被用户改分辨率，所以基准不能是死的）：
    //   当前尺寸 == 上次由我们设置的尺寸 → 用户没动过，沿用记录里的基准（反复缩放不累积、重开也能放大回去）
    //   其余情况                          → 用户改过窗口大小，以当前尺寸为新基准
    RECT ResolveBaseRect(uint pid, string cls, RECT current, out bool userChanged)
    {
        userChanged = true;
        if (!RectValid(current)) return current;
        TargetState st;
        if (!targets.TryGetValue(TargetKey(pid, cls), out st)) return current;
        if (st.HasApplied && RectValid(st.Applied) && SameSize(current, st.Applied))
        {
            userChanged = false;
            // 只沿用历史基准的宽高，位置必须留在 current（副屏最大化后尺寸可能与主屏历史记录相同）
            int w = RectWidth(st.Base), h = RectHeight(st.Base);
            return new RECT
            {
                left = current.left,
                top = current.top,
                right = current.left + w,
                bottom = current.top + h,
            };
        }
        return current;
    }

    static int RectWidth(RECT r) { return r.right - r.left; }
    static int RectHeight(RECT r) { return r.bottom - r.top; }
    static bool RectValid(RECT r) { return RectWidth(r) >= 20 && RectHeight(r) >= 20; }

    static bool RectEquals(RECT a, RECT b)
    {
        return a.left == b.left && a.top == b.top && a.right == b.right && a.bottom == b.bottom;
    }

    static bool PointInRect(int x, int y, RECT r)
    {
        return x >= r.left && x < r.right && y >= r.top && y < r.bottom;
    }

    static bool RectCoversMonitor(RECT wnd, RECT mon)
    {
        return wnd.left <= mon.left + 8 && wnd.top <= mon.top + 8
            && wnd.right >= mon.right - 8 && wnd.bottom >= mon.bottom - 8
            && RectWidth(wnd) >= RectWidth(mon) - 16
            && RectHeight(wnd) >= RectHeight(mon) - 16;
    }

    // SetWindowPlacement 按 rcNormalPosition 所在屏决定最大化落点。
    // 用户把窗口拖到副屏再最大化时，rcNormalPosition 常仍停在主屏 → 还原会跳回主屏。
    static void EnsurePlacementOnMonitor(ref WINDOWPLACEMENT pl, RECT screenRect)
    {
        RECT mon, work;
        if (!Win32.TryGetMonitorRect(screenRect, out mon, out work)) return;

        RECT n = pl.rcNormalPosition;
        int nw = n.right - n.left;
        int nh = n.bottom - n.top;
        if (nw < 100) nw = Math.Min(800, Math.Max(100, RectWidth(work) * 2 / 3));
        if (nh < 80) nh = Math.Min(600, Math.Max(80, RectHeight(work) * 2 / 3));

        int cx = (n.left + n.right) / 2;
        int cy = (n.top + n.bottom) / 2;
        if (PointInRect(cx, cy, mon)) return;

        int left = work.left + Math.Min(80, Math.Max(0, (RectWidth(work) - nw) / 2));
        int top = work.top + Math.Min(80, Math.Max(0, (RectHeight(work) - nh) / 2));
        if (left + nw > work.right) left = Math.Max(work.left, work.right - nw);
        if (top + nh > work.bottom) top = Math.Max(work.top, work.bottom - nh);
        pl.rcNormalPosition = new RECT { left = left, top = top, right = left + nw, bottom = top + nh };
    }

    // 已可见但跑错屏时，拽回隐藏瞬间所在显示器（并保持最大化/铺满）
    void ReassertHideMonitor(IntPtr hwnd, WINDOWPLACEMENT pl, RECT baseRect)
    {
        RECT cur;
        if (!Win32.GetWindowRect(hwnd, out cur) || !RectValid(cur)) return;
        RECT mon, work;
        if (!Win32.TryGetMonitorRect(baseRect, out mon, out work)) return;
        int cx = (cur.left + cur.right) / 2;
        int cy = (cur.top + cur.bottom) / 2;
        if (PointInRect(cx, cy, mon)) return;

        pl.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
        EnsurePlacementOnMonitor(ref pl, baseRect);
        bool wantMax = pl.showCmd == Win32.SW_SHOWMAXIMIZED;
        bool covers = RectCoversMonitor(baseRect, mon);

        if (wantMax)
        {
            Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            Win32.SetWindowPos(hwnd, IntPtr.Zero, pl.rcNormalPosition.left, pl.rcNormalPosition.top,
                RectWidth(pl.rcNormalPosition), RectHeight(pl.rcNormalPosition),
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
            Win32.ShowWindowAsync(hwnd, Win32.SW_SHOWMAXIMIZED);
        }
        else if (covers)
        {
            Win32.SetWindowPos(hwnd, IntPtr.Zero, mon.left, mon.top, RectWidth(mon), RectHeight(mon),
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        else
        {
            Win32.SetWindowPlacement(hwnd, ref pl);
        }
    }

    // 判断"当前尺寸是不是我们上次设置的那一个"。
    // 容差取 3%/8px：SetWindowPos 的真实尺寸可能有 1~2px 偏差，
    // 而用户改分辨率或拖边框一定远超这个范围。
    static bool SameSize(RECT a, RECT b)
    {
        int aw = RectWidth(a), ah = RectHeight(a);
        int bw = RectWidth(b), bh = RectHeight(b);
        if (bw < 20 || bh < 20) return false;
        return Math.Abs(aw - bw) <= Math.Max(8, bw * 3 / 100)
            && Math.Abs(ah - bh) <= Math.Max(8, bh * 3 / 100);
    }

    static string TargetKey(uint pid, string cls)
    {
        return Config.NormProc(GetProcName(pid)) + "|" + cls;
    }

    // 记录基准。基准一变，旧的 applied 就不再代表"我们上次设的尺寸"，必须作废，
    // 否则下次会把用户改过的窗口误判成"没动过"。
    void RememberBase(uint pid, string cls, RECT baseRect)
    {
        if (!RectValid(baseRect)) return;
        string key = TargetKey(pid, cls);
        TargetState st;
        if (!targets.TryGetValue(key, out st))
        {
            st = new TargetState();
            targets[key] = st;
        }
        if (RectEquals(st.Base, baseRect)) return; // 基准没变，保留已记录的 applied
        st.Base = baseRect;
        st.HasApplied = false; // 基准变了，旧的 applied 不再代表"我们上次设的尺寸"
        MarkBaseDirty();
    }

    void MarkBaseDirty() { baseDirty = true; }

    void FlushBase()
    {
        if (!baseDirty) return;
        baseDirty = false;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 缩放基准：进程名|窗口类@基准(left,top,right,bottom)[@上次设置(left,top,right,bottom)]");
            foreach (var kv in targets)
            {
                var st = kv.Value;
                if (!RectValid(st.Base)) continue;
                sb.AppendFormat("{0}@{1},{2},{3},{4}",
                    kv.Key, st.Base.left, st.Base.top, st.Base.right, st.Base.bottom);
                if (st.HasApplied && RectValid(st.Applied))
                    sb.AppendFormat("@{0},{1},{2},{3}",
                        st.Applied.left, st.Applied.top, st.Applied.right, st.Applied.bottom);
                sb.Append("\r\n");
            }
            File.WriteAllText(baseFile, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex) { Program.LogText("[BASE ERR] " + ex.Message); }
    }

    // 持锁时让出 operationGate 再睡，避免缩放/还原阻塞热键与监视器。
    // 调用方必须保证当前线程对 gate 只持有一层（勿从已持锁的公开方法再进公开方法）。
    void YieldGate(int ms)
    {
        Monitor.Exit(operationGate);
        try { Thread.Sleep(ms); }
        finally { Monitor.Enter(operationGate); }
    }

    void AddHidden(HideEntry entry)
    {
        lock (hidden)
        {
            hidden.Add(entry);
            hiddenIndex[entry.Hwnd.ToInt64()] = entry;
        }
    }

    void RemoveHidden(HideEntry entry)
    {
        lock (hidden)
        {
            hidden.Remove(entry);
            HideEntry cur;
            if (hiddenIndex.TryGetValue(entry.Hwnd.ToInt64(), out cur) && ReferenceEquals(cur, entry))
                hiddenIndex.Remove(entry.Hwnd.ToInt64());
        }
    }

    void LoadBase()
    {
        if (!File.Exists(baseFile)) return;
        try
        {
            foreach (string line in File.ReadAllLines(baseFile, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] f = line.Split('@');
                if (f.Length < 2) continue;
                RECT r;
                if (!TryParseRect(f[1], out r) || !RectValid(r)) continue;
                var st = new TargetState { Base = r };
                // 旧版只有基准、没有"上次设置的尺寸"：无法判断用户是否改过窗口，
                // 按新规则一律以当前尺寸为准，这里不做假设。
                RECT a;
                if (f.Length >= 3 && TryParseRect(f[2], out a) && RectValid(a))
                {
                    st.Applied = a;
                    st.HasApplied = true;
                }
                targets[f[0]] = st;
            }
        }
        catch (Exception ex) { Program.LogText("[BASE LOAD ERR] " + ex.Message); }
    }

    static bool TryParseRect(string text, out RECT r)
    {
        r = default(RECT);
        string[] p = text.Split(',');
        if (p.Length != 4) return false;
        int l, t, rt, b;
        if (!int.TryParse(p[0], out l) || !int.TryParse(p[1], out t)
            || !int.TryParse(p[2], out rt) || !int.TryParse(p[3], out b)) return false;
        r = new RECT { left = l, top = t, right = rt, bottom = b };
        return true;
    }

    // 记录本次由我们设置到窗口上的尺寸，供下次判断"是否被用户改过"。
    // 键用"进程名|窗口类"而不是 pid：游戏重开/程序重启后 pid 必变，按 pid 存的记录会失联。
    void RememberApplied(uint pid, string cls, RECT baseRect, RECT applied)
    {
        string key = TargetKey(pid, cls);
        if (key.StartsWith("|")) return; // 拿不到进程名，无法跨重启识别
        TargetState st;
        if (!targets.TryGetValue(key, out st))
        {
            st = new TargetState();
            targets[key] = st;
        }
        else if (st.HasApplied && RectEquals(st.Base, baseRect) && RectEquals(st.Applied, applied))
            return; // 没有变化，不必写盘
        st.Base = baseRect;
        st.Applied = applied;
        st.HasApplied = RectValid(applied);
        MarkBaseDirty();
    }

    // ----- 核心: 一键隐藏 -----

    public int HideAll()
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return HideAllCore();
        }
    }

    int HideAllCore()
    {
        restoring = false;
        startTicksCache = new Dictionary<uint, long>();
        try
        {
            PruneStaleEntries();
            processSession = true;
            var targets = GetTargetPids();
            int count = HideProcessTargets(targets);
            LastActionWindowCount = count;
            if (count > 0)
            {
                SaveState();
                ApplyAudioTargets(targets);
            }
            RaiseDone(count, true);
            RaiseStateChanged();
            return count;
        }
        finally { startTicksCache = null; FlushBase(); }
    }

    // 隐藏一组目标 PID 的全部可见窗口（HideAll 与单进程隐藏共用）
    int HideProcessTargets(HashSet<uint> targets)
    {
        int count = 0;
        foreach (IntPtr h in EnumTopWindows())
        {
            uint pid; string cls;
            if (!Identify(h, out pid, out cls)) continue;
            if (!IsTarget(h, pid, cls, targets)) continue;
            if (!Win32.IsWindowVisible(h)) continue;
            if (Win32.IsCloaked(h)) continue;
            var existing = FindEntry(h);
            if (existing != null)
            {
                if (MatchesIdentity(existing)) Win32.ShowWindowAsync(h, Win32.SW_HIDE);
                continue;
            }
            var entry = CreateEntry(h, pid, cls);
            Win32.ShowWindowAsync(h, Win32.SW_HIDE);
            AddHidden(entry);
            count++;
        }
        return count;
    }

    // 计算静音/暂停目标分组（软件级判定）：
    // 多进程软件（Chrome 等）的窗口、渲染、GPU、音频进程同属一个进程族——
    // 只要该软件还有任何一个可见窗口，其全部进程（含无窗口的渲染/GPU/音频进程）都不可挂起，
    // 否则会冻结仍在使用的可见窗口（页面无法响应鼠标）。
    // full = 软件的全部窗口都已隐藏（可安全挂起，声音必停）
    // partial = 软件仍有可见窗口（只做会话级静音，绝不挂起）
    void ComputeAudioTargets(HashSet<uint> basePids, out HashSet<uint> fullPids, out HashSet<uint> partialPids)
    {
        fullPids = new HashSet<uint>();
        partialPids = new HashSet<uint>();
        if (basePids.Count == 0) return;

        var visibleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint self = (uint)Process.GetCurrentProcess().Id;
        foreach (IntPtr h in EnumTopWindows())
        {
            uint p; string cls;
            if (!Identify(h, out p, out cls)) continue;
            if (p == self) continue;
            if (FindEntry(h) != null) continue; // 已隐藏的不算可见
            if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) continue;
            visibleNames.Add(GetProcName(p));
        }

        foreach (var pid in basePids)
        {
            var name = GetProcName(pid);
            if (visibleNames.Contains(name)) partialPids.Add(pid);
            else fullPids.Add(pid);
        }
    }

    // 统一分发：暂停模式挂起 full、会话静音 partial；静音模式会话静音全部（full 允许挂起兜底）
    // DNF/DNFC 等网游禁止挂起（会冻心跳导致掉线），只藏窗口或会话静音。
    void ApplyAudioTargets(HashSet<uint> basePids)
    {
        if (basePids == null || basePids.Count == 0) return;
        HashSet<uint> fullPids; HashSet<uint> partialPids;
        ComputeAudioTargets(basePids, out fullPids, out partialPids);
        if (fullPids.Count > 0)
        {
            if (cfg.SuspendOnHide)
            {
                HashSet<uint> suspendable, protectedGames;
                SplitSuspendable(fullPids, out suspendable, out protectedGames);
                if (suspendable.Count > 0) AudioMuter.SuspendTargets(suspendable);
                // 受保护网游：暂停开关对它们无效，改为会话静音（若也关了静音则仅藏窗口）
                if (protectedGames.Count > 0) AudioMuter.MuteProcesses(protectedGames, false);
            }
            else if (cfg.MuteOnHide)
            {
                HashSet<uint> suspendable, protectedGames;
                SplitSuspendable(fullPids, out suspendable, out protectedGames);
                if (suspendable.Count > 0) AudioMuter.MuteProcesses(suspendable, true);
                if (protectedGames.Count > 0) AudioMuter.MuteProcesses(protectedGames, false);
            }
        }
        if (partialPids.Count > 0 && (cfg.MuteOnHide || cfg.SuspendOnHide))
        {
            // 仍有可见窗口：只尝试会话级静音，绝不挂起（否则可见窗口假死）
            AudioMuter.MuteProcesses(partialPids, false);
        }
        audioCovered.UnionWith(basePids);
        audioCovered.UnionWith(fullPids);
        audioCovered.UnionWith(partialPids);
    }

    static void SplitSuspendable(HashSet<uint> pids, out HashSet<uint> suspendable, out HashSet<uint> protectedGames)
    {
        suspendable = new HashSet<uint>();
        protectedGames = new HashSet<uint>();
        foreach (uint pid in pids)
        {
            string n = GetProcName(pid);
            if (n == "dnf" || n == "dnfc" || n == "dnfcchatwindow") protectedGames.Add(pid);
            else suspendable.Add(pid);
        }
    }

    HashSet<uint> CollectAudioPids(Dictionary<string, HashSet<uint>> procMap = null)
    {
        var audioTargets = new HashSet<uint>();
        var map = procMap ?? BuildProcPidMap();
        foreach (var entry in Entries)
        {
            audioTargets.Add(entry.Pid);
            string name = Config.NormProc(entry.ProcName ?? "");
            HashSet<uint> siblings;
            if (name.Length > 0 && map.TryGetValue(name, out siblings))
                audioTargets.UnionWith(siblings);
        }
        return audioTargets;
    }

    static Dictionary<string, HashSet<uint>> BuildProcPidMap()
    {
        var map = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    string n = Config.NormProc(p.ProcessName);
                    if (n.Length == 0) continue;
                    HashSet<uint> set;
                    if (!map.TryGetValue(n, out set)) map[n] = set = new HashSet<uint>();
                    set.Add((uint)p.Id);
                }
                catch { }
            }
        }
        return map;
    }

    internal class WindowRow
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string ProcName, Title, Path, DisplayName;
        public bool Hidden;
    }

    internal static readonly HashSet<string> KnownNonSoftwareNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Windows 系统组件
        "ctfmon", "dwm", "tabtip", "conhost", "svchost", "lsass", "services", "smss",
        "csrss", "wininit", "winlogon", "spoolsv", "taskhostw", "sihost", "wudfhost",
        "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "widgets", "textinputhost", "applicationframehost", "explorer", "audiodg",
        // 常见框架 / 辅助进程
        "crashpad_handler", "bash", "client", "downloader", "upgrader",
        "sguard64", "taslogin64", "nvdisplay.container", "msedgewebview2",
        "wechatappex", "crossdeviceservice", "oneupingame",
        "wetype_server", "wetype_update", "wetype_renderer", "wetype",
    };

    // 系统框架进程：exe 位于 Windows 目录（System32/SystemApps/WinSxS 等）——重启电脑也在，不是用户的"软件"
    internal static bool IsSystemProcessPath(string path, string winDir)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(winDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // 软件友好名：exe 的文件描述（FileDescription）优先，其次窗口标题，最后内部进程名
    internal static string GetDisplayName(string procName, string title, string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path))
            {
                var fi = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrEmpty(fi.FileDescription)) return fi.FileDescription;
            }
        }
        catch { }
        if (!string.IsNullOrEmpty(title) && title != "(无标题窗口)") return title;
        return procName;
    }

    // 枚举"软件窗口行"：可见的顶层用户窗口 + 已隐藏会话中的窗口；系统/框架进程已过滤
    internal List<WindowRow> EnumWindowRows()
    {
        lock (operationGate)
        {
            if (stopped) return new List<WindowRow>();
            return EnumWindowRowsCore();
        }
    }

    List<WindowRow> EnumWindowRowsCore()
    {
        var rows = new List<WindowRow>();
        string winDir = Path.GetDirectoryName(Environment.SystemDirectory) ?? "C:\\WINDOWS";
        string selfName = Process.GetCurrentProcess().ProcessName.ToLowerInvariant();

        foreach (IntPtr h in EnumTopWindows())
        {
            uint pid; string cls;
            if (!Identify(h, out pid, out cls)) continue;
            long key = h.ToInt64();
            bool isHidden = IsWindowHidden(h);
            bool visible = Win32.IsWindowVisible(h) && !Win32.IsCloaked(h);
            if (!visible && !isHidden) continue;

            var sb = new StringBuilder(256);
            Win32.GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrEmpty(title) && !isHidden) continue; // 无标题的不可见消息窗口跳过

            string procName = GetProcName(pid).ToLowerInvariant();
            if (procName == selfName) continue; // 自己

            string path = ProcessPath.Get(pid); // 受保护进程（DNF 等）只能靠这条兜底拿到路径
            if (!isHidden)
            {
                if (!string.IsNullOrEmpty(path) && IsSystemProcessPath(path, winDir)) continue;
                if (KnownNonSoftwareNames.Contains(procName)) continue;
            }

            string display = GetDisplayName(procName, title, path);
            rows.Add(new WindowRow { Hwnd = h, Pid = pid, ProcName = procName, Title = title, Path = path, DisplayName = display, Hidden = isHidden });
        }
        rows.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return rows;
    }

    // ----- 窗口级操作（进程面板逐窗口勾选/缩放）-----

    HideEntry CreateEntry(IntPtr h, uint pid, string cls)
    {
        var entry = new HideEntry { Hwnd = h, Pid = pid, ProcessStartTicks = GetProcessStartTicks(pid), Class = cls, ProcName = GetProcName(pid) };
        entry.Placement.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
        if (!Win32.GetWindowPlacement(h, ref entry.Placement)) entry.Placement.showCmd = Win32.SW_SHOW;
        // 隐藏瞬间的真实屏幕矩形（副屏最大化/全屏必须用这个定位，不能被 scale_base 历史坐标带跑）
        RECT realRect;
        if (Win32.GetWindowRect(h, out realRect) && RectValid(realRect))
        {
            entry.BaseRect = realRect;
            bool userChanged;
            RECT scaleBase = ResolveBaseRect(pid, cls, realRect, out userChanged);
            RememberBase(pid, cls, scaleBase);
            if (Win32.IsZoomed(h) || entry.Placement.showCmd == Win32.SW_SHOWMAXIMIZED)
                entry.Placement.showCmd = Win32.SW_SHOWMAXIMIZED;
        }
        else entry.BaseRect = entry.Placement.rcNormalPosition;
        // 把 rcNormalPosition 钉到当前所在屏，否则副屏最大化还原会落到主屏
        EnsurePlacementOnMonitor(ref entry.Placement, entry.BaseRect);
        return entry;
    }

    // 该窗口是否处于隐藏集合中
    internal bool IsWindowHidden(IntPtr hwnd)
    {
        var e = FindEntry(hwnd);
        return e != null && MatchesIdentity(e);
    }

    // 单窗口隐藏（进程面板勾选）
    public int HideWindow(IntPtr hwnd)
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return HideWindowCore(hwnd);
        }
    }

    int HideWindowCore(IntPtr hwnd)
    {
        restoring = false;
        PruneStaleEntries();
        uint pid; string cls;
        if (!Identify(hwnd, out pid, out cls)) return 0;
        if (FindEntry(hwnd) != null) return 0;
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsCloaked(hwnd)) return 0;
        winModePids.Add(pid);
        var entry = CreateEntry(hwnd, pid, cls);
        Win32.ShowWindowAsync(hwnd, Win32.SW_HIDE);
        AddHidden(entry);
        string norm = Config.NormProc(GetProcName(pid));
        // 附带：同进程 ExtraClasses（经典 DNF_WND_CHAT）+ 伴生进程（DNFC 外置聊天 DnfcChatWindow）
        int extra = HideExtraOfPid(pid);
        extra += HideCompanionProcessWindows(norm);
        // 静音/暂停：按软件名覆盖其全部进程，再按"是否仍有可见窗口"分流（可见窗口绝不挂起）
        var pids = GetPidsForProc(norm);
        foreach (uint cp in GetCompanionPids(norm)) pids.Add(cp);
        SaveState();
        ApplyAudioTargets(pids);
        FlushBase();
        RaiseStateChanged();
        return 1 + extra;
    }

    // 附带隐藏同 pid 的 ExtraClasses 窗口（如 DNF 的外置聊天窗口）
    int HideExtraOfPid(uint pid)
    {
        int n = 0;
        foreach (IntPtr h in EnumTopWindows())
        {
            uint p; string cls;
            if (!Identify(h, out p, out cls)) continue;
            if (p != pid) continue;
            if (FindEntry(h) != null) continue;
            if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) continue;
            if (!IsExtraClass(cls)) continue;
            var entry = CreateEntry(h, p, cls);
            Win32.ShowWindowAsync(h, Win32.SW_HIDE);
            AddHidden(entry);
            n++;
        }
        return n;
    }

    // DNFC 等外置聊天是独立进程，不是主进程窗口类
    static readonly Dictionary<string, string[]> CompanionProcesses =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "dnfc", new[] { "dnfcchatwindow" } },
        };

    static IEnumerable<string> CompanionNamesOf(string normProc)
    {
        string[] names;
        if (normProc != null && CompanionProcesses.TryGetValue(normProc, out names)) return names;
        return new string[0];
    }

    HashSet<uint> GetCompanionPids(string normProc, Dictionary<string, HashSet<uint>> map = null)
    {
        var set = new HashSet<uint>();
        var pidMap = map ?? BuildProcPidMap();
        foreach (string name in CompanionNamesOf(normProc))
        {
            HashSet<uint> pids;
            if (pidMap.TryGetValue(name, out pids))
                foreach (uint p in pids) set.Add(p);
        }
        return set;
    }

    int HideCompanionProcessWindows(string normProc)
    {
        var companions = GetCompanionPids(normProc);
        return companions.Count == 0 ? 0 : HideProcessTargets(companions);
    }

    bool IsExtraClass(string cls)
    {
        foreach (string c in cfg.ExtraClasses)
            if (string.Equals(cls, c, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // 单窗口显示（进程面板取消勾选）
    public int ShowWindowEntry(IntPtr hwnd)
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return ShowWindowEntryCore(hwnd);
        }
    }

    int ShowWindowEntryCore(IntPtr hwnd)
    {
        var e = FindEntry(hwnd);
        if (e == null) return 0;
        string norm = Config.NormProc(e.ProcName ?? GetProcName(e.Pid));
        var companionPids = GetCompanionPids(norm);
        AudioMuter.ResumePid(e.Pid);
        foreach (uint cp in companionPids) AudioMuter.ResumePid(cp);
        var entries = new List<HideEntry> { e };
        foreach (var x in Entries)
        {
            if (x == e) continue;
            if (x.Pid == e.Pid && IsExtraClass(x.Class)) entries.Add(x);
            else if (companionPids.Contains(x.Pid)) entries.Add(x);
        }
        int count = RestoreEntries(entries);
        bool stillHidden = false;
        foreach (var x in Entries)
            if (x.Pid == e.Pid) { stillHidden = true; break; }
        if (!stillHidden) winModePids.Remove(e.Pid);
        if (HiddenCount == 0)
        {
            AudioMuter.RestoreAllMutes();
            audioCovered.Clear();
            audioCatchupTicks = 0;
        }
        SaveState();
        FlushBase();
        RaiseStateChanged();
        return count;
    }

    // 窗口级缩放比例（会话内有效，仅用于界面显示与任务栏联动）；
    // 基准不在这里记 —— 统一由 targets（进程名|窗口类）负责，才能感知用户改过窗口大小。
    readonly Dictionary<long, int> windowScalePct = new Dictionary<long, int>();

    internal int GetWindowScalePct(IntPtr hwnd)
    {
        lock (operationGate)
        {
            if (stopped) return 100;
            return GetWindowScalePctCore(hwnd);
        }
    }

    int GetWindowScalePctCore(IntPtr hwnd)
    {
        int v;
        return windowScalePct.TryGetValue(hwnd.ToInt64(), out v) ? v : 100;
    }

    // 给缩放对话框显示"基准尺寸"用：用户能直接看到 1067x600 → 50% → 534x300，
    // 不用靠猜来判断缩放逻辑有没有生效。
    internal bool TryGetScaleBase(IntPtr hwnd, out Size baseSize)
    {
        baseSize = Size.Empty;
        lock (operationGate)
        {
            if (stopped) return false;
            uint pid; string cls;
            if (!Identify(hwnd, out pid, out cls)) return false;
            RECT cur;
            if (!Win32.GetWindowRect(hwnd, out cur) || !RectValid(cur)) return false;
            bool userChanged;
            RECT b = ResolveBaseRect(pid, cls, cur, out userChanged);
            baseSize = new Size(RectWidth(b), RectHeight(b));
            return true;
        }
    }

    // 缩放单个窗口（进程面板双击行）；100 = 恢复原始大小
    public int ScaleWindowEntry(IntPtr hwnd, int pct)
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return ScaleWindowEntryCore(hwnd, pct);
        }
    }

    int ScaleWindowEntryCore(IntPtr hwnd, int pct)
    {
        try
        {
            pct = ClampScale(pct);
            uint pid; string cls;
            if (!Identify(hwnd, out pid, out cls)) return 0;

            RECT before;
            RECT baseRect;
            bool userChanged;
            if (!PrepareScaleRect(hwnd, pid, cls, out before, out baseRect, out userChanged)) return 0;
            long key = hwnd.ToInt64();

            // 用户自己改过窗口大小：按 100% 只更新基准，不强行改回旧值
            if (pct >= 100 && userChanged)
            {
                windowScalePct.Remove(key);
                RememberBase(pid, cls, before);
                Program.LogText("[SCALE] " + cls + " 用户已改窗口大小，基准更新为 "
                    + RectWidth(before) + "X" + RectHeight(before));
                ApplyTaskbarVisibility(hwnd, pct);
                LastActionWindowCount = 1;
                return 1;
            }

            windowScalePct[key] = pct;
            RememberBase(pid, cls, baseRect);

            int baseW = RectWidth(baseRect), baseH = RectHeight(baseRect);
            if (baseW <= 0 || baseH <= 0) return 0;
            int targetW = pct >= 100 ? baseW : (int)Math.Round(baseW * pct / 100.0);
            int targetH = pct >= 100 ? baseH : (int)Math.Round(baseH * pct / 100.0);

            // 隐藏中的窗口不在这里改尺寸：还原时会按 baseRect × 比例显示
            if (!Win32.IsWindowVisible(hwnd))
            {
                ApplyTaskbarVisibility(hwnd, pct);
                return 1;
            }

            if (Win32.IsZoomed(hwnd)) Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            Win32.SetWindowPos(hwnd, IntPtr.Zero, baseRect.left, baseRect.top, targetW, targetH,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_ASYNCWINDOWPOS);
            YieldGate(120);
            if (stopped) return 0;
            if (!EnsureWindowUsable(hwnd, before, targetW, targetH))
            {
                windowScalePct.Remove(key);
                LastActionWindowCount = 0;
                return 0;
            }
            RECT real;
            if (Win32.GetWindowRect(hwnd, out real) && RectValid(real))
            {
                Program.LogText("[SCALE] " + cls + " base=" + baseW + "X" + baseH
                    + " target=" + targetW + "X" + targetH
                    + " real=" + RectWidth(real) + "X" + RectHeight(real) + " pct=" + pct);
                RememberApplied(pid, cls, baseRect, real);
            }
            ApplyTaskbarVisibility(hwnd, pct);
            LastActionWindowCount = 1;
            return 1;
        }
        finally { FlushBase(); }
    }

    // 读当前矩形并解析基准；最大化时先还原（YieldGate 让出锁）。
    bool PrepareScaleRect(IntPtr hwnd, uint pid, string cls, out RECT before, out RECT baseRect, out bool userChanged)
    {
        before = default(RECT);
        baseRect = default(RECT);
        userChanged = true;
        if (Win32.IsWindowVisible(hwnd) && Win32.IsZoomed(hwnd))
        {
            Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
            YieldGate(40);
            if (stopped || !Win32.IsWindow(hwnd)) return false;
        }
        if (!Win32.GetWindowRect(hwnd, out before) || !RectValid(before)) return false;
        baseRect = ResolveBaseRect(pid, cls, before, out userChanged);
        return true;
    }

    // 缩放后窗口必须仍然"看得见、能用"。
    // 带反作弊的网游（DNF 等）被 SetWindowPos 改尺寸后常会自行最小化/黑屏，
    // 这里先尝试把它拉回可见；实在拉不回来就回滚到缩放前的矩形 ——
    // 宁可缩放失败，也绝不把用户的窗口弄丢。
    bool EnsureWindowUsable(IntPtr hwnd, RECT before, int targetW, int targetH)
    {
        if (Win32.IsUsableWindow(hwnd)) return true;

        Win32.ShowWindowAsync(hwnd, Win32.SW_RESTORE);
        for (int i = 0; i < 12 && !Win32.IsUsableWindow(hwnd); i++)
        {
            YieldGate(20);
            if (stopped) return false;
        }
        if (Win32.IsUsableWindow(hwnd)) return true;

        Win32.SetWindowPos(hwnd, IntPtr.Zero, before.left, before.top,
            RectWidth(before), RectHeight(before),
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        Program.LogText("[SCALE ROLLBACK] 缩放到 " + targetW + "X" + targetH
            + " 后窗口不可用，已回滚到 " + RectWidth(before) + "X" + RectHeight(before));
        for (int i = 0; i < 12 && !Win32.IsUsableWindow(hwnd); i++)
        {
            YieldGate(20);
            if (stopped) return false;
        }
        return Win32.IsUsableWindow(hwnd);
    }

    // ----- 核心: 一键还原 -----

    public int RestoreAll()
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return RestoreAllCore();
        }
    }

    int RestoreAllCore()
    {
        processSession = false;
        restoring = true;
        startTicksCache = new Dictionary<uint, long>();
        try
        {
            AudioMuter.ResumeAllSuspended();
            int count = RestoreEntries(Entries);
            LastActionWindowCount = count;
            SaveState();
            AudioMuter.RestoreAllMutes();
            winModePids.Clear();
            audioCovered.Clear();
            audioCatchupTicks = 0;
            RaiseDone(count, false);
            RaiseStateChanged();
            return count;
        }
        finally { startTicksCache = null; FlushBase(); }
    }

    int RestoreEntries(List<HideEntry> entries)
    {
        int count = 0;
        foreach (var e in entries)
        {
            if (IsStale(e)) { RemoveHidden(e); continue; }
            if (RestoreEntry(e))
            {
                RemoveHidden(e);
                count++;
            }
            else Program.LogRun("还原未确认成功，保留重试记录：hwnd=" + e.Hwnd + " pid=" + e.Pid);
        }
        return count;
    }

    internal void Stop(bool restore)
    {
        lock (operationGate)
        {
            stopped = true;
            processSession = false;
            if (restore) RestoreAllCore();
            else AudioMuter.RestoreAllMutes();
            RestoreTaskbarButtonsCore();
            FlushBase();
        }
    }

    // 还原单条记录；句柄被系统复用（pid/类名对不上）时放弃
    bool RestoreEntry(HideEntry e)
    {
        if (!MatchesIdentity(e)) return false;
        var pl = e.Placement;
        pl.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));

        int pct = cfg.GetScale(Config.NormProc(e.ProcName ?? ""));
        RECT baseRect = e.BaseRect;
        if (baseRect.right <= baseRect.left) baseRect = pl.rcNormalPosition;

        // 先按隐藏时的真实屏幕矩形钉住显示器（副屏最大化/全屏的关键）
        EnsurePlacementOnMonitor(ref pl, baseRect);

        // 目标程序自己已经露出来：若跑到别的屏，拽回隐藏时所在屏
        if (Win32.IsUsableWindow(e.Hwnd))
        {
            ReassertHideMonitor(e.Hwnd, pl, baseRect);
            ApplyTaskbarVisibility(e.Hwnd, pct);
            return true;
        }

        // 记录里的基准可能本身就是"缩小后的尺寸"。确认用户没改尺寸时只放大宽高，不改屏幕归属。
        bool resize = pct != 100;
        if (pct >= 100)
        {
            RECT cur;
            bool hasCur = Win32.GetWindowRect(e.Hwnd, out cur) && RectValid(cur);
            bool userChanged;
            RECT resolved = ResolveBaseRect(e.Pid, e.Class, hasCur ? cur : baseRect, out userChanged);
            if (!userChanged && RectWidth(resolved) > RectWidth(baseRect))
            {
                baseRect = new RECT
                {
                    left = baseRect.left,
                    top = baseRect.top,
                    right = baseRect.left + RectWidth(resolved),
                    bottom = baseRect.top + RectHeight(resolved),
                };
                resize = true;
            }
        }

        int targetW = baseRect.right - baseRect.left;
        int targetH = baseRect.bottom - baseRect.top;
        if (pct != 100)
        {
            targetW = (int)Math.Round(targetW * pct / 100.0);
            targetH = (int)Math.Round(targetH * pct / 100.0);
        }

        bool wantMax = pl.showCmd == Win32.SW_SHOWMAXIMIZED;
        RECT mon, work;
        bool haveMon = Win32.TryGetMonitorRect(baseRect, out mon, out work);
        bool covers = haveMon && RectCoversMonitor(baseRect, mon);

        if (resize)
        {
            pl.rcNormalPosition = new RECT
            {
                left = baseRect.left,
                top = baseRect.top,
                right = baseRect.left + targetW,
                bottom = baseRect.top + targetH,
            };
            EnsurePlacementOnMonitor(ref pl, baseRect);
        }

        bool ok = pl.rcNormalPosition.right > pl.rcNormalPosition.left
            && pl.rcNormalPosition.bottom > pl.rcNormalPosition.top
            && Win32.SetWindowPlacement(e.Hwnd, ref pl);
        if (!ok || pl.showCmd == Win32.SW_HIDE)
            Win32.ShowWindowAsync(e.Hwnd, wantMax ? Win32.SW_SHOWMAXIMIZED : Win32.SW_SHOW);

        if (resize)
        {
            Win32.SetWindowPos(e.Hwnd, IntPtr.Zero, pl.rcNormalPosition.left, pl.rcNormalPosition.top, targetW, targetH,
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_ASYNCWINDOWPOS);
            if (wantMax) Win32.ShowWindowAsync(e.Hwnd, Win32.SW_SHOWMAXIMIZED);
        }
        else if (covers && !wantMax && haveMon)
        {
            // 无边框铺满副屏（抖音等应用内全屏）：Placement 常仍记着主屏普通窗口
            Win32.SetWindowPos(e.Hwnd, IntPtr.Zero, mon.left, mon.top, RectWidth(mon), RectHeight(mon),
                Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
        }
        else if (wantMax && haveMon)
        {
            // 最大化：若系统仍落到错误屏，先还原到钉好的 normal 再最大化
            RECT now;
            if (Win32.GetWindowRect(e.Hwnd, out now))
            {
                int cx = (now.left + now.right) / 2;
                int cy = (now.top + now.bottom) / 2;
                if (!PointInRect(cx, cy, mon))
                {
                    Win32.ShowWindowAsync(e.Hwnd, Win32.SW_RESTORE);
                    Win32.SetWindowPos(e.Hwnd, IntPtr.Zero, pl.rcNormalPosition.left, pl.rcNormalPosition.top,
                        RectWidth(pl.rcNormalPosition), RectHeight(pl.rcNormalPosition),
                        Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
                    Win32.ShowWindowAsync(e.Hwnd, Win32.SW_SHOWMAXIMIZED);
                }
            }
        }

        RECT realApplied;
        if (Win32.GetWindowRect(e.Hwnd, out realApplied))
        {
            Program.LogText("[SHOW] " + e.Class + " base=" + RectWidth(baseRect) + " target=" + targetW
                + " real=" + RectWidth(realApplied) + " pct=" + pct);
            RememberApplied(e.Pid, e.Class, baseRect, realApplied);
        }
        else
            RememberApplied(e.Pid, e.Class, baseRect,
                new RECT { left = baseRect.left, top = baseRect.top, right = baseRect.left + targetW, bottom = baseRect.top + targetH });
        for (int i = 0; i < 15 && MatchesIdentity(e) && !Win32.IsUsableWindow(e.Hwnd); i++)
        {
            if (i == 6 && Win32.IsWindowVisible(e.Hwnd) && Win32.IsIconic(e.Hwnd))
                Win32.ShowWindowAsync(e.Hwnd, Win32.SW_RESTORE);
            YieldGate(20);
            if (stopped) return false;
        }
        if (!MatchesIdentity(e) || !Win32.IsUsableWindow(e.Hwnd)) return false;
        // 最终再核一次屏幕归属（异步 ShowWindow 可能晚于上面的校正）
        ReassertHideMonitor(e.Hwnd, pl, baseRect);
        ApplyTaskbarVisibility(e.Hwnd, pct);
        return true;
    }

    // ----- 即时缩放（双击进程行 / 缩放热键）-----

    public static int ClampScale(int pct)
    {
        if (pct < 25) return 25;
        if (pct > 100) return 100;
        return pct;
    }

    // pct=100 时恢复基准尺寸；其他值按基准矩形缩放，避免反复缩放后越来越小
    public int ScaleProcess(string procName, int pct)
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return ScaleProcessCore(procName, pct);
        }
    }

    int ScaleProcessCore(string procName, int pct)
    {
        try
        {
            pct = ClampScale(pct);
            string norm = Config.NormProc(procName ?? "");
            var pids = GetPidsForProc(norm);
            LastActionWindowCount = 0;
            if (pids.Count == 0) return 0;

            // SetWindowPos 异步：先全部下发，YieldGate 后再统一回读
            var pending = new List<ScaleApply>();
            foreach (IntPtr h in EnumTopWindows())
            {
                uint pid; string cls;
                if (!Identify(h, out pid, out cls)) continue;
                if (!pids.Contains(pid)) continue;
                if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) continue;

                RECT before, baseRect;
                bool userChanged;
                if (!PrepareScaleRect(h, pid, cls, out before, out baseRect, out userChanged)) continue;

                if (pct >= 100 && userChanged)
                {
                    RememberBase(pid, cls, before);
                    RememberApplied(pid, cls, before, before);
                    Program.LogText("[SCALE] " + cls + " 用户已改窗口大小，基准更新为 "
                        + RectWidth(before) + "X" + RectHeight(before));
                    pending.Add(new ScaleApply
                    {
                        Hwnd = h, Pid = pid, Class = cls, Base = before, Before = before,
                        TargetW = RectWidth(before), TargetH = RectHeight(before), Pct = pct, SkipResize = true,
                    });
                    continue;
                }

                RememberBase(pid, cls, baseRect);
                int baseW = RectWidth(baseRect), baseH = RectHeight(baseRect);
                if (baseW <= 0 || baseH <= 0) continue;
                int targetW = pct >= 100 ? baseW : (int)Math.Round(baseW * pct / 100.0);
                int targetH = pct >= 100 ? baseH : (int)Math.Round(baseH * pct / 100.0);

                Win32.SetWindowPos(h, IntPtr.Zero, baseRect.left, baseRect.top, targetW, targetH,
                    Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_ASYNCWINDOWPOS);
                pending.Add(new ScaleApply
                {
                    Hwnd = h, Pid = pid, Class = cls, Base = baseRect, Before = before,
                    TargetW = targetW, TargetH = targetH, Pct = pct,
                });
            }
            if (pending.Count == 0) return 0;

            YieldGate(120);
            if (stopped) return 0;
            int appliedCount = 0;
            foreach (var p in pending)
            {
                if (p.SkipResize)
                {
                    appliedCount++;
                    ApplyTaskbarVisibility(p.Hwnd, p.Pct);
                    continue;
                }
                if (!EnsureWindowUsable(p.Hwnd, p.Before, p.TargetW, p.TargetH))
                {
                    Program.LogText("[SCALE] " + p.Class + " 缩放后窗口不可用，本次未生效 pct=" + p.Pct);
                    continue;
                }
                appliedCount++;
                RECT applied;
                if (!Win32.GetWindowRect(p.Hwnd, out applied))
                    applied = new RECT
                    {
                        left = p.Base.left, top = p.Base.top,
                        right = p.Base.left + p.TargetW, bottom = p.Base.top + p.TargetH,
                    };
                Program.LogText("[SCALE] " + p.Class
                    + " base=" + RectWidth(p.Base) + "X" + RectHeight(p.Base)
                    + " target=" + p.TargetW + "X" + p.TargetH
                    + " real=" + RectWidth(applied) + "X" + RectHeight(applied)
                    + " pct=" + p.Pct);
                RememberApplied(p.Pid, p.Class, p.Base, applied);
                ApplyTaskbarVisibility(p.Hwnd, p.Pct);
            }
            LastActionWindowCount = appliedCount;
            return appliedCount;
        }
        finally { FlushBase(); }
    }

    class ScaleApply
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Class;
        public RECT Base;
        public RECT Before;   // 缩放前的矩形（守护失败时回滚用）
        public int TargetW;
        public int TargetH;
        public int Pct;
        public bool SkipResize; // 基准已跟上用户当前尺寸，不需要再改窗口
    }

    // 缩放热键：把所有已配置比例的进程窗口按各自比例缩放（只缩放，不隐藏）
    public int ApplyConfiguredScales()
    {
        lock (operationGate)
        {
            if (stopped) return 0;
            return ApplyConfiguredScalesCore();
        }
    }

    int ApplyConfiguredScalesCore()
    {
        // 直接调 Core，避免对 operationGate 重入后再 YieldGate 把外层锁解开
        int total = 0;
        var snapshot = new List<KeyValuePair<string, int>>(cfg.Scale);
        foreach (var kv in snapshot)
        {
            if (kv.Value >= 25 && kv.Value < 100)
                total += ScaleProcessCore(kv.Key, kv.Value);
        }
        LastActionWindowCount = total;
        return total;
    }

    HashSet<uint> GetPidsForProc(string norm, Dictionary<string, HashSet<uint>> map = null)
    {
        if (norm.Length == 0) return new HashSet<uint>();
        if (map != null)
        {
            HashSet<uint> found;
            return map.TryGetValue(norm, out found) ? new HashSet<uint>(found) : new HashSet<uint>();
        }
        HashSet<uint> set;
        return BuildProcPidMap().TryGetValue(norm, out set) ? new HashSet<uint>(set) : new HashSet<uint>();
    }

    // 缩放时隐藏任务栏按钮；回到 100% 时恢复
    void ApplyTaskbarVisibility(IntPtr h, int pct)
    {
        long key = h.ToInt64();
        HideEntry tracked;
        if (taskbarHidden.TryGetValue(key, out tracked) && IsStale(tracked)) taskbarHidden.Remove(key);
        if (!cfg.HideTaskbarWhenScaled || pct >= 100)
        {
            if (taskbarHidden.TryGetValue(key, out tracked) && MatchesIdentity(tracked) && TaskbarList.ShowTab(h))
                taskbarHidden.Remove(key);
            return;
        }
        uint pid; string cls;
        if (Identify(h, out pid, out cls) && TaskbarList.HideTab(h))
            taskbarHidden[key] = new HideEntry { Hwnd = h, Pid = pid, Class = cls, ProcessStartTicks = GetProcessStartTicks(pid) };
    }

    // 失败项保留，下次关闭选项或退出时可以重试。
    public void RestoreTaskbarButtons()
    {
        lock (operationGate)
        {
            if (stopped) return;
            RestoreTaskbarButtonsCore();
        }
    }

    void RestoreTaskbarButtonsCore()
    {
        foreach (var pair in new List<KeyValuePair<long, HideEntry>>(taskbarHidden))
        {
            if (IsStale(pair.Value) || (MatchesIdentity(pair.Value) && TaskbarList.ShowTab(pair.Value.Hwnd)))
                taskbarHidden.Remove(pair.Key);
        }
        if (taskbarHidden.Count > 0) Program.LogRun("仍有 " + taskbarHidden.Count + " 个任务栏按钮待恢复");
    }

    public void ApplyTaskbarOption()
    {
        lock (operationGate)
        {
            if (stopped) return;
            ApplyTaskbarOptionCore();
        }
    }

    void ApplyTaskbarOptionCore()
    {
        if (!cfg.HideTaskbarWhenScaled)
        {
            RestoreTaskbarButtonsCore();
            return;
        }
        foreach (IntPtr h in EnumTopWindows())
        {
            uint pid; string cls;
            if (!Identify(h, out pid, out cls)) continue;
            if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) continue;
            int pct = cfg.GetScale(GetProcName(pid));
            if (pct >= 25 && pct < 100) ApplyTaskbarVisibility(h, pct);
        }
    }

    static string GetProcName(uint pid)
    {
        try { return Config.NormProc(Process.GetProcessById((int)pid).ProcessName); }
        catch { return ""; }
    }

    // ----- 监视: 隐藏期间补藏新窗口（外置聊天窗口是动态创建的）-----

    public int WatchStep()
    {
        if (!Monitor.TryEnter(operationGate)) return 0;
        try { return stopped ? 0 : WatchStepCore(); }
        finally { Monitor.Exit(operationGate); }
    }

    int WatchStepCore()
    {
        startTicksCache = new Dictionary<uint, long>();
        try
        {
            if (!cfg.HideTaskbarWhenScaled && taskbarHidden.Count > 0) RestoreTaskbarButtonsCore();
            PruneStaleEntries();
            if (restoring || (!processSession && HiddenCount == 0)) return 0;
            int count = 0;
            // 窗口模式只处理已隐藏窗口，不能沿用进程模式的旧清单去静音其他软件。
            var targets = processSession ? GetTargetPids() : new HashSet<uint>();
            lock (hidden)
            {
                foreach (var e in hidden) targets.Add(e.Pid);
            }
            lock (winModePids)
            {
                foreach (var pid in winModePids) targets.Add(pid);
            }
            foreach (IntPtr h in EnumTopWindows())
            {
                uint pid; string cls;
                if (!Identify(h, out pid, out cls)) continue;
                var e = FindEntry(h);
                if (e != null && !MatchesIdentity(e)) continue;
                if (e == null)
                {
                    // 仅进程模式补藏新窗口（窗口模式勾选即精确目标，不自动扩大范围）
                    if (!processSession) continue;
                    if (!IsTarget(h, pid, cls, targets)) continue;
                    if (!Win32.IsWindowVisible(h) || Win32.IsCloaked(h)) continue;
                    var ne = CreateEntry(h, pid, cls);
                    Win32.ShowWindowAsync(h, Win32.SW_HIDE);
                    AddHidden(ne);
                    count++;
                }
                else if (Win32.IsWindowVisible(h))
                {
                    // 已记录但又被目标程序重新显示了 → 保持隐藏状态
                    Win32.ShowWindowAsync(h, Win32.SW_HIDE);
                }
            }
            if (count > 0)
            {
                SaveState();
                RaiseStateChanged();
            }
            // 音频：新窗口 / 新同名子进程立即补；否则约每 5s 静音补漏（避免 500ms COM 枚举）
            if (HiddenCount > 0 && (cfg.MuteOnHide || cfg.SuspendOnHide))
            {
                var audioTargets = CollectAudioPids();
                var fresh = new HashSet<uint>(audioTargets);
                fresh.ExceptWith(audioCovered);
                if (count > 0)
                    ApplyAudioTargets(audioTargets);
                else if (fresh.Count > 0)
                    ApplyAudioTargets(fresh);
                else if (cfg.MuteOnHide && ++audioCatchupTicks >= 10)
                {
                    audioCatchupTicks = 0;
                    AudioMuter.MuteProcesses(audioTargets, false);
                }
            }
            return count;
        }
        finally { startTicksCache = null; FlushBase(); }
    }

    HideEntry FindEntry(IntPtr h)
    {
        lock (hidden)
        {
            HideEntry e;
            return hiddenIndex.TryGetValue(h.ToInt64(), out e) ? e : null;
        }
    }

    static long GetProcessStartTicks(uint pid)
    {
        long ticks;
        if (startTicksCache != null && startTicksCache.TryGetValue(pid, out ticks)) return ticks;
        try
        {
            using (var p = Process.GetProcessById((int)pid))
                ticks = p.StartTime.ToUniversalTime().Ticks;
        }
        catch { ticks = 0; }
        if (startTicksCache != null) startTicksCache[pid] = ticks;
        return ticks;
    }

    internal static bool TryGetWindowIdentity(IntPtr hwnd, out HideEntry identity)
    {
        identity = null;
        uint pid; string cls;
        if (!Win32.IsWindow(hwnd) || !Identify(hwnd, out pid, out cls)) return false;
        identity = new HideEntry { Hwnd = hwnd, Pid = pid, Class = cls, ProcessStartTicks = GetProcessStartTicks(pid) };
        return true;
    }

    internal static bool MatchesIdentity(HideEntry e)
    {
        uint pid; string cls;
        if (!Win32.IsWindow(e.Hwnd) || !Identify(e.Hwnd, out pid, out cls) || pid != e.Pid || cls != e.Class) return false;
        return e.ProcessStartTicks == 0 || GetProcessStartTicks(pid) == e.ProcessStartTicks;
    }

    internal static bool IsStale(HideEntry e)
    {
        if (!Win32.IsWindow(e.Hwnd)) return true;
        uint pid; string cls;
        if (Identify(e.Hwnd, out pid, out cls) && (pid != e.Pid || cls != e.Class)) return true;
        long start = GetProcessStartTicks(e.Pid);
        return e.ProcessStartTicks != 0 && start != 0 && start != e.ProcessStartTicks;
    }

    void PruneStaleEntries()
    {
        bool changed = false;
        foreach (var e in Entries)
        {
            if (!IsStale(e)) continue;
            RemoveHidden(e);
            changed = true;
        }
        if (changed) { SaveState(); RaiseStateChanged(); }
    }

    static IntPtr[] EnumTopWindows()
    {
        var list = new List<IntPtr>();
        Win32.EnumWindows((h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list.ToArray();
    }

    void RaiseDone(int count, bool isHide)
    {
        var d = ActionDone;
        if (d != null) d(count, isHide);
    }

    void RaiseStateChanged()
    {
        var d = StateChanged;
        if (d != null) d();
    }

    // ----- 目标匹配 -----

    HashSet<uint> GetTargetPids()
    {
        var set = new HashSet<uint>();
        var match = new Config
        {
            Processes = cfg.Processes,
            ProcessKeywords = cfg.ProcessKeywords,
            ProcessExclusions = cfg.ProcessExclusions,
        };
        var map = BuildProcPidMap();
        foreach (var kv in map)
        {
            if (!match.MatchesProcess(kv.Key)) continue;
            foreach (uint pid in kv.Value) set.Add(pid);
            // DNFC 外置聊天等伴生进程一并纳入隐藏/监视目标
            foreach (uint cp in GetCompanionPids(kv.Key, map)) set.Add(cp);
        }
        return set;
    }

    bool IsTarget(IntPtr hwnd, uint pid, string cls, HashSet<uint> pids)
    {
        if (pid == (uint)Process.GetCurrentProcess().Id) return false;
        if (pids.Contains(pid)) return true;
        foreach (string c in cfg.ExtraClasses)
            if (string.Equals(cls, c, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool Identify(IntPtr hwnd, out uint pid, out string cls)
    {
        pid = 0;
        cls = null;
        uint p;
        Win32.GetWindowThreadProcessId(hwnd, out p);
        if (p == 0) return false;
        pid = p;
        var sb = new StringBuilder(256);
        if (Win32.GetClassName(hwnd, sb, 256) <= 0) return false;
        cls = sb.ToString();
        return cls.Length > 0;
    }

    // ----- 崩溃保护: 隐藏状态落盘，重启后可还原 -----

    void SaveState()
    {
        try
        {
            if (HiddenCount == 0)
            {
                if (File.Exists(stateFile)) File.Delete(stateFile);
                return;
            }
            var sb = new StringBuilder();
            foreach (var e in Entries)
            {
                var p = e.Placement;
                var br = e.BaseRect;
                sb.AppendFormat("{0}|{1}|{2}|{3}|{4}|{5},{6}|{7},{8}|{9},{10},{11},{12}|{13}|{14},{15},{16},{17}|{18}\r\n",
                    e.Hwnd.ToInt64(), e.Pid, Uri.EscapeDataString(e.Class), p.flags, p.showCmd,
                    p.ptMinPosition.x, p.ptMinPosition.y, p.ptMaxPosition.x, p.ptMaxPosition.y,
                    p.rcNormalPosition.left, p.rcNormalPosition.top, p.rcNormalPosition.right, p.rcNormalPosition.bottom,
                    Uri.EscapeDataString(e.ProcName ?? ""),
                    br.left, br.top, br.right, br.bottom, e.ProcessStartTicks);
            }
            Program.WriteRecoveryFile(stateFile, sb.ToString(), Encoding.ASCII);
        }
        catch (Exception ex) { Program.LogRun("保存窗口恢复记录失败：" + ex.Message); }
    }

    void LoadState()
    {
        Program.LogText("[LOADSTATE] path=" + stateFile + " exists=" + File.Exists(stateFile));
        if (!File.Exists(stateFile)) return;
        try
        {
            foreach (string line in File.ReadAllLines(stateFile))
            {
                string[] f = line.Split('|');
                if (f.Length < 8) continue;
                long h; uint pid;
                if (!long.TryParse(f[0], out h) || !uint.TryParse(f[1], out pid)) continue;
                var e = new HideEntry
                {
                    Hwnd = new IntPtr(h),
                    Pid = pid,
                    Class = Uri.UnescapeDataString(f[2]),
                    ProcName = f.Length >= 9 ? Uri.UnescapeDataString(f[8]) : "",
                };
                if (f.Length >= 11) long.TryParse(f[10], out e.ProcessStartTicks);
                e.Placement.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
                int.TryParse(f[3], out e.Placement.flags);
                int.TryParse(f[4], out e.Placement.showCmd);
                int a, b, c2, d;
                var mn = f[5].Split(','); var mx = f[6].Split(','); var rc = f[7].Split(',');
                if (mn.Length == 2 && int.TryParse(mn[0], out a) && int.TryParse(mn[1], out b)) { e.Placement.ptMinPosition.x = a; e.Placement.ptMinPosition.y = b; }
                if (mx.Length == 2 && int.TryParse(mx[0], out a) && int.TryParse(mx[1], out b)) { e.Placement.ptMaxPosition.x = a; e.Placement.ptMaxPosition.y = b; }
                if (rc.Length == 4 && int.TryParse(rc[0], out a) && int.TryParse(rc[1], out b) && int.TryParse(rc[2], out c2) && int.TryParse(rc[3], out d))
                {
                    e.Placement.rcNormalPosition.left = a; e.Placement.rcNormalPosition.top = b;
                    e.Placement.rcNormalPosition.right = c2; e.Placement.rcNormalPosition.bottom = d;
                }
                // 基准尺寸：f[9] 是逗号串 "left,top,right,bottom"
                if (f.Length >= 10)
                {
                    var br = f[9].Split(',');
                    int bl, bt, br2, bb;
                    if (br.Length == 4
                        && int.TryParse(br[0], out bl) && int.TryParse(br[1], out bt)
                        && int.TryParse(br[2], out br2) && int.TryParse(br[3], out bb) && br2 > bl)
                    {
                        e.BaseRect.left = bl; e.BaseRect.top = bt;
                        e.BaseRect.right = br2; e.BaseRect.bottom = bb;
                    }
                }
                if (e.BaseRect.right <= e.BaseRect.left) {
                    e.BaseRect = e.Placement.rcNormalPosition;
                    Program.LogText("[LOAD] " + e.Class + " base fallback to rcNormal=" + (e.BaseRect.right-e.BaseRect.left));
                } else {
                    Program.LogText("[LOAD] " + e.Class + " base=" + (e.BaseRect.right-e.BaseRect.left) + " fields=" + f.Length);
                }
                AddHidden(e);
            }
        }
        catch { }
    }
}
}
