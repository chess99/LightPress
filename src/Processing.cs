using System;
using System.IO;
using System.Threading;

namespace LightPress
{
    internal sealed class Skip : Exception
    {
        public Skip(string reason) : base(reason) { }
    }

    internal sealed class Result
    {
        public State Status;
        public string Message, Output, Backup;
        public long Length;
        public bool Estimated;
        public VideoFacts Facts;

        public Result(State status, string message, long length = 0)
        {
            Status = status;
            Message = message;
            Length = length;
        }

        public void Apply(Media row)
        {
            if (Facts != null) row.SetFacts(Facts);
            row.Update(Status, Message, Length, Estimated, Output, Backup);
        }
    }

    internal sealed class Processor
    {
        public readonly int Quality;
        public readonly bool Replace;
        public readonly bool Trial;
        readonly VideoEncoder encoder;

        public Processor(int quality, bool replace, bool trial, VideoEncoder tools)
        {
            if (quality != 80 && quality != 90 && quality != 95)
                throw new ArgumentOutOfRangeException("quality");
            Quality = quality;
            Replace = replace;
            Trial = trial;
            encoder = tools;
        }

        static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

        internal static void CheckSource(Media item)
        {
            var current = new FileInfo(MediaPaths.ForIO(item.Source));
            if (!current.Exists || current.Length != item.Bytes || current.LastWriteTimeUtc != item.ModifiedUtc ||
                (current.Attributes & Scanner.Unsafe) != 0)
                throw new Skip("原文件缺失或已变化，请重新扫描。");
        }

        static void CheckFolder(string folder)
        {
            var blocked = new DirectoryInfo(folder).Parent == null ?
                Scanner.Unsafe & ~FileAttributes.System : Scanner.Unsafe;
            if (File.Exists(folder) || (Directory.Exists(folder) &&
                (File.GetAttributes(folder) & blocked) != 0))
                throw new Skip("输出或备份目录不可用，可能是链接或受保护的目录。");
        }

        internal static void Install(string temp, string output, string source, string backup)
        {
            // Move never overwrites a file created by another program during the encode.
            if (backup == null) { File.Move(temp, output); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(backup));
            CheckFolder(Path.GetDirectoryName(backup));
            File.Move(source, backup);
            try { File.Move(temp, output); }
            catch
            {
                try { File.Move(backup, source); }
                catch (Exception e)
                {
                    throw new IOException("无法自动还原。请从此处取回原文件：" + backup, e);
                }
                throw;
            }
        }

        public Result Process(Media item, CancellationToken token, Action<double, string> report = null)
        {
            try
            {
                return Run(item, token, report ?? ((percent, stage) => { }));
            }
            catch (OperationCanceledException) { throw; }
            catch (Skip e) { return new Result(State.Skipped, e.Message); }
            catch (Exception e)
            {
                token.ThrowIfCancellationRequested();
                return new Result(State.Error, e.Message);
            }
        }

        Result Run(Media item, CancellationToken token, Action<double, string> report)
        {
            token.ThrowIfCancellationRequested();
            CheckSource(item);
            if (item.Video && (encoder == null || !encoder.Available))
                throw new Skip("视频需要可用的 FFmpeg、FFprobe 和 NVIDIA H.265 编码器。");
            string ext = item.Video ? VideoEncoder.Extension(item.Source) : ".jpg";
            string sourcePath = MediaPaths.ForIO(item.Source);
            string folder = MediaPaths.ForIO(Replace ? item.Folder : Path.Combine(item.Folder, Scanner.Copies));
            string target = MediaPaths.ForIO(Path.Combine(folder, Path.GetFileNameWithoutExtension(item.Source) + ext));
            string backup = Replace ? MediaPaths.ForIO(Path.Combine(item.Folder, Scanner.Originals, item.Name)) : null;
            bool same = String.Equals(MediaPaths.Plain(target), item.Source, StringComparison.OrdinalIgnoreCase);
            if (!Trial)
            {
                CheckFolder(folder);
                if (!same && Exists(target)) throw new Skip("已有同名文件：" + target);
                if (Replace)
                {
                    CheckFolder(Path.GetDirectoryName(backup));
                    if (Exists(backup)) throw new Skip("已有同名备份：" + backup);
                    if ((File.GetAttributes(sourcePath) & FileAttributes.ReadOnly) != 0)
                        throw new Skip("原文件为只读，无法覆盖。");
                }
            }
            // A rejected result should leave no empty output folder among the user's files.
            string staging = Trial ? Path.GetTempPath() : (Directory.Exists(folder) ? folder : item.Folder);
            string temp = MediaPaths.ForIO(Path.Combine(staging,
                "lightpress-" + Guid.NewGuid().ToString("N") + ".tmp"));
            try
            {
                long length;
                bool sampled = false;
                VideoFacts facts = null;
                string note = "";
                using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CheckSource(item);
                    if (item.Video)
                        length = encoder.Convert(sourcePath, item.Bytes, temp, ext, Trial, Replace, token, report, out sampled, out facts);
                    else
                        length = Photo.Convert(source, Trial ? null : temp, Quality, Replace, token, out note);
                    token.ThrowIfCancellationRequested();
                    CheckSource(item);
                    if (length <= 0) throw new InvalidDataException("编码器未生成有效文件。");
                    if (Trial)
                    {
                        bool recommended = (double)length / item.Bytes <= 0.95;
                        string text = sampled ? "取三段视频估算，实际大小以完整编码为准。" : "完整试压，未保存副本。";
                        if (!recommended) text += "预计节省不足 5%。";
                        return new Result(recommended ? State.Recommended : State.LittleGain, text + note, length)
                            { Estimated = sampled, Facts = facts };
                    }
                    if (length >= item.Bytes) return new Result(State.Skipped, "压缩后没有变小，未保存。", length) { Facts = facts };
                    File.SetLastWriteTimeUtc(temp, item.ModifiedUtc);
                }
                CheckFolder(folder);
                if (!Replace) Directory.CreateDirectory(folder);
                CheckSource(item);
                token.ThrowIfCancellationRequested();
                Install(temp, target, sourcePath, backup);
                string message = "已保存至 " + MediaPaths.Plain(target) + (backup == null ? "" : "\n原件备份：" + MediaPaths.Plain(backup));
                return new Result(State.Saved, message + note, length) { Output = target, Backup = backup, Facts = facts };
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
