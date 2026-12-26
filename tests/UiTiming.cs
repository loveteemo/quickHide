// 从项目根目录用 Framework csc /main:UiTiming /r:System.Web.Extensions.dll src\*.cs tests\UiTiming.cs 编译。
using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
using quickHide;

class UiTiming
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    static System.Collections.Generic.IEnumerable<Control> FindCards(Control c)
    {
        if (c is CardTable) yield return c;
        foreach (Control child in c.Controls)
            foreach (Control card in FindCards(child)) yield return card;
    }

    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        // 不启动真实托盘、全局热键、自动更新或自启维护。
        var cfg = new Config { Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "test.ini") };
        Autorun.ReadTaskXml = () => null;
        var owner = (TrayContext)FormatterServices.GetUninitializedObject(typeof(TrayContext));
        typeof(TrayContext).GetField("cfg", Fields).SetValue(owner, cfg);
        typeof(TrayContext).GetField("engine", Fields).SetValue(owner, new HideEngine(cfg));
        var timer = Stopwatch.StartNew();
        using (var home = new HomeForm(owner))
        {
            home.StartPosition = FormStartPosition.Manual;
            home.Location = new Point(-10000, -10000);
            home.ShowInTaskbar = false;
            home.Show();
            home.Update();
            Console.WriteLine("show_ms={0}", timer.ElapsedMilliseconds);
            Application.DoEvents();
            Application.RaiseIdle(EventArgs.Empty);
            Application.DoEvents();
            var settings = (Button)typeof(HomeForm).GetField("btnSettings", Fields).GetValue(home);
            var processes = (Button)typeof(HomeForm).GetField("btnProcesses", Fields).GetValue(home);
            Console.WriteLine("settled_ms={0}", timer.ElapsedMilliseconds);
            int layouts = 0, sizes = 0;
            foreach (Control card in FindCards(home))
            {
                card.Layout += (s,e) => layouts++;
                card.SizeChanged += (s,e) => sizes++;
            }
            for (int i = 0; i < 11; i++)
            {
                timer.Restart();
                layouts = sizes = 0;
                settings.PerformClick();
                long click = timer.ElapsedMilliseconds;
                Application.DoEvents();
                timer.Stop();
                if (!((Control)typeof(HomeForm).GetField("settingsPanel", Fields).GetValue(home)).Visible) throw new Exception("settings hidden");
                Console.WriteLine("settings_ms={0:F2} click={1} layouts={2} sizes={3}", timer.Elapsed.TotalMilliseconds, click, layouts, sizes);
                if (i == 0)
                {
                    home.Hide();
                    timer.Restart();
                    home.Show();
                    Application.DoEvents();
                    Console.WriteLine("reopen_settings_ms={0:F2}", timer.Elapsed.TotalMilliseconds);
                    home.ClientSize = new Size(790, 530);
                    Application.DoEvents();
                    int count = 0;
                    foreach (Control card in FindCards(home))
                    {
                        if (!card.Visible || card.Height <= card.Padding.Vertical || card.Width < 500)
                            throw new Exception("invalid card layout: " + card.Bounds);
                        count++;
                    }
                    if (count != 6) throw new Exception("missing cards");
                    home.ClientSize = new Size(860, 580);
                    Application.DoEvents();
                }
                processes.PerformClick();
                Application.DoEvents();
                if (!((Control)typeof(HomeForm).GetField("processPanel", Fields).GetValue(home)).Visible) throw new Exception("processes hidden");
            }
            home.Hide();
            timer.Restart();
            home.Show();
            Application.DoEvents();
            Console.WriteLine("reopen_processes_ms={0:F2}", timer.Elapsed.TotalMilliseconds);
        }
    }
}
