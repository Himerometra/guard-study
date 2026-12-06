using System;
using System.Runtime.InteropServices;
using GuardStudy.Vision;

namespace GuardStudy.Desktop
{
    internal sealed class TargetWindowEvents : IDisposable
    {
        private const uint Foreground = 0x0003;
        private const uint LocationChange = 0x800B;
        private const uint OutOfContext = 0;
        private readonly Action onChange;
        private readonly WinEventCallback callback;
        private IntPtr target, focusHook, locationHook;

        internal TargetWindowEvents(Action onChange)
        {
            this.onChange = onChange;
            callback = OnEvent;
        }

        internal void Watch(GameWindow window)
        {
            if ((window?.Handle ?? IntPtr.Zero) == target) return;
            Dispose();
            if (window == null) return;
            target = window.Handle;
            focusHook = SetWinEventHook(Foreground, Foreground, IntPtr.Zero, callback, 0, 0, OutOfContext);
            locationHook = SetWinEventHook(LocationChange, LocationChange, IntPtr.Zero, callback, window.ProcessId, 0, OutOfContext);
        }

        private void OnEvent(IntPtr hook, uint kind, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
        {
            if (hook == focusHook || (hook == locationHook && hwnd == target && objectId == 0 && childId == 0))
                onChange();
        }

        public void Dispose()
        {
            if (focusHook != IntPtr.Zero) UnhookWinEvent(focusHook);
            if (locationHook != IntPtr.Zero) UnhookWinEvent(locationHook);
            target = focusHook = locationHook = IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void WinEventCallback(IntPtr hook, uint kind, IntPtr hwnd, int objectId, int childId, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventCallback callback, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);
    }
}
