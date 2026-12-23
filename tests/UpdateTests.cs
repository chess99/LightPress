using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace LightPress
{
    internal static partial class Tests
    {
        static void RejectUpdate(Action action, string test)
        {
            try { action(); }
            catch (InvalidDataException) { Expect(true, test); return; }
            throw new Exception("FAILED " + test);
        }

        static void TestUpdates()
        {
            var now = DateTime.UtcNow;
            var settings = new UpdatePreferences();
            Expect(!settings.Due(now), "no network check until enabled");
            settings.Automatic = true;
            Expect(settings.Due(now), "first automatic check");
            settings.CheckedUtcTicks = now.Ticks;
            Expect(!settings.Due(now.AddHours(23)) && settings.Due(now.AddDays(1)) && settings.Due(now.AddHours(-1)),
                "24h cooldown and clock rollback");

            const string sample = "{\"tag_name\":\"v1.10.0\",\"published_at\":\"2026-12-21T13:15:00Z\"," +
                "\"body\":\"- 改进大目录扫描时的响应速度。\\n- 修复部分视频缩略图方向错误的问题。\"," +
                "\"html_url\":\"https://example.com/\",\"assets\":[{\"name\":\"latest.json\"}," +
                "{\"name\":\"LightPress-v1.10.0-windows-x64.zip\"}]}";
            var current = new Version("1.9.1");
            var next = Release.Parse(sample, current);
            Expect(next.HasPackage && next.Version.ToString() == "1.10.0" &&
                next.Page == "https://github.com/chess99/LightPress/releases/tag/v1.10.0" &&
                next.Download == "https://github.com/chess99/LightPress/releases/download/v1.10.0/",
                "numeric version comparison and pinned GitHub endpoints");
            Expect(Release.Parse(sample, next.Version) == null && Release.Parse(sample, new Version("2.0.0")) == null &&
                Release.Parse(sample.Replace("v1.10.0", "v2.0.0-beta"), current) == null &&
                Release.Parse(sample.Insert(1, "\"draft\":true,"), current) == null &&
                Release.Parse(sample.Insert(1, "\"prerelease\":true,"), current) == null, "only newer stable releases");
            RejectUpdate(() => Release.Parse(sample.Replace("v1.10.0", "v1.10.0/extra"), current), "reject malformed tag");
            Expect(!Release.Parse(sample.Replace("latest.json", "notes.txt"), current).HasPackage,
                "unsigned releases use browser download");

            var win = new MainWindow();
            var dialog = win.CreateUpdateDialog();
            var page = InfoPage(dialog);
            Expect(win.Find<TextBlock>("CurrentVersion").Text == Updater.DisplayVersion &&
                ((CheckBox)page.FindName("AutoCheck")).IsChecked == false, "version and startup check defaults");
            RenderDetails(dialog, "updates", 478);
            win.SetRelease(next, false);
            Expect(win.Find<TextBlock>("UpdateBadge").Visibility == Visibility.Visible &&
                (((Button)page.FindName("Install")).Visibility == Visibility.Visible) == (Updater.PublicKey != null),
                "show badge, only offer install with embedded key");
            RenderDetails(dialog, "update-release", 478);
            win.ApplyTheme(true, false);
            RenderDetails(dialog, "update-dark", 478);
            win.ApplyTheme(false, false);
            ((Button)page.FindName("Skip")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            win.SetRelease(next, false);
            Expect(win.Find<TextBlock>("UpdateBadge").Visibility == Visibility.Collapsed, "automatic check respects skip");
            win.SetRelease(next, true);
            Expect(win.Find<TextBlock>("UpdateBadge").Visibility == Visibility.Visible, "manual check restores skipped release");
            TestPackage();
        }

        static void TestPackage()
        {
            var release = Release.Parse("{\"tag_name\":\"v" + Updater.Current + "\"}", new Version(0, 0));
            var binary = File.ReadAllBytes("dist/LightPress.exe");
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo("dist/LightPress.exe");
            Expect(File.ReadAllText("build/app.manifest").Contains("version=\"" + Updater.Current + ".0\"") &&
                info.FileVersion == Updater.Current + ".0" && info.ProductVersion == Updater.ProductVersion &&
                (info.ProductVersion == Updater.Current.ToString() || info.ProductVersion == Updater.Current + "-dev"),
                "manifest, file version, product version and UI agree");
            byte[] archive;
            using (var data = new MemoryStream())
            {
                using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                using (var file = zip.CreateEntry("LightPress.exe").Open())
                    file.Write(binary, 0, binary.Length);
                archive = data.ToArray();
            }
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.PersistKeyInCsp = false;
                byte[] key = rsa.ExportCspBlob(false);
                string manifest = new JavaScriptSerializer().Serialize(new {
                    version = release.Version.ToString(), asset = release.Archive,
                    signature = Convert.ToBase64String(rsa.SignData(archive, "SHA256"))
                });
                Expect(binary.SequenceEqual(UpdatePackage.Verify(archive, manifest, release, key)),
                    "signed ZIP round trip");
                RejectUpdate(() => UpdatePackage.Verify(archive, manifest.Replace(release.Archive, "other.zip"), release, key),
                    "reject substituted manifest asset");
                RejectUpdate(() => UpdatePackage.Verify(archive, manifest.Replace(release.Version.ToString(), "9.9.9-test"), release, key),
                    "reject substituted manifest version");
                RejectUpdate(() => UpdatePackage.Verify(archive, manifest, release, null), "no public key cannot install");
                archive[0] ^= 1;
                RejectUpdate(() => UpdatePackage.Verify(archive, manifest, release, key), "reject altered package before extraction");
            }

            var dir = Directory.CreateDirectory(Path.GetFullPath("build/update-" + Guid.NewGuid().ToString("N")));
            var target = Path.Combine(dir.FullName, "LightPress.exe");
            try
            {
                var original = File.ReadAllBytes("build/Tests.exe");
                File.WriteAllBytes(target, original);
                var wrongVersion = new Version(Updater.Current.Major == 0 ? 1 : 0, 0, 0);
                RejectUpdate(() => UpdatePackage.Replace(binary, wrongVersion, target, p => { }),
                    "reject signed binary with wrong internal version");
                bool attempted = false;
                try
                {
                    UpdatePackage.Replace(binary, Updater.Current, target, p => {
                        attempted = File.ReadAllBytes(p).SequenceEqual(binary);
                        throw new IOException("simulated launch failure");
                    });
                }
                catch (IOException) { }
                Expect(attempted && File.ReadAllBytes(target).SequenceEqual(original), "failed restart restores executable");
                File.WriteAllText(target + ".previous", "occupied");
                try
                {
                    UpdatePackage.Replace(binary, Updater.Current, target, p => { });
                    throw new Exception("occupied backup must block replacement");
                }
                catch (BadImageFormatException) { }
                Expect(File.ReadAllText(target + ".previous") == "occupied" && File.ReadAllBytes(target).SequenceEqual(original),
                    "unrelated pre-existing backup and current executable survive");
                File.Delete(target + ".previous");
                UpdatePackage.Replace(binary, Updater.Current, target, p => { });
                Expect(File.ReadAllBytes(target).SequenceEqual(binary) &&
                    File.ReadAllBytes(target + ".previous").SequenceEqual(original) && dir.GetFiles().Length == 2,
                    "replace only executable, retain backup, no temporary files");
            }
            finally { dir.Delete(true); }
        }
    }
}
