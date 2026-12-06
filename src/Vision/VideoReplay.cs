using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GuardStudy.Vision
{
    internal sealed class VideoReplay : IDisposable
    {
        private IntPtr session;
        private readonly int width, height;
        public TimeSpan Duration { get; }

        private VideoReplay(IntPtr session, int width, int height, long duration)
        {
            this.session = session;
            this.width = width;
            this.height = height;
            Duration = TimeSpan.FromTicks(duration);
        }

        public static bool IsVideo(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".mp4": case ".m4v": case ".wmv": return true;
                default: return false;
            }
        }

        public static VideoReplay Open(string path)
        {
            if (!IsVideo(path) || !File.Exists(path)) throw new InvalidDataException("请选择本地 MP4、M4V 或 WMV 文件。");
            try
            {
                int result = OpenVideo(Path.GetFullPath(path), out var session, out int width, out int height, out long duration);
                if (result != 0)
                    throw new InvalidDataException($"Windows 无法解码此视频（0x{result:X8}）。请用常见 H.264 MP4、WMV，或改用图片序列。");
                return new VideoReplay(session, width, height, duration);
            }
            catch (DllNotFoundException)
            { throw new InvalidDataException("当前系统的媒体组件不可用。可以用图片序列校准与回放。"); }
            catch (EntryPointNotFoundException)
            { throw new InvalidDataException("当前程序的媒体模块不可用。可以用图片序列校准与回放。"); }
        }

        public BitmapSource Read(TimeSpan time)
        {
            if (session == IntPtr.Zero) throw new ObjectDisposedException(nameof(VideoReplay));
            int stride = checked(width * 4);
            var pixels = new byte[checked(stride * height)];
            int result = ReadVideo(session, time.Ticks, pixels);
            if (result == 1) return null;
            if (result != 0) throw new InvalidDataException($"视频帧读取失败（0x{result:X8}）。");
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            image.Freeze();
            return image;
        }

        public void Dispose()
        {
            if (session != IntPtr.Zero)
            {
                CloseVideo(session);
                session = IntPtr.Zero;
            }
        }

        [DllImport("GuardStudy.Capture.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int OpenVideo(string path, out IntPtr session, out int width, out int height, out long duration);
        [DllImport("GuardStudy.Capture.dll")] private static extern int ReadVideo(IntPtr session, long timestamp, [Out] byte[] pixels);
        [DllImport("GuardStudy.Capture.dll")] private static extern void CloseVideo(IntPtr session);
    }
}
