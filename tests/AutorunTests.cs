// Compile with Autorun.cs only. Process and Registry below are in-memory mocks;
// no scheduled task, registry value, application instance or network is touched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Xml;
using quickHide;

static class AutorunTests
{
    const string CurrentExe = @"C:\应用程序\Quick Hide\quickHide-0.1.51.exe";
    const string OldExe = @"C:\应用程序\Quick Hide\quickHide-0.1.50.exe";
    static int passed, failed;

    static int Main()
    {
        Check("existing task follows the new executable", delegate
        {
            Reset(TaskXml(OldExe, true), false);
            Assert(Autorun.Refresh(CurrentExe), "refresh failed");
            Assert(quickHide.Process.Mutations.Count == 1 && Value(quickHide.Process.Mutations[0], "/XML") != null, "must update the existing task XML");
            Assert(Target()[0] == CurrentExe && Target().Length == 1, "space/unicode path was split or changed");
        });
        Check("existing task arguments survive migration", delegate
        {
            string arguments = "--config=\"C:\\My Data\\custom.ini\" --status";
            Reset(TaskXml(OldExe, true, arguments), false);
            Assert(Autorun.Refresh(CurrentExe), "refresh failed");
            string[] target = Target();
            Assert(target.Length == 3 && target[0] == CurrentExe && target[1] == @"--config=C:\My Data\custom.ini" && target[2] == "--status", "arguments were lost or misquoted");
        });
        Check("current target is not rewritten", delegate
        {
            Reset(TaskXml(CurrentExe.ToUpperInvariant(), true), true);
            Assert(Autorun.Refresh(CurrentExe), "refresh failed");
            Assert(quickHide.Process.Mutations.Count == 0, "current target was rewritten");
            Assert(!Registry.HasLegacy, "duplicate legacy entry remains");
        });
        Check("closed autorun remains closed", delegate
        {
            Reset(null, false);
            Assert(Autorun.Refresh(CurrentExe) && !Autorun.IsEnabled(), "disabled state changed");
            Assert(quickHide.Process.Mutations.Count == 0, "created unwanted task");
        });
        Check("disabled scheduled task remains disabled", delegate
        {
            Reset(TaskXml(OldExe, false), false);
            Assert(!Autorun.IsEnabled() && Autorun.Refresh(CurrentExe), "disabled task mishandled");
            Assert(quickHide.Process.Mutations.Count == 0, "disabled task was modified");
        });
        Check("disabled task removes a leftover legacy startup entry", delegate
        {
            Reset(TaskXml(OldExe, false), true);
            Assert(Autorun.Refresh(CurrentExe) && !Autorun.IsEnabled() && !Registry.HasLegacy, "disabled startup retained the old Run entry");
            Assert(quickHide.Process.Mutations.Count == 0, "disabled task was modified");
        });
        Check("task working directory and settings survive path refresh", delegate
        {
            string xml = TaskXml(OldExe, true).Replace("</Exec>", "<WorkingDirectory>C:\\Custom Data</WorkingDirectory></Exec>")
                .Replace("</Settings>", "<Hidden>true</Hidden></Settings>");
            Reset(xml, false);
            Assert(Autorun.Refresh(CurrentExe), "refresh failed");
            var expected = new XmlDocument();
            expected.LoadXml(xml.Replace(OldExe, CurrentExe));
            var actual = new XmlDocument();
            actual.LoadXml(quickHide.Process.TaskXml);
            Assert(actual.DocumentElement.OuterXml == expected.DocumentElement.OuterXml, "unrelated task settings changed");
            Assert(!File.Exists(quickHide.Process.LastXmlPath), "temporary task XML was not cleaned up");
        });
        Check("legacy Run entry migrates after successful create", delegate
        {
            Reset(null, true);
            Assert(Autorun.IsEnabled() && Autorun.Refresh(CurrentExe), "legacy migration failed");
            Assert(!Registry.HasLegacy && Target()[0] == CurrentExe && Target().Length == 1, "legacy migration is incomplete");
            string[] args = quickHide.Process.Mutations[0];
            Assert(Array.IndexOf(args, "/Create") >= 0 && Value(args, "/RL") == "HIGHEST" && Value(args, "/SC") == "ONLOGON", "task permissions/trigger changed");
        });
        Check("legacy custom config arguments survive migration", delegate
        {
            Reset(null, true);
            Registry.LegacyCommand += " --config=\"C:\\My Data\\custom.ini\"";
            Assert(Autorun.Refresh(CurrentExe), "legacy migration failed");
            string[] target = Target();
            Assert(target.Length == 2 && target[0] == CurrentExe && target[1] == @"--config=C:\My Data\custom.ini", "legacy arguments were lost");
        });
        Check("query failure never overwrites a disabled task", delegate
        {
            Reset(TaskXml(OldExe, false), true);
            quickHide.Process.FailQuery = true;
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy && quickHide.Process.Mutations.Count == 0, "query failure overwrote startup");
        });
        Check("query failure without a legacy entry is reported", delegate
        {
            Reset(TaskXml(OldExe, true), false);
            quickHide.Process.FailQuery = true;
            Assert(!Autorun.Refresh(CurrentExe) && quickHide.Process.Mutations.Count == 0, "query failure was treated as absent");
        });
        Check("disable query failure retains existing startup", delegate
        {
            Reset(TaskXml(CurrentExe, true), true);
            quickHide.Process.FailQuery = true;
            Assert(!Autorun.SetEnabled(false, CurrentExe) && Registry.HasLegacy && quickHide.Process.Mutations.Count == 0, "query failure was treated as successful disable");
        });
        Check("explicit enable keeps existing task arguments", delegate
        {
            Reset(TaskXml(OldExe, false, "--config=custom.ini"), true);
            Assert(Autorun.SetEnabled(true, CurrentExe), "enable failed");
            var mutation = quickHide.Process.Mutations[0];
            Assert(Value(mutation, "/XML") != null && Autorun.IsEnabled(), "existing task was not enabled through its XML");
            Assert(Target().Length == 2 && Target()[1] == "--config=custom.ini", "existing arguments lost");
        });
        Check("failed create retains legacy Run entry", delegate
        {
            Reset(null, true);
            quickHide.Process.FailMutation = true;
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy, "failed migration lost the old startup entry");
        });
        Check("failed path change retains legacy entry and reports failure", delegate
        {
            Reset(TaskXml(OldExe, true), true);
            quickHide.Process.FailMutation = true;
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy, "failed change was treated as success");
        });
        Check("explicit enable quotes the executable path", delegate
        {
            Reset(null, false);
            Assert(Autorun.SetEnabled(true, CurrentExe), "enable failed");
            Assert(Target().Length == 1 && Target()[0] == CurrentExe, "created task command was split");
        });
        Check("explicit disable removes task and legacy entry", delegate
        {
            Reset(TaskXml(CurrentExe, true), true);
            Assert(Autorun.SetEnabled(false, CurrentExe) && !Autorun.IsEnabled() && !Registry.HasLegacy, "disable failed");
        });
        Check("failed delete does not report successful disable", delegate
        {
            Reset(TaskXml(CurrentExe, true), false);
            quickHide.Process.FailMutation = true;
            Assert(!Autorun.SetEnabled(false, CurrentExe) && Autorun.IsEnabled(), "delete failure was hidden");
        });
        Check("malformed task XML fails without modifying startup", delegate
        {
            Reset("not task XML", true);
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy && quickHide.Process.Mutations.Count == 0, "malformed task was overwritten");
        });
        Check("omitted Enabled setting uses the task default", delegate
        {
            Reset(TaskXml(OldExe, true).Replace("<Enabled>true</Enabled>", ""), false);
            Assert(Autorun.IsEnabled() && Autorun.Refresh(CurrentExe) && Target()[0] == CurrentExe, "enabled default was ignored");
        });
        Check("unrecognized task action is left untouched", delegate
        {
            Reset(TaskXml(OldExe, true).Replace("<Command>" + SecurityElement.Escape(OldExe) + "</Command>", ""), true);
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy && quickHide.Process.Mutations.Count == 0, "unknown action was overwritten");
        });
        Check("timed out create retains the original entry", delegate
        {
            Reset(null, true);
            quickHide.Process.TimeoutMutation = true;
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy && quickHide.Process.Killed, "timeout was hidden or old entry lost");
        });
        Check("legacy cleanup failure is reported", delegate
        {
            Reset(TaskXml(CurrentExe, true), true);
            Registry.FailDelete = true;
            Assert(!Autorun.Refresh(CurrentExe) && Registry.HasLegacy, "cleanup failure was hidden");
        });
        Console.WriteLine("Autorun regression: " + passed + " passed, " + failed + " failed.");
        return failed == 0 ? 0 : 1;
    }

    internal static string TaskXml(string path, bool enabled, string arguments = "")
    {
        return "<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Settings><Enabled>" +
            (enabled ? "true" : "false") + "</Enabled></Settings><Actions><Exec><Command>" + SecurityElement.Escape(path) +
            "</Command><Arguments>" + SecurityElement.Escape(arguments) + "</Arguments></Exec></Actions></Task>";
    }

    static void Reset(string taskXml, bool legacy)
    {
        quickHide.Process.TaskXml = taskXml;
        quickHide.Process.LastTarget = quickHide.Process.LastXmlPath = null;
        quickHide.Process.FailMutation = quickHide.Process.TimeoutMutation = quickHide.Process.Killed = quickHide.Process.FailQuery = false;
        quickHide.Process.Mutations.Clear();
        Autorun.ReadTaskXml = delegate
        {
            if (quickHide.Process.FailQuery) throw new UnauthorizedAccessException("mock task query denied");
            return quickHide.Process.TaskXml;
        };
        Registry.HasLegacy = legacy;
        Registry.LegacyCommand = "\"" + OldExe + "\"";
        Registry.FailDelete = false;
    }

    static string[] Target()
    {
        return Parse(quickHide.Process.LastTarget);
    }

    internal static string Value(string[] args, string flag)
    {
        int index = Array.IndexOf(args, flag);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    // Use the actual Windows argv parser to check both layers of /TR quoting.
    internal static string[] Parse(string command)
    {
        int count;
        IntPtr pointer = CommandLineToArgvW(command, out count);
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("CommandLineToArgvW failed");
        try
        {
            var args = new string[count];
            for (int i = 0; i < count; i++) args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size));
            return args;
        }
        finally { LocalFree(pointer); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr pointer);

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Check(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
    }
}

namespace quickHide
{
    static class Program
    {
        public static void LogUiError(Exception ex) { }
        public static void LogText(string message) { }
    }

    static class Registry
    {
        internal static bool HasLegacy, FailDelete;
        internal static string LegacyCommand;
        internal static readonly RegistryKey CurrentUser = new RegistryKey();
    }

    sealed class RegistryKey : IDisposable
    {
        public RegistryKey OpenSubKey(string name) { return new RegistryKey(); }
        public RegistryKey OpenSubKey(string name, bool writable) { return new RegistryKey(); }
        public object GetValue(string name) { return Registry.HasLegacy ? Registry.LegacyCommand : null; }
        public void DeleteValue(string name, bool throwOnMissing)
        {
            if (Registry.FailDelete) throw new UnauthorizedAccessException("mock registry denied");
            Registry.HasLegacy = false;
        }
        public void Dispose() { }
    }

    sealed class Process : IDisposable
    {
        internal static string TaskXml, LastTarget, LastXmlPath;
        internal static bool FailMutation, TimeoutMutation, Killed, FailQuery;
        internal static readonly List<string[]> Mutations = new List<string[]>();
        public StringReader StandardOutput { get; private set; }
        public StringReader StandardError { get; private set; }
        public int ExitCode { get; private set; }
        bool timeout;

        public static Process Start(ProcessStartInfo info)
        {
            string[] args = AutorunTests.Parse("schtasks.exe " + info.Arguments);
            bool query = args[1] == "/Query";
            var process = new Process
            {
                StandardOutput = new StringReader(query && TaskXml != null ? TaskXml : ""),
                StandardError = new StringReader(""),
                ExitCode = query ? (TaskXml == null ? 1 : 0) : (FailMutation ? 1 : 0),
                timeout = !query && TimeoutMutation,
            };
            if (!query)
            {
                Mutations.Add(args);
                if (!FailMutation && !TimeoutMutation)
                {
                    if (args[1] == "/Delete") TaskXml = null;
                    else
                    {
                        string xmlPath = AutorunTests.Value(args, "/XML");
                        if (xmlPath != null)
                        {
                            LastXmlPath = xmlPath;
                            TaskXml = File.ReadAllText(xmlPath);
                            var task = new XmlDocument();
                            task.LoadXml(TaskXml);
                            var ns = new XmlNamespaceManager(task.NameTable);
                            ns.AddNamespace("t", task.DocumentElement.NamespaceURI);
                            string path = task.SelectSingleNode("/t:Task/t:Actions/t:Exec/t:Command", ns).InnerText;
                            var arguments = task.SelectSingleNode("/t:Task/t:Actions/t:Exec/t:Arguments", ns);
                            LastTarget = "\"" + path + "\"" + (arguments == null ? "" : " " + arguments.InnerText);
                        }
                        else
                        {
                            LastTarget = AutorunTests.Value(args, "/TR");
                            string[] parsed = AutorunTests.Parse(LastTarget);
                            TaskXml = AutorunTests.TaskXml(parsed[0], true);
                        }
                    }
                }
            }
            return process;
        }

        public bool WaitForExit(int milliseconds) { return !timeout; }
        public void Kill() { Killed = true; }
        public void Dispose() { StandardOutput.Dispose(); StandardError.Dispose(); }
    }
}
