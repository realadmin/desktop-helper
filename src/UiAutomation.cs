// desktop-helper v0.3.0 UI Automation element layer.
// Reads the accessibility tree of a target window and returns a pruned,
// compact structure whose bounding_rect values are physical screen
// pixels in the same coordinate space as screenshot / mouse_click
// (process is PerMonitorV2 DPI aware). All UIA calls run on a worker
// thread with a timeout so a hung target app cannot stall the server.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace DesktopHelper
{
    public static class UiAutomation
    {
        private const int TimeoutMs = 5000;
        private static readonly Dictionary<string, AutomationElement> LastSnapshot =
            new Dictionary<string, AutomationElement>();
        private static readonly object SnapshotLock = new object();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd,
            System.Text.StringBuilder text, int max);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        private static T Run<T>(Func<T> work)
        {
            T result = default(T);
            Exception error = null;
            Thread t = new Thread(delegate()
            {
                try { result = work(); }
                catch (Exception ex) { error = ex; }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            if (!t.Join(TimeoutMs))
                throw new Exception("ui automation timed out after " +
                    TimeoutMs + "ms (target app may be hung)");
            if (error != null)
            {
                if (error is ElementNotAvailableException)
                    throw new Exception("element no longer available");
                throw new Exception(error.Message);
            }
            return result;
        }

        private static AutomationElement ResolveRoot(
            Dictionary<string, object> p)
        {
            object hwndValue;
            if (p.TryGetValue("hwnd", out hwndValue) && hwndValue != null)
            {
                long hwnd = Convert.ToInt64(hwndValue);
                AutomationElement el =
                    AutomationElement.FromHandle(new IntPtr(hwnd));
                if (el == null) throw new Exception("window not found for hwnd");
                return el;
            }
            object titleValue;
            if (p.TryGetValue("window_title", out titleValue) &&
                titleValue != null && Convert.ToString(titleValue).Length > 0)
            {
                string needle = Convert.ToString(titleValue);
                AutomationElementCollection windows =
                    AutomationElement.RootElement.FindAll(
                        TreeScope.Children, System.Windows.Automation.Condition.TrueCondition);
                foreach (AutomationElement w in windows)
                {
                    string name = SafeName(w);
                    if (name.IndexOf(needle,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                        return w;
                }
                // Owned modal dialogs are not always direct children of
                // the UIA root; fall back to EnumWindows by title.
                IntPtr foundHwnd = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    System.Text.StringBuilder sb =
                        new System.Text.StringBuilder(512);
                    GetWindowText(hwnd, sb, 512);
                    if (sb.ToString().IndexOf(needle,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foundHwnd = hwnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                if (foundHwnd != IntPtr.Zero)
                {
                    AutomationElement byHwnd =
                        AutomationElement.FromHandle(foundHwnd);
                    if (byHwnd != null) return byHwnd;
                }
                throw new Exception("window not found: " + needle);
            }
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
                throw new Exception("no foreground window");
            AutomationElement root = AutomationElement.FromHandle(fg);
            if (root == null) throw new Exception("foreground window unavailable");
            return root;
        }

        private static string SafeName(AutomationElement el)
        {
            try { return el.Current.Name ?? ""; } catch { return ""; }
        }

        private static string ControlTypeName(AutomationElement el)
        {
            try
            {
                string s = el.Current.ControlType.ProgrammaticName;
                if (s.StartsWith("ControlType.")) s = s.Substring(12);
                return s;
            }
            catch { return "Unknown"; }
        }

        private static List<string> Patterns(AutomationElement el)
        {
            List<string> list = new List<string>();
            object pat;
            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out pat)) list.Add("invoke");
            if (el.TryGetCurrentPattern(TogglePattern.Pattern, out pat)) list.Add("toggle");
            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out pat)) list.Add("value");
            if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pat)) list.Add("selection_item");
            if (el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pat)) list.Add("expand_collapse");
            if (el.TryGetCurrentPattern(ScrollPattern.Pattern, out pat)) list.Add("scroll");
            if (el.TryGetCurrentPattern(SelectionPattern.Pattern, out pat)) list.Add("selection");
            if (el.TryGetCurrentPattern(RangeValuePattern.Pattern, out pat)) list.Add("range_value");
            return list;
        }

        private static string Truncate(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        private static Dictionary<string, object> RectDict(Rect r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (r.IsEmpty || double.IsInfinity(r.X))
            {
                d["x"] = 0; d["y"] = 0; d["width"] = 0; d["height"] = 0;
                return d;
            }
            d["x"] = (int)Math.Round(r.X);
            d["y"] = (int)Math.Round(r.Y);
            d["width"] = (int)Math.Round(r.Width);
            d["height"] = (int)Math.Round(r.Height);
            return d;
        }

        private static Dictionary<string, object> CenterDict(Rect r)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            if (r.IsEmpty || double.IsInfinity(r.X))
            {
                d["x"] = 0; d["y"] = 0;
                return d;
            }
            d["x"] = (int)Math.Round(r.X + r.Width / 2);
            d["y"] = (int)Math.Round(r.Y + r.Height / 2);
            return d;
        }

        private static bool IsInteractiveType(string type)
        {
            switch (type)
            {
                case "Button": case "Edit": case "CheckBox":
                case "RadioButton": case "ComboBox": case "ListItem":
                case "MenuItem": case "TabItem": case "Hyperlink":
                case "Slider": case "TreeItem": case "DataItem":
                case "HeaderItem": case "SplitButton": case "Document":
                case "List": case "Tree": case "Tab": case "Menu":
                case "MenuBar": case "ToolBar": case "StatusBar":
                case "ProgressBar": case "ScrollBar": case "Spinner":
                case "Calendar": case "Table": case "Header":
                    return true;
                default:
                    return false;
            }
        }

        private class WalkState
        {
            public int Count;
            public int MaxNodes;
            public int MaxDepth;
            public bool Truncated;
            public int NextId = 1;
            public Dictionary<string, AutomationElement> Ids =
                new Dictionary<string, AutomationElement>();
        }

        // Returns node dict, or null when the element is a nameless
        // layout container whose children were promoted into `promoted`.
        private static Dictionary<string, object> Walk(
            AutomationElement el, int depth, WalkState state,
            List<object> promoted, bool isRoot)
        {
            if (state.Count >= state.MaxNodes)
            {
                state.Truncated = true;
                return null;
            }
            string name = SafeName(el);
            string type = ControlTypeName(el);
            List<string> patterns = Patterns(el);
            bool keep = isRoot || name.Length > 0 || patterns.Count > 0 ||
                IsInteractiveType(type);
            bool container = type == "Pane" || type == "Group" ||
                type == "Custom" || type == "Window";

            List<object> children = new List<object>();
            if (depth < state.MaxDepth)
            {
                AutomationElement child =
                    TreeWalker.ControlViewWalker.GetFirstChild(el);
                while (child != null)
                {
                    List<object> childPromoted = new List<object>();
                    Dictionary<string, object> node = Walk(
                        child, depth + 1, state, childPromoted, false);
                    if (node != null) children.Add(node);
                    children.AddRange(childPromoted);
                    if (state.Count >= state.MaxNodes)
                    {
                        state.Truncated = true;
                        break;
                    }
                    child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                }
            }
            else if (TreeWalker.ControlViewWalker.GetFirstChild(el) != null)
            {
                state.Truncated = true;
            }

            if (!keep && container)
            {
                promoted.AddRange(children);
                return null;
            }
            if (!keep && children.Count == 0) return null;

            state.Count++;
            string id = "e" + state.NextId++;
            state.Ids[id] = el;
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = id;
            d["name"] = Truncate(name, 120);
            d["control_type"] = type;
            try
            {
                string aid = el.Current.AutomationId;
                if (!string.IsNullOrEmpty(aid)) d["automation_id"] = aid;
                string cls = el.Current.ClassName;
                if (!string.IsNullOrEmpty(cls)) d["class_name"] = cls;
                Rect rect = el.Current.BoundingRectangle;
                d["bounding_rect"] = RectDict(rect);
                d["center"] = CenterDict(rect);
                d["is_enabled"] = el.Current.IsEnabled;
                d["is_offscreen"] = el.Current.IsOffscreen;
            }
            catch
            {
                d["bounding_rect"] = RectDict(Rect.Empty);
                d["center"] = CenterDict(Rect.Empty);
                d["is_enabled"] = false;
                d["is_offscreen"] = true;
            }
            List<object> patList = new List<object>();
            foreach (string pat in patterns) patList.Add(pat);
            d["patterns"] = patList;
            object valuePat;
            if (el.TryGetCurrentPattern(ValuePattern.Pattern, out valuePat))
            {
                bool isPassword = false;
                try { isPassword = el.Current.IsPassword; } catch { }
                if (isPassword) d["value"] = null;
                else
                {
                    try
                    {
                        d["value"] = Truncate(
                            ((ValuePattern)valuePat).Current.Value, 100);
                    }
                    catch { d["value"] = null; }
                }
            }
            if (children.Count > 0) d["children"] = children;
            return d;
        }

        private static Dictionary<string, object> WindowInfo(
            AutomationElement root)
        {
            Dictionary<string, object> w = new Dictionary<string, object>();
            w["title"] = Truncate(SafeName(root), 200);
            try
            {
                w["hwnd"] = root.Current.NativeWindowHandle;
                int pid = root.Current.ProcessId;
                w["pid"] = pid;
                try
                {
                    w["process"] = Process.GetProcessById(pid).ProcessName;
                }
                catch { w["process"] = ""; }
                w["bounding_rect"] = RectDict(root.Current.BoundingRectangle);
            }
            catch { }
            return w;
        }

        private static int ParamInt(Dictionary<string, object> p,
            string key, int fallback, int min, int max)
        {
            object v;
            if (!p.TryGetValue(key, out v) || v == null) return fallback;
            int n = Convert.ToInt32(v);
            if (n < min) n = min;
            if (n > max) n = max;
            return n;
        }

        public static Dictionary<string, object> Snapshot(
            Dictionary<string, object> p)
        {
            return Run<Dictionary<string, object>>(delegate()
            {
                AutomationElement root = ResolveRoot(p);
                WalkState state = new WalkState();
                state.MaxDepth = ParamInt(p, "max_depth", 12, 1, 30);
                state.MaxNodes = ParamInt(p, "max_nodes", 300, 10, 2000);
                List<object> promoted = new List<object>();
                Dictionary<string, object> tree =
                    Walk(root, 0, state, promoted, true);
                lock (SnapshotLock)
                {
                    LastSnapshot.Clear();
                    foreach (KeyValuePair<string, AutomationElement> kv
                        in state.Ids)
                        LastSnapshot[kv.Key] = kv.Value;
                }
                Dictionary<string, object> r = new Dictionary<string, object>();
                r["window"] = WindowInfo(root);
                r["node_count"] = state.Count;
                r["truncated"] = state.Truncated;
                r["tree"] = tree;
                return r;
            });
        }

        private static void FindWalk(AutomationElement el, int depth,
            string name, bool exact, string controlType, string automationId,
            List<object> matches, ref int visited, ref bool truncated)
        {
            if (visited >= 3000 || matches.Count >= 50)
            {
                truncated = true;
                return;
            }
            visited++;
            string elName = SafeName(el);
            string elType = ControlTypeName(el);
            string elAid = "";
            try { elAid = el.Current.AutomationId ?? ""; } catch { }
            bool nameOk = name == null || (exact
                ? string.Equals(elName, name, StringComparison.OrdinalIgnoreCase)
                : elName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            bool typeOk = controlType == null ||
                string.Equals(elType, controlType,
                    StringComparison.OrdinalIgnoreCase);
            bool aidOk = automationId == null || elAid == automationId;
            if (nameOk && typeOk && aidOk &&
                (name != null || controlType != null || automationId != null))
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["name"] = Truncate(elName, 120);
                d["control_type"] = elType;
                if (elAid.Length > 0) d["automation_id"] = elAid;
                try
                {
                    Rect rect = el.Current.BoundingRectangle;
                    d["bounding_rect"] = RectDict(rect);
                    d["center"] = CenterDict(rect);
                    d["is_enabled"] = el.Current.IsEnabled;
                    d["is_offscreen"] = el.Current.IsOffscreen;
                }
                catch { }
                List<object> patList = new List<object>();
                foreach (string pat in Patterns(el)) patList.Add(pat);
                d["patterns"] = patList;
                matches.Add(d);
            }
            if (depth >= 25) return;
            AutomationElement child =
                TreeWalker.ControlViewWalker.GetFirstChild(el);
            while (child != null)
            {
                FindWalk(child, depth + 1, name, exact, controlType,
                    automationId, matches, ref visited, ref truncated);
                if (visited >= 3000 || matches.Count >= 50)
                {
                    truncated = true;
                    return;
                }
                child = TreeWalker.ControlViewWalker.GetNextSibling(child);
            }
        }

        private static string ParamString(Dictionary<string, object> p,
            string key)
        {
            object v;
            if (!p.TryGetValue(key, out v) || v == null) return null;
            string s = Convert.ToString(v);
            return s.Length == 0 ? null : s;
        }

        public static Dictionary<string, object> Find(
            Dictionary<string, object> p)
        {
            return Run<Dictionary<string, object>>(delegate()
            {
                string name = ParamString(p, "name");
                string controlType = ParamString(p, "control_type");
                string automationId = ParamString(p, "automation_id");
                if (name == null && controlType == null && automationId == null)
                    throw new Exception(
                        "ui_find needs name, control_type or automation_id");
                bool exact = false;
                object exactValue;
                if (p.TryGetValue("exact", out exactValue) && exactValue != null)
                    exact = Convert.ToBoolean(exactValue);
                AutomationElement root = ResolveRoot(p);
                List<object> matches = new List<object>();
                int visited = 0;
                bool truncated = false;
                FindWalk(root, 0, name, exact, controlType, automationId,
                    matches, ref visited, ref truncated);
                Dictionary<string, object> r = new Dictionary<string, object>();
                r["window"] = WindowInfo(root);
                r["matches"] = matches;
                r["match_count"] = matches.Count;
                r["truncated"] = truncated;
                return r;
            });
        }

        private static AutomationElement Locate(Dictionary<string, object> p)
        {
            string id = ParamString(p, "id");
            if (id != null)
            {
                lock (SnapshotLock)
                {
                    AutomationElement el;
                    if (LastSnapshot.TryGetValue(id, out el)) return el;
                }
                throw new Exception("snapshot id not found: " + id +
                    " (take a fresh ui_snapshot first)");
            }
            string name = ParamString(p, "name");
            string controlType = ParamString(p, "control_type");
            string automationId = ParamString(p, "automation_id");
            if (name == null && automationId == null)
                throw new Exception("needs id, or name/automation_id");
            bool exact = false;
            object exactValue;
            if (p.TryGetValue("exact", out exactValue) && exactValue != null)
                exact = Convert.ToBoolean(exactValue);
            AutomationElement root = ResolveRoot(p);
            List<AutomationElement> found = new List<AutomationElement>();
            CollectMatches(root, 0, name, exact, controlType, automationId, found);
            if (found.Count == 0)
                throw new Exception("element not found: " +
                    (name ?? automationId));
            return found[0];
        }

        private static void CollectMatches(AutomationElement el, int depth,
            string name, bool exact, string controlType, string automationId,
            List<AutomationElement> found)
        {
            if (found.Count >= 5 || depth > 25) return;
            string elName = SafeName(el);
            string elType = ControlTypeName(el);
            string elAid = "";
            try { elAid = el.Current.AutomationId ?? ""; } catch { }
            bool nameOk = name == null || (exact
                ? string.Equals(elName, name, StringComparison.OrdinalIgnoreCase)
                : elName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            bool typeOk = controlType == null || string.Equals(
                elType, controlType, StringComparison.OrdinalIgnoreCase);
            bool aidOk = automationId == null || elAid == automationId;
            if (nameOk && typeOk && aidOk) found.Add(el);
            AutomationElement child =
                TreeWalker.ControlViewWalker.GetFirstChild(el);
            while (child != null && found.Count < 5)
            {
                CollectMatches(child, depth + 1, name, exact, controlType,
                    automationId, found);
                child = TreeWalker.ControlViewWalker.GetNextSibling(child);
            }
        }

        private static Dictionary<string, object> ElementSummary(
            AutomationElement el)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["name"] = Truncate(SafeName(el), 120);
            d["control_type"] = ControlTypeName(el);
            try
            {
                Rect rect = el.Current.BoundingRectangle;
                d["bounding_rect"] = RectDict(rect);
                d["center"] = CenterDict(rect);
            }
            catch { }
            return d;
        }

        public static Dictionary<string, object> Invoke(
            Dictionary<string, object> p, out string logName)
        {
            string captured = "";
            Dictionary<string, object> result =
                Run<Dictionary<string, object>>(delegate()
            {
                AutomationElement el = Locate(p);
                captured = SafeName(el);
                Dictionary<string, object> summary = ElementSummary(el);
                bool enabled = true;
                try { enabled = el.Current.IsEnabled; } catch { }
                if (!enabled)
                    throw new Exception("element is disabled: " + captured);
                object pat;
                string used = null;
                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out pat))
                {
                    ((InvokePattern)pat).Invoke();
                    used = "invoke";
                }
                else if (el.TryGetCurrentPattern(TogglePattern.Pattern, out pat))
                {
                    ((TogglePattern)pat).Toggle();
                    used = "toggle";
                }
                else if (el.TryGetCurrentPattern(
                    SelectionItemPattern.Pattern, out pat))
                {
                    ((SelectionItemPattern)pat).Select();
                    used = "selection_item";
                }
                else if (el.TryGetCurrentPattern(
                    ExpandCollapsePattern.Pattern, out pat))
                {
                    ExpandCollapsePattern ec = (ExpandCollapsePattern)pat;
                    if (ec.Current.ExpandCollapseState ==
                        ExpandCollapseState.Collapsed)
                        ec.Expand();
                    else
                        ec.Collapse();
                    used = "expand_collapse";
                }
                else
                {
                    throw new Exception(
                        "element has no invoke/toggle/selection_item/" +
                        "expand_collapse pattern: " + captured);
                }
                Dictionary<string, object> r = summary;
                r["invoked"] = true;
                r["pattern"] = used;
                return r;
            });
            logName = captured;
            return result;
        }

        public static Dictionary<string, object> SetValue(
            Dictionary<string, object> p, out string logName)
        {
            string text = ParamString(p, "text");
            if (text == null)
            {
                object v;
                if (p.TryGetValue("text", out v) && v != null)
                    text = Convert.ToString(v);
                else throw new Exception("ui_set_value needs text");
            }
            string captured = "";
            Dictionary<string, object> result =
                Run<Dictionary<string, object>>(delegate()
            {
                AutomationElement el = Locate(p);
                captured = SafeName(el);
                Dictionary<string, object> summary = ElementSummary(el);
                object pat;
                if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out pat))
                    throw new Exception(
                        "element does not support ValuePattern: " + captured);
                ValuePattern vp = (ValuePattern)pat;
                if (vp.Current.IsReadOnly)
                    throw new Exception("element value is read-only: " + captured);
                vp.SetValue(text);
                Dictionary<string, object> r = summary;
                r["set"] = true;
                bool isPassword = false;
                try { isPassword = el.Current.IsPassword; } catch { }
                if (isPassword)
                {
                    r["value_readback"] = null;
                    r["matches"] = null;
                }
                else
                {
                    string readback = "";
                    try { readback = vp.Current.Value ?? ""; } catch { }
                    r["value_readback"] = Truncate(readback, 100);
                    r["matches"] = readback == text;
                }
                return r;
            });
            logName = captured + " len=" + text.Length;
            return result;
        }

        public static Dictionary<string, object> Focus(
            Dictionary<string, object> p, out string logName)
        {
            string captured = "";
            Dictionary<string, object> result =
                Run<Dictionary<string, object>>(delegate()
            {
                AutomationElement el = Locate(p);
                captured = SafeName(el);
                Dictionary<string, object> r = ElementSummary(el);
                el.SetFocus();
                r["focused"] = true;
                return r;
            });
            logName = captured;
            return result;
        }

        // Self-test helper: snapshot own window by title, return node count.
        public static int SnapshotNodeCount(string windowTitle)
        {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["window_title"] = windowTitle;
            Dictionary<string, object> r = Snapshot(p);
            return Convert.ToInt32(r["node_count"]);
        }
    }
}
