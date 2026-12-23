using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace LightPress
{
    internal static class UpdatePackage
    {
        internal const int Limit = 16 * 1024 * 1024;

        sealed class Manifest
        {
            public string version { get; set; }
            public string asset { get; set; }
            public string signature { get; set; }
        }

        internal static byte[] Verify(byte[] archive, string json, Release release, byte[] publicKey)
        {
            var manifest = new JavaScriptSerializer().Deserialize<Manifest>(json);
            if (manifest == null || manifest.version != release.Version.ToString() || manifest.asset != release.Archive ||
                String.IsNullOrEmpty(manifest.signature) || publicKey == null || archive.Length > Limit)
                throw new InvalidDataException("更新清单与所选版本不符。");
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.PersistKeyInCsp = false;
                rsa.ImportCspBlob(publicKey);
                if (!rsa.VerifyData(archive, "SHA256", Convert.FromBase64String(manifest.signature)))
                    throw new InvalidDataException("更新包签名无效。");
            }

            // The signed archive also contains documentation. Never extract paths supplied by the archive.
            using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
            {
                var entry = zip.GetEntry("LightPress.exe");
                if (entry == null || entry.Length <= 0 || entry.Length > Limit)
                    throw new InvalidDataException("更新包缺少有效的 LightPress.exe。");
                using (var input = new BinaryReader(entry.Open()))
                {
                    var bytes = input.ReadBytes((int)entry.Length);
                    if (bytes.Length != entry.Length) throw new InvalidDataException("更新包不完整。");
                    return bytes;
                }
            }
        }

        internal static void Install(byte[] binary, Release release)
        {
            if (release.Version <= Updater.Current) throw new InvalidOperationException("请重新检查更新。");
            Replace(binary, release.Version, typeof(Updater).Assembly.Location, path => {
                using (var process = Process.Start(new ProcessStartInfo(path) {
                    WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = false
                }))
                    if (process == null) throw new IOException("新版未能启动。");
            });
        }

        internal static void Replace(byte[] binary, Version expected, string target, Action<string> restart)
        {
            var pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var backup = target + ".previous";
            try
            {
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    output.Write(binary, 0, binary.Length);
                // Check the version *inside* the signed package, even if the release and manifest agree.
                var name = AssemblyName.GetAssemblyName(pending);
                if (name.Name != "LightPress" || name.Version.ToString() != expected + ".0")
                    throw new InvalidDataException("更新包中的程序版本与发布版本不符。");
                var installed = AssemblyName.GetAssemblyName(target);
                if (installed.Version != typeof(Updater).Assembly.GetName().Version)
                    throw new IOException("程序已被其他进程更新，请重新启动。");
                if (File.Exists(backup) && AssemblyName.GetAssemblyName(backup).Name != installed.Name)
                    throw new IOException("备份路径已被占用。");
                File.Replace(pending, target, backup);
                try { restart(target); }
                catch
                {
                    // The old image is mapped by Windows. Restore from a copy while it is still running.
                    File.Copy(backup, pending);
                    File.Replace(pending, target, null);
                    throw;
                }
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }
}
