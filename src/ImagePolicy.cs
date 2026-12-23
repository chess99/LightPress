using System;
using System.IO;
using System.Text;
using System.Threading;

namespace LightPress
{
    // A private staging directory keeps user file names out of ImageMagick's
    // format, scene, glob and template syntax. Only explicit still coders are accepted.
    internal sealed class ImagePolicy
    {
        internal readonly bool Metadata, Alpha, Dates, Progressive;
        internal readonly string Space;
        internal static readonly string Tool = Locate();

        static string Locate()
        {
            var dir = Environment.GetEnvironmentVariable("LIGHTPRESS_MAGICK_DIR");
            if (String.IsNullOrWhiteSpace(dir)) dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ImageMagick");
            if (!Path.IsPathRooted(dir)) return null;
            string path = Path.Combine(dir, "magick.exe");
            return File.Exists(path) ? path : null;
        }

        internal ImagePolicy(bool metadata, bool alpha, bool dates, bool progressive, string space)
        {
            Metadata = metadata;
            Alpha = alpha;
            Dates = dates;
            Progressive = progressive;
            Space = space;
        }

        internal bool Same(ImagePolicy other)
        {
            return Metadata == other.Metadata && Alpha == other.Alpha && Dates == other.Dates &&
                Progressive == other.Progressive && Space == other.Space;
        }

        internal static ImagePolicy Defaults()
        {
            return new ImagePolicy(Tool != null, true, true, Tool != null, "Original");
        }

        static string Coder(string ext)
        {
            if (PictureOutput.Jpeg(ext)) return "jpeg";
            switch (ext)
            {
                case ".png": return "png";
                case ".webp": return "webp";
                case ".tiff": case ".tif": return "tiff";
                case ".bmp": return "bmp";
                case ".heif": case ".heic": return "heic";
                case ".avif": return "avif";
                default: throw new Skip("暂不支持此图片格式。");
            }
        }

        static string Quote(string path) { return "\"" + path + "\""; }

        internal long Convert(Media row, Stream source, string dest, string ext, int edge, int quality,
            CancellationToken token, out string note)
        {
            if (Tool == null) throw new Skip("高级图片选项需要 ImageMagick。");
            var facts = PhotoFacts.Read(row, token);
            Photo.CheckSize(facts.Width, facts.Height);
            string from = Coder("." + facts.Format.ToLowerInvariant()), to = Coder(ext);
            bool cmyk = to == "jpeg" || to == "tiff";
            bool alpha = to == "png" || to == "webp" || to == "tiff" || to == "avif" || to == "heic";
            if (Space == "CMYK" && !cmyk) throw new Skip("CMYK 仅可用于 JPG 或 TIF。");
            int longest = Math.Max(facts.Width, facts.Height);
            int limit = edge > 0 ? Math.Min(edge, longest) : longest;
            if (to == "webp" && limit > 16383) throw new Skip("WebP 单边上限为 16383，请先缩小长边。");
            string dir = Path.Combine(Path.GetTempPath(), "lightpress-" + Guid.NewGuid().ToString("N"));
            string input = Path.Combine(dir, "source.bin"), output = Path.Combine(dir, "result.bin");
            string src = Quote(from + ":" + input), target = Quote(to + ":" + output);
            const string limits = " -limit thread 4 -limit memory 4GiB -limit map 6GiB -limit disk 12GiB -limit list-length 4 ";
            Directory.CreateDirectory(dir);
            note = "";
            try
            {
                using (var stream = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    source.Position = 0;
                    source.CopyTo(stream);
                }
                var probe = VideoEncoder.Execute(Tool, "identify" + limits +
                    "-format \"%[colorspace]|%[profiles]|%[opaque]\" " + src, token).Trim().Split('|');
                if (probe.Length != 3) throw new InvalidDataException("无法确认源图色彩和透明度。");
                bool transparent = probe[2].Equals("False", StringComparison.OrdinalIgnoreCase);
                if (Alpha && transparent && !alpha)
                    throw new Skip("此格式无法保留透明度。请选择 PNG、TIF、WebP 或选择删除透明度并填白。");
                if (probe[0] == "CMYK" && Space == "Original" && !cmyk)
                    throw new Skip("此格式不能保留 CMYK，请选择 sRGB。");
                var args = new StringBuilder(limits).Append(src).Append(" -auto-orient");
                if (limit < longest) args.Append(" -resize ").Append(Quote(limit + "x" + limit + ">"));
                if (!Alpha) args.Append(" -background white -alpha remove -alpha off");
                if (Space != "Original")
                {
                    string profiles = Path.Combine(Environment.SystemDirectory, "spool", "drivers", "color");
                    string profile = Path.Combine(profiles, Space == "CMYK" ? "USWebCoatedSWOP.icc" : "sRGB Color Space Profile.icm");
                    if (File.Exists(profile) && probe[1].IndexOf("icc", StringComparison.OrdinalIgnoreCase) >= 0)
                        args.Append(" -profile ").Append(Quote(profile));
                    else
                    {
                        args.Append(" +profile icc -colorspace ").Append(Space == "CMYK" ? "CMYK" : "sRGB");
                        if (File.Exists(profile)) args.Append(" -profile ").Append(Quote(profile));
                    }
                    if (Space == "sRGB") args.Append(" -type ").Append(Alpha && transparent ? "TrueColorAlpha" : "TrueColor");
                }
                if (!Metadata) args.Append(" -strip -define png:exclude-chunk=date,time");
                if (to == "jpeg" || to == "png")
                    args.Append(Progressive ? " -interlace Plane" : " -interlace None");
                if (to == "tiff") args.Append(" -compress Zip");
                if (to == "jpeg" || to == "webp" || to == "heic" || to == "avif") args.Append(" -quality ").Append(quality);
                args.Append(" ").Append(target);
                VideoEncoder.Execute(Tool, args.ToString(), token);
                string[] result = VideoEncoder.Execute(Tool, "identify" + limits +
                    "-format \"%w|%h|%[colorspace]|%[interlace]|%[opaque]\" " + target, token).Trim().Split('|');
                int w, h;
                if (result.Length != 5 || !Int32.TryParse(result[0], out w) || !Int32.TryParse(result[1], out h) ||
                    Math.Max(w,h) != limit || Math.Abs(w - (double)facts.Width * limit / longest) > 1 ||
                    Math.Abs(h - (double)facts.Height * limit / longest) > 1)
                    throw new InvalidDataException("图片输出尺寸校验失败。");
                if ((Space == "CMYK" && result[2] != "CMYK") || (Space == "sRGB" && result[2] != "sRGB") ||
                    (Space == "Original" && probe[0] == "CMYK" && result[2] != "CMYK"))
                    throw new InvalidDataException("目标格式未保留指定色彩空间。");
                if ((to == "jpeg" || to == "png") && Progressive == (result[3] == "None"))
                    throw new InvalidDataException("渐进或交错编码校验失败。");
                if ((!Alpha && result[4] != "True") || (Alpha && transparent && result[4] != "False"))
                    throw new InvalidDataException("透明度校验失败。");
                if (dest != null) File.Copy(output, dest, false);
                return new FileInfo(output).Length;
            }
            finally
            {
                if (File.Exists(input)) File.Delete(input);
                if (File.Exists(output)) File.Delete(output);
                if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
            }
        }
    }
}
