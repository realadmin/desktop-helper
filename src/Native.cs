using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DesktopHelper
{
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        // PER_MONITOR_AWARE_V2 = -4. Returns false on older Windows where
        // the entry point does not exist, so the caller can fall back to
        // SetProcessDPIAware. Must be called before any screen metrics
        // are read, otherwise mixed-scaling monitors skew screenshot
        // pixels versus cursor coordinates.
        public static bool TrySetPerMonitorAwareV2()
        {
            try
            {
                return SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private static void Send(INPUT[] inputs)
        {
            if (inputs.Length == 0) return;
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (sent != (uint)inputs.Length)
            {
                throw new Exception("SendInput failed, Win32 error " + Marshal.GetLastWin32Error());
            }
        }

        private static INPUT MouseInput(uint flags)
        {
            INPUT input = new INPUT();
            input.type = INPUT_MOUSE;
            input.u.mi.dwFlags = flags;
            return input;
        }

        private static INPUT KeyInput(ushort vk, ushort scan, uint flags)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.u.ki.wVk = vk;
            input.u.ki.wScan = scan;
            input.u.ki.dwFlags = flags;
            return input;
        }

        public static void MoveMouse(int x, int y)
        {
            if (!SetCursorPos(x, y))
            {
                throw new Exception("SetCursorPos failed, Win32 error " + Marshal.GetLastWin32Error());
            }
        }

        public static void Click(string button)
        {
            uint down;
            uint up;
            if (button == "right") { down = MOUSEEVENTF_RIGHTDOWN; up = MOUSEEVENTF_RIGHTUP; }
            else if (button == "middle") { down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; }
            else { down = MOUSEEVENTF_LEFTDOWN; up = MOUSEEVENTF_LEFTUP; }
            Send(new INPUT[] { MouseInput(down), MouseInput(up) });
        }

        // Press all keys in order, release in reverse order (for hotkeys).
        public static void SendVirtualKeys(int[] vks)
        {
            List<INPUT> inputs = new List<INPUT>();
            foreach (int vk in vks) inputs.Add(KeyInput((ushort)vk, 0, 0));
            for (int i = vks.Length - 1; i >= 0; i--)
            {
                inputs.Add(KeyInput((ushort)vks[i], 0, KEYEVENTF_KEYUP));
            }
            Send(inputs.ToArray());
        }

        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint MOUSEEVENTF_HWHEEL = 0x1000;

        // Held mouse buttons / keys (mouse_down, key_down). Tracked so
        // the emergency pause and a 30-second watchdog can always
        // release them; a client can never leave input stuck down.
        private static readonly object heldLock = new object();
        private static readonly Dictionary<string, DateTime> heldButtons = new Dictionary<string, DateTime>();
        private static readonly Dictionary<int, DateTime> heldKeys = new Dictionary<int, DateTime>();
        private const double MaxHoldSeconds = 30.0;

        private static void ButtonFlags(string button, out uint down, out uint up)
        {
            if (button == "right") { down = MOUSEEVENTF_RIGHTDOWN; up = MOUSEEVENTF_RIGHTUP; }
            else if (button == "middle") { down = MOUSEEVENTF_MIDDLEDOWN; up = MOUSEEVENTF_MIDDLEUP; }
            else { down = MOUSEEVENTF_LEFTDOWN; up = MOUSEEVENTF_LEFTUP; }
        }

        public static void MouseDown(string button)
        {
            uint down, up;
            ButtonFlags(button, out down, out up);
            Send(new INPUT[] { MouseInput(down) });
            lock (heldLock) { heldButtons[button] = DateTime.UtcNow; }
        }

        public static void MouseUp(string button)
        {
            uint down, up;
            ButtonFlags(button, out down, out up);
            Send(new INPUT[] { MouseInput(up) });
            lock (heldLock) { heldButtons.Remove(button); }
        }

        public static void KeyDown(int vk)
        {
            Send(new INPUT[] { KeyInput((ushort)vk, 0, 0) });
            lock (heldLock) { heldKeys[vk] = DateTime.UtcNow; }
        }

        public static void KeyUp(int vk)
        {
            Send(new INPUT[] { KeyInput((ushort)vk, 0, KEYEVENTF_KEYUP) });
            lock (heldLock) { heldKeys.Remove(vk); }
        }

        public static void ReleaseAllHeld()
        {
            List<string> buttons;
            List<int> keys;
            lock (heldLock)
            {
                buttons = new List<string>(heldButtons.Keys);
                keys = new List<int>(heldKeys.Keys);
                heldButtons.Clear();
                heldKeys.Clear();
            }
            foreach (string button in buttons)
            {
                uint down, up;
                ButtonFlags(button, out down, out up);
                try { Send(new INPUT[] { MouseInput(up) }); } catch { }
            }
            foreach (int vk in keys)
            {
                try { Send(new INPUT[] { KeyInput((ushort)vk, 0, KEYEVENTF_KEYUP) }); } catch { }
            }
        }

        private static void StartHoldWatchdog()
        {
            System.Threading.Thread thread = new System.Threading.Thread(delegate()
            {
                while (true)
                {
                    System.Threading.Thread.Sleep(1000);
                    List<string> expiredButtons = new List<string>();
                    List<int> expiredKeys = new List<int>();
                    lock (heldLock)
                    {
                        foreach (KeyValuePair<string, DateTime> kv in heldButtons)
                        {
                            if ((DateTime.UtcNow - kv.Value).TotalSeconds > MaxHoldSeconds)
                                expiredButtons.Add(kv.Key);
                        }
                        foreach (KeyValuePair<int, DateTime> kv in heldKeys)
                        {
                            if ((DateTime.UtcNow - kv.Value).TotalSeconds > MaxHoldSeconds)
                                expiredKeys.Add(kv.Key);
                        }
                    }
                    foreach (string button in expiredButtons)
                    {
                        Console.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                            " auto-released held mouse button " + button + " after " + MaxHoldSeconds + "s");
                        try { MouseUp(button); } catch { }
                    }
                    foreach (int vk in expiredKeys)
                    {
                        Console.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                            " auto-released held key " + vk + " after " + MaxHoldSeconds + "s");
                        try { KeyUp(vk); } catch { }
                    }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Drag with the button held, moving in small steps so apps see
        // a real drag path. Aborts (releasing the button) if paused.
        public static void Drag(int x1, int y1, int x2, int y2, string button, int durationMs)
        {
            MoveMouse(x1, y1);
            System.Threading.Thread.Sleep(60);
            MouseDown(button);
            try
            {
                int steps = Math.Max(10, durationMs / 16);
                for (int i = 1; i <= steps; i++)
                {
                    if (paused) throw new Exception("paused by local emergency hotkey Ctrl+Alt+Q");
                    ShowWorkingIndicator();
                    int x = x1 + (int)Math.Round((x2 - x1) * (double)i / steps);
                    int y = y1 + (int)Math.Round((y2 - y1) * (double)i / steps);
                    MoveMouse(x, y);
                    System.Threading.Thread.Sleep(Math.Max(1, durationMs / steps));
                }
                System.Threading.Thread.Sleep(60);
            }
            finally
            {
                MouseUp(button);
            }
        }

        // Scroll wheel: positive notches scroll up (or right when
        // horizontal), negative scroll down (or left). One notch is
        // the standard 120 wheel units.
        public static void Scroll(int notches, bool horizontal)
        {
            INPUT input = MouseInput(horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL);
            input.u.mi.mouseData = unchecked((uint)(notches * 120));
            Send(new INPUT[] { input });
        }

        // Working indicator: a red banner at the top center of every
        // monitor while remote input actions run (and for 2.5s after
        // the last one), so the person at the laptop can see control
        // is active and not interrupt by accident. Click-through,
        // never takes focus, excluded from screenshots where Windows
        // supports it (WDA_EXCLUDEFROMCAPTURE).
        private static volatile bool overlayStarted = false;
        private static DateTime lastInputUtc = DateTime.MinValue;
        private static readonly object overlayLock = new object();

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left; public int top; public int right; public int bottom; }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        // Physical monitor rectangles. Screen.AllScreens reports
        // DPI-scaled bounds in this process, which misplaced the
        // secondary monitor's banner onto the primary screen.
        private static List<Rectangle> PhysicalMonitorRects()
        {
            List<Rectangle> rects = new List<Rectangle>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                delegate(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)
                {
                    rects.Add(Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom));
                    return true;
                }, IntPtr.Zero);
            if (rects.Count == 0) rects.Add(Screen.PrimaryScreen.Bounds);
            return rects;
        }

        private class OverlayForm : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x20;       // WS_EX_TRANSPARENT (click-through)
                    cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                    cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW
                    return cp;
                }
            }
        }

        // v0.3.0: UI can turn the red banner off in Settings.
        public static volatile bool IndicatorEnabled = true;

        public static void ShowWorkingIndicator()
        {
            if (!IndicatorEnabled) return;
            lastInputUtc = DateTime.UtcNow;
            lock (overlayLock)
            {
                if (overlayStarted) return;
                overlayStarted = true;
            }
            System.Threading.Thread thread = new System.Threading.Thread(delegate()
            {
                List<Form> forms = new List<Form>();
                List<Rectangle> targets = new List<Rectangle>();
                foreach (Rectangle screenBounds in PhysicalMonitorRects())
                {
                    OverlayForm form = new OverlayForm();
                    form.FormBorderStyle = FormBorderStyle.None;
                    form.TopMost = true;
                    form.ShowInTaskbar = false;
                    form.AutoScaleMode = AutoScaleMode.None;
                    form.BackColor = Color.FromArgb(198, 32, 32);
                    form.Opacity = 0.94;
                    Label label = new Label();
                    label.Dock = DockStyle.Fill;
                    label.TextAlign = ContentAlignment.MiddleCenter;
                    label.ForeColor = Color.White;
                    label.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold);
                    label.Text = "Muse \u6b63\u5728\u64cd\u63a7\u952e\u76d8\u9f20\u6807\uff0c\u8bf7\u52ff\u64cd\u4f5c  \u00b7  Ctrl+Alt+Q \u7d27\u6025\u6682\u505c";
                    // Size the banner to the rendered text, not a fixed
                    // 640x46: at 150% display scaling the fixed box wrapped
                    // the text to two lines and clipped it (a 150%-scaling laptop,
                    // 2026-12-31). Measure in the form's own DPI context
                    // so any resolution/scaling fits on one line; if the
                    // screen is too narrow, grow the height for wrapping.
                    Size textSize;
                    using (Graphics g = Graphics.FromHwnd(form.Handle))
                    {
                        textSize = TextRenderer.MeasureText(g, label.Text, label.Font);
                    }
                    int maxWidth = screenBounds.Width - 40;
                    int width = Math.Min(maxWidth, textSize.Width + 48);
                    int textLines = (int)Math.Ceiling((textSize.Width + 48) / (double)width);
                    int height = textSize.Height * textLines + 24;
                    Rectangle target = new Rectangle(
                        screenBounds.X + (screenBounds.Width - width) / 2,
                        screenBounds.Y + 10, width, height);
                    form.Bounds = target;
                    targets.Add(target);
                    form.Controls.Add(label);
                    // Do not Show yet: the timer positions each banner
                    // first, then shows it, so there is no initial
                    // stacked flash on the primary screen.
                    IntPtr handle = form.Handle;
                    try { SetWindowDisplayAffinity(handle, 0x11); } catch { }
                    forms.Add(form);
                }
                System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
                timer.Interval = 200;
                timer.Tick += delegate(object sender, EventArgs e)
                {
                    bool show = (DateTime.UtcNow - lastInputUtc).TotalSeconds < 2.5;
                    for (int i = 0; i < forms.Count; i++)
                    {
                        Form form = forms[i];
                        if (show)
                        {
                            // Reassert physical position: WinForms DPI
                            // handling otherwise drags the secondary
                            // monitor's banner onto the primary screen.
                            Rectangle r = targets[i];
                            SetWindowPos(form.Handle, (IntPtr)(-1), r.X, r.Y,
                                r.Width, r.Height, 0x0010 | 0x0040);
                        }
                        if (form.Visible != show) form.Visible = show;
                    }
                };
                timer.Start();
                Application.Run();
            });
            thread.SetApartmentState(System.Threading.ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }

        // Emergency pause hotkey: Ctrl+Alt+Q on the physical keyboard
        // toggles Paused. While paused every remote action is refused
        // and an in-progress TypeText aborts between characters, so the
        // person at the laptop immediately regains sole control.
        // Injected (synthetic) key events are ignored, so a remote
        // client cannot trigger or release the pause itself.
        private static volatile bool paused = false;
        public static bool IsPaused { get { return paused; } }

        // v0.3.0: UI pause button + status callback + hook health.
        public static volatile bool HotkeyInstalled = false;
        public static Action<bool> PauseChanged;
        public static void SetPaused(bool value)
        {
            if (paused == value) return;
            paused = value;
            if (paused) { ReleaseAllHeld(); lastInputUtc = DateTime.MinValue; }
            Action<bool> cb = PauseChanged;
            if (cb != null) { try { cb(paused); } catch { } }
        }

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private static IntPtr hookHandle = IntPtr.Zero;
        private static LowLevelKeyboardProc hookProc;
        private static bool ctrlDown = false;
        private static bool altDown = false;
        private static bool qDown = false;

        private static IntPtr EmergencyHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                KBDLLHOOKSTRUCT data = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                bool injected = (data.flags & LLKHF_INJECTED) != 0;
                if (!injected)
                {
                    int msg = wParam.ToInt32();
                    bool down = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);
                    bool up = (msg == WM_KEYUP || msg == WM_SYSKEYUP);
                    uint vk = data.vkCode;
                    if (vk == 0x11 || vk == 0xA2 || vk == 0xA3) ctrlDown = down;
                    else if (vk == 0x12 || vk == 0xA4 || vk == 0xA5) altDown = down;
                    else if (vk == 0x51) // Q
                    {
                        if (up) qDown = false;
                        else if (down && ctrlDown && altDown && !qDown)
                        {
                            qDown = true;
                            SetPaused(!paused);
                            Console.WriteLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                                (paused
                                    ? " PAUSED by Ctrl+Alt+Q: remote control suspended. Press Ctrl+Alt+Q again to resume."
                                    : " RESUMED by Ctrl+Alt+Q: remote control active."));
                            return (IntPtr)1; // swallow the Q
                        }
                    }
                }
            }
            return CallNextHookEx(hookHandle, nCode, wParam, lParam);
        }

        public static void StartEmergencyHotkey()
        {
            StartHoldWatchdog();
            System.Threading.Thread thread = new System.Threading.Thread(delegate()
            {
                hookProc = EmergencyHookCallback;
                hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, hookProc, GetModuleHandle(null), 0);
                HotkeyInstalled = hookHandle != IntPtr.Zero;
                if (hookHandle == IntPtr.Zero)
                {
                    Console.WriteLine("WARNING: emergency hotkey Ctrl+Alt+Q could not be installed (Win32 error " +
                        Marshal.GetLastWin32Error() + "). Close this window to stop instead.");
                    return;
                }
                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
                UnhookWindowsHookEx(hookHandle);
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Type text via KEYEVENTF_UNICODE: no clipboard involved, works for
        // Chinese and other Unicode text. Enter/Tab use real virtual keys
        // because some apps ignore a Unicode newline.
        // Send one character per SendInput call with a short pause,
        // plus a longer pause every 10 characters: verified on real
        // hardware 2026-12-09 that one big batch of Unicode packets
        // gets mangled by the receiving app/IME (chars dropped or
        // repeated), a 263-char per-character stream at 3ms/char still
        // got mangled, while 10-char chunks with ~300ms between them
        // landed exactly.
        // Long text goes through the clipboard (owner-approved
        // 2026-12-09): synthetic per-character input has no delivery
        // acknowledgement and randomly drops a character in long
        // streams, worse under a Chinese IME. Previous clipboard
        // content is saved and restored around the paste.
        public static void PasteText(string text)
        {
            if (paused) throw new Exception("paused by local emergency hotkey Ctrl+Alt+Q");
            Dictionary<string, object> saved = null;
            Exception error = null;
            System.Threading.Thread sta = new System.Threading.Thread(delegate()
            {
                try
                {
                    IDataObject current = Clipboard.GetDataObject();
                    if (current != null)
                    {
                        saved = new Dictionary<string, object>();
                        foreach (string format in current.GetFormats())
                        {
                            try { saved[format] = current.GetData(format); }
                            catch { }
                        }
                    }
                    Clipboard.SetText(text);
                }
                catch (Exception ex) { error = ex; }
            });
            sta.SetApartmentState(System.Threading.ApartmentState.STA);
            sta.Start(); sta.Join();
            if (error != null) throw error;
            ShowWorkingIndicator();
            Send(new INPUT[] {
                KeyInput(0x11, 0, 0),
                KeyInput(0x56, 0, 0),
                KeyInput(0x56, 0, KEYEVENTF_KEYUP),
                KeyInput(0x11, 0, KEYEVENTF_KEYUP) });
            System.Threading.Thread.Sleep(400);
            System.Threading.Thread restore = new System.Threading.Thread(delegate()
            {
                try
                {
                    if (saved != null && saved.Count > 0)
                    {
                        DataObject data = new DataObject();
                        foreach (KeyValuePair<string, object> kv in saved)
                        {
                            if (kv.Value != null) data.SetData(kv.Key, kv.Value);
                        }
                        Clipboard.SetDataObject(data, true);
                    }
                    else
                    {
                        Clipboard.Clear();
                    }
                }
                catch { }
            });
            restore.SetApartmentState(System.Threading.ApartmentState.STA);
            restore.Start(); restore.Join();
        }

        public static void TypeText(string text)
        {
            if (text.Length > 80)
            {
                PasteText(text);
                return;
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (paused) throw new Exception("paused by local emergency hotkey Ctrl+Alt+Q");
                char c = text[i];
                INPUT[] pair;
                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    pair = new INPUT[] {
                        KeyInput(0x0D, 0, 0),
                        KeyInput(0x0D, 0, KEYEVENTF_KEYUP) };
                }
                else if (c == '\t')
                {
                    pair = new INPUT[] {
                        KeyInput(0x09, 0, 0),
                        KeyInput(0x09, 0, KEYEVENTF_KEYUP) };
                }
                else
                {
                    pair = new INPUT[] {
                        KeyInput(0, (ushort)c, KEYEVENTF_UNICODE),
                        KeyInput(0, (ushort)c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP) };
                }
                Send(pair);
                System.Threading.Thread.Sleep(15);
                if ((i + 1) % 10 == 0 && i + 1 < text.Length)
                {
                    ShowWorkingIndicator();
                    System.Threading.Thread.Sleep(500);
                }
            }
        }

        // Returns "pid<TAB>title" lines for visible windows with a title.
        public static string[] ListWindows()
        {
            List<string> result = new List<string>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (IsWindowVisible(hWnd))
                {
                    int len = GetWindowTextLength(hWnd);
                    if (len > 0)
                    {
                        StringBuilder sb = new StringBuilder(len + 1);
                        GetWindowText(hWnd, sb, sb.Capacity);
                        uint pid;
                        GetWindowThreadProcessId(hWnd, out pid);
                        result.Add(pid.ToString() + "\t" + sb.ToString());
                    }
                }
                return true;
            }, IntPtr.Zero);
            return result.ToArray();
        }
    }
}
