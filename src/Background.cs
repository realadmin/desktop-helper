// desktop-helper v0.4.0 background-first delivery channels.
//
// Windows has no public per-process key/mouse delivery API, so the
// non-preemptive routes are, in order: UIA patterns (UiAutomation.cs),
// window messages to a child HWND (this file), synthetic pen/touch
// pointer injection (this file), and only then SendInput under an
// explicit foreground lease (Native.cs). Background delivery never
// silently escalates to the foreground: it throws DeliveryException
// with a structured code instead.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DesktopHelper
{
    public class DeliveryException : Exception
    {
        public string Code;
        public DeliveryException(string code, string message)
            : base(message) { Code = code; }
    }

    // Tracks physical (non-injected) keyboard/mouse activity through
    // low-level hooks so foreground-lease actions can yield while the
    // person at the laptop is actively using it. Injected events
    // (ours included) carry LLMHF/LLKHF_INJECTED and are ignored.
    public static class UserActivity
    {
        private static DateTime lastPhysicalUtc = DateTime.UtcNow;
        private static volatile bool started = false;
        private static IntPtr kbHook = IntPtr.Zero;
        private static IntPtr mouseHook = IntPtr.Zero;
        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        private static HookProc kbProc;
        private static HookProc mouseProc;

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const uint INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLL { public uint vk; public uint scan; public uint flags; public uint time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MSLL { public int x; public int y; public uint mouseData; public uint flags; public uint time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int ptX; public int ptY; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint tid);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string name);

        private static IntPtr KbCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                KBDLL d = (KBDLL)Marshal.PtrToStructure(lParam, typeof(KBDLL));
                if ((d.flags & INJECTED) == 0 &&
                    DateTime.UtcNow > suppressUntilUtc)
                    lastPhysicalUtc = DateTime.UtcNow;
            }
            return CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        private static IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                MSLL d = (MSLL)Marshal.PtrToStructure(lParam, typeof(MSLL));
                if ((d.flags & INJECTED) == 0 &&
                    DateTime.UtcNow > suppressUntilUtc)
                    lastPhysicalUtc = DateTime.UtcNow;
            }
            return CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        public static void Start()
        {
            if (started) return;
            started = true;
            Thread t = new Thread(delegate()
            {
                kbProc = KbCallback;
                mouseProc = MouseCallback;
                kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, GetModuleHandle(null), 0);
                mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, GetModuleHandle(null), 0);
                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private static DateTime suppressUntilUtc = DateTime.MinValue;
        public static void NoteSynthetic()
        {
            suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
        }

        public static double IdleMs
        {
            get { return (DateTime.UtcNow - lastPhysicalUtc).TotalMilliseconds; }
        }

        // Throws user_active when the person used physical input within
        // thresholdMs. waitMs > 0 waits for an idle gap first.
        public static void GuardForeground(HelperConfig cfg, int waitMs)
        {
            if (cfg == null || !cfg.UserGuard) return;
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (true)
            {
                double idle = IdleMs;
                if (idle >= cfg.UserGuardMs) return;
                if (DateTime.UtcNow >= deadline)
                    throw new DeliveryException("user_active",
                        "user used physical keyboard/mouse " +
                        (int)idle + "ms ago (guard threshold " +
                        cfg.UserGuardMs + "ms); foreground action deferred");
                Thread.Sleep(100);
            }
        }
    }

    public static class Win32
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int x; public int y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int left; public int top; public int right; public int bottom; }

        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hwnd, ref POINT p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam,
            IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern IntPtr ChildWindowFromPointEx(IntPtr parent, POINT p, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr RealChildWindowFromPoint(IntPtr parent, POINT p);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);

        public const uint GA_ROOT = 2;

        public static string Title(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, 512);
            return sb.ToString();
        }

        public static string ClassName(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hwnd, sb, 256);
            return sb.ToString();
        }

        public static string ProcessName(IntPtr hwnd)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            try { return Process.GetProcessById((int)pid).ProcessName; }
            catch { return ""; }
        }

        public static IntPtr RootOf(IntPtr hwnd)
        {
            IntPtr root = GetAncestor(hwnd, GA_ROOT);
            return root != IntPtr.Zero ? root : hwnd;
        }

        public static IntPtr FindWindowByTitle(string needle)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hwnd)) return true;
                if (Title(hwnd).IndexOf(needle,
                    StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static IntPtr FindChildByClass(IntPtr parent, string className)
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(parent, delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (ClassName(hwnd) == className)
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static Dictionary<string, object> CursorAndForeground()
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            POINT p;
            GetCursorPos(out p);
            Dictionary<string, object> cursor = new Dictionary<string, object>();
            cursor["x"] = p.x; cursor["y"] = p.y;
            d["cursor"] = cursor;
            IntPtr fg = GetForegroundWindow();
            d["foreground_title"] = fg == IntPtr.Zero ? "" : Title(fg);
            d["foreground_hwnd"] = fg.ToInt64();
            return d;
        }
    }

    // Window-message delivery to a child HWND. Effective for classic
    // Win32/WinForms controls even when the window is background or
    // occluded; silently discarded by Chromium DOM, UWP, GTK,
    // terminals and DirectInput games, so those are refused up front
    // instead of pretending success.
    public static class PostMessageChannel
    {
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_MBUTTONDOWN = 0x0207;
        private const uint WM_MBUTTONUP = 0x0208;
        private const uint WM_MOUSEWHEEL = 0x020A;
        private const uint WM_MOUSEHWHEEL = 0x020E;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const uint WM_CHAR = 0x0102;
        private const uint BM_GETCHECK = 0x00F0;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        private static readonly string[] DiscardProcesses = {
            "chrome", "msedge", "brave", "opera", "vivaldi", "arc",
            "code", "discord", "slack", "teams", "ms-teams", "spotify",
            "applicationframehost", "windowsterminal", "conhost",
            "openconsole", "wechat", "weixin", "qq", "telegram"
        };
        private static readonly string[] DiscardClasses = {
            "Chrome_RenderWidgetHostHWND", "ApplicationFrameWindow",
            "Windows.UI.Core.CoreWindow", "gdkWindowToplevel",
            "CASCADIA_HOSTING_WINDOW_CLASS"
        };

        public static string DiscardReason(IntPtr root)
        {
            string proc = Win32.ProcessName(root).ToLowerInvariant();
            foreach (string d in DiscardProcesses)
                if (proc == d)
                    return "process " + proc +
                        " discards posted window messages";
            string cls = Win32.ClassName(root);
            foreach (string d in DiscardClasses)
                if (cls == d)
                    return "window class " + cls +
                        " discards posted window messages";
            return null;
        }

        private static IntPtr Pack(int x, int y)
        {
            return new IntPtr((y << 16) | (x & 0xFFFF));
        }

        // Resolve the deepest child at a screen point within root.
        private static IntPtr ChildAt(IntPtr root, int screenX, int screenY,
            out int clientX, out int clientY)
        {
            Win32.POINT p;
            p.x = screenX; p.y = screenY;
            IntPtr child = Win32.RealChildWindowFromPoint(root, p);
            if (child == IntPtr.Zero) child = root;
            Win32.POINT c;
            c.x = screenX; c.y = screenY;
            Win32.ScreenToClient(child, ref c);
            clientX = c.x; clientY = c.y;
            return child;
        }

        public static Dictionary<string, object> Click(
            IntPtr root, int x, int y, string button, bool dbl)
        {
            string discard = DiscardReason(root);
            if (discard != null)
                throw new DeliveryException("background_unavailable", discard);
            int cx, cy;
            IntPtr child = ChildAt(root, x, y, out cx, out cy);
            string childClass = Win32.ClassName(child);
            foreach (string d in DiscardClasses)
                if (childClass == d)
                    throw new DeliveryException("background_unavailable",
                        "child window class " + d +
                        " discards posted window messages");
            IntPtr before;
            bool hasCheck = Win32.SendMessageTimeout(child, BM_GETCHECK,
                IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 300,
                out before) != IntPtr.Zero;
            uint down = button == "right" ? WM_RBUTTONDOWN :
                button == "middle" ? WM_MBUTTONDOWN : WM_LBUTTONDOWN;
            uint up = button == "right" ? WM_RBUTTONUP :
                button == "middle" ? WM_MBUTTONUP : WM_LBUTTONUP;
            IntPtr mk = new IntPtr(button == "right" ? 0x0002 :
                button == "middle" ? 0x0010 : 0x0001);
            int clicks = dbl ? 2 : 1;
            for (int i = 0; i < clicks; i++)
            {
                Win32.PostMessage(child, WM_MOUSEMOVE, IntPtr.Zero, Pack(cx, cy));
                Win32.PostMessage(child, down, mk, Pack(cx, cy));
                Thread.Sleep(40);
                Win32.PostMessage(child, up, IntPtr.Zero, Pack(cx, cy));
                if (dbl) Thread.Sleep(60);
            }
            Thread.Sleep(120);
            bool verified = false;
            if (hasCheck)
            {
                IntPtr after;
                if (Win32.SendMessageTimeout(child, BM_GETCHECK,
                    IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 300,
                    out after) != IntPtr.Zero)
                    verified = after != before;
            }
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "postmessage";
            r["target_hwnd"] = child.ToInt64();
            r["target_class"] = childClass;
            r["verified"] = verified;
            return r;
        }

        public static Dictionary<string, object> Scroll(
            IntPtr root, int x, int y, int notches, bool horizontal)
        {
            string discard = DiscardReason(root);
            if (discard != null)
                throw new DeliveryException("background_unavailable", discard);
            int cx, cy;
            IntPtr child = ChildAt(root, x, y, out cx, out cy);
            // WM_MOUSEWHEEL lParam is screen coordinates.
            IntPtr wParam = new IntPtr((notches * 120) << 16);
            Win32.PostMessage(child,
                horizontal ? WM_MOUSEHWHEEL : WM_MOUSEWHEEL,
                wParam, Pack(x, y));
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "postmessage";
            r["target_hwnd"] = child.ToInt64();
            r["verified"] = false;
            return r;
        }

        // Keyboard focus child of the target thread, else the root.
        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize; public uint flags;
            public IntPtr hwndActive; public IntPtr hwndFocus;
            public IntPtr hwndCapture; public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize; public IntPtr hwndCaret;
            public Win32.RECT rcCaret;
        }
        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO info);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint code, uint mapType);

        private static IntPtr FocusChild(IntPtr root)
        {
            uint pid;
            uint tid = GetWindowThreadProcessId(root, out pid);
            GUITHREADINFO info = new GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(tid, ref info) &&
                info.hwndFocus != IntPtr.Zero)
                return info.hwndFocus;
            return root;
        }

        public static Dictionary<string, object> TypeText(
            IntPtr root, string text)
        {
            string discard = DiscardReason(root);
            if (discard != null)
                throw new DeliveryException("background_unavailable", discard);
            IntPtr child = FocusChild(root);
            string before = Win32.Title(child);
            foreach (char c in text)
            {
                if (c == '\r' || c == '\n')
                {
                    Win32.PostMessage(child, WM_KEYDOWN,
                        new IntPtr(0x0D), new IntPtr(0x001C0001));
                    Win32.PostMessage(child, WM_CHAR,
                        new IntPtr('\r'), new IntPtr(0x001C0001));
                    Win32.PostMessage(child, WM_KEYUP,
                        new IntPtr(0x0D), new IntPtr(unchecked((int)0xC01C0001)));
                }
                else
                {
                    Win32.PostMessage(child, WM_CHAR,
                        new IntPtr(c), new IntPtr(1));
                }
            }
            Thread.Sleep(150);
            string after = Win32.Title(child);
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "postmessage";
            r["target_hwnd"] = child.ToInt64();
            r["target_class"] = Win32.ClassName(child);
            r["chars"] = text.Length;
            r["verified"] = after.Length > before.Length &&
                after.IndexOf(text.Trim(), StringComparison.Ordinal) >= 0;
            return r;
        }

        public static Dictionary<string, object> Hotkey(
            IntPtr root, int[] vks)
        {
            string discard = DiscardReason(root);
            if (discard != null)
                throw new DeliveryException("background_unavailable", discard);
            IntPtr child = FocusChild(root);
            foreach (int vk in vks)
            {
                uint scan = MapVirtualKey((uint)vk, 0);
                Win32.PostMessage(child, WM_KEYDOWN, new IntPtr(vk),
                    new IntPtr((int)((scan << 16) | 1)));
            }
            for (int i = vks.Length - 1; i >= 0; i--)
            {
                uint scan = MapVirtualKey((uint)vks[i], 0);
                Win32.PostMessage(child, WM_KEYUP, new IntPtr(vks[i]),
                    new IntPtr(unchecked((int)(0xC0000000 |
                        (scan << 16) | 1))));
            }
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "postmessage";
            r["target_hwnd"] = child.ToInt64();
            r["verified"] = false;
            r["note"] = "posted key messages do not update modifier " +
                "state; combinations relying on GetKeyState may not fire";
            return r;
        }
    }

    // Synthetic pen pointer injection: an independent pointer stream
    // that does not move the physical mouse cursor. Hit-testing is by
    // screen coordinate, so the target point must be visible and
    // topmost; occluded targets are refused, never mis-clicked.
    public static class SyntheticPointer
    {
        private const uint PT_PEN = 3;
        private const uint POINTER_FLAG_NEW = 0x00000001;
        private const uint POINTER_FLAG_INRANGE = 0x00000002;
        private const uint POINTER_FLAG_INCONTACT = 0x00000004;
        private const uint POINTER_FLAG_PRIMARY = 0x00002000;
        private const uint POINTER_FLAG_DOWN = 0x00010000;
        private const uint POINTER_FLAG_UPDATE = 0x00020000;
        private const uint POINTER_FLAG_UP = 0x00040000;
        private const uint PEN_MASK_PRESSURE = 0x00000001;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINTER_INFO
        {
            public uint pointerType;
            public uint pointerId;
            public uint frameId;
            public uint pointerFlags;
            public IntPtr sourceDevice;
            public IntPtr hwndTarget;
            public Win32.POINT ptPixelLocation;
            public Win32.POINT ptHimetricLocation;
            public Win32.POINT ptPixelLocationRaw;
            public Win32.POINT ptHimetricLocationRaw;
            public uint dwTime;
            public uint historyCount;
            public int inputData;
            public uint dwKeyStates;
            public ulong performanceCount;
            public uint buttonChangeType;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINTER_PEN_INFO
        {
            public POINTER_INFO pointerInfo;
            public uint penFlags;
            public uint penMask;
            public uint pressure;
            public uint rotation;
            public int tiltX;
            public int tiltY;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct POINTER_TYPE_INFO
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(8)] public POINTER_PEN_INFO penInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateSyntheticPointerDevice(
            uint pointerType, uint maxCount, uint feedbackMode);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool InjectSyntheticPointerInput(
            IntPtr device, POINTER_TYPE_INFO[] info, uint count);
        [DllImport("user32.dll")]
        private static extern void DestroySyntheticPointerDevice(IntPtr device);

        private static IntPtr device = IntPtr.Zero;
        private static readonly object deviceLock = new object();
        private static uint frameCounter = 0;

        private static IntPtr Device()
        {
            lock (deviceLock)
            {
                if (device == IntPtr.Zero)
                {
                    // POINTER_FEEDBACK_DEFAULT = 1
                    device = CreateSyntheticPointerDevice(PT_PEN, 1, 1);
                    if (device == IntPtr.Zero)
                        throw new DeliveryException("background_unavailable",
                            "CreateSyntheticPointerDevice failed, Win32 " +
                            "error " + Marshal.GetLastWin32Error());
                }
                return device;
            }
        }

        private static void Inject(uint flags, int x, int y)
        {
            POINTER_TYPE_INFO info = new POINTER_TYPE_INFO();
            info.type = PT_PEN;
            info.penInfo.pointerInfo.pointerType = PT_PEN;
            info.penInfo.pointerInfo.pointerId = 0;
            info.penInfo.pointerInfo.frameId = ++frameCounter;
            info.penInfo.pointerInfo.pointerFlags = flags;
            info.penInfo.pointerInfo.ptPixelLocation.x = x;
            info.penInfo.pointerInfo.ptPixelLocation.y = y;
            info.penInfo.penMask = PEN_MASK_PRESSURE;
            info.penInfo.pressure = 512;
            POINTER_TYPE_INFO[] arr = new POINTER_TYPE_INFO[] { info };
            if (!InjectSyntheticPointerInput(Device(), arr, 1))
                throw new DeliveryException("background_unavailable",
                    "InjectSyntheticPointerInput failed, Win32 error " +
                    Marshal.GetLastWin32Error());
        }

        // When expectedRoot is given, the point must hit-test to that
        // window; otherwise the synthetic tap would land on whatever
        // occludes it.
        public static void CheckVisible(int x, int y, IntPtr expectedRoot)
        {
            if (expectedRoot == IntPtr.Zero) return;
            Win32.POINT p;
            p.x = x; p.y = y;
            IntPtr hit = Win32.WindowFromPoint(p);
            if (hit == IntPtr.Zero || Win32.RootOf(hit) != expectedRoot)
                throw new DeliveryException("background_unavailable",
                    "target point " + x + "," + y + " is occluded by '" +
                    (hit == IntPtr.Zero ? "" : Win32.Title(Win32.RootOf(hit))) +
                    "'; synthetic pointer would mis-click");
        }

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        // Synthetic pointer promotion can drag the system cursor to
        // the tap point on some Windows builds (measured 2026-12-31);
        // save and restore it so the user's cursor ends where it was.
        private static Win32.POINT SaveCursor()
        {
            Win32.POINT p;
            Win32.GetCursorPos(out p);
            UserActivity.NoteSynthetic();
            return p;
        }

        private static void RestoreCursor(Win32.POINT p)
        {
            UserActivity.NoteSynthetic();
            SetCursorPos(p.x, p.y);
        }

        public static Dictionary<string, object> Tap(
            int x, int y, IntPtr expectedRoot, bool dbl)
        {
            CheckVisible(x, y, expectedRoot);
            Win32.POINT saved = SaveCursor();
            int taps = dbl ? 2 : 1;
            for (int i = 0; i < taps; i++)
            {
                Inject(POINTER_FLAG_NEW | POINTER_FLAG_INRANGE |
                    POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY |
                    POINTER_FLAG_DOWN, x, y);
                Thread.Sleep(60);
                Inject(POINTER_FLAG_INRANGE | POINTER_FLAG_PRIMARY |
                    POINTER_FLAG_UP, x, y);
                Thread.Sleep(40);
                Inject(0, x, y); // pen leaves range
                if (dbl) Thread.Sleep(80);
            }
            Thread.Sleep(350);
            RestoreCursor(saved);
            Thread.Sleep(150);
            RestoreCursor(saved);
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "synthetic_pointer";
            r["verified"] = false;
            return r;
        }

        public static Dictionary<string, object> Drag(
            int x1, int y1, int x2, int y2, IntPtr expectedRoot,
            int durationMs)
        {
            CheckVisible(x1, y1, expectedRoot);
            Win32.POINT saved = SaveCursor();
            Inject(POINTER_FLAG_NEW | POINTER_FLAG_INRANGE |
                POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY |
                POINTER_FLAG_DOWN, x1, y1);
            try
            {
                int steps = Math.Max(10, durationMs / 16);
                for (int i = 1; i <= steps; i++)
                {
                    if (Native.IsPaused)
                        throw new Exception(
                            "paused by local emergency hotkey Ctrl+Alt+Q");
                    int x = x1 + (int)Math.Round((x2 - x1) * (double)i / steps);
                    int y = y1 + (int)Math.Round((y2 - y1) * (double)i / steps);
                    Inject(POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT |
                        POINTER_FLAG_PRIMARY | POINTER_FLAG_UPDATE, x, y);
                    Thread.Sleep(Math.Max(1, durationMs / steps));
                }
            }
            finally
            {
                Inject(POINTER_FLAG_INRANGE | POINTER_FLAG_PRIMARY |
                    POINTER_FLAG_UP, x2, y2);
                Thread.Sleep(40);
                Inject(0, x2, y2);
                Thread.Sleep(350);
                RestoreCursor(saved);
                Thread.Sleep(150);
                RestoreCursor(saved);
            }
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["delivery_mode"] = "synthetic_pointer";
            r["verified"] = false;
            return r;
        }

        // Touch swipe as scroll: finger moves opposite to content.
        public static Dictionary<string, object> SwipeScroll(
            int x, int y, int notches, bool horizontal, IntPtr expectedRoot)
        {
            int dist = Math.Min(600, Math.Abs(notches) * 120);
            int dx = horizontal ? (notches > 0 ? -dist : dist) : 0;
            int dy = horizontal ? 0 : (notches > 0 ? dist : -dist);
            Dictionary<string, object> r = Drag(x, y, x + dx, y + dy,
                expectedRoot, 300);
            r["note"] = "synthetic pen swipe";
            return r;
        }
    }
}
