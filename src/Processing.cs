using System;
using System.IO;
using System.Threading;

namespace LightPress
{
    internal sealed class Skip : Exception
    {
        public Skip(string reason) : base(reason) { }

        internal bool Missing { get; private set; }

        internal static Skip Unavailable(FilePresence presence)
        {
            return presence == FilePresence.Missing
                ? new Skip("文件已移动或删除。") { Missing = true }
                : new Skip("文件暂时无法访问，请检查磁盘、网络连接或读取权限。");
        }

        internal Result AsResult() { return new Result(Missing ? State.Missing : State.Skipped, Message); }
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
            if (Status == State.Missing)
            {
                row.SetWorking(null);
                row.SetMissing(true);
                return;
            }
            if (Facts != null) row.SetFactsSilent(Facts);
            row.Update(Status, Message, Length, Estimated, Output, Backup);
        }
    }

    internal sealed class Processor
    {
        public readonly int Quality;
        public readonly bool Replace;
        public readonly bool Trial;
        readonly VideoEncoder encoder;
        internal string Format = "JPG";
        internal int LongEdge;
        internal ImagePolicy Policy { get; set; }

        readonly TrialCache trialCache;
        readonly PathReservation reservations;

        public Processor(int quality, bool replace, bool trial, VideoEncoder tools)
            : this(quality, replace, trial, tools, null, null) { }

        internal Processor(int quality, bool replace, bool trial, VideoEncoder tools,
            TrialCache cache, PathReservation pathReservations)
        {
            if (quality < 1 || quality > 100)
                throw new ArgumentOutOfRangeException("quality");
            Quality = quality;
            Replace = replace;
            Trial = trial;
            encoder = tools;
            trialCache = cache;
            reservations = pathReservations;
        }

        static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

        Result TrialResult(Media item, long length, bool sampled, VideoFacts facts, string note = "")
        {
            string text = sampled ? "抽取三段各 4 秒估算，未保存副本。实际大小以完整编码为准。" : "完整试压，未保存副本。";
            if (length > item.Bytes && item.Video)
            {
                string quality = encoder.Cpu ? "CRF" : "CQ";
                text += "\n" + encoder.Description + " 按目标画质编码，所需码率可能高于原片。";
                if (encoder.Cq < 51) text += "可调高 " + quality + " 再试，画质可能下降。";
                if (Replace || !encoder.ChangesVideo(facts)) text += "\n完整编码后若未变小，会自动跳过。";
            }
            return new Result(item.TrialStatus(length), text + note, length) { Estimated = sampled, Facts = facts };
        }

        internal static void CheckSource(Media item)
        {
            var current = new FileInfo(MediaPaths.ForIO(item.Source));
            if (!current.Exists) throw Skip.Unavailable(Scanner.Probe(item.Source));
            if ((current.Attributes & Scanner.Unsafe) != 0)
                throw new Skip("原文件是链接、系统文件或离线占位文件。");
            if (current.Length != item.Bytes || current.LastWriteTimeUtc != item.ModifiedUtc)
                throw new Skip("扫描后文件大小或修改时间已变化，请重新扫描。");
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

        // Staged video execution helpers allowing Jobs.Process to overlap
        // Stage 2 (NVENC encode) with Stage 3 (CPU -xerror verify + atomic install)
        // without duplicating safety checks or temp/reservation handling.
        internal sealed class VideoStage
        {
            internal Media Item;
            internal string SourcePath, Folder, Target, Backup, Temp;
            internal bool Reserved;
            internal VideoEncoder.VideoPlan Plan;
            internal long Length;
            internal FileStream SourceLock;
        }

        internal VideoStage PrepareVideoStage(Media item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            CheckSource(item);
            if (encoder == null || !encoder.Available)
                throw new Skip("视频需要可用的 FFmpeg、FFprobe 和所选编码器。");

            string ext = VideoEncoder.Extension(item.Source);
            string sourcePath = MediaPaths.ForIO(item.Source);
            string folder = MediaPaths.ForIO(Replace ? item.Folder : Path.Combine(item.Folder, Scanner.Copies));
            string target = MediaPaths.ForIO(Path.Combine(folder, Path.GetFileNameWithoutExtension(item.Source) + ext));
            string backup = Replace ? MediaPaths.ForIO(Path.Combine(item.Folder, Scanner.Originals, item.Name)) : null;
            bool same = String.Equals(MediaPaths.Plain(target), item.Source, StringComparison.OrdinalIgnoreCase);

            bool reserved = false;
            if (!Trial && reservations != null)
            {
                string conflict;
                if (!reservations.TryReserve(target, backup, out conflict))
                    throw new Skip("已有同名文件：" + conflict);
                reserved = true;
            }

            VideoStage stage = new VideoStage {
                Item = item,
                SourcePath = sourcePath,
                Folder = folder,
                Target = target,
                Backup = backup,
                Reserved = reserved
            };
            try
            {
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
                string staging = Trial ? Path.GetTempPath() : (Directory.Exists(folder) ? folder : item.Folder);
                stage.Temp = MediaPaths.ForIO(Path.Combine(staging,
                    "lightpress-" + Guid.NewGuid().ToString("N") + ".tmp"));
                stage.SourceLock = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                CheckSource(item);
                stage.Plan = encoder.PrepareConvert(sourcePath, item.Bytes, ext, Trial, Replace, token);
                return stage;
            }
            catch
            {
                CleanupVideoStage(stage);
                throw;
            }
        }

        internal long EncodeVideoStage(VideoStage stage, CancellationToken token, Action<double, string> report)
        {
            stage.Length = encoder.EncodePrepared(stage.Plan, stage.Temp, Trial, token, report);
            return stage.Length;
        }

        internal Result FinalizeVideoStage(VideoStage stage, CancellationToken token, Action<double, string> report)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                CheckSource(stage.Item);
                encoder.VerifyEncoded(stage.Plan, stage.Temp, stage.Length, Trial, token, report);
                token.ThrowIfCancellationRequested();
                CheckSource(stage.Item);
                if (stage.Length <= 0) throw new InvalidDataException("编码器未生成有效文件。");
                if (Trial) return TrialResult(stage.Item, stage.Length, stage.Plan.Sampled, stage.Plan.Facts);
                if (stage.Length >= stage.Item.Bytes && (Replace || !encoder.ChangesVideo(stage.Plan.Facts)))
                    return new Result(State.Skipped, "压缩后没有变小，未保存。", stage.Length) { Facts = stage.Plan.Facts };
                File.SetLastWriteTimeUtc(stage.Temp, stage.Item.ModifiedUtc);
                if (stage.SourceLock != null) { stage.SourceLock.Dispose(); stage.SourceLock = null; }
                CheckFolder(stage.Folder);
                if (!Replace) Directory.CreateDirectory(stage.Folder);
                CheckSource(stage.Item);
                token.ThrowIfCancellationRequested();
                Install(stage.Temp, stage.Target, stage.SourcePath, stage.Backup);
                string message = "已保存至 " + MediaPaths.Plain(stage.Target) +
                    (stage.Backup == null ? "" : "\n原件备份：" + MediaPaths.Plain(stage.Backup));
                return new Result(State.Saved, message, stage.Length)
                    { Output = stage.Target, Backup = stage.Backup, Facts = stage.Plan.Facts };
            }
            finally
            {
                CleanupVideoStage(stage);
            }
        }

        internal void CleanupVideoStage(VideoStage stage)
        {
            if (stage == null) return;
            try { if (stage.SourceLock != null) { stage.SourceLock.Dispose(); stage.SourceLock = null; } }
            catch { }
            try { if (stage.Temp != null && File.Exists(stage.Temp)) File.Delete(stage.Temp); }
            catch { }
            if (stage.Reserved && reservations != null)
            {
                reservations.Release(stage.Target, stage.Backup);
                stage.Reserved = false;
            }
        }

        public Result Process(Media item, CancellationToken token, Action<double, string> report = null)
        {
            try
            {
                return Run(item, token, report ?? ((percent, stage) => { }));
            }
            catch (OperationCanceledException) { throw; }
            catch (Skip e) { return e.AsResult(); }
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
                throw new Skip("视频需要可用的 FFmpeg、FFprobe 和所选编码器。");
            string ext = item.Video ? VideoEncoder.Extension(item.Source) : PictureOutput.Extension(item, Format, token);
            string sourcePath = MediaPaths.ForIO(item.Source);
            string folder = MediaPaths.ForIO(Replace ? item.Folder : Path.Combine(item.Folder, Scanner.Copies));
            string target = MediaPaths.ForIO(Path.Combine(folder, Path.GetFileNameWithoutExtension(item.Source) + ext));
            string backup = Replace ? MediaPaths.ForIO(Path.Combine(item.Folder, Scanner.Originals, item.Name)) : null;
            bool same = String.Equals(MediaPaths.Plain(target), item.Source, StringComparison.OrdinalIgnoreCase);
            bool reserved = false;
            if (!Trial)
            {
                if (reservations != null)
                {
                    string conflict;
                    if (!reservations.TryReserve(target, backup, out conflict))
                        throw new Skip("已有同名文件：" + conflict);
                    reserved = true;
                }
            }
            try
            {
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
                        {
                            length = encoder.Convert(sourcePath, item.Bytes, temp, ext, Trial, Replace, token, report, out sampled, out facts);
                        }
                        else if (Policy != null && ImagePolicy.Tool != null)
                            length = Policy.Convert(item, source, Trial ? null : temp, ext, LongEdge, Quality, token, out note);
                        else if (Format != "JPG" || LongEdge != 0)
                            length = Photo.ConvertFormat(source, Trial ? null : temp, Quality, Replace, token, out note, ext, LongEdge, encoder);
                        else if (!Trial && trialCache != null)
                        {
                            TrialCache.Entry cached;
                            if (trialCache.TryGet(item, Quality, Replace, out cached))
                            {
                                note = cached.Note;
                                length = Photo.SaveFromCachedBytes(cached.Data, temp, cached.Width, cached.Height, token);
                            }
                            else
                            {
                                byte[] encodedBytes;
                                int w, h;
                                length = Photo.Convert(source, temp, Quality, Replace, true, false, token,
                                    out note, out encodedBytes, out w, out h);
                            }
                        }
                        else
                        {
                            byte[] encodedBytes;
                            int w, h;
                            bool capture = Trial && trialCache != null;
                            length = Photo.Convert(source, Trial ? null : temp, Quality, Replace, !Trial, capture, token,
                                out note, out encodedBytes, out w, out h);
                            if (capture && encodedBytes != null && length < item.Bytes)
                                trialCache.Put(item, Quality, Replace, new TrialCache.Entry(encodedBytes, note, w, h));
                        }
                        token.ThrowIfCancellationRequested();
                        CheckSource(item);
                        if (length <= 0) throw new InvalidDataException("编码器未生成有效文件。");
                        if (Trial) return TrialResult(item, length, sampled, facts, note);
                        bool conversion = item.Video ? encoder.ChangesVideo(facts) :
                            (Policy != null && !Policy.Same(ImagePolicy.Defaults())) ||
                            (Format != "JPG" && Format != "Original" &&
                                !String.Equals(ext, Path.GetExtension(item.Source), StringComparison.OrdinalIgnoreCase));
                        if (!Replace && !item.Video && length >= item.Bytes && !conversion && LongEdge > 0)
                        {
                            var dimensions = item.Picture ?? PhotoFacts.Read(item, token);
                            conversion = LongEdge < Math.Max(dimensions.Width, dimensions.Height);
                        }
                        if (length >= item.Bytes && (Replace || !conversion)) return new Result(State.Skipped, "压缩后没有变小，未保存。", length) { Facts = facts };
                        if (item.Video || Policy == null || Policy.Dates)
                        {
                            if (!item.Video && Policy != null)
                                File.SetCreationTimeUtc(temp, File.GetCreationTimeUtc(sourcePath));
                            File.SetLastWriteTimeUtc(temp, item.ModifiedUtc);
                        }
                        else
                        {
                            DateTime now = DateTime.UtcNow;
                            File.SetCreationTimeUtc(temp, now);
                            File.SetLastWriteTimeUtc(temp, now);
                        }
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
            finally
            {
                if (reserved) reservations.Release(target, backup);
            }
        }
    }
}
