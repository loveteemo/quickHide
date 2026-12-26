using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace quickHide
{
// 每个进程实例单独记录，退出、重启或移出名单时丢弃。
sealed class GameHistory
{
    readonly Queue<KeyValuePair<TimeSpan,long>> samples = new Queue<KeyValuePair<TimeSpan,long>>();
    public long Started;
    public HideEntry Hidden;
    public TimeSpan HiddenSince, NextTrim, NextWarning;
    public long BeforeTrim;
    public long Growth;
    public int Minutes;

    public bool Observe(TimeSpan now, long privateBytes, long workingSet, HideEntry hidden)
    {
        if (hidden == null || hidden != Hidden || (samples.Count > 0 && now - last > TimeSpan.FromSeconds(15)))
        {
            Hidden = hidden;
            HiddenSince = now;
        }
        last = now;
        samples.Enqueue(new KeyValuePair<TimeSpan,long>(now, privateBytes));
        while (now - samples.Peek().Key > TimeSpan.FromMinutes(30)) samples.Dequeue();
        Minutes = (int)(now - samples.Peek().Key).TotalMinutes;
        Growth = privateBytes - samples.Peek().Value;
        // 下一次采样评估驻留量，迅速回涨或收益不足时延长冷却。
        if (BeforeTrim > 0)
        {
            if (workingSet > BeforeTrim * 0.9) NextTrim = now + TimeSpan.FromHours(1);
            BeforeTrim = 0;
        }
        return hidden != null && now - HiddenSince >= TimeSpan.FromSeconds(30)
            && now >= NextTrim && workingSet >= 512L * 1024 * 1024;
    }
    TimeSpan last;
}

sealed class GameMemoryMonitor
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    readonly Dictionary<int, GameHistory> games = new Dictionary<int, GameHistory>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    TimeSpan nextWarning;
    public string Summary, Details, Warning;
    public bool Trimmed;

    static bool SafeWindowState(int pid, HideEntry entry, HideEngine engine)
    {
        if (entry == null || !engine.Entries.Contains(entry) || !engine.IsWindowHidden(entry.Hwnd) || Win32.IsWindowVisible(entry.Hwnd)) return false;
        // 同一进程可能还有其他游戏窗口。枚举失败、前台未知均不处理。
        if (!Win32.EnumWindows((h, _) => {
            uint p;
            if (!Win32.IsWindowVisible(h) || Win32.IsIconic(h)) return true;
            return Win32.GetWindowThreadProcessId(h, out p) != 0 && p != pid;
        }, IntPtr.Zero)) return false;
        uint foreground;
        return Win32.GetWindowThreadProcessId(GetForegroundWindow(), out foreground) != 0 && foreground != pid;
    }

    // 单个后台任务串行采样，UI 线程只接收字符串结果。
    public void Sample(string names, HideEngine engine, bool pressure, Func<bool> current)
    {
        Warning = Summary = null;
        Trimmed = false;
        var targets = Config.NormalizeProcs(Config.ParseList(names.Replace('，', ',')));
        var seen = new HashSet<int>();
        var text = new StringBuilder();
        var now = clock.Elapsed;
        var entries = engine.Entries;
        int commit = MemoryCleaner.CommitPercent();
        if (commit >= 0) text.AppendLine("系统提交率 " + commit + "%");
        if (commit >= 92) Warning = "系统提交率已达 " + commit + "%，请保存进度并考虑重启高占用程序。";
        long total = 0;
        foreach (var p in targets.Count == 0 ? new Process[0] : Process.GetProcesses())
        using (p)
        {
            try
            {
                string name = p.ProcessName;
                if (!targets.Contains(name.ToLowerInvariant())) continue;
                int pid = p.Id;
                long started = p.StartTime.ToFileTimeUtc();
                long ws = p.WorkingSet64, priv = p.PrivateMemorySize64;
                GameHistory state;
                if (!games.TryGetValue(pid, out state) || state.Started != started)
                    games[pid] = state = new GameHistory { Started = started };
                seen.Add(pid);
                total += ws;
                var hidden = entries.Find(e => e.Pid == pid && HideEngine.MatchesIdentity(e));
                if (hidden != null && !SafeWindowState(pid, hidden, engine)) hidden = null;
                bool ready = state.Observe(now, priv, ws, hidden);
                text.AppendFormat("{0} ({1}) · {2} · 运行 {3:F1} 小时\n工作集 {4:F1} GB，私有提交 {5:F1} GB，近 {6} 分钟 {7:+0;-0;0} MB\n",
                    name, pid, hidden == null ? "仅监控" : "已隐藏", (DateTime.Now - p.StartTime).TotalHours,
                    ws / 1073741824.0, priv / 1073741824.0, state.Minutes, state.Growth / 1048576);
                if (state.Minutes >= 15 && state.Growth >= 2L * 1073741824 && Warning == null && now >= state.NextWarning)
                {
                    Warning = name + " 私有提交近 " + state.Minutes + " 分钟增长超过 2 GB，请留意内存占用，必要时重启游戏。";
                    state.NextWarning = now + TimeSpan.FromMinutes(30);
                }
                if (!pressure || !ready || Trimmed || !current()) continue;
                state.NextTrim = now + TimeSpan.FromMinutes(15);
                Trimmed = MemoryCleaner.TrimGame(pid, started, () => current() && SafeWindowState(pid, hidden, engine));
                if (Trimmed) state.BeforeTrim = ws;
                Program.LogRun(name + " PID=" + pid + (Trimmed ? " 已定向整理工作集" : " 跳过整理：状态变化、忙碌或访问受限"));
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
            catch (NotSupportedException) { }
        }
        foreach (int pid in new List<int>(games.Keys)) if (!seen.Contains(pid)) games.Remove(pid);
        if (seen.Count > 0) Summary = string.Format("游戏 {0:F1} GB", total / 1073741824.0);
        Details = text.ToString();
        if (now < nextWarning) Warning = null;
        else if (Warning != null) nextWarning = now + TimeSpan.FromMinutes(30);
    }
}
}
