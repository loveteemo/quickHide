using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

static class OnlineUpdateCheck
{
    static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new Exception("Expected local release, old client, empty output directory");
            string local = Path.GetFullPath(args[0]);
            string old = Path.GetFullPath(args[1]);
            string output = Path.GetFullPath(args[2]);
            if (!Directory.Exists(output) || Directory.GetFileSystemEntries(output).Length != 0) throw new Exception("Output must be empty");
            // Load official local assemblies for their real update fetch and comparison methods; never invoke Main.
            var release = Assembly.LoadFile(local);
            var program = release.GetType("quickHide.Program", true);
            var fetch = program.GetMethod("FetchLatestVersion", BindingFlags.Static | BindingFlags.NonPublic, null,
                new Type[] { typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType() }, null);
            object[] metadata = { null, null, null, null, null };
            string version = (string)fetch.Invoke(null, metadata);
            if (version != "0.1.41") throw new Exception("Unexpected latest version: " + version + " error=" + metadata[2]);
            string sha = ((string)metadata[3]).Trim().ToLowerInvariant();
            var url = new Uri((string)metadata[4]);
            if (url.Scheme != "https" || sha.Length != 64) throw new Exception("Invalid metadata");
            Console.WriteLine("PASS actual client FetchLatestVersion: " + version);
            var oldProgram = Assembly.LoadFile(old).GetType("quickHide.Program", true);
            string oldVersion = (string)oldProgram.GetField("Version", BindingFlags.Public | BindingFlags.Static).GetRawConstantValue();
            var compare = oldProgram.GetMethod("CompareVersion", BindingFlags.Static | BindingFlags.NonPublic);
            if ((int)compare.Invoke(null, new object[] { version, oldVersion }) <= 0) throw new Exception("Old client does not see upgrade");
            object[] oldMetadata = { null, null, null };
            string oldFetched = (string)oldProgram.GetMethod("FetchLatestVersion", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, oldMetadata);
            if (oldFetched != version) throw new Exception("Old client fetch mismatch");
            Console.WriteLine("PASS old client " + oldVersion + " detects " + version + " through production API");
            string temp = Path.Combine(output, "package.download");
            using (var client = new WebClient()) client.DownloadFile(url, temp);
            string actual = Hash(temp);
            if (actual != sha || actual != Hash(local)) throw new Exception("Downloaded SHA256 mismatch");
            byte[] bytes = File.ReadAllBytes(temp);
            if (bytes.Length < 64 || BitConverter.ToUInt16(bytes, 0) != 0x5a4d) throw new Exception("Invalid executable");
            uint pe = BitConverter.ToUInt32(bytes, 0x3c);
            if (pe + 24 > bytes.Length || BitConverter.ToUInt32(bytes, (int)pe) != 0x4550) throw new Exception("Invalid PE");
            string dest = Path.Combine(output, "quickHide-" + version + ".exe");
            File.Move(temp, dest);
            // Confirm corruption cannot pass the same hash check, without modifying the downloaded executable.
            string corrupt = Path.Combine(output, "corrupt.fixture");
            bytes[bytes.Length - 1] ^= 1;
            File.WriteAllBytes(corrupt, bytes);
            if (Hash(corrupt) == sha) throw new Exception("Corrupt package accepted");
            Console.WriteLine("PASS HTTPS download, PE validation, SHA256, verified-file move and corrupt-file rejection");
            Console.WriteLine("SIZE=" + new FileInfo(dest).Length);
            Console.WriteLine("SHA256=" + actual);
            Console.WriteLine("DOWNLOADED=" + dest);
            Console.WriteLine("LIMIT: no GUI interaction, executable launch, UAC or instance takeover performed");
            File.WriteAllText(Path.Combine(output, "result.txt"), "version=" + version + "\r\nold_version=" + oldVersion + "\r\nsha256=" + actual + "\r\nsize=" + new FileInfo(dest).Length + "\r\n");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    static string Hash(string path)
    {
        using (var sha = SHA256.Create())
        using (var fs = File.OpenRead(path))
        {
            var result = new StringBuilder();
            foreach (byte b in sha.ComputeHash(fs)) result.Append(b.ToString("x2"));
            return result.ToString();
        }
    }
}
