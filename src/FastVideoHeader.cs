using System;
using System.IO;
using System.Text;
using System.Threading;

namespace LightPress
{
    // Zero-spawn binary container header reader for clean MP4/MOV/M4V (ISOBMFF)
    // and MKV/WebM (EBML). Strict-or-fallback: on ANY ambiguity, cover art,
    // fragmentation, unsupported codec, edit list mismatch, or corruption,
    // returns false so VideoEncoder.Probe runs ffprobe.exe.
    internal static class FastVideoHeader
    {
        internal static bool TryRead(string path, long fileBytes, CancellationToken token, out VideoFacts facts)
        {
            facts = null;
            if (fileBytes < 16) return false;
            try
            {
                using (var fs = new FileStream(MediaPaths.ForIO(path), FileMode.Open, FileAccess.Read, FileShare.Read, 4096))
                {
                    if (fs.Length != fileBytes) return false;
                    byte[] head = new byte[12];
                    if (ReadExact(fs, head, 0, 12) < 12) return false;

                    // EBML (MKV / WebM)
                    if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3)
                    {
                        fs.Position = 0;
                        return TryReadEbml(fs, fileBytes, token, out facts);
                    }

                    // ISOBMFF (MP4 / MOV / M4V)
                    string type = Encoding.ASCII.GetString(head, 4, 4);
                    if (type == "ftyp" || type == "moov" || type == "wide" || type == "free" || type == "skip" || type == "mdat")
                    {
                        fs.Position = 0;
                        return TryReadIsobmff(fs, fileBytes, token, out facts);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return false; }
            return false;
        }

        // ---------------- ISOBMFF (MP4 / MOV / M4V) ----------------

        const int MaxMoovBytes = 64 * 1024 * 1024;

        sealed class IsoVideoTrack
        {
            public bool IsVideo;
            public string Codec;
            public int Width, Height, Rotation;
            public uint Timescale;
            public ulong Duration;
            public long SampleCount, DurationSum, BytesSum;
            public bool HasElstMismatch;
        }

        static bool TryReadIsobmff(FileStream fs, long fileBytes, CancellationToken token, out VideoFacts facts)
        {
            facts = null;
            long pos = 0;
            byte[] moov = null;

            for (int boxIndex = 0; boxIndex < 256 && pos + 8 <= fileBytes; boxIndex++)
            {
                token.ThrowIfCancellationRequested();
                fs.Position = pos;
                byte[] hdr = new byte[16];
                if (ReadExact(fs, hdr, 0, 8) < 8) return false;
                long size = ReadBE32(hdr, 0);
                string type = Encoding.ASCII.GetString(hdr, 4, 4);
                long headerLen = 8;

                if (size == 1)
                {
                    if (ReadExact(fs, hdr, 8, 8) < 8) return false;
                    ulong large = ReadBE64(hdr, 8);
                    if (large < 16 || large > (ulong)(fileBytes - pos)) return false;
                    size = (long)large;
                    headerLen = 16;
                }
                else if (size == 0)
                {
                    size = fileBytes - pos;
                }

                if (size < headerLen || pos + size > fileBytes) return false;

                if (type == "moov")
                {
                    long payload = size - headerLen;
                    if (payload <= 0 || payload > MaxMoovBytes) return false;
                    moov = new byte[(int)payload];
                    if (ReadExact(fs, moov, 0, moov.Length) < moov.Length) return false;
                    break;
                }
                if (type == "moof") return false; // fragmented MP4
                pos += size;
            }

            if (moov == null) return false;

            uint mvhdScale = 0;
            ulong mvhdDur = 0;
            int videoTracks = 0;
            IsoVideoTrack picked = null;

            int p = 0;
            int end = moov.Length;
            while (p + 8 <= end)
            {
                token.ThrowIfCancellationRequested();
                int bStart, bEnd;
                string bType;
                if (!ReadBox(moov, p, end, out bType, out bStart, out bEnd)) return false;
                if (bType == "mvex") return false; // fragmented MP4
                if ((bType == "udta" || bType == "meta") && ContainsFourCc(moov, bStart, bEnd, "covr")) return false; // cover art
                if (bType == "mvhd")
                {
                    if (!ParseMvhd(moov, bStart, bEnd, out mvhdScale, out mvhdDur)) return false;
                }
                else if (bType == "trak")
                {
                    IsoVideoTrack trk;
                    if (!ParseTrak(moov, bStart, bEnd, out trk)) return false;
                    if (trk.IsVideo)
                    {
                        videoTracks++;
                        if (videoTracks > 1) return false;
                        picked = trk;
                    }
                }
                p = bEnd;
            }

            if (videoTracks != 1 || picked == null) return false;
            if (picked.Codec == null || picked.Width <= 0 || picked.Height <= 0) return false;
            if (picked.HasElstMismatch) return false;

            double seconds = 0;
            if (mvhdScale > 0 && mvhdDur > 0) seconds = (double)mvhdDur / mvhdScale;
            if ((!(seconds > 0) || double.IsInfinity(seconds)) && picked.Timescale > 0 && picked.Duration > 0)
                seconds = (double)picked.Duration / picked.Timescale;
            if (!(seconds > 0) || double.IsInfinity(seconds)) return false;

            double fps = 0;
            if (picked.Timescale > 0 && picked.SampleCount > 0 && picked.DurationSum > 0)
                fps = (double)picked.SampleCount * picked.Timescale / picked.DurationSum;

            long rate;
            bool total;
            if (picked.BytesSum > 0 && picked.Timescale > 0 && picked.DurationSum > 0)
            {
                double trackSeconds = (double)picked.DurationSum / picked.Timescale;
                if (trackSeconds > 0 && Math.Abs(trackSeconds - seconds) <= Math.Max(0.5, seconds * 0.1))
                {
                    rate = (long)Math.Round(picked.BytesSum * 8.0 / trackSeconds);
                    total = false;
                }
                else
                {
                    rate = (long)Math.Round(fileBytes * 8.0 / seconds);
                    total = true;
                }
            }
            else
            {
                rate = (long)Math.Round(fileBytes * 8.0 / seconds);
                total = true;
            }

            if (rate <= 0) return false;
            bool swap = picked.Rotation % 180 != 0;
            facts = new VideoFacts(rate, total, picked.Codec, swap ? picked.Height : picked.Width,
                swap ? picked.Width : picked.Height, seconds, fps);
            return true;
        }

        static bool ContainsFourCc(byte[] buf, int start, int end, string target)
        {
            byte c0 = (byte)target[0], c1 = (byte)target[1], c2 = (byte)target[2], c3 = (byte)target[3];
            for (int i = start; i + 4 <= end; i++)
                if (buf[i] == c0 && buf[i + 1] == c1 && buf[i + 2] == c2 && buf[i + 3] == c3)
                    return true;
            return false;
        }

        static bool ParseMvhd(byte[] buf, int start, int end, out uint scale, out ulong dur)
        {
            scale = 0;
            dur = 0;
            if (end - start < 20) return false;
            byte ver = buf[start];
            if (ver == 0)
            {
                scale = ReadBE32(buf, start + 12);
                dur = ReadBE32(buf, start + 16);
                return scale > 0;
            }
            if (ver == 1 && end - start >= 32)
            {
                scale = ReadBE32(buf, start + 20);
                dur = ReadBE64(buf, start + 24);
                return scale > 0;
            }
            return false;
        }

        static bool ParseTrak(byte[] buf, int start, int end, out IsoVideoTrack track)
        {
            track = new IsoVideoTrack();
            int p = start;
            bool hasTkhd = false;
            int tkhdW = 0, tkhdH = 0;
            int elstStart = -1, elstEnd = -1;

            while (p + 8 <= end)
            {
                int bStart, bEnd;
                string bType;
                if (!ReadBox(buf, p, end, out bType, out bStart, out bEnd)) return false;
                if (bType == "tkhd")
                {
                    if (!ParseTkhd(buf, bStart, bEnd, out track.Rotation, out tkhdW, out tkhdH)) return false;
                    hasTkhd = true;
                }
                else if (bType == "edts")
                {
                    int ep = bStart;
                    while (ep + 8 <= bEnd)
                    {
                        int eStart, eEnd;
                        string eType;
                        if (!ReadBox(buf, ep, bEnd, out eType, out eStart, out eEnd)) return false;
                        if (eType == "elst") { elstStart = eStart; elstEnd = eEnd; }
                        ep = eEnd;
                    }
                }
                else if (bType == "mdia")
                {
                    if (!ParseMdia(buf, bStart, bEnd, track)) return false;
                }
                p = bEnd;
            }

            if (track.IsVideo)
            {
                if (!hasTkhd) return false;
                if (track.Width <= 0) track.Width = tkhdW;
                if (track.Height <= 0) track.Height = tkhdH;
                if (elstStart >= 0 && elstEnd - elstStart >= 8)
                {
                    byte elstVer = buf[elstStart];
                    uint entryCount = ReadBE32(buf, elstStart + 4);
                    if (entryCount > 1) track.HasElstMismatch = true;
                    else if (entryCount == 1)
                    {
                        // B-frame MP4s routinely carry a 1-entry elst with small positive media_time
                        // (reordering delay, e.g. 1-2 frames). Reject empty edits (< 0) or real trims (> 1s).
                        long maxDelay = track.Timescale > 0 ? (long)track.Timescale : 0;
                        if (elstVer == 0 && elstEnd - elstStart >= 20)
                        {
                            int mediaTime = (int)ReadBE32(buf, elstStart + 12);
                            if (mediaTime < 0 || mediaTime > maxDelay) track.HasElstMismatch = true;
                        }
                        else if (elstVer == 1 && elstEnd - elstStart >= 28)
                        {
                            long mediaTime = (long)ReadBE64(buf, elstStart + 16);
                            if (mediaTime < 0 || mediaTime > maxDelay) track.HasElstMismatch = true;
                        }
                        else track.HasElstMismatch = true;
                    }
                }
            }
            return true;
        }

        static bool ParseTkhd(byte[] buf, int start, int end, out int rotation, out int w, out int h)
        {
            rotation = 0;
            w = 0;
            h = 0;
            if (end - start < 84) return false;
            byte ver = buf[start];
            int matrixOffset = ver == 1 ? start + 52 : start + 40;
            if (ver == 1 && end - start < 96) return false;
            if (matrixOffset + 44 > end) return false;

            int a = (int)ReadBE32(buf, matrixOffset);
            int b = (int)ReadBE32(buf, matrixOffset + 4);
            int c = (int)ReadBE32(buf, matrixOffset + 12);
            int d = (int)ReadBE32(buf, matrixOffset + 16);

            // Detect orthogonal rotations from 16.16 fixed-point matrix
            if (a != 0 && b == 0 && c == 0 && d != 0)
            {
                rotation = a > 0 && d > 0 ? 0 : (a < 0 && d < 0 ? 180 : -1);
            }
            else if (a == 0 && d == 0 && b != 0 && c != 0)
            {
                rotation = b > 0 && c < 0 ? 90 : (b < 0 && c > 0 ? 270 : -1);
            }
            else
            {
                rotation = -1;
            }
            if (rotation < 0) return false; // non-right-angle or flip -> ffprobe

            w = (int)(ReadBE32(buf, matrixOffset + 36) >> 16);
            h = (int)(ReadBE32(buf, matrixOffset + 40) >> 16);
            return true;
        }

        static bool ParseMdia(byte[] buf, int start, int end, IsoVideoTrack track)
        {
            int p = start;
            int minfStart = -1, minfEnd = -1;
            while (p + 8 <= end)
            {
                int bStart, bEnd;
                string bType;
                if (!ReadBox(buf, p, end, out bType, out bStart, out bEnd)) return false;
                if (bType == "hdlr")
                {
                    if (bEnd - bStart < 12) return false;
                    string handler = Encoding.ASCII.GetString(buf, bStart + 8, 4);
                    track.IsVideo = handler == "vide";
                }
                else if (bType == "mdhd")
                {
                    if (!ParseMvhd(buf, bStart, bEnd, out track.Timescale, out track.Duration)) return false;
                }
                else if (bType == "minf")
                {
                    minfStart = bStart;
                    minfEnd = bEnd;
                }
                p = bEnd;
            }
            if (!track.IsVideo || minfStart < 0) return true;

            int mp = minfStart;
            while (mp + 8 <= minfEnd)
            {
                int bStart, bEnd;
                string bType;
                if (!ReadBox(buf, mp, minfEnd, out bType, out bStart, out bEnd)) return false;
                if (bType == "stbl")
                {
                    if (!ParseStbl(buf, bStart, bEnd, track)) return false;
                }
                mp = bEnd;
            }
            return true;
        }

        static bool ParseStbl(byte[] buf, int start, int end, IsoVideoTrack track)
        {
            int p = start;
            while (p + 8 <= end)
            {
                int bStart, bEnd;
                string bType;
                if (!ReadBox(buf, p, end, out bType, out bStart, out bEnd)) return false;
                if (bType == "stsd")
                {
                    if (!ParseStsd(buf, bStart, bEnd, track)) return false;
                }
                else if (bType == "stts")
                {
                    if (bEnd - bStart < 8) return false;
                    uint count = ReadBE32(buf, bStart + 4);
                    if (count > (uint)((bEnd - bStart - 8) / 8)) return false;
                    long samples = 0, durSum = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        int off = bStart + 8 + (int)i * 8;
                        uint sc = ReadBE32(buf, off);
                        uint sd = ReadBE32(buf, off + 4);
                        samples += sc;
                        durSum += (long)sc * sd;
                    }
                    track.SampleCount = samples;
                    track.DurationSum = durSum;
                }
                else if (bType == "stsz")
                {
                    if (bEnd - bStart < 12) return false;
                    uint uniform = ReadBE32(buf, bStart + 4);
                    uint count = ReadBE32(buf, bStart + 8);
                    if (uniform > 0)
                    {
                        track.BytesSum = (long)uniform * count;
                    }
                    else
                    {
                        if (count > (uint)((bEnd - bStart - 12) / 4)) return false;
                        long total = 0;
                        for (uint i = 0; i < count; i++)
                            total += ReadBE32(buf, bStart + 12 + (int)i * 4);
                        track.BytesSum = total;
                    }
                }
                p = bEnd;
            }
            return true;
        }

        static bool ParseStsd(byte[] buf, int start, int end, IsoVideoTrack track)
        {
            if (end - start < 8) return false;
            uint count = ReadBE32(buf, start + 4);
            if (count != 1) return false; // multiple sample descriptions -> ffprobe
            int eStart, eEnd;
            string codecFourCc;
            if (!ReadBox(buf, start + 8, end, out codecFourCc, out eStart, out eEnd)) return false;
            if (eEnd - eStart < 78) return false;

            switch (codecFourCc)
            {
                case "avc1": case "avc3": track.Codec = "h264"; break;
                case "hvc1": case "hev1": track.Codec = "hevc"; break;
                case "vp09": track.Codec = "vp9"; break;
                case "av01": track.Codec = "av1"; break;
                case "mp4v": track.Codec = "mpeg4"; break;
                default: return false;
            }
            track.Width = ReadBE16(buf, eStart + 24);
            track.Height = ReadBE16(buf, eStart + 26);
            return track.Width > 0 && track.Height > 0;
        }

        static bool ReadBox(byte[] buf, int pos, int limit, out string type, out int payloadStart, out int boxEnd)
        {
            type = null;
            payloadStart = 0;
            boxEnd = 0;
            if (pos + 8 > limit) return false;
            long size = ReadBE32(buf, pos);
            type = Encoding.ASCII.GetString(buf, pos + 4, 4);
            int hdr = 8;
            if (size == 1)
            {
                if (pos + 16 > limit) return false;
                ulong large = ReadBE64(buf, pos + 8);
                if (large < 16 || large > (ulong)(limit - pos)) return false;
                size = (long)large;
                hdr = 16;
            }
            else if (size == 0)
            {
                size = limit - pos;
            }
            if (size < hdr || pos + size > limit) return false;
            payloadStart = pos + hdr;
            boxEnd = (int)(pos + size);
            return true;
        }

        // ---------------- EBML (MKV / WebM) ----------------

        const ulong IdSegment = 0x18538067;
        const ulong IdInfo = 0x1549A966;
        const ulong IdTracks = 0x1654AE6B;
        const ulong IdAttachments = 0x1941A469;
        const ulong IdCluster = 0x1F43B675;
        const ulong IdTimestampScale = 0x2AD7B1;
        const ulong IdDuration = 0x4489;
        const ulong IdTrackEntry = 0xAE;
        const ulong IdTrackType = 0x83;
        const ulong IdCodecId = 0x86;
        const ulong IdDefaultDuration = 0x23E383;
        const ulong IdVideo = 0xE0;
        const ulong IdPixelWidth = 0xB0;
        const ulong IdPixelHeight = 0xBA;
        const ulong IdProjection = 0x7670;

        static bool TryReadEbml(FileStream fs, long fileBytes, CancellationToken token, out VideoFacts facts)
        {
            facts = null;
            ulong hdrId, hdrSize;
            if (!ReadVintId(fs, fileBytes, out hdrId) || hdrId != 0x1A45DFA3) return false;
            if (!ReadVintSize(fs, fileBytes, out hdrSize)) return false;
            long segPos = fs.Position + (long)hdrSize;
            if (segPos <= 0 || segPos >= fileBytes) return false;
            fs.Position = segPos;

            ulong segId, segSize;
            if (!ReadVintId(fs, fileBytes, out segId) || segId != IdSegment) return false;
            if (!ReadVintSize(fs, fileBytes, out segSize)) return false;
            long segEnd = segSize == ulong.MaxValue ? fileBytes : Math.Min(fileBytes, fs.Position + (long)segSize);

            ulong timestampScale = 1000000;
            double durationRaw = 0;
            bool hasInfo = false, hasTracks = false;
            int videoTracks = 0;
            string codec = null;
            int width = 0, height = 0;
            ulong defaultDuration = 0;

            for (int i = 0; i < 64 && fs.Position < segEnd; i++)
            {
                token.ThrowIfCancellationRequested();
                ulong id, size;
                if (!ReadVintId(fs, segEnd, out id)) return false;
                if (!ReadVintSize(fs, segEnd, out size)) return false;
                if (size == ulong.MaxValue) break;
                long start = fs.Position;
                long end = start + (long)size;
                if (end > segEnd || end < start) return false;

                if (id == IdAttachments) return false; // may contain cover art stream
                if (id == IdCluster) break;

                if (id == IdInfo)
                {
                    if (!ParseMkvInfo(fs, end, out timestampScale, out durationRaw)) return false;
                    hasInfo = true;
                }
                else if (id == IdTracks)
                {
                    if (!ParseMkvTracks(fs, end, out videoTracks, out codec, out width, out height, out defaultDuration))
                        return false;
                    hasTracks = true;
                }
                fs.Position = end;
            }

            if (!hasInfo || !hasTracks || videoTracks != 1 || codec == null || width <= 0 || height <= 0)
                return false;
            double seconds = durationRaw * timestampScale / 1e9;
            if (!(seconds > 0) || double.IsInfinity(seconds)) return false;
            double fps = defaultDuration > 0 ? 1e9 / defaultDuration : 0;
            long rate = (long)Math.Round(fileBytes * 8.0 / seconds);
            if (rate <= 0) return false;
            facts = new VideoFacts(rate, true, codec, width, height, seconds, fps);
            return true;
        }

        static bool ParseMkvInfo(FileStream fs, long end, out ulong scale, out double duration)
        {
            scale = 1000000;
            duration = 0;
            while (fs.Position < end)
            {
                ulong id, size;
                if (!ReadVintId(fs, end, out id) || !ReadVintSize(fs, end, out size)) return false;
                if (size == ulong.MaxValue || fs.Position + (long)size > end) return false;
                long next = fs.Position + (long)size;
                if (id == IdTimestampScale && size >= 1 && size <= 8)
                    scale = ReadBEUInt(fs, (int)size);
                else if (id == IdDuration && (size == 4 || size == 8))
                    duration = ReadBEFloat(fs, (int)size);
                fs.Position = next;
            }
            return scale > 0 && duration > 0;
        }

        static bool ParseMkvTracks(FileStream fs, long end, out int videoTracks, out string codec,
            out int width, out int height, out ulong defaultDuration)
        {
            videoTracks = 0;
            codec = null;
            width = 0;
            height = 0;
            defaultDuration = 0;

            while (fs.Position < end)
            {
                ulong id, size;
                if (!ReadVintId(fs, end, out id) || !ReadVintSize(fs, end, out size)) return false;
                if (size == ulong.MaxValue || fs.Position + (long)size > end) return false;
                long entryEnd = fs.Position + (long)size;
                if (id != IdTrackEntry) { fs.Position = entryEnd; continue; }

                ulong tType = 0, tDefDur = 0;
                string tCodecId = null;
                int tW = 0, tH = 0;
                while (fs.Position < entryEnd)
                {
                    ulong cid, csize;
                    if (!ReadVintId(fs, entryEnd, out cid) || !ReadVintSize(fs, entryEnd, out csize)) return false;
                    if (csize == ulong.MaxValue || fs.Position + (long)csize > entryEnd) return false;
                    long cEnd = fs.Position + (long)csize;
                    if (cid == IdTrackType && csize >= 1 && csize <= 8)
                        tType = ReadBEUInt(fs, (int)csize);
                    else if (cid == IdDefaultDuration && csize >= 1 && csize <= 8)
                        tDefDur = ReadBEUInt(fs, (int)csize);
                    else if (cid == IdCodecId && csize <= 64)
                    {
                        byte[] str = new byte[(int)csize];
                        if (ReadExact(fs, str, 0, str.Length) != str.Length) return false;
                        tCodecId = Encoding.ASCII.GetString(str).TrimEnd('\0');
                    }
                    else if (cid == IdVideo)
                    {
                        while (fs.Position < cEnd)
                        {
                            ulong vid, vsize;
                            if (!ReadVintId(fs, cEnd, out vid) || !ReadVintSize(fs, cEnd, out vsize)) return false;
                            if (vsize == ulong.MaxValue || fs.Position + (long)vsize > cEnd) return false;
                            long vEnd = fs.Position + (long)vsize;
                            if (vid == IdProjection) return false; // possible pose/rotation -> ffprobe
                            if (vid == IdPixelWidth && vsize >= 1 && vsize <= 8) tW = (int)ReadBEUInt(fs, (int)vsize);
                            else if (vid == IdPixelHeight && vsize >= 1 && vsize <= 8) tH = (int)ReadBEUInt(fs, (int)vsize);
                            fs.Position = vEnd;
                        }
                    }
                    fs.Position = cEnd;
                }
                if (tType == 1)
                {
                    videoTracks++;
                    if (videoTracks > 1) return false;
                    codec = MapMkvCodec(tCodecId);
                    width = tW;
                    height = tH;
                    defaultDuration = tDefDur;
                }
                fs.Position = entryEnd;
            }
            return true;
        }

        static string MapMkvCodec(string codecId)
        {
            if (codecId == null) return null;
            switch (codecId)
            {
                case "V_MPEG4/ISO/AVC": return "h264";
                case "V_MPEGH/ISO/HEVC": return "hevc";
                case "V_VP9": return "vp9";
                case "V_VP8": return "vp8";
                case "V_AV1": return "av1";
                default: return null;
            }
        }

        static bool ReadVintId(FileStream fs, long limit, out ulong value)
        {
            value = 0;
            if (fs.Position >= limit) return false;
            int first = fs.ReadByte();
            if (first <= 0) return false;
            int len = 1;
            int mask = 0x80;
            while (len <= 4 && (first & mask) == 0) { mask >>= 1; len++; }
            if (len > 4 || fs.Position + (len - 1) > limit) return false;
            value = (ulong)first;
            for (int i = 1; i < len; i++)
            {
                int b = fs.ReadByte();
                if (b < 0) return false;
                value = (value << 8) | (uint)b;
            }
            return true;
        }

        static bool ReadVintSize(FileStream fs, long limit, out ulong value)
        {
            value = 0;
            if (fs.Position >= limit) return false;
            int first = fs.ReadByte();
            if (first <= 0) return false;
            int len = 1;
            int mask = 0x80;
            while (len <= 8 && (first & mask) == 0) { mask >>= 1; len++; }
            if (len > 8 || fs.Position + (len - 1) > limit) return false;
            ulong raw = (ulong)(first & (mask - 1));
            ulong allOnes = (len == 8) ? 0x00FFFFFFFFFFFFFFUL : ((1UL << (7 * len)) - 1UL);
            for (int i = 1; i < len; i++)
            {
                int b = fs.ReadByte();
                if (b < 0) return false;
                raw = (raw << 8) | (uint)b;
            }
            value = (raw == allOnes) ? ulong.MaxValue : raw;
            return true;
        }

        static ulong ReadBEUInt(FileStream fs, int n)
        {
            ulong v = 0;
            for (int i = 0; i < n; i++) v = (v << 8) | (uint)fs.ReadByte();
            return v;
        }

        static double ReadBEFloat(FileStream fs, int n)
        {
            byte[] b = new byte[n];
            ReadExact(fs, b, 0, n);
            Array.Reverse(b);
            return n == 4 ? BitConverter.ToSingle(b, 0) : BitConverter.ToDouble(b, 0);
        }

        static int ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        static int ReadBE16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        static uint ReadBE32(byte[] b, int o) { return (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]); }
        static ulong ReadBE64(byte[] b, int o) { return ((ulong)ReadBE32(b, o) << 32) | ReadBE32(b, o + 4); }
    }
}
