// 用 /main:GameMemoryTests 与 src\*.cs 编译。只监测测试进程，不执行真实整理。
using System;
using System.Diagnostics;
using System.IO;
using quickHide;

class GameMemoryTests
{
    static void Check(bool value, string scenario)
    {
        if (!value) throw new Exception(scenario);
        Console.WriteLine("PASS " + scenario);
    }

    static void Main()
    {
        const long gb = 1073741824;
        var history = new GameHistory();
        var entry = new HideEntry();
        for (int i = 0; i < 30; i += 6)
            if (history.Observe(TimeSpan.FromSeconds(i), gb, gb, entry)) throw new Exception("early trim");
        Check(history.Observe(TimeSpan.FromSeconds(30), gb, gb, entry), "hidden 30 seconds");
        Check(!history.Observe(TimeSpan.FromSeconds(36), gb, gb, null), "restored");
        Check(!history.Observe(TimeSpan.FromSeconds(42), gb, gb, new HideEntry()), "new hide session");
        history.BeforeTrim = gb;
        history.Observe(TimeSpan.FromSeconds(48), gb, gb, entry);
        Check(history.NextTrim >= TimeSpan.FromHours(1), "low benefit backoff");
        for (int i = 54; i <= 2400; i += 6)
            if (history.Observe(TimeSpan.FromSeconds(i), gb + i * 2000000L, gb, entry)) throw new Exception("cooldown");
        Check(history.Minutes == 30 && history.Growth == 3600000000L, "rolling trend");
        string path = Path.GetTempFileName();
        try
        {
            var cfg = Config.Load(path);
            Check(cfg.MemoryGames == "dnf,dnfc", "old config defaults");
            cfg.MemoryGames = Process.GetCurrentProcess().ProcessName + ".exe";
            Config.WriteCurrent(cfg, path);
            Check(Config.Load(path).MemoryGames == cfg.MemoryGames, "config round trip");
            var monitor = new GameMemoryMonitor();
            var engine = new HideEngine(cfg);
            monitor.Sample(cfg.MemoryGames, engine, true, () => false);
            Check(monitor.Summary != null && !monitor.Trimmed && monitor.Details.Contains("私有提交"), "read-only self sample");
            monitor.Sample("", engine, true, () => false);
            Check(monitor.Summary == null && !monitor.Trimmed, "empty target list");
            Check(MemoryCleaner.CommitPercent() >= 0, "system commit");
        }
        finally { File.Delete(path); }
    }
}
