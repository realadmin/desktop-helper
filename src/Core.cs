// desktop-helper v0.4.0 core: config, TCP JSON server, action dispatch
// with background-first delivery routing (see Background.cs).
// Protocol and behaviour are intentionally identical to v0.2.16
// (helper.ps1): one JSON line per connection, params nested, identity =
// source Tailscale IP matched against config.json allowlist, config
// re-read on every connection, same log line format.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DesktopHelper
{
    public class ClientEntry
    {
        public string Name = "";
        public string Ip = "";
        public bool Enabled = true;
        public string Created = "";
    }

    public class HelperConfig
    {
        public int Port = 47821;
        public string BindIp = "";
        public List<ClientEntry> Clients = new List<ClientEntry>();
        public bool CloseToTray = true;
        public bool Indicator = true;
        public bool BackgroundFirst = true;
        public bool UserGuard = true;
        public int UserGuardMs = 1500;
    }

    public class ActivityItem
    {
        public DateTime Time;
        public string Client = "";
        public string Source = "";
        public string Action = "";
        public string Result = "";
        public string Channel = "";
    }

    public static class Paths
    {
        public static string Dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        public static string Config { get { return Path.Combine(Dir, "config.json"); } }
        public static string Log { get { return Path.Combine(Dir, "helper.log"); } }
        public static string StopFlag { get { return Path.Combine(Dir, "stop.flag"); } }
    }

    public static class ConfigStore
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static bool Exists { get { return File.Exists(Paths.Config); } }

        public static HelperConfig Load()
        {
            HelperConfig cfg = new HelperConfig();
            if (!Exists) return cfg;
            string raw = File.ReadAllText(Paths.Config, Encoding.UTF8);
            Dictionary<string, object> root =
                Json.Deserialize<Dictionary<string, object>>(raw);
            if (root == null) return cfg;
            object v;
            if (root.TryGetValue("port", out v) && v != null)
                cfg.Port = Convert.ToInt32(v);
            if (root.TryGetValue("bind_ip", out v) && v != null)
                cfg.BindIp = Convert.ToString(v);
            if (root.TryGetValue("clients", out v) && v is System.Collections.ArrayList)
            {
                foreach (object item in (System.Collections.ArrayList)v)
                {
                    Dictionary<string, object> e = item as Dictionary<string, object>;
                    if (e == null) continue;
                    ClientEntry c = new ClientEntry();
                    object f;
                    if (e.TryGetValue("name", out f) && f != null) c.Name = Convert.ToString(f);
                    if (e.TryGetValue("tailnet_ip", out f) && f != null) c.Ip = Convert.ToString(f).Trim();
                    if (e.TryGetValue("enabled", out f) && f != null) c.Enabled = Convert.ToBoolean(f);
                    if (e.TryGetValue("created", out f) && f != null) c.Created = Convert.ToString(f);
                    if (c.Ip.Length > 0) cfg.Clients.Add(c);
                }
            }
            if (root.TryGetValue("ui", out v) && v is Dictionary<string, object>)
            {
                Dictionary<string, object> ui = (Dictionary<string, object>)v;
                object f;
                if (ui.TryGetValue("close_to_tray", out f) && f != null)
                    cfg.CloseToTray = Convert.ToBoolean(f);
                if (ui.TryGetValue("indicator", out f) && f != null)
                    cfg.Indicator = Convert.ToBoolean(f);
                if (ui.TryGetValue("background_first", out f) && f != null)
                    cfg.BackgroundFirst = Convert.ToBoolean(f);
                if (ui.TryGetValue("user_guard", out f) && f != null)
                    cfg.UserGuard = Convert.ToBoolean(f);
                if (ui.TryGetValue("user_guard_ms", out f) && f != null)
                    cfg.UserGuardMs = Convert.ToInt32(f);
            }
            return cfg;
        }

        public static void Save(HelperConfig cfg)
        {
            List<object> clients = new List<object>();
            foreach (ClientEntry c in cfg.Clients)
            {
                Dictionary<string, object> e = new Dictionary<string, object>();
                e["name"] = c.Name;
                e["tailnet_ip"] = c.Ip;
                e["enabled"] = c.Enabled;
                if (c.Created.Length > 0) e["created"] = c.Created;
                clients.Add(e);
            }
            Dictionary<string, object> ui = new Dictionary<string, object>();
            ui["close_to_tray"] = cfg.CloseToTray;
            ui["indicator"] = cfg.Indicator;
            ui["background_first"] = cfg.BackgroundFirst;
            ui["user_guard"] = cfg.UserGuard;
            ui["user_guard_ms"] = cfg.UserGuardMs;
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["port"] = cfg.Port;
            root["bind_ip"] = cfg.BindIp;
            root["clients"] = clients;
            root["ui"] = ui;
            string tmp = Paths.Config + ".tmp";
            File.WriteAllText(tmp, Json.Serialize(root), new UTF8Encoding(false));
            if (File.Exists(Paths.Config)) File.Replace(tmp, Paths.Config, null);
            else File.Move(tmp, Paths.Config);
        }

        public static bool IsTailnetIp(string ip)
        {
            IPAddress addr;
            if (!IPAddress.TryParse(ip, out addr)) return false;
            byte[] b = addr.GetAddressBytes();
            if (b.Length != 4) return false;
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        public static List<string> TailnetAddresses()
        {
            List<string> found = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation ua in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                            IsTailnetIp(ua.Address.ToString()))
                            found.Add(ua.Address.ToString());
                    }
                }
            }
            catch { }
            return found;
        }
    }

    public class HelperServer
    {
        public const string Version = "0.4.0";
        private const int MaxRequestChars = 1048576;
        private const int MaxTypeChars = 10000;

        private TcpListener listener;
        private Thread thread;
        private volatile bool running;
        private readonly object logLock = new object();
        private readonly JavaScriptSerializer json = new JavaScriptSerializer();

        public string BindIp { get; private set; }
        public int Port { get; private set; }
        public string LastError { get; private set; }
        public bool IsRunning { get { return running; } }
        public DateTime StartedAt { get; private set; }

        // Extra log detail for ui_* actions (target element name).
        private string logSuffix = "";
        public event Action<ActivityItem> Activity;
        public event Action StateChanged;

        public List<ActivityItem> Recent = new List<ActivityItem>();
        public Dictionary<string, DateTime> LastSeen =
            new Dictionary<string, DateTime>();

        public HelperServer()
        {
            json.MaxJsonLength = int.MaxValue;
            SeedRecentFromLog();
        }

        private void SeedRecentFromLog()
        {
            try
            {
                if (!File.Exists(Paths.Log)) return;
                string[] lines = File.ReadAllLines(Paths.Log, Encoding.UTF8);
                Regex rx = new Regex(
                    @"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}) client=(\S+) source=(\S+) action=(\S+) result=(\S+)(?: via=(\S+))?");
                for (int i = Math.Max(0, lines.Length - 200); i < lines.Length; i++)
                {
                    Match m = rx.Match(lines[i]);
                    if (!m.Success) continue;
                    ActivityItem a = new ActivityItem();
                    DateTime t;
                    if (!DateTime.TryParse(m.Groups[1].Value, out t)) continue;
                    a.Time = t; a.Client = m.Groups[2].Value;
                    a.Source = m.Groups[3].Value; a.Action = m.Groups[4].Value;
                    a.Result = m.Groups[5].Value;
                    a.Channel = m.Groups[6].Success ? m.Groups[6].Value : "";
                    Recent.Add(a);
                    LastSeen[a.Client] = t;
                }
                if (Recent.Count > 50) Recent.RemoveRange(0, Recent.Count - 50);
            }
            catch { }
        }

        public bool Start()
        {
            if (running) return true;
            LastError = null;
            HelperConfig cfg;
            try { cfg = ConfigStore.Load(); }
            catch (Exception ex) { LastError = "读取 config.json 失败：" + ex.Message; FireState(); return false; }

            Port = cfg.Port;
            if (Port < 1024 || Port > 65535)
            {
                LastError = "端口超出范围（1024-65535）：" + Port;
                FireState(); return false;
            }
            string bind = (cfg.BindIp ?? "").Trim();
            if (bind.Length > 0)
            {
                if (!ConfigStore.IsTailnetIp(bind))
                {
                    LastError = "bind_ip 不是 Tailscale 地址，拒绝监听：" + bind;
                    FireState(); return false;
                }
            }
            else
            {
                List<string> candidates = ConfigStore.TailnetAddresses();
                if (candidates.Count == 0)
                {
                    LastError = "没有找到 Tailscale 地址（100.64.0.0/10），请确认 Tailscale 已登录。不会监听任何公网地址。";
                    FireState(); return false;
                }
                bind = candidates[0];
            }
            BindIp = bind;
            try
            {
                listener = new TcpListener(IPAddress.Parse(bind), Port);
                listener.Start();
            }
            catch (Exception ex)
            {
                LastError = "监听 " + bind + ":" + Port + " 失败：" + ex.Message;
                listener = null;
                FireState(); return false;
            }
            running = true;
            StartedAt = DateTime.Now;
            thread = new Thread(AcceptLoop);
            thread.IsBackground = true;
            thread.Start();
            FireState();
            return true;
        }

        public void Stop()
        {
            if (!running && listener == null) return;
            running = false;
            try { if (listener != null) listener.Stop(); } catch { }
            listener = null;
            FireState();
        }

        private void FireState()
        {
            Action cb = StateChanged;
            if (cb != null) { try { cb(); } catch { } }
        }

        private void AcceptLoop()
        {
            while (running)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { break; }
                try { HandleConnection(client); }
                catch { }
                finally { try { client.Close(); } catch { } }
            }
        }

        private static string Sanitize(string s)
        {
            if (s == null) s = "";
            s = Regex.Replace(s, @"[^\w\.\-:=]", "?");
            if (s.Length > 64) s = s.Substring(0, 64);
            return s;
        }

        private string lastChannel = "";
        private void WriteLog(string client, string source, string action, string result)
        {
            WriteLog(client, source, action, result, "");
        }

        private void WriteLog(string client, string source, string action,
            string result, string channel)
        {
            ActivityItem a = new ActivityItem();
            a.Time = DateTime.Now;
            a.Client = Sanitize(client);
            a.Source = Sanitize(source);
            a.Action = Sanitize(action.Replace(' ', '_'));
            a.Result = result;
            a.Channel = Sanitize(channel);
            string line = a.Time.ToString("yyyy-MM-dd HH:mm:ss") +
                " client=" + a.Client + " source=" + a.Source +
                " action=" + a.Action + " result=" + a.Result +
                (a.Channel.Length > 0 ? " via=" + a.Channel : "");
            lock (logLock)
            {
                try { File.AppendAllText(Paths.Log, line + "\r\n", Encoding.UTF8); }
                catch { }
                Recent.Add(a);
                if (Recent.Count > 50) Recent.RemoveAt(0);
                LastSeen[a.Client] = a.Time;
            }
            Action<ActivityItem> cb = Activity;
            if (cb != null) { try { cb(a); } catch { } }
        }

        private void SendReply(StreamWriter writer, Dictionary<string, object> reply)
        {
            writer.WriteLine(json.Serialize(reply));
            writer.Flush();
        }

        private void HandleConnection(TcpClient tcp)
        {
            string sourceIp = "";
            try
            {
                sourceIp = ((IPEndPoint)tcp.Client.RemoteEndPoint).Address.ToString();
                if (sourceIp.StartsWith("::ffff:")) sourceIp = sourceIp.Substring(7);
            }
            catch { }

            NetworkStream stream = tcp.GetStream();
            stream.ReadTimeout = 10000;
            stream.WriteTimeout = 30000;
            StreamReader reader = new StreamReader(stream, Encoding.UTF8);
            StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false));
            try
            {
                HelperConfig cfg;
                try { cfg = ConfigStore.Load(); }
                catch
                {
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["error"] = "helper config unavailable";
                    SendReply(writer, err);
                    return;
                }

                ClientEntry entry = null;
                foreach (ClientEntry c in cfg.Clients)
                    if (c.Ip == sourceIp) { entry = c; break; }
                string clientName = entry != null ? entry.Name : "unknown";

                if (entry == null || !entry.Enabled)
                {
                    try { stream.ReadTimeout = 1000; reader.ReadLine(); } catch { }
                    WriteLog(clientName, sourceIp, "-", "auth_failed");
                    Thread.Sleep(500);
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["error"] = "unauthorized";
                    SendReply(writer, err);
                    return;
                }

                string line = reader.ReadLine();
                if (string.IsNullOrEmpty(line)) return;
                if (line.Length > MaxRequestChars)
                {
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["error"] = "request too large";
                    SendReply(writer, err);
                    return;
                }
                Dictionary<string, object> request;
                try { request = json.Deserialize<Dictionary<string, object>>(line); }
                catch
                {
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["error"] = "invalid json";
                    SendReply(writer, err);
                    return;
                }
                if (request == null) request = new Dictionary<string, object>();
                string action = GetString(request, "action") ?? "";
                Dictionary<string, object> parms =
                    GetDict(request, "params") ?? new Dictionary<string, object>();

                object claimed;
                if (request.TryGetValue("client", out claimed) && claimed != null &&
                    Convert.ToString(claimed) != clientName)
                {
                    WriteLog(clientName, sourceIp, action, "auth_failed");
                    Thread.Sleep(500);
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["error"] = "unauthorized";
                    SendReply(writer, err);
                    return;
                }

                bool lease = GetString(parms, "delivery") == "foreground";
                try
                {
                    logSuffix = "";
                    lastChannel = "";
                    if (lease)
                        WriteLog(clientName, sourceIp, action + ":lease_start",
                            "ok", "sendinput");
                    object result = InvokeAction(action, parms, cfg);
                    if (lease)
                        WriteLog(clientName, sourceIp, action + ":lease_end",
                            "ok", "sendinput");
                    WriteLog(clientName, sourceIp,
                        logSuffix.Length > 0 ? action + ":" + logSuffix : action,
                        "ok", lastChannel);
                    Dictionary<string, object> ok = new Dictionary<string, object>();
                    ok["ok"] = true; ok["action"] = action; ok["result"] = result;
                    SendReply(writer, ok);
                }
                catch (Exception ex)
                {
                    if (lease)
                        WriteLog(clientName, sourceIp, action + ":lease_end",
                            "error", "sendinput");
                    WriteLog(clientName, sourceIp, action, "error", lastChannel);
                    Dictionary<string, object> err = new Dictionary<string, object>();
                    err["ok"] = false; err["action"] = action; err["error"] = ex.Message;
                    DeliveryException dex = ex as DeliveryException;
                    if (dex != null) err["error_code"] = dex.Code;
                    SendReply(writer, err);
                }
            }
            finally
            {
                try { writer.Dispose(); } catch { }
                try { reader.Dispose(); } catch { }
            }
        }

        // ---- param helpers ----
        private static object GetRaw(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v;
            return null;
        }
        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v = GetRaw(d, key);
            return v == null ? null : Convert.ToString(v);
        }
        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            return GetRaw(d, key) as Dictionary<string, object>;
        }
        private static bool HasNum(Dictionary<string, object> d, string key, out int value)
        {
            object v = GetRaw(d, key);
            value = 0;
            if (v == null) return false;
            value = Convert.ToInt32(v);
            return true;
        }
        private static bool GetBool(Dictionary<string, object> d, string key)
        {
            object v = GetRaw(d, key);
            return v != null && Convert.ToBoolean(v);
        }

        private static Dictionary<string, object> RectDict(Rectangle r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["x"] = r.X; d["y"] = r.Y; d["width"] = r.Width; d["height"] = r.Height;
            return d;
        }

        private static List<object> Monitors()
        {
            List<object> list = new List<object>();
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["index"] = i;
                d["device_name"] = screens[i].DeviceName;
                d["primary"] = screens[i].Primary;
                d["x"] = screens[i].Bounds.X;
                d["y"] = screens[i].Bounds.Y;
                d["width"] = screens[i].Bounds.Width;
                d["height"] = screens[i].Bounds.Height;
                list.Add(d);
            }
            return list;
        }

        private static void CheckInScreen(int x, int y)
        {
            Rectangle vs = SystemInformation.VirtualScreen;
            if (x < vs.X || x >= vs.X + vs.Width || y < vs.Y || y >= vs.Y + vs.Height)
                throw new Exception("coordinates outside screen");
        }

        private static string Button(Dictionary<string, object> p)
        {
            string b = GetString(p, "button");
            if (string.IsNullOrEmpty(b)) b = "left";
            b = b.ToLowerInvariant();
            if (b != "left" && b != "right" && b != "middle")
                throw new Exception("button must be left/right/middle");
            return b;
        }

        private static void MaybeMove(Dictionary<string, object> p)
        {
            int x, y;
            if (HasNum(p, "x", out x) && HasNum(p, "y", out y))
            {
                CheckInScreen(x, y);
                Native.MoveMouse(x, y);
                Thread.Sleep(50);
            }
        }

        private object Screenshot(Dictionary<string, object> p)
        {
            int mw;
            bool hasMw = HasNum(p, "max_width", out mw);
            if (hasMw && (mw < 100 || mw > 10000))
                throw new Exception("max_width out of range (100-10000)");
            Rectangle virtualRect = SystemInformation.VirtualScreen;
            Rectangle rect = virtualRect;
            object monitorValue = null;
            int mi;
            if (HasNum(p, "monitor", out mi))
            {
                Screen[] screens = Screen.AllScreens;
                if (mi < 0 || mi >= screens.Length)
                    throw new Exception("monitor index out of range (0-" + (screens.Length - 1) + ")");
                rect = screens[mi].Bounds;
                monitorValue = mi;
            }
            Bitmap bitmap = new Bitmap(rect.Width, rect.Height);
            using (Graphics g = Graphics.FromImage(bitmap))
                g.CopyFromScreen(rect.X, rect.Y, 0, 0, new Size(rect.Width, rect.Height));
            Bitmap outBitmap = bitmap;
            if (hasMw && rect.Width > mw)
            {
                int newHeight = (int)Math.Round(rect.Height * (double)mw / rect.Width);
                Bitmap scaled = new Bitmap(mw, newHeight);
                using (Graphics g2 = Graphics.FromImage(scaled))
                {
                    g2.InterpolationMode =
                        System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g2.DrawImage(bitmap, 0, 0, mw, newHeight);
                }
                outBitmap = scaled;
            }
            string base64;
            int iw = outBitmap.Width, ih = outBitmap.Height;
            using (MemoryStream ms = new MemoryStream())
            {
                outBitmap.Save(ms, ImageFormat.Png);
                base64 = Convert.ToBase64String(ms.ToArray());
            }
            if (outBitmap != bitmap) outBitmap.Dispose();
            bitmap.Dispose();

            Dictionary<string, object> r = new Dictionary<string, object>();
            r["format"] = "png";
            r["screen"] = RectDict(rect);
            r["virtual_screen"] = RectDict(virtualRect);
            r["monitors"] = Monitors();
            r["monitor"] = monitorValue;
            r["image_width"] = iw;
            r["image_height"] = ih;
            r["data_base64"] = base64;
            return r;
        }

        private static int VirtualKey(string name)
        {
            string key = name.Trim().ToLowerInvariant();
            Dictionary<string, int> map = new Dictionary<string, int>();
            map["ctrl"] = 0x11; map["control"] = 0x11;
            map["alt"] = 0x12; map["shift"] = 0x10;
            map["win"] = 0x5B; map["windows"] = 0x5B; map["meta"] = 0x5B;
            map["enter"] = 0x0D; map["return"] = 0x0D;
            map["esc"] = 0x1B; map["escape"] = 0x1B;
            map["tab"] = 0x09; map["space"] = 0x20;
            map["backspace"] = 0x08; map["delete"] = 0x2E; map["del"] = 0x2E;
            map["insert"] = 0x2D; map["home"] = 0x24; map["end"] = 0x23;
            map["pageup"] = 0x21; map["pagedown"] = 0x22;
            map["left"] = 0x25; map["up"] = 0x26; map["right"] = 0x27; map["down"] = 0x28;
            map["capslock"] = 0x14;
            map["minus"] = 0xBD; map["equal"] = 0xBB;
            map["comma"] = 0xBC; map["period"] = 0xBE; map["slash"] = 0xBF;
            map["semicolon"] = 0xBA; map["quote"] = 0xDE;
            map["lbracket"] = 0xDB; map["rbracket"] = 0xDD;
            map["backslash"] = 0xDC; map["backquote"] = 0xC0;
            int vk;
            if (map.TryGetValue(key, out vk)) return vk;
            Match m = Regex.Match(key, @"^f([1-9]|1[0-2])$");
            if (m.Success) return 0x70 + int.Parse(m.Groups[1].Value) - 1;
            if (key.Length == 1 && Regex.IsMatch(key, "^[a-z0-9]$"))
                return (int)char.ToUpperInvariant(key[0]);
            throw new Exception("unknown key name: " + name);
        }

        // ---- v0.4.0 background-first routing ----
        // delivery:"background" never touches the physical cursor or
        // foreground focus and never silently escalates; it throws
        // background_unavailable with the reason. delivery:"foreground"
        // is an explicit lease: user-activity guard, red banner,
        // SendInput, lease logged. Legacy actions without a delivery
        // parameter keep their v0.3.0 behaviour (foreground input,
        // UIA for ui_*), except ui_focus which now requires a lease.
        // The unified `act` action defaults to background when
        // background_first is on.
        private string Delivery(Dictionary<string, object> p,
            HelperConfig cfg, string legacyDefault)
        {
            string d = GetString(p, "delivery");
            if (string.IsNullOrEmpty(d)) return legacyDefault;
            d = d.ToLowerInvariant();
            if (d != "background" && d != "foreground")
                throw new Exception(
                    "delivery must be background or foreground");
            return d;
        }

        private void ForegroundGate(Dictionary<string, object> p,
            HelperConfig cfg)
        {
            int waitMs;
            if (!HasNum(p, "wait_ms", out waitMs)) waitMs = 0;
            if (waitMs < 0) waitMs = 0;
            if (waitMs > 30000) waitMs = 30000;
            UserActivity.GuardForeground(cfg, waitMs);
            Native.ShowWorkingIndicator();
            lastChannel = "sendinput";
        }

        private IntPtr TargetRoot(Dictionary<string, object> p,
            int? x, int? y)
        {
            object hwndValue = GetRaw(p, "hwnd");
            if (hwndValue != null)
                return Win32.RootOf(new IntPtr(Convert.ToInt64(hwndValue)));
            string title = GetString(p, "window_title");
            if (!string.IsNullOrEmpty(title))
            {
                IntPtr found = Win32.FindWindowByTitle(title);
                if (found == IntPtr.Zero)
                    throw new Exception("window not found: " + title);
                return Win32.RootOf(found);
            }
            if (x.HasValue && y.HasValue)
            {
                Win32.POINT pt;
                pt.x = x.Value; pt.y = y.Value;
                IntPtr hit = Win32.WindowFromPoint(pt);
                if (hit != IntPtr.Zero) return Win32.RootOf(hit);
            }
            return Win32.GetForegroundWindow();
        }

        private bool HasExplicitTarget(Dictionary<string, object> p)
        {
            return GetRaw(p, "hwnd") != null ||
                !string.IsNullOrEmpty(GetString(p, "window_title"));
        }

        private Dictionary<string, object> BackgroundClick(
            Dictionary<string, object> p, int x, int y, string button,
            bool dbl)
        {
            List<string> reasons = new List<string>();
            bool explicitTarget = HasExplicitTarget(p);
            IntPtr root = TargetRoot(p, x, y);
            // 1) UIA hit-test invoke (left button only). Only when the
            // point actually hit-tests to the intended window.
            if (button == "left" && !dbl)
            {
                Win32.POINT pt;
                pt.x = x; pt.y = y;
                IntPtr hit = Win32.WindowFromPoint(pt);
                bool hitOk = !explicitTarget ||
                    (hit != IntPtr.Zero && Win32.RootOf(hit) == root);
                if (hitOk)
                {
                    try
                    {
                        string logName;
                        Dictionary<string, object> res =
                            UiAutomation.HitTestInvoke(x, y, out logName);
                        if (res != null)
                        {
                            logSuffix = logName;
                            lastChannel = "uia";
                            return res;
                        }
                        reasons.Add("no actionable UIA element at point");
                    }
                    catch (Exception ex) { reasons.Add("uia: " + ex.Message); }
                }
                else reasons.Add("point occluded for UIA hit-test");
            }
            // 2) PostMessage to child HWND (works occluded/background
            // for classic Win32; discard list refused inside).
            try
            {
                Dictionary<string, object> res =
                    PostMessageChannel.Click(root, x, y, button, dbl);
                lastChannel = "postmessage";
                return res;
            }
            catch (DeliveryException ex) { reasons.Add(ex.Message); }
            // 3) Synthetic touch pointer (left only, must be visible).
            if (button == "left")
            {
                try
                {
                    Dictionary<string, object> res = SyntheticPointer.Tap(
                        x, y, explicitTarget ? root : IntPtr.Zero, dbl);
                    lastChannel = "synthetic_pointer";
                    return res;
                }
                catch (DeliveryException ex) { reasons.Add(ex.Message); }
            }
            else reasons.Add("synthetic pointer is left-button only");
            throw new DeliveryException("background_unavailable",
                "background click unavailable: " +
                string.Join("; ", reasons.ToArray()));
        }

        private Dictionary<string, object> BackgroundDrag(
            Dictionary<string, object> p, int x1, int y1, int x2, int y2,
            string button, int duration)
        {
            if (button != "left")
                throw new DeliveryException("background_unavailable",
                    "background drag is left-button only (synthetic touch)");
            IntPtr root = TargetRoot(p, x1, y1);
            Dictionary<string, object> res = SyntheticPointer.Drag(
                x1, y1, x2, y2,
                HasExplicitTarget(p) ? root : IntPtr.Zero, duration);
            lastChannel = "synthetic_pointer";
            return res;
        }

        private Dictionary<string, object> BackgroundScroll(
            Dictionary<string, object> p, int notches, bool horizontal)
        {
            int x = 0, y = 0;
            bool hasPoint = HasNum(p, "x", out x) && HasNum(p, "y", out y);
            if (!hasPoint)
            {
                // Element-targeted scroll via ScrollPattern.
                if (GetString(p, "name") != null ||
                    GetString(p, "automation_id") != null ||
                    GetString(p, "id") != null)
                {
                    string logName;
                    Dictionary<string, object> res =
                        UiAutomation.ScrollElement(p, out logName);
                    logSuffix = logName;
                    lastChannel = "uia";
                    return res;
                }
                throw new DeliveryException("background_unavailable",
                    "background scroll needs x/y or an element name");
            }
            CheckInScreen(x, y);
            IntPtr root = TargetRoot(p, x, y);
            List<string> reasons = new List<string>();
            try
            {
                Dictionary<string, object> res =
                    PostMessageChannel.Scroll(root, x, y, notches, horizontal);
                lastChannel = "postmessage";
                return res;
            }
            catch (DeliveryException ex) { reasons.Add(ex.Message); }
            try
            {
                Dictionary<string, object> res =
                    SyntheticPointer.SwipeScroll(x, y, notches, horizontal,
                        HasExplicitTarget(p) ? root : IntPtr.Zero);
                lastChannel = "synthetic_pointer";
                return res;
            }
            catch (DeliveryException ex) { reasons.Add(ex.Message); }
            throw new DeliveryException("background_unavailable",
                "background scroll unavailable: " +
                string.Join("; ", reasons.ToArray()));
        }

        private int[] ParseHotkey(Dictionary<string, object> p,
            out List<object> keyList)
        {
            object keys = GetRaw(p, "keys");
            if (keys == null) throw new Exception("hotkey needs keys");
            List<string> names = new List<string>();
            if (keys is string)
            {
                foreach (string part in ((string)keys).Split('+'))
                    if (part.Trim().Length > 0) names.Add(part.Trim());
            }
            else if (keys is System.Collections.ArrayList)
            {
                foreach (object k in (System.Collections.ArrayList)keys)
                    names.Add(Convert.ToString(k));
            }
            if (names.Count == 0 || names.Count > 6)
                throw new Exception("hotkey needs 1-6 keys");
            int[] vks = new int[names.Count];
            keyList = new List<object>();
            for (int i = 0; i < names.Count; i++)
            {
                vks[i] = VirtualKey(names[i]);
                keyList.Add(names[i]);
            }
            return vks;
        }

        private object InvokeAction(string action,
            Dictionary<string, object> p, HelperConfig cfg)
        {
            if (Native.IsPaused)
                throw new Exception("paused by local emergency hotkey Ctrl+Alt+Q");
            Dictionary<string, object> r = new Dictionary<string, object>();
            int x, y;
            switch (action)
            {
                case "ping":
                    r["pong"] = true;
                    r["version"] = Version;
                    r["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    r["screen"] = RectDict(SystemInformation.VirtualScreen);
                    r["monitors"] = Monitors();
                    r["background_first"] = cfg.BackgroundFirst;
                    r["user_guard"] = cfg.UserGuard;
                    r["user_guard_ms"] = cfg.UserGuardMs;
                    r["user_idle_ms"] = (int)UserActivity.IdleMs;
                    Dictionary<string, object> cf =
                        Win32.CursorAndForeground();
                    r["cursor"] = cf["cursor"];
                    r["foreground_title"] = cf["foreground_title"];
                    r["foreground_hwnd"] = cf["foreground_hwnd"];
                    List<object> modes = new List<object>();
                    modes.Add("uia"); modes.Add("postmessage");
                    modes.Add("synthetic_pointer"); modes.Add("sendinput");
                    r["delivery_modes"] = modes;
                    return r;
                case "screenshot":
                    return Screenshot(p);
                case "act":
                    {
                        string kind = (GetString(p, "kind") ?? "")
                            .ToLowerInvariant();
                        string mapped;
                        switch (kind)
                        {
                            case "click": mapped = "mouse_click"; break;
                            case "drag": mapped = "mouse_drag"; break;
                            case "scroll": mapped = "mouse_scroll"; break;
                            case "type": mapped = "type_text"; break;
                            case "key": mapped = "hotkey"; break;
                            case "move": mapped = "mouse_move"; break;
                            default:
                                throw new Exception(
                                    "act needs kind click/drag/scroll/type/key/move");
                        }
                        if (GetString(p, "delivery") == null)
                            p["delivery"] = cfg.BackgroundFirst
                                ? "background" : "foreground";
                        return InvokeAction(mapped, p, cfg);
                    }
                case "mouse_move":
                    {
                        if (!HasNum(p, "x", out x) || !HasNum(p, "y", out y))
                            throw new Exception("mouse_move needs x and y");
                        if (Delivery(p, cfg, "foreground") == "background")
                            throw new DeliveryException(
                                "background_unavailable",
                                "mouse_move moves the physical cursor by " +
                                "definition; use act click with background " +
                                "delivery or a foreground lease");
                        CheckInScreen(x, y);
                        ForegroundGate(p, cfg);
                        Native.MoveMouse(x, y);
                        r["x"] = x; r["y"] = y;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "mouse_click":
                    {
                        string button = Button(p);
                        bool dbl = GetBool(p, "double");
                        if (Delivery(p, cfg, "foreground") == "background")
                        {
                            if (!HasNum(p, "x", out x) ||
                                !HasNum(p, "y", out y))
                                throw new DeliveryException(
                                    "background_unavailable",
                                    "background click needs x and y");
                            CheckInScreen(x, y);
                            Dictionary<string, object> res =
                                BackgroundClick(p, x, y, button, dbl);
                            res["button"] = button;
                            res["double"] = dbl;
                            return res;
                        }
                        ForegroundGate(p, cfg);
                        MaybeMove(p);
                        Native.Click(button);
                        if (dbl) { Thread.Sleep(80); Native.Click(button); }
                        r["button"] = button; r["double"] = dbl;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "type_text":
                    {
                        string text = GetString(p, "text");
                        if (text == null) throw new Exception("type_text needs text");
                        if (text.Length > MaxTypeChars)
                            throw new Exception("text too long (max " + MaxTypeChars + " chars)");
                        if (Delivery(p, cfg, "foreground") == "background")
                        {
                            if (!HasExplicitTarget(p) &&
                                GetString(p, "name") == null &&
                                GetString(p, "automation_id") == null)
                                throw new DeliveryException(
                                    "background_unavailable",
                                    "background type needs window_title/" +
                                    "hwnd or an element name");
                            if (GetString(p, "name") != null ||
                                GetString(p, "automation_id") != null)
                            {
                                string logName;
                                Dictionary<string, object> res =
                                    UiAutomation.SetValue(p, out logName);
                                logSuffix = logName;
                                lastChannel = "uia";
                                res["delivery_mode"] = "uia";
                                return res;
                            }
                            IntPtr root = TargetRoot(p, null, null);
                            Dictionary<string, object> pm =
                                PostMessageChannel.TypeText(root, text);
                            lastChannel = "postmessage";
                            return pm;
                        }
                        ForegroundGate(p, cfg);
                        if (text.Length > 0) Native.TypeText(text);
                        r["chars"] = text.Length;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "hotkey":
                    {
                        List<object> keyList;
                        int[] vks = ParseHotkey(p, out keyList);
                        if (Delivery(p, cfg, "foreground") == "background")
                        {
                            if (!HasExplicitTarget(p))
                                throw new DeliveryException(
                                    "background_unavailable",
                                    "background hotkey needs " +
                                    "window_title or hwnd");
                            IntPtr root = TargetRoot(p, null, null);
                            Dictionary<string, object> pm =
                                PostMessageChannel.Hotkey(root, vks);
                            lastChannel = "postmessage";
                            pm["keys"] = keyList;
                            return pm;
                        }
                        ForegroundGate(p, cfg);
                        Native.SendVirtualKeys(vks);
                        r["keys"] = keyList;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "mouse_drag":
                    {
                        int x1, y1, x2, y2;
                        if (!HasNum(p, "x1", out x1) || !HasNum(p, "y1", out y1) ||
                            !HasNum(p, "x2", out x2) || !HasNum(p, "y2", out y2))
                            throw new Exception("mouse_drag needs x1, y1, x2, y2");
                        string button = Button(p);
                        int duration;
                        if (!HasNum(p, "duration_ms", out duration)) duration = 500;
                        if (duration < 0) duration = 0;
                        if (duration > 5000) duration = 5000;
                        CheckInScreen(x1, y1);
                        CheckInScreen(x2, y2);
                        if (Delivery(p, cfg, "foreground") == "background")
                        {
                            Dictionary<string, object> res =
                                BackgroundDrag(p, x1, y1, x2, y2, button,
                                    duration);
                            res["x1"] = x1; res["y1"] = y1;
                            res["x2"] = x2; res["y2"] = y2;
                            res["button"] = button;
                            res["duration_ms"] = duration;
                            return res;
                        }
                        ForegroundGate(p, cfg);
                        Native.Drag(x1, y1, x2, y2, button, duration);
                        r["x1"] = x1; r["y1"] = y1; r["x2"] = x2; r["y2"] = y2;
                        r["button"] = button; r["duration_ms"] = duration;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "mouse_scroll":
                    {
                        int notches;
                        if (!HasNum(p, "notches", out notches))
                            throw new Exception("mouse_scroll needs notches (positive up, negative down)");
                        if (notches == 0 || notches < -100 || notches > 100)
                            throw new Exception("notches must be between -100 and 100, excluding 0");
                        bool horizontal = GetBool(p, "horizontal");
                        if (Delivery(p, cfg, "foreground") == "background")
                        {
                            Dictionary<string, object> res =
                                BackgroundScroll(p, notches, horizontal);
                            res["notches"] = notches;
                            res["horizontal"] = horizontal;
                            return res;
                        }
                        ForegroundGate(p, cfg);
                        MaybeMove(p);
                        Native.Scroll(notches, horizontal);
                        r["notches"] = notches; r["horizontal"] = horizontal;
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "mouse_down":
                case "mouse_up":
                case "key_down":
                case "key_up":
                    {
                        if (Delivery(p, cfg, "foreground") == "background")
                            throw new DeliveryException(
                                "background_unavailable",
                                action + " holds physical input state; " +
                                "foreground lease only");
                        ForegroundGate(p, cfg);
                        if (action == "mouse_down")
                        {
                            string button = Button(p);
                            MaybeMove(p);
                            Native.MouseDown(button);
                            r["button"] = button; r["held"] = true;
                            r["auto_release_seconds"] = 30;
                        }
                        else if (action == "mouse_up")
                        {
                            string button = Button(p);
                            Native.MouseUp(button);
                            r["button"] = button; r["held"] = false;
                        }
                        else if (action == "key_down")
                        {
                            string key = GetString(p, "key");
                            if (string.IsNullOrEmpty(key))
                                throw new Exception("key_down needs key");
                            Native.KeyDown(VirtualKey(key));
                            r["key"] = key; r["held"] = true;
                            r["auto_release_seconds"] = 30;
                        }
                        else
                        {
                            string key = GetString(p, "key");
                            if (string.IsNullOrEmpty(key))
                                throw new Exception("key_up needs key");
                            Native.KeyUp(VirtualKey(key));
                            r["key"] = key; r["held"] = false;
                        }
                        r["delivery_mode"] = "sendinput";
                        return r;
                    }
                case "list_clients":
                    {
                        HelperConfig fresh = ConfigStore.Load();
                        List<object> list = new List<object>();
                        foreach (ClientEntry c in fresh.Clients)
                        {
                            Dictionary<string, object> e = new Dictionary<string, object>();
                            e["name"] = c.Name;
                            e["tailnet_ip"] = c.Ip;
                            e["enabled"] = c.Enabled;
                            list.Add(e);
                        }
                        r["clients"] = list;
                        return r;
                    }
                case "list_windows":
                    {
                        string[] lines = Native.ListWindows();
                        List<object> windows = new List<object>();
                        foreach (string line in lines)
                        {
                            if (windows.Count >= 100) break;
                            string[] parts = line.Split(new char[] { '\t' }, 2);
                            Dictionary<string, object> w = new Dictionary<string, object>();
                            int pid;
                            w["pid"] = parts.Length > 0 && int.TryParse(parts[0], out pid) ? pid : 0;
                            w["title"] = parts.Length > 1 ? parts[1] : "";
                            windows.Add(w);
                        }
                        r["windows"] = windows;
                        return r;
                    }
                case "ui_snapshot":
                    return UiAutomation.Snapshot(p);
                case "ui_find":
                    return UiAutomation.Find(p);
                case "ui_invoke":
                    {
                        string logName;
                        Dictionary<string, object> res =
                            UiAutomation.Invoke(p, out logName);
                        logSuffix = logName;
                        lastChannel = "uia";
                        res["delivery_mode"] = "uia";
                        return res;
                    }
                case "ui_set_value":
                    {
                        string logName;
                        Dictionary<string, object> res =
                            UiAutomation.SetValue(p, out logName);
                        logSuffix = logName;
                        lastChannel = "uia";
                        res["delivery_mode"] = "uia";
                        return res;
                    }
                case "ui_scroll":
                    {
                        string logName;
                        Dictionary<string, object> res =
                            UiAutomation.ScrollElement(p, out logName);
                        logSuffix = logName;
                        lastChannel = "uia";
                        return res;
                    }
                case "ui_focus":
                    {
                        bool lease = Delivery(p, cfg, "background") ==
                            "foreground" || GetBool(p, "allow_focus");
                        if (!lease)
                            throw new DeliveryException(
                                "background_unavailable",
                                "ui_focus steals keyboard focus; pass " +
                                "delivery:\"foreground\" or allow_focus:true");
                        ForegroundGate(p, cfg);
                        string logName;
                        Dictionary<string, object> res =
                            UiAutomation.Focus(p, out logName);
                        logSuffix = logName;
                        res["delivery_mode"] = "sendinput";
                        return res;
                    }
                default:
                    throw new Exception("unknown action: " + action);
            }
        }
    }
}
