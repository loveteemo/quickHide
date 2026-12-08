using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace quickHide
{
    // 自启目标必须跟随当前 EXE；更新会保留旧的带版本号文件。
    internal static class Autorun
    {
        const string TaskName = "QuickHide";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal static Func<string> ReadTaskXml = delegate { return ReadTaskXmlFromScheduler(TaskName); };

        internal static bool IsEnabled()
        {
            try
            {
                XmlDocument task = ReadTask();
                return task != null ? TaskEnabled(task) : HasLegacyRunKey();
            }
            catch (Exception ex) { Program.LogUiError(ex); return false; }
        }

        internal static bool Refresh(string executablePath)
        {
            try
            {
                XmlDocument task = ReadTask();
                if (task == null)
                    return !HasLegacyRunKey() || SetEnabled(true, executablePath);
                // 尊重在任务计划程序中禁用自启的选择。
                if (!TaskEnabled(task)) return RemoveLegacyRunKey();
                XmlNode command = TaskNode(task, "Actions/t:Exec/t:Command");
                if (command == null) return false;
                if (!string.Equals(command.InnerText.Trim('"'), executablePath, StringComparison.OrdinalIgnoreCase) &&
                    !WriteTask(task, executablePath, false, TaskName)) return false;
                return RemoveLegacyRunKey();
            }
            catch (Exception ex) { Program.LogUiError(ex); return false; }
        }

        internal static bool SetEnabled(bool on, string executablePath)
        {
            try
            {
                XmlDocument task = ReadTask();
                string output;
                if (on)
                {
                    if (task != null)
                    {
                        if (!WriteTask(task, executablePath, true, TaskName)) return false;
                    }
                    else
                    {
                        string arguments = LegacyArguments();
                        string target = "\"" + executablePath + "\"";
                        if (arguments.Length > 0) target += " " + arguments;
                        // /TR 的值本身也要保留引号，避免带空格的 EXE 路径被拆开。
                        string command = "/Create /TN \"" + TaskName + "\" /SC ONLOGON /RL HIGHEST /TR " + QuoteArgument(target);
                        if (!RunSchtasks(command, out output))
                        {
                            Program.LogText("开启开机自启失败：" + output);
                            return false;
                        }
                    }
                }
                else if (task != null && !RunSchtasks("/Delete /F /TN \"" + TaskName + "\"", out output))
                {
                    Program.LogText("关闭开机自启失败：" + output);
                    return false;
                }
                // 写入成功后才清理旧 Run 值，失败时保留原有启动入口。
                return RemoveLegacyRunKey();
            }
            catch (Exception ex) { Program.LogUiError(ex); return false; }
        }

        static XmlDocument ReadTask()
        {
            string xml = ReadTaskXml();
            if (xml == null) return null;
            var task = new XmlDocument { XmlResolver = null };
            task.LoadXml(xml);
            return task;
        }

        static bool WriteTask(XmlDocument task, string executablePath, bool enable, string taskName)
        {
            XmlNode command = TaskNode(task, "Actions/t:Exec/t:Command");
            if (command == null) return false;
            command.InnerText = executablePath;
            if (enable)
            {
                XmlNode enabled = TaskNode(task, "Settings/t:Enabled");
                if (enabled == null)
                {
                    XmlNode settings = TaskNode(task, "Settings");
                    if (settings == null) return false;
                    enabled = task.CreateElement("Enabled", task.DocumentElement.NamespaceURI);
                    settings.AppendChild(enabled);
                }
                enabled.InnerText = "true";
            }
            // /Change /TR 会清空 WorkingDirectory；从现有 XML 更新才能保留完整任务定义。
            string path = Path.Combine(Path.GetTempPath(), "quickHide-autorun-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                task.Save(path);
                string output;
                if (RunSchtasks("/Create /F /TN " + QuoteArgument(taskName) + " /XML " + QuoteArgument(path), out output)) return true;
                Program.LogText("更新开机自启任务失败：" + output);
                return false;
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        static string ReadTaskXmlFromScheduler(string taskName)
        {
            object service = null, folder = null, task = null;
            try
            {
                Type serviceType = Type.GetTypeFromProgID("Schedule.Service", true);
                service = Activator.CreateInstance(serviceType);
                serviceType.InvokeMember("Connect", BindingFlags.InvokeMethod, null, service,
                    new object[] { Type.Missing, Type.Missing, Type.Missing, Type.Missing });
                folder = serviceType.InvokeMember("GetFolder", BindingFlags.InvokeMethod, null, service, new object[] { @"\" });
                try
                {
                    task = folder.GetType().InvokeMember("GetTask", BindingFlags.InvokeMethod, null, folder, new object[] { taskName });
                }
                catch (Exception ex)
                {
                    // CLR 也可能将 COM 的文件不存在映射成 FileNotFoundException。
                    // 只有确实不存在才按旧 Run 入口迁移；拒绝访问等查询失败必须向上传递。
                    Exception error = ex is TargetInvocationException ? ex.InnerException : ex;
                    if (error != null && error.HResult == unchecked((int)0x80070002)) return null;
                    throw;
                }
                return (string)task.GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, task, null);
            }
            finally
            {
                if (task != null) Marshal.FinalReleaseComObject(task);
                if (folder != null) Marshal.FinalReleaseComObject(folder);
                if (service != null) Marshal.FinalReleaseComObject(service);
            }
        }

        static string LegacyArguments()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string command = key == null ? "" : Convert.ToString(key.GetValue(TaskName)).Trim();
                if (command.Length == 0) return "";
                int end = command[0] == '"' ? command.IndexOf('"', 1) : command.IndexOfAny(new[] { ' ', '\t' });
                if (command[0] == '"' && end < 0) throw new FormatException("旧版自启命令的引号不完整");
                return end < 0 ? "" : command.Substring(end + 1).TrimStart();
            }
        }

        static XmlNode TaskNode(XmlDocument task, string path)
        {
            var ns = new XmlNamespaceManager(task.NameTable);
            ns.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            return task.SelectSingleNode("/t:Task/t:" + path, ns);
        }

        static bool TaskEnabled(XmlDocument task)
        {
            XmlNode enabled = TaskNode(task, "Settings/t:Enabled");
            return enabled == null || XmlConvert.ToBoolean(enabled.InnerText.Trim());
        }

        static bool HasLegacyRunKey()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(TaskName) != null;
        }

        static bool RemoveLegacyRunKey()
        {
            try
            {
                if (!HasLegacyRunKey()) return true;
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (key != null) key.DeleteValue(TaskName, false);
                return true;
            }
            catch (Exception ex) { Program.LogUiError(ex); return false; }
        }

        static string QuoteArgument(string value)
        {
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                quoted.Append(c);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }

        static bool RunSchtasks(string args, out string output)
        {
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var process = Process.Start(psi))
                {
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(10000))
                    {
                        process.Kill();
                        output = "任务计划程序响应超时";
                        return false;
                    }
                    output = stdout.Result + stderr.Result;
                    return process.ExitCode == 0;
                }
            }
            catch (Exception ex) { output = ex.Message; return false; }
        }
    }
}
