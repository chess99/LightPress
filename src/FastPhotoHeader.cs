using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LightPress
{
    // Safe C# 5.0 zero-exception header parser for JPG, PNG, BMP, and WebP.
    // Returns false for TIFF, HEIC, HEIF, AVIF, GIF, ambiguous or corrupt files
    // so callers seamlessly fall back to WIC. Never trusts file extensions.
    internal static class FastPhotoHeader
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME
        {
            public uint Low;
            public uint High;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public FILETIME CreationTime;
            public FILETIME LastAccessTime;
            public FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFileAttributesW(string lpFileName);

        const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

        internal static void CheckLinkSafe(string path)
        {
            uint attrs = GetFileAttributesW(MediaPaths.ForIO(path));
            if (attrs == INVALID_FILE_ATTRIBUTES || ((FileAttributes)attrs & Scanner.Unsafe) != 0)
                throw new Skip("原文件缺失或已变化，请重新扫描。");
        }

        internal static void CheckHandleSource(FileStream stream, Media row)
        {
            BY_HANDLE_FILE_INFORMATION info;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out info))
            {
                Processor.CheckSource(row);
                return;
            }
            long size = ((long)info.FileSizeHigh << 32) | info.FileSizeLow;
            long ticks = ((long)info.LastWriteTime.High << 32) | info.LastWriteTime.Low;
            DateTime modifiedUtc = DateTime.FromFileTimeUtc(ticks);
            if (size != row.Bytes || modifiedUtc != row.ModifiedUtc ||
                ((FileAttributes)info.FileAttributes & Scanner.Unsafe) != 0)
            {
                throw new Skip("原文件缺失或已变化，请重新扫描。");
            }
        }

        internal static bool TryReadDimensions(string path, out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                using (var stream = new FileStream(MediaPaths.ForIO(path), FileMode.Open, FileAccess.Read, FileShare.Read, 4096))
                {
                    PhotoFacts facts;
                    if (TryRead(stream, stream.Length, CancellationToken.None, out facts))
                    {
                        width = facts.Width;
                        height = facts.Height;
                        return true;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Skip) { }
            return false;
        }

        internal static bool TryRead(Stream stream, long length, CancellationToken token, out PhotoFacts facts)
        {
            facts = null;
            if (length < 12) return false;
            byte[] buf = new byte[64];
            stream.Position = 0;
            int read = ReadUpTo(stream, buf, 0, Math.Min(buf.Length, (int)Math.Min(length, 64)));
            if (read < 12) return false;

            // JPEG: FF D8
            if (buf[0] == 0xFF && buf[1] == 0xD8)
                return TryReadJpeg(stream, length, token, out facts);

            // PNG: 89 50 4E 47 0D 0A 1A 0A
            if (read >= 33 &&
                buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47 &&
                buf[4] == 0x0D && buf[5] == 0x0A && buf[6] == 0x1A && buf[7] == 0x0A)
                return TryReadPng(stream, length, buf, read, token, out facts);

            // BMP: 42 4D
            if (buf[0] == 0x42 && buf[1] == 0x4D && read >= 26)
                return TryReadBmp(buf, read, length, out facts);

            // WebP: RIFF....WEBP
            if (read >= 21 &&
                buf[0] == 0x52 && buf[1] == 0x49 && buf[2] == 0x46 && buf[3] == 0x46 &&
                buf[8] == 0x57 && buf[9] == 0x45 && buf[10] == 0x42 && buf[11] == 0x50)
                return TryReadWebP(buf, read, length, out facts);

            return false;
        }

        static bool TryReadJpeg(Stream stream, long length, CancellationToken token, out PhotoFacts facts)
        {
            facts = null;
            stream.Position = 2;
            const long MaxScan = 2 * 1024 * 1024;
            int width = 0, height = 0, orientation = 1;
            bool hasSize = false, hasOrientation = false;
            byte[] small = new byte[16];

            for (int i = 0; i < 256 && stream.Position < MaxScan && stream.Position < length; i++)
            {
                token.ThrowIfCancellationRequested();
                int b = stream.ReadByte();
                if (b != 0xFF) return false;
                while (b == 0xFF) b = stream.ReadByte();
                if (b < 0) return false;
                if (b == 0x00) return false;
                if (b == 0xD9 || b == 0xDA) break; // EOI or SOS
                if (b == 0x01 || (b >= 0xD0 && b <= 0xD8)) continue; // standalone marker

                int hi = stream.ReadByte();
                int lo = stream.ReadByte();
                if (hi < 0 || lo < 0) return false;
                int segLen = (hi << 8) | lo;
                if (segLen < 2) return false;
                int payloadLen = segLen - 2;
                long segStart = stream.Position;
                if (segStart + payloadLen > length) return false;

                if (b >= 0xC0 && b <= 0xCF && b != 0xC4 && b != 0xC8 && b != 0xCC)
                {
                    // SOFn: precision(1), height(2), width(2)
                    if (payloadLen < 5) return false;
                    if (ReadExact(stream, small, 0, 5) < 5) return false;
                    height = (small[1] << 8) | small[2];
                    width = (small[3] << 8) | small[4];
                    if (width <= 0 || height <= 0) return false;
                    hasSize = true;
                }
                else if (b == 0xE1 && !hasOrientation && payloadLen >= 14)
                {
                    // APP1 Exif\0\0
                    int check = Math.Min(payloadLen, 65536);
                    if (ReadExact(stream, small, 0, 6) == 6 &&
                        small[0] == (byte)'E' && small[1] == (byte)'x' &&
                        small[2] == (byte)'i' && small[3] == (byte)'f' &&
                        small[4] == 0 && small[5] == 0)
                    {
                        byte[] exif = new byte[check - 6];
                        if (ReadExact(stream, exif, 0, exif.Length) == exif.Length)
                        {
                            int ori;
                            if (TryParseTiffOrientation(exif, 0, exif.Length, out ori))
                            {
                                orientation = ori;
                                hasOrientation = true;
                            }
                        }
                    }
                }

                stream.Position = segStart + payloadLen;
                if (hasSize && hasOrientation) break;
            }

            if (!hasSize) return false;
            bool swap = orientation >= 5 && orientation <= 8;
            facts = new PhotoFacts(swap ? height : width, swap ? width : height, length, "JPG");
            return true;
        }

        static bool TryReadPng(Stream stream, long length, byte[] head, int headLen, CancellationToken token, out PhotoFacts facts)
        {
            facts = null;
            if (headLen < 33) return false;
            uint ihdrLen = ReadBE32(head, 8);
            if (ihdrLen != 13 || head[12] != (byte)'I' || head[13] != (byte)'H' || head[14] != (byte)'D' || head[15] != (byte)'R')
                return false;
            uint w = ReadBE32(head, 16);
            uint h = ReadBE32(head, 20);
            if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue) return false;

            int orientation = 1;
            long pos = 8 + 8 + 13 + 4; // 33
            byte[] chunkHead = new byte[8];
            while (pos < length)
            {
                token.ThrowIfCancellationRequested();
                stream.Position = pos;
                if (ReadExact(stream, chunkHead, 0, 8) != 8)
                    throw new Skip("PNG 数据块不完整。");
                long count = ReadBE32(chunkHead, 0);
                if (count + 4 > length - (pos + 8))
                    throw new Skip("PNG 数据块不完整。");

                uint type = ReadBE32(chunkHead, 4);
                if (type == 0x6163544C) // acTL
                    throw new Skip("跳过动态 PNG。");
                if (type == 0x49444154) // IDAT
                    break;
                if (type == 0x65584966 && count >= 8 && count <= 65536) // eXIf
                {
                    byte[] exif = new byte[(int)count];
                    if (ReadExact(stream, exif, 0, exif.Length) == exif.Length)
                    {
                        int ori;
                        if (TryParseTiffOrientation(exif, 0, exif.Length, out ori))
                            orientation = ori;
                    }
                }
                pos += 8 + count + 4;
            }

            bool swap = orientation >= 5 && orientation <= 8;
            int width = (int)w, height = (int)h;
            facts = new PhotoFacts(swap ? height : width, swap ? width : height, length, "PNG");
            return true;
        }

        static bool TryReadBmp(byte[] head, int headLen, long length, out PhotoFacts facts)
        {
            facts = null;
            uint dibSize = ReadLE32(head, 14);
            int width, height;
            if (dibSize == 12 && headLen >= 26)
            {
                if (ReadLE16(head, 22) != 1) return false; // planes must be 1
                width = ReadLE16(head, 18);
                height = ReadLE16(head, 20);
            }
            else if ((dibSize == 40 || dibSize == 52 || dibSize == 56 || dibSize == 64 || dibSize == 108 || dibSize == 124) && headLen >= 28)
            {
                if (ReadLE16(head, 26) != 1) return false; // planes must be 1
                width = (int)ReadLE32(head, 18);
                int rawH = (int)ReadLE32(head, 22);
                if (rawH == int.MinValue) return false;
                height = Math.Abs(rawH);
            }
            else return false;

            if (width <= 0 || height <= 0 || width > 65535 || height > 65535) return false;
            facts = new PhotoFacts(width, height, length, "BMP");
            return true;
        }

        static bool TryReadWebP(byte[] head, int headLen, long length, out PhotoFacts facts)
        {
            facts = null;
            uint chunk = ReadBE32(head, 12);
            if (chunk == 0x56503858) // VP8X
            {
                if (headLen < 30) return false;
                byte flags = head[20];
                if ((flags & 0x02) != 0) throw new Skip("跳过动态 WebP。");
                if ((flags & 0x08) != 0) return false; // Has EXIF chunk (often at EOF); let WIC read orientation
                int w = 1 + (head[24] | (head[25] << 8) | (head[26] << 16));
                int h = 1 + (head[27] | (head[28] << 8) | (head[29] << 16));
                if (w <= 0 || h <= 0) return false;
                facts = new PhotoFacts(w, h, length, "WebP");
                return true;
            }
            if (chunk == 0x56503820) // VP8 (lossy)
            {
                if (headLen < 30) return false;
                if (head[23] != 0x9D || head[24] != 0x01 || head[25] != 0x2A) return false;
                int w = ReadLE16(head, 26) & 0x3FFF;
                int h = ReadLE16(head, 28) & 0x3FFF;
                if (w <= 0 || h <= 0) return false;
                facts = new PhotoFacts(w, h, length, "WebP");
                return true;
            }
            if (chunk == 0x5650384C) // VP8L (lossless)
            {
                if (headLen < 25 || head[20] != 0x2F) return false;
                uint bits = ReadLE32(head, 21);
                int w = (int)(bits & 0x3FFF) + 1;
                int h = (int)((bits >> 14) & 0x3FFF) + 1;
                if (w <= 0 || h <= 0) return false;
                facts = new PhotoFacts(w, h, length, "WebP");
                return true;
            }
            return false;
        }

        // Parse TIFF IFD0 orientation tag (0x0112), handling both II (little-endian)
        // and MM (big-endian, where inline SHORT sits in the upper 2 bytes).
        internal static bool TryParseTiffOrientation(byte[] data, int offset, int length, out int orientation)
        {
            orientation = 1;
            if (length < 8) return false;
            bool bigEndian;
            if (data[offset] == (byte)'I' && data[offset + 1] == (byte)'I') bigEndian = false;
            else if (data[offset] == (byte)'M' && data[offset + 1] == (byte)'M') bigEndian = true;
            else return false;

            if (ReadU16(data, offset + 2, bigEndian) != 42) return false;
            uint ifdRel = ReadU32(data, offset + 4, bigEndian);
            if (ifdRel < 8 || ifdRel > (uint)(length - 2)) return false;
            int ifd = offset + (int)ifdRel;
            int count = ReadU16(data, ifd, bigEndian);
            int maxEntries = (offset + length - (ifd + 2)) / 12;
            if (count > maxEntries) count = maxEntries;

            for (int i = 0; i < count; i++)
            {
                int entry = ifd + 2 + i * 12;
                int tag = ReadU16(data, entry, bigEndian);
                if (tag != 0x0112) continue;
                int type = ReadU16(data, entry + 2, bigEndian);
                uint num = ReadU32(data, entry + 4, bigEndian);
                if (type != 3 || num != 1) return false;
                // Inline SHORT occupies the first 2 bytes of the 4-byte value field
                // for BOTH endiannesses (in MM those are the upper bytes).
                int val = ReadU16(data, entry + 8, bigEndian);
                if (val >= 1 && val <= 8)
                {
                    orientation = val;
                    return true;
                }
                return false;
            }
            return false;
        }

        static int ReadUpTo(Stream s, byte[] buf, int offset, int count)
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

        static int ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            return ReadUpTo(s, buf, offset, count);
        }

        static int ReadLE16(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        static uint ReadLE32(byte[] b, int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
        static int ReadBE16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        static uint ReadBE32(byte[] b, int o) { return (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]); }
        static int ReadU16(byte[] b, int o, bool be) { return be ? ReadBE16(b, o) : ReadLE16(b, o); }
        static uint ReadU32(byte[] b, int o, bool be) { return be ? ReadBE32(b, o) : ReadLE32(b, o); }
    }
}
