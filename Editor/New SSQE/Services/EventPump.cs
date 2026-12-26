using OpenTK.Windowing.Desktop;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace New_SSQE.Services
{
    /// <summary>
    /// Handles window messages on Windows for a limited time per frame.
    /// GLFW keeps reading messages until none are left, but when another program keeps the PC busy a single mouse move can take
    /// longer to read than the mouse takes to send the next one, so GLFW may not return for seconds and nothing gets drawn.
    /// </summary>
    internal static unsafe class EventPump
    {
        private const uint PM_REMOVE = 1;
        private const uint WM_QUIT = 0x0012;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public nint hwnd;
            public uint message;
            public nint wParam;
            public nint lParam;
            public uint time;
            public int x;
            public int y;
            public uint lPrivate;
        }

        [DllImport("user32.dll")]
        private static extern int PeekMessageW(MSG* message, nint hwnd, uint filterMin, uint filterMax, uint remove);
        [DllImport("user32.dll")]
        private static extern int TranslateMessage(MSG* message);
        [DllImport("user32.dll")]
        private static extern nint DispatchMessageW(MSG* message);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint period);

        // OpenTK stores exceptions thrown by window events and only rethrows them from its own event loop
        private static readonly Action? rethrowExceptions = typeof(NativeWindow)
            .GetMethod("RethrowCallbackExceptionsIfNeeded", BindingFlags.NonPublic | BindingFlags.Static)?
            .CreateDelegate<Action>();

        public static bool Supported => OperatingSystem.IsWindows() && rethrowExceptions != null;

        /// <summary>
        /// Handles waiting messages until none are left or the time limit has passed, leaving the rest for the next frame
        /// </summary>
        /// <returns>False if the application was asked to quit</returns>
        public static bool Process(double maxMilliseconds)
        {
            long start = Stopwatch.GetTimestamp();
            bool running = true;
            MSG message;

            while (PeekMessageW(&message, 0, 0, 0, PM_REMOVE) != 0)
            {
                if (message.message == WM_QUIT)
                    running = false;
                else
                {
                    TranslateMessage(&message);
                    DispatchMessageW(&message);
                }

                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= maxMilliseconds)
                    break;
            }

            rethrowExceptions?.Invoke();
            return running;
        }
    }
}
