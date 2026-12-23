using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LightPress
{
    internal sealed partial class VideoEncoder
    {
        // A Matroska cover is an attachment. Mapping it as a video stream, even
        // with -disposition attached_pic, produces an extra MJPEG/PNG video track.
        string MapArtwork(VideoPlan plan, List<string> files, CancellationToken token)
        {
            var maps = new StringBuilder();
            var covers = plan.Original.Covers.ToList();
            if (plan.Ext == ".mp4")
            {
                for (int i = 0; i < covers.Count; i++)
                    maps.AppendFormat(Invariant, " -map 0:{0} -c:v:{1} copy -disposition:v:{1} attached_pic",
                        covers[i].index, i + 1);
                return maps.ToString();
            }

            maps.Append(" -map 0:t? -c:t copy");
            if (covers.Count == 0) return maps.ToString();
            int slot = plan.Original.Attachments.Count();
            var extract = new StringBuilder(Cli + " -n" + Input + " -i " + Quote(plan.Path));
            foreach (var cover in covers)
            {
                // Never use names supplied by the container as filesystem paths.
                string temp = Path.Combine(Path.GetTempPath(), "lightpress-cover-" + Guid.NewGuid().ToString("N") + ".tmp");
                files.Add(temp);
                extract.AppendFormat(Invariant, " -map 0:{0} -c copy -frames:v 1 -f data {1}", cover.index, Quote(temp));
                string name = Tag(cover.tags, "filename"), mime = Tag(cover.tags, "mimetype");
                if (string.IsNullOrEmpty(mime))
                {
                    if (cover.codec_name == "mjpeg") mime = "image/jpeg";
                    else if (cover.codec_name == "png") mime = "image/png";
                    else throw new Skip("封面缺少图片类型，无法安全保留。");
                }
                if (string.IsNullOrEmpty(name))
                    name = "cover" + (slot == 0 ? "" : "-" + slot) + (cover.codec_name == "mjpeg" ? ".jpg" : ".png");
                maps.Append(" -attach ").Append(Quote(temp));
                AddAttachmentTag(maps, slot, "filename", name);
                AddAttachmentTag(maps, slot, "mimetype", mime);
                AddAttachmentTag(maps, slot, "title", Tag(cover.tags, "title"));
                slot++;
            }

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try { Execute(ffmpeg, extract.ToString(), timeout.Token); }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("读取嵌入封面超时。");
                }
            }
            for (int i = 0; i < covers.Count; i++)
                if (new FileInfo(files[i]).Length != covers[i].Artwork.size)
                    throw new InvalidDataException("未能完整提取封面，已停止编码。");
            return maps.ToString();
        }

        // ProcessStartInfo.Arguments on .NET Framework follows Windows quoting
        // rules. Escape embedded quotes and double backslashes before a quote.
        static void AddAttachmentTag(StringBuilder args, int slot, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            args.AppendFormat(Invariant, " -metadata:s:t:{0} \"{1}=", slot, key);
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                args.Append('\\', c == '"' ? 2 * slashes + 1 : slashes).Append(c);
                slashes = 0;
            }
            args.Append('\\', 2 * slashes).Append('"');
        }

        static void VerifyExtras(Info original, Info result)
        {
            if (!original.Covers.Select(c => c.Artwork.data_hash).SequenceEqual(result.Covers.Select(c => c.Artwork.data_hash)))
                throw new InvalidDataException("输出校验失败，嵌入封面缺失或内容已改变。");
            if (!original.Attachments.Select(a => a.extradata_hash).SequenceEqual(result.Attachments.Select(a => a.extradata_hash)))
                throw new InvalidDataException("输出校验失败，附件与原文件不匹配。");
            if (original.chapters.Count != result.chapters.Count)
                throw new InvalidDataException("输出校验失败，章节数量与原文件不匹配。");
            for (int i = 0; i < original.chapters.Count; i++)
            {
                var a = original.chapters[i];
                var b = result.chapters[i];
                if (Math.Abs(a.start_time - b.start_time) > .5 || Math.Abs(a.end_time - b.end_time) > .5 ||
                    Tag(a.tags, "title") != Tag(b.tags, "title"))
                    throw new InvalidDataException("输出校验失败，章节时间或标题与原文件不匹配。");
            }
        }
    }
}
