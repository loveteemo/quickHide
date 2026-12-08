// Read-only WASAPI check: compiles actual AudioMuter.cs; never changes volume or process state.
using System;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using quickHide;

static class AudioInteropCheck
{
    static int sessions;
    static int Main()
    {
        try
        {
            var method = typeof(AudioMuter).GetMethod("ForEachSession", BindingFlags.NonPublic | BindingFlags.Static);
            Type callbackType = method.GetParameters()[0].ParameterType;
            Type[] args = callbackType.GetGenericArguments();
            var control = Expression.Parameter(args[0], "control");
            var volume = Expression.Parameter(args[1], "volume");
            var visit = typeof(AudioInteropCheck).GetMethod("Visit", BindingFlags.NonPublic | BindingFlags.Static);
            var callback = Expression.Lambda(callbackType, Expression.Call(visit,
                Expression.Convert(control, typeof(object)), Expression.Convert(volume, typeof(object))), control, volume).Compile();
            bool complete = (bool)method.Invoke(null, new object[] { callback });
            if (!complete) throw new Exception("Actual WASAPI enumeration failed");
            Console.WriteLine("PASS actual WASAPI enumeration; readable sessions=" + sessions);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static bool Visit(object control, object volume)
    {
        if (volume == null) throw new Exception("ISimpleAudioVolume QueryInterface failed");
        Type controlType = typeof(AudioMuter).GetNestedType("IAudioSessionControl2", BindingFlags.NonPublic);
        Type volumeType = typeof(AudioMuter).GetNestedType("ISimpleAudioVolume", BindingFlags.NonPublic);
        object[] pid = { 0u }, level = { 0f };
        int pidResult = (int)controlType.GetMethod("GetProcessId").Invoke(control, pid);
        int volumeResult = (int)volumeType.GetMethod("GetMasterVolume").Invoke(volume, level);
        if (pidResult < 0 || volumeResult < 0) throw new Exception("Read-only session query failed");
        sessions++;
        return true;
    }
}

namespace quickHide
{
    static class Program
    {
        internal static string DataDir = Path.GetTempPath();
        public static void LogText(string message) { Console.WriteLine(message); }
        public static void WriteRecoveryFile(string path, string text, System.Text.Encoding encoding)
        {
            throw new InvalidOperationException("Recovery writes are forbidden in the read-only audio check");
        }
    }
}
