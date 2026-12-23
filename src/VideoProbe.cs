using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace LightPress
{
    internal sealed partial class VideoEncoder
    {
        internal sealed class SideData
        {
            public int rotation { get; set; }
        }

        internal sealed class Disposition
        {
            public int attached_pic { get; set; }
            public int timed_thumbnails { get; set; }
            public int still_image { get; set; }
        }

        internal sealed class Track
        {
            public int index { get; set; }
            public string codec_type { get; set; }
            public string codec_name { get; set; }
            public string codec_tag_string { get; set; }
            public string pix_fmt { get; set; }
            public string color_transfer { get; set; }
            public int width { get; set; }
            public int height { get; set; }
            public string nb_frames { get; set; }
            public string bit_rate { get; set; }
            public string avg_frame_rate { get; set; }
            public string duration { get; set; }
            public Disposition disposition { get; set; }
            public Dictionary<string,string> tags { get; set; }
            public List<SideData> side_data_list { get; set; }
            public int extradata_size { get; set; }
            public string extradata_hash { get; set; }
            internal Packet Artwork;
            internal bool Cover { get { return codec_type == "video" && disposition != null && disposition.attached_pic != 0; } }
            internal int Rotation
            {
                get
                {
                    if (side_data_list != null)
                        foreach (var data in side_data_list)
                            if (data.rotation != 0) return data.rotation % 360;
                    return 0;
                }
            }
        }

        internal sealed class Chapter
        {
            public double start_time { get; set; }
            public double end_time { get; set; }
            public Dictionary<string,string> tags { get; set; }
        }

        internal sealed class Packet
        {
            public int stream_index { get; set; }
            public long size { get; set; }
            public string data_hash { get; set; }
        }

        internal sealed class Info
        {
            public List<Track> streams { get; set; }
            public Dictionary<string,string> format { get; set; }
            public List<Chapter> chapters { get; set; }
            public List<Packet> packets { get; set; }
            internal double Duration;
            internal Track Video;
            internal IEnumerable<Track> Covers { get { return streams.Where(s => s.Cover); } }
            internal IEnumerable<Track> Attachments { get { return streams.Where(s => s.codec_type == "attachment"); } }
            internal IEnumerable<string> Audio { get { return streams.Where(s => s.codec_type == "audio").Select(s => s.codec_name); } }
            internal IEnumerable<string> Subtitles { get { return streams.Where(s => s.codec_type == "subtitle").Select(s => s.codec_name); } }

            internal bool CanPreserve(Track stream, string ext)
            {
                if (stream.codec_type == "attachment") return ext == ".mkv" && !string.IsNullOrEmpty(stream.extradata_hash);
                // QuickTime exposes its chapter table as a timed text data track.
                return ext == ".mp4" && chapters.Count > 0 && stream.codec_type == "data" &&
                    stream.codec_name == "bin_data" && stream.codec_tag_string == "text" &&
                    stream.nb_frames == chapters.Count.ToString(Invariant);
            }
        }

        static string Tag(Dictionary<string,string> tags, string name)
        {
            if (tags != null)
                foreach (var item in tags)
                    if (string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase)) return item.Value;
            return null;
        }

        static double DurationSeconds(string value)
        {
            if (String.IsNullOrEmpty(value)) return 0;
            // Matroska DURATION tags can have nanosecond precision and more than 24 hours.
            string[] fields = value.Split(':');
            double seconds;
            if (!double.TryParse(fields[fields.Length - 1], NumberStyles.Float, Invariant, out seconds) || !(seconds >= 0)) return 0;
            if (fields.Length == 3)
            {
                int hours, minutes;
                if (!int.TryParse(fields[0], NumberStyles.None, Invariant, out hours) ||
                    !int.TryParse(fields[1], NumberStyles.None, Invariant, out minutes) || minutes >= 60 || seconds >= 60) return 0;
                seconds += hours * 3600.0 + minutes * 60;
            }
            else if (fields.Length != 1) return 0;
            return seconds < TimeSpan.MaxValue.TotalSeconds - 1 ? seconds : 0;
        }

        internal static Info ParseProbe(string json)
        {
            var info = new JavaScriptSerializer().Deserialize<Info>(json);
            if (info == null || info.streams == null) throw new InvalidDataException("未能读取视频轨道信息。");
            var pictures = info.streams.Where(s => s.codec_type == "video" && !s.Cover).ToList();
            if (pictures.Count == 0)
                throw new Skip(info.Covers.Any() ? "只有嵌入封面，没有正片视频轨。" : "未找到视频轨。");
            if (pictures.Count > 1)
                throw new Skip("检测到 " + pictures.Count + " 路视频画面。为保留全部画面，暂不处理多视频轨文件。");
            var video = info.Video = pictures[0];
            if (video.disposition != null && (video.disposition.timed_thumbnails != 0 || video.disposition.still_image != 0))
                throw new Skip("未找到正片视频轨，只有缩略图或静态图片。");
            if (video.width <= 0 || video.height <= 0)
                throw new InvalidDataException("无法读取正片分辨率，请检查视频是否完整。");
            info.Duration = DurationSeconds(Tag(info.format, "duration"));
            if (info.Duration == 0) info.Duration = DurationSeconds(video.duration);
            if (info.Duration == 0) info.Duration = DurationSeconds(Tag(video.tags, "duration"));
            if (info.chapters == null) info.chapters = new List<Chapter>();
            return info;
        }

        // Only for inputs with no usable duration metadata. Stream packet times instead
        // of accumulating frame records or estimating from file size and bitrate.
        double PacketDuration(string path, int index, CancellationToken token)
        {
            double first = double.PositiveInfinity, end = double.NegativeInfinity;
            Execute(ffprobe, "-v error" + Input + " -select_streams " + index +
                " -show_entries packet=pts_time,dts_time,duration_time -of csv=p=0 -i " + Quote(path), token, line => {
                    string[] values = line.Split(',');
                    double stamp, duration;
                    if (values.Length < 3 ||
                        (!double.TryParse(values[0], NumberStyles.Float, Invariant, out stamp) &&
                         !double.TryParse(values[1], NumberStyles.Float, Invariant, out stamp))) return;
                    if (double.IsInfinity(stamp) || double.IsNaN(stamp)) return;
                    double.TryParse(values[2], NumberStyles.Float, Invariant, out duration);
                    first = Math.Min(first, stamp);
                    end = Math.Max(end, stamp + Math.Max(0, duration));
                });
            double seconds = end - first;
            if (!(seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds - 1))
                throw new InvalidDataException("缺少有效时长，也未能从正片时间戳恢复。请检查视频是否完整。");
            return seconds;
        }

        // In MOV and Matroska, libavformat queues the attached pictures before
        // normal playback. Bind their hashes by stream index, never by position.
        void ReadCovers(string path, Info info, CancellationToken token)
        {
            int count = info.Covers.Count();
            if (count == 0) return;
            string json = Execute(ffprobe, "-v error" + Input + " -select_streams v -read_intervals %+#" + count +
                " -show_entries packet=stream_index,size,data_hash -show_data_hash sha256 -of json -i " + Quote(path), token);
            var result = new JavaScriptSerializer().Deserialize<Info>(json);
            foreach (var cover in info.Covers)
            {
                var packet = result.packets == null ? null : result.packets.FirstOrDefault(p => p.stream_index == cover.index);
                if (packet == null || packet.size <= 0 || string.IsNullOrEmpty(packet.data_hash))
                    throw new InvalidDataException("无法完整读取嵌入封面，未保存文件。");
                cover.Artwork = packet;
            }
        }

        enum ProbeMode { Metadata, Preview, Encoding }

        Info Probe(string path, CancellationToken token, ProbeMode mode = ProbeMode.Metadata)
        {
            if (ffprobe == null) throw new Skip("未找到 ffprobe.exe，无法读取视频信息。");
            bool preview = mode == ProbeMode.Preview;
            bool encoding = mode == ProbeMode.Encoding;
            probeLimit.Wait(token);
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(preview ? 5 : 30));
                    bool timestamps = false;
                    try
                    {
                        string entries = "format=duration:stream=index,codec_type,codec_name,pix_fmt,width,height,nb_frames,color_transfer,bit_rate,avg_frame_rate,duration" +
                            ":stream_side_data=rotation:stream_disposition=attached_pic,timed_thumbnails,still_image:stream_tags=duration";
                        if (encoding) entries += ",filename,mimetype,title:chapter=start_time,end_time:chapter_tags=title:stream=codec_tag_string,extradata_size,extradata_hash";
                        // Match the single V:0 stream used by Poster. Full metadata
                        // and encoding still inspect every stream and attachment.
                        string json = Execute(ffprobe, "-v error" + Input + (preview ? " -select_streams V:0" : "") +
                            " -of json -show_entries " + entries +
                            (encoding ? " -show_data_hash sha256" : "") + " -i " + Quote(path), timeout.Token);
                        var info = ParseProbe(json);
                        if (!preview && info.Duration == 0)
                        {
                            timestamps = true;
                            info.Duration = PacketDuration(path, info.Video.index, timeout.Token);
                            timestamps = false;
                        }
                        if (encoding) ReadCovers(path, info, timeout.Token);
                        return info;
                    }
                    catch (OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException(timestamps ? "缺少时长信息，补读正片时间戳超时。" : "读取视频信息超时。");
                    }
                    catch (InvalidDataException ex)
                    {
                        string message = ex.Message;
                        if (message.IndexOf("not on whitelist", StringComparison.OrdinalIgnoreCase) >= 0)
                            throw new Skip(message.IndexOf("[dts @", StringComparison.OrdinalIgnoreCase) >= 0 ?
                                "检测到独立 DTS 音频流，未识别到视频容器。请核对文件内容和扩展名。" :
                                "检测到不支持的封装格式，请核对文件内容和扩展名。");
                        if (message.Contains("Invalid data found") || message.Contains("EBML header parsing failed") ||
                            message.Contains("moov atom not found"))
                            throw new InvalidDataException("无法识别视频文件头，文件可能不完整或格式有误。", ex);
                        throw;
                    }
                }
            }
            finally { probeLimit.Release(); }
        }
    }
}
