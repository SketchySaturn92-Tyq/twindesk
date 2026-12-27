using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TwinDesk
{
    // Call only on a foreground change or a potential crossing. Nothing is
    // subscribed, captured, logged, or retained between checks. Full-screen
    // video and presentations intentionally receive the same protection.
    internal static class GameGuard
    {
        const uint QueryLimitedInformation = 0x1000;
        const int ExtendedFrameBounds = 9, D3dFullscreen = 3;

        static readonly string[] GameFolders = {
            @"\steamapps\common\", @"\Epic Games\", @"\XboxGames\", @"\GOG Games\",
            @"\Origin Games\", @"\EA Games\", @"\Riot Games\", @"\Rockstar Games\",
            @"\WeGameApps\", @"\Tencent Games\", @"\腾讯游戏\", @"\网络游戏\",
            @"\单机游戏\", @"\游戏\", @"\Games\"
        };

        internal static bool GamePath(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            path = path.Replace('/', '\\');
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            if (path.EndsWith("-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith("-Win32-Shipping.exe", StringComparison.OrdinalIgnoreCase)) return true;

            // The Epic launcher and editor share an install root with games.
            if (path.IndexOf(@"\Epic Games\Launcher\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                path.EndsWith(@"\UnrealEditor.exe", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(@"\EpicGamesLauncher.exe", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(@"\RiotClientServices.exe", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(@"\steam.exe", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string folder in GameFolders)
                if (path.IndexOf(folder, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        internal static bool CoversMonitor(Rectangle frame, Rectangle monitor)
        {
            // Compare against the entire display, never its taskbar-reduced work area.
            return monitor.Width > 0 && monitor.Height > 0 && frame.Contains(monitor);
        }

        static bool IsShell(IntPtr window)
        {
            if (window == GetShellWindow() || window == GetDesktopWindow()) return true;
            var name = new StringBuilder(80);
            if (GetClassName(window, name, name.Capacity) == 0) return false;
            switch (name.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                case "NotifyIconOverflowWindow":
                case "TopLevelWindowForOverflowXamlIsland":
                    return true;
                default:
                    return false;
            }
        }

        static bool FromGameFolder(uint pid)
        {
            IntPtr process = OpenProcess(QueryLimitedInformation, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                int capacity = 512;
                var path = new StringBuilder(capacity);
                if (!QueryFullProcessImageName(process, 0, path, ref capacity))
                {
                    if (Marshal.GetLastWin32Error() != 122) return false; // insufficient buffer
                    capacity = 32768;
                    path = new StringBuilder(capacity);
                    if (!QueryFullProcessImageName(process, 0, path, ref capacity)) return false;
                }
                return GamePath(path.ToString());
            }
            finally { CloseHandle(process); }
        }

        public static string Reason(bool testPointer)
        {
            IntPtr window = GetForegroundWindow();
            uint pid;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0 ||
                pid == GetCurrentProcessId() || IsShell(window)) return null;

            // QUNS_BUSY also covers general presentation settings, so test only
            // exclusive Direct3D here and detect borderless windows separately.
            int state;
            if (SHQueryUserNotificationState(out state) == 0 && state == D3dFullscreen)
                return "独占全屏";

            NativeRect frame;
            if (!IsIconic(window) && IsWindowVisible(window) &&
                ((DwmGetWindowAttribute(window, ExtendedFrameBounds, out frame, 16) == 0 &&
                  frame.Right > frame.Left && frame.Bottom > frame.Top) || GetWindowRect(window, out frame)) &&
                CoversMonitor(frame.Rect, Screen.FromHandle(window).Bounds) &&
                !(IsZoomed(window)&&(GetWindowLong(window,-16)&0x00C00000)==0x00C00000))
                return "前台应用全屏";

            if (testPointer)
            {
                CursorInfo cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
                if (GetCursorInfo(ref cursor) && cursor.Flags == 0) return "鼠标指针已隐藏";
                NativeRect clip;
                if (GetClipCursor(out clip) && !clip.Rect.Contains(SystemInformation.VirtualScreen))
                    return "鼠标活动范围受限";
            }
            return FromGameFolder(pid) ? "前台疑似游戏" : null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Rect { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CursorInfo { public int Size, Flags; public IntPtr Handle; public Point Position; }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr window, StringBuilder text, int count);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr window,int index);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] static extern bool GetClipCursor(out NativeRect clip);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect rect, int size);
        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);
    }
}
