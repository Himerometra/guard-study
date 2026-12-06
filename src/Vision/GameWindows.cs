using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;

namespace GuardStudy.Vision
{
    public sealed class GameWindow
    {
        public IntPtr Handle { get; }
        public uint ProcessId { get; }
        public string ProcessName { get; }
        public string Title { get; }
        public GameWindow(IntPtr handle, uint processId, string processName, string title)
        { Handle = handle; ProcessId = processId; ProcessName = processName; Title = title; }
        public override string ToString() => ProcessName.Length > 0 ? $"{Title}  ·  {ProcessName}" : Title;
    }

    public readonly struct ClientArea
    {
        public readonly int Left, Top, Width, Height;
        public int Right => Left + Width;
        public int Bottom => Top + Height;
        public ClientArea(int left, int top, int width, int height)
        { Left = left; Top = top; Width = width; Height = height; }
    }

    public static class GameWindows
    {
        public static IReadOnlyList<GameWindow> Enumerate()
        {
            var windows = new List<GameWindow>();
            NativeWindow.EnumWindows((hwnd, unused) =>
            {
                if (!NativeWindow.IsWindowVisible(hwnd) || NativeWindow.IsCloaked(hwnd)) return true;
                NativeWindow.GetWindowThreadProcessId(hwnd, out uint processId);
                if (processId == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return true;
                var text = new StringBuilder(1024);
                NativeWindow.GetWindowText(hwnd, text, text.Capacity);
                if (text.Length == 0) return true;
                string processName = "";
                try { using (var process = System.Diagnostics.Process.GetProcessById((int)processId)) processName = process.ProcessName; }
                catch (ArgumentException) { return true; }
                catch (Win32Exception) { }
                windows.Add(new GameWindow(hwnd, processId, processName, text.ToString()));
                return true;
            }, IntPtr.Zero);
            return windows.OrderByDescending(w => string.Equals(w.ProcessName, "Arknights", StringComparison.OrdinalIgnoreCase))
                .ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static bool IsSameWindow(GameWindow selected) =>
            selected != null && NativeWindow.GetWindowThreadProcessId(selected.Handle, out uint id) != 0 &&
            id == selected.ProcessId;

        public static bool IsForeground(IntPtr game, IntPtr overlay)
        {
            if (!TryGetClient(game, out _)) return false;
            IntPtr foreground = NativeWindow.GetForegroundWindow();
            return foreground == game || (overlay != IntPtr.Zero && foreground == overlay);
        }

        public static bool TryGetClient(IntPtr handle, out ClientArea area)
        {
            area = default;
            if (handle == IntPtr.Zero || !NativeWindow.IsWindowVisible(handle) ||
                NativeWindow.IsIconic(handle) || NativeWindow.IsCloaked(handle)) return false;
            var point = new NativeWindow.Point();
            if (!NativeWindow.GetClientRect(handle, out var bounds) ||
                !NativeWindow.ClientToScreen(handle, ref point) ||
                bounds.Right < 64 || bounds.Bottom < 64 || bounds.Right > 8000 || bounds.Bottom > 8000) return false;
            area = new ClientArea(point.X, point.Y, bounds.Right, bounds.Bottom);
            return true;
        }
    }

    public static class WindowCapture
    {
        internal const string PendingFrameReason = "正在等待所选窗口的下一帧";
        private static volatile bool nativeAvailable = true;

        public static bool TryCapture(IntPtr target, out BitmapSource frame, out string reason)
        {
            frame = null;
            if (!GameWindows.TryGetClient(target, out var area))
            { reason = "所选窗口已关闭、隐藏或最小化"; return false; }

            int stride = checked(area.Width * 4);
            var pixels = new byte[checked(stride * area.Height)];
            string nativeError = null;
            if (nativeAvailable)
            {
                try
                {
                    int result = NativeWindow.CaptureClient(target, pixels, area.Width, area.Height);
                    if (result == 0)
                        return MakeFrame(area, pixels, stride, "Windows 图形捕获", out frame, out reason);
                    if (result == 1) { reason = PendingFrameReason; return false; }
                    nativeError = $"图形捕获 0x{result:X8}";
                }
                catch (DllNotFoundException) { nativeAvailable = false; }
                catch (EntryPointNotFoundException) { nativeAvailable = false; }
                catch (BadImageFormatException) { nativeAvailable = false; }
            }

            // Client-only fallback for ordinary Win32 windows. GPU windows may return no image.
            using (var bitmap = new System.Drawing.Bitmap(area.Width, area.Height, DrawingPixelFormat.Format32bppRgb))
            {
                using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                {
                    IntPtr dc = graphics.GetHdc();
                    bool printed;
                    try { printed = NativeWindow.PrintWindow(target, dc, 1); }
                    finally { graphics.ReleaseHdc(dc); }
                    if (!printed)
                    { reason = (nativeError ?? "图形捕获不可用") + "，客户区也未能返回图像"; return false; }
                }
                var data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, area.Width, area.Height),
                    ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < area.Height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
                }
                finally { bitmap.UnlockBits(data); }
            }
            return MakeFrame(area, pixels, stride, "PrintWindow 客户区", out frame, out reason);
        }

        public static void Close(IntPtr target)
        {
            if (nativeAvailable)
            {
                try { NativeWindow.CloseCapture(target); }
                catch (DllNotFoundException) { nativeAvailable = false; }
                catch (EntryPointNotFoundException) { nativeAvailable = false; }
            }
        }

        private static bool MakeFrame(ClientArea area, byte[] pixels, int stride, string method, out BitmapSource frame, out string reason)
        {
            int samples = 0;
            int lowest = 255, highest = 0;
            for (int y = 0; y < area.Height; y += Math.Max(1, area.Height / 30))
            for (int x = 0; x < area.Width; x += Math.Max(1, area.Width / 30))
            {
                int i = y * stride + 4 * x;
                int level = (pixels[i] + 2 * pixels[i + 1] + pixels[i + 2]) / 4;
                if (level > 12) samples++;
                lowest = Math.Min(level, lowest);
                highest = Math.Max(level, highest);
            }
            frame = null;
            if (samples < 4 || highest - lowest < 10)
            { reason = method + "返回空白，暂停识别"; return false; }
            frame = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            frame.Freeze();
            reason = method;
            return true;
        }
    }

    internal static class NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
        internal delegate bool EnumWindowProc(IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowProc callback, IntPtr param);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int size);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("GuardStudy.Capture.dll")] internal static extern int CaptureClient(IntPtr hwnd, [Out] byte[] pixels, int width, int height);
        [DllImport("GuardStudy.Capture.dll")] internal static extern void CloseCapture(IntPtr hwnd);
        internal static bool IsCloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, 14, out int value, sizeof(int)) == 0 && value != 0;
    }
}
