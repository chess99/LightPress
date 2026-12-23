using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LightPress
{
    internal sealed class UpdatePreferences
    {
        public bool Automatic { get; set; }
        public long CheckedUtcTicks { get; set; }
        public string Skipped { get; set; }

        internal bool Due(DateTime now)
        {
            return Automatic && (CheckedUtcTicks <= 0 || now.Ticks < CheckedUtcTicks ||
                now.Ticks - CheckedUtcTicks >= TimeSpan.TicksPerDay);
        }

        static string SettingsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LightPress", "updates.json"); }
        }

        internal static UpdatePreferences Load()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") != "1" && File.Exists(SettingsFile))
                    return new JavaScriptSerializer().Deserialize<UpdatePreferences>(
                        File.ReadAllText(SettingsFile)) ?? new UpdatePreferences();
            }
            catch (Exception) { } // A damaged preference file must not prevent startup.
            return new UpdatePreferences();
        }

        internal void Save()
        {
            if (Environment.GetEnvironmentVariable("LIGHTPRESS_NO_CACHE") == "1") return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile));
                File.WriteAllText(SettingsFile, new JavaScriptSerializer().Serialize(this));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class Release
    {
        public string tag_name { get; set; }
        public string body { get; set; }
        public string published_at { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public Asset[] assets { get; set; }
        public sealed class Asset { public string name { get; set; } }

        internal Version Version { get; private set; }
        internal string Archive { get { return "LightPress-v" + Version + "-windows-x64.zip"; } }
        internal string Page { get { return Updater.Releases + "/tag/" + tag_name; } }
        internal string Download { get { return Updater.Releases + "/download/" + tag_name + "/"; } }
        internal bool HasPackage
        {
            get { return assets != null && assets.Any(a => a != null && a.name == Archive) &&
                assets.Any(a => a != null && a.name == "latest.json"); }
        }

        internal static Release Parse(string json, Version current)
        {
            var release = new JavaScriptSerializer().Deserialize<Release>(json);
            if (release == null || String.IsNullOrWhiteSpace(release.tag_name))
                throw new InvalidDataException("无法识别 GitHub 上的版本信息。");
            var tag = release.tag_name;
            if (release.draft || release.prerelease || tag.Contains("-")) return null;
            var raw = tag[0] == 'v' || tag[0] == 'V' ? tag.Substring(1) : tag;
            Version version;
            if (!Version.TryParse(raw, out version) || version.Build < 0 || version.Revision >= 0 ||
                version.ToString() != raw || version.Major > 65534 || version.Minor > 65534 || version.Build > 65534)
                throw new InvalidDataException("无法识别 GitHub 上的版本号。");
            if (version <= current) return null;
            release.Version = version;
            var notes = (release.body ?? "").Trim();
            release.body = notes.Length > 2000 ? notes.Substring(0, 2000) + "…" : notes;
            return release;
        }
    }

    internal static class Updater
    {
        const string Repository = "chess99/LightPress";
        const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
        internal const string Releases = "https://github.com/" + Repository + "/releases";
        internal static readonly Version Current = new Version(typeof(Updater).Assembly.GetName().Version.ToString(3));
        internal static readonly string ProductVersion = typeof(Updater).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion;
        internal static string DisplayVersion { get { return ProductVersion == "0.0.0-dev" ? "开发版" : "v" + ProductVersion; } }
        internal static readonly byte[] PublicKey = LoadKey();

        static byte[] LoadKey()
        {
            using (var input = typeof(Updater).Assembly.GetManifestResourceStream("update.pub"))
            {
                if (input == null) return null;
                using (var reader = new BinaryReader(input)) return reader.ReadBytes((int)input.Length);
            }
        }

        internal static async Task<Release> Check()
        {
            var json = await Get(Latest, 1024 * 1024, 10, CancellationToken.None).ConfigureAwait(false);
            return json == null ? null : Release.Parse(Encoding.UTF8.GetString(json), Current);
        }

        internal static async Task<byte[]> Download(Release release, CancellationToken cancel)
        {
            if (PublicKey == null || !release.HasPackage || release.Version <= Current)
                throw new InvalidOperationException();
            var manifest = await Get(release.Download + "latest.json", 16384, 12, cancel).ConfigureAwait(false);
            var zip = await Get(release.Download + release.Archive, UpdatePackage.Limit, 90, cancel).ConfigureAwait(false);
            return UpdatePackage.Verify(zip, Encoding.UTF8.GetString(manifest), release, PublicKey);
        }

        // Only the tag and fixed asset names are used. GitHub redirects downloads to its asset CDN.
        static async Task<byte[]> Get(string url, int limit, int seconds, CancellationToken cancel)
        {
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }))
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("LightPress/" + Current);
                client.Timeout = TimeSpan.FromSeconds(seconds);
                client.MaxResponseContentBufferSize = limit;
                var uri = new Uri(url);
                for (int i = 0; i < 4; i++)
                {
                    using (var response = await client.GetAsync(uri, cancel).ConfigureAwait(false))
                    {
                        // GitHub returns 404 before the first stable release. A missing asset is still an error.
                        if (url == Latest && response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && response.Headers.Location != null)
                        {
                            uri = new Uri(uri, response.Headers.Location);
                            if (uri.Scheme != "https" || !uri.IsDefaultPort || (uri.Host != "github.com" &&
                                !uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))) break;
                            continue;
                        }
                        response.EnsureSuccessStatusCode();
                        return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }
                throw new InvalidDataException("GitHub 返回了无效的下载地址。");
            }
        }
    }
}
