using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading;

namespace LightPress
{
    // Only an explicit choice is persisted. Automatic discovery can follow an
    // upgraded installation, including a PATH change made after LightPress started.
    internal sealed class ImageMagick
    {
        internal readonly string Executable, Version;
        internal string DirectoryName { get { return Path.GetDirectoryName(Executable); } }

        ImageMagick(string exe, string version)
        {
            Executable = exe;
            Version = version;
        }

        static string Preference
        {
            get
            {
                if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return null;
                var dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "LightPress", "image-tool.txt");
            }
        }

        static string PreferredDirectory()
        {
            try
            {
                string file = Preference;
                return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal void Remember()
        {
            string file = Preference;
            if (file == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, DirectoryName);
        }

        static IEnumerable<string> Candidates()
        {
            yield return PreferredDirectory();
            yield return Environment.GetEnvironmentVariable("LIGHTPRESS_MAGICK_DIR");
            yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ImageMagick");
            yield return Environment.GetEnvironmentVariable("LIGHTPRESS_MAGICK_DIR", EnvironmentVariableTarget.User);
            yield return Environment.GetEnvironmentVariable("LIGHTPRESS_MAGICK_DIR", EnvironmentVariableTarget.Machine);
            foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                foreach (string entry in (Environment.GetEnvironmentVariable("PATH", target) ?? "").Split(';'))
                    yield return entry;
        }

        internal static ImageMagick Find()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Candidates())
            {
                if (!seen.Add(dir)) continue;
                var found = FromDirectory(dir);
                if (found != null) return found;
            }
            return null;
        }

        internal static ImageMagick FromDirectory(string directory)
        {
            if (String.IsNullOrWhiteSpace(directory)) return null;
            try
            {
                string dir = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
                if (dir.Length < 3 || dir[1] != ':' || dir[2] != '\\') return null;
                var type = new DriveInfo(dir.Substring(0, 3)).DriveType;
                if (type != DriveType.Fixed && type != DriveType.Removable) return null;
                string file = Path.GetFullPath(Path.Combine(dir, "magick.exe"));
                if (!File.Exists(file)) return null;
                var info = FileVersionInfo.GetVersionInfo(file);
                if (info.FileMajorPart != 7 || !string.Equals(info.ProductName, "ImageMagick", StringComparison.OrdinalIgnoreCase))
                    return null;
                return new ImageMagick(file, info.FileVersion);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        internal void Verify(CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(5000);
                string result = VideoEncoder.Execute(Executable, "-version", timeout.Token);
                if (!result.StartsWith("Version: ImageMagick 7.", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("该程序未返回有效的 ImageMagick 7 版本。");
            }
        }
    }
}
