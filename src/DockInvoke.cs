using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace PokeCatchLauncher
{
    // Call from a worker thread. Walk named native browser containers only.
    // Neither the page title nor any control supplied by web content identifies a favorite.
    internal static class DockInvoke
    {
        private const string WrongPage = "无法确认当前游戏页。请在该窗口选中游戏标签，退出地址栏编辑后再试。";
        private const string Duplicate = "收藏栏上有多个同名同步书签。请核对「PC Box」收藏项，保留此账号的原版书签。";
        private const string Unavailable = "Edge 暂时无法调用同步书签。请在普通游戏窗口显示收藏栏后重试。";
        private const string Stale = "Edge 窗口或控件已变化，请确认对应入口仍在运行后重试。";

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        // Keep the authority comparison literal. In particular do not let the URI
        // parser normalize userinfo, escapes, Unicode lookalikes or backslashes.
        internal static bool MatchesOrigin(string value, string expectedOrigin, bool allowElidedScheme)
        {
            if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(expectedOrigin)) return false;
            Uri origin;
            if (!Uri.TryCreate(expectedOrigin, UriKind.Absolute, out origin) ||
                !(origin.Scheme == "https" || (origin.Scheme == "http" && origin.Host == "127.0.0.1")) ||
                origin.UserInfo.Length != 0) return false;
            string full = origin.GetLeftPart(UriPartial.Authority);
            if (!string.Equals(expectedOrigin, full, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(expectedOrigin, full + "/", StringComparison.OrdinalIgnoreCase)) return false;
            string prefix = origin.Scheme + "://";
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) value = value.Substring(prefix.Length);
            else if (!allowElidedScheme) return false;
            int cut = value.IndexOfAny(new[] {'/', '?', '#'});
            string authority = cut < 0 ? value : value.Substring(0, cut);
            if (authority.Any(c => c <= 32 || c >= 127)) return false;
            return string.Equals(authority, origin.Authority, StringComparison.OrdinalIgnoreCase)
                || (origin.IsDefaultPort && string.Equals(authority, origin.Authority + ":" + origin.Port,
                    StringComparison.OrdinalIgnoreCase));
        }

        private sealed class BrowserFrame
        {
            private readonly IntPtr window;
            private readonly int pid;
            private readonly string origin;
            private readonly AutomationElement browser, address, top;
            private readonly TreeWalker walker = TreeWalker.RawViewWalker;
            private int remaining = 1200;

            private IEnumerable<AutomationElement> Children(AutomationElement parent)
            {
                for (var c = walker.GetFirstChild(parent); c != null; c = walker.GetNextSibling(c))
                {
                    Require(--remaining >= 0, Stale);
                    if (c.Current.ProcessId == pid) yield return c;
                }
            }

            private AutomationElement Child(AutomationElement parent, string name, string error, bool optional = false)
            {
                AutomationElement found = null;
                foreach (var c in Children(parent))
                {
                    if (c.Current.ClassName != name || c.Current.ControlType == ControlType.Document) continue;
                    Require(found == null, error);
                    found = c;
                }
                Require(optional || found != null, error);
                return found;
            }

            internal BrowserFrame(IntPtr window, int pid, string origin)
            {
                this.window = window;
                this.pid = pid;
                this.origin = origin;
                Require(window != IntPtr.Zero && pid > 0 && Native.BelongsTo(window, pid), Stale);
                using (var proc = Process.GetProcessById(pid))
                    Require(string.Equals(proc.ProcessName, "msedge", StringComparison.OrdinalIgnoreCase), Stale);
                var root = AutomationElement.FromHandle(window);
                Require(root != null && root.Current.ProcessId == pid &&
                    root.Current.NativeWindowHandle == unchecked((int)window.ToInt64()) &&
                    root.Current.ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal), Stale);
                var shell = Child(Child(root, "BrowserRootView", Stale), "NonClientView", Stale);
                browser = Child(Child(shell, "EdgeBrowserFrameViewWin", Stale), "BrowserView", Stale);
                // In F11 mode Edge reparents the entire toolbar into a native overlay.
                var toolbarHost = Child(browser, "TopContainerView", Stale, true);
                var overlay = Child(shell, "TopContainerOverlayView", Stale, true);
                var full = overlay == null ? null : Child(overlay, "TopContainerView", Stale, true);
                Require((toolbarHost == null) != (full == null), Stale);
                top = toolbarHost ?? full;
                var toolbar = Child(top, "EdgeToolbarView", WrongPage);
                Require(toolbar.Current.ControlType == ControlType.ToolBar, WrongPage);
                address = Child(Child(toolbar, "LocationBarView", WrongPage), "OmniboxViewViews", WrongPage);
                Require(address.Current.ControlType == ControlType.Edit, WrongPage);
            }

            private static string Value(AutomationElement c)
            {
                object pattern;
                return c.TryGetCurrentPattern(ValuePattern.Pattern, out pattern)
                    ? ((ValuePattern)pattern).Current.Value : null;
            }

            // Only a top-level renderer in the main content area qualifies. A page
            // cannot supply its own replacement toolbar, address or nested document.
            private void Documents(AutomationElement parent, bool main, int depth, List<AutomationElement> docs)
            {
                Require(depth < 18, WrongPage);
                foreach (var c in Children(parent))
                {
                    if (c.Current.ControlType == ControlType.Document) continue;
                    string cls = c.Current.ClassName;
                    if (cls == "SidebarContentsSplitView" || cls == "MultiContentsView" || (main && cls == "View"))
                        Documents(c, main || cls == "MultiContentsView", depth + 1, docs);
                    else if (main && cls == "Chrome_RenderWidgetHostHWND")
                    {
                        foreach (var doc in Children(c))
                            if (doc.Current.ControlType == ControlType.Document &&
                                doc.Current.AutomationId == "RootWebArea" && doc.Current.IsControlElement)
                                docs.Add(doc);
                    }
                }
            }

            internal void CheckPage()
            {
                // Chromium may create the accessibility root on the first request.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var docs = new List<AutomationElement>();
                    Documents(browser, false, 0, docs);
                    Require(docs.Count <= 1, WrongPage);
                    string url = docs.Count == 1 ? Value(docs[0]) : null;
                    if (!string.IsNullOrEmpty(url))
                    {
                        Require(MatchesOrigin(url, origin, false) && !address.Current.HasKeyboardFocus &&
                            MatchesOrigin(Value(address), origin, true), WrongPage);
                        Require(Native.BelongsTo(window, pid), Stale);
                        return;
                    }
                    if (attempt < 2) Thread.Sleep(125);
                }
                throw new InvalidOperationException(WrongPage);
            }

            private AutomationElement FindFavorite(string label, out AutomationElement bar)
            {
                Require(!string.IsNullOrWhiteSpace(label), Unavailable);
                bar = Child(top, "BookmarkBarView", Unavailable, true);
                if (bar == null) return null;
                Require(bar.Current.ControlType == ControlType.ToolBar, Unavailable);
                // Edge may expose different items in the same bar as ListItem or Button.
                // Count all direct, exact-name matches before checking the accessible role.
                var hits = Children(bar).Where(c => c.Current.ClassName == "BookmarkButton" &&
                    c.Current.Name == label).Take(2).ToList();
                if (hits.Count == 0) return null;
                Require(hits.Count == 1, Duplicate);
                var target = hits[0];
                var role = target.Current.ControlType;
                Require(role == ControlType.ListItem || role == ControlType.Button, Unavailable);
                return target;
            }

            internal bool Click(string label)
            {
                AutomationElement bar;
                var target = FindFavorite(label, out bar);
                if (target == null)
                {
                    CheckPage();
                    return false;
                }
                object action;
                Require(target.TryGetCurrentPattern(InvokePattern.Pattern, out action), Unavailable);
                CheckPage();
                Require(target.Current.IsEnabled && target.Current.ClassName == "BookmarkButton" &&
                    target.Current.ProcessId == pid && target.Current.Name == label &&
                    Automation.Compare(walker.GetParent(target), bar) && Native.BelongsTo(window, pid), Stale);
                ((InvokePattern)action).Invoke();
                return true;
            }
        }

        internal static bool IsGame(IntPtr window, int pid, string expectedOrigin)
        {
            try { new BrowserFrame(window, pid, expectedOrigin).CheckPage(); return true; }
            catch (Exception) { return false; }
        }

        // Only a missing native item can be retried. Never repeat an Invoke,
        // including one which threw after Edge might have dispatched it.
        internal static bool TryInvoke(IntPtr window, int pid, string label, string expectedOrigin, CancellationToken stop)
        {
            try
            {
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt != 0) stop.WaitHandle.WaitOne(300);
                    stop.ThrowIfCancellationRequested();
                    if (new BrowserFrame(window, pid, expectedOrigin).Click(label)) return true;
                }
                return false;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (ex is InvalidOperationException && (ex.Message == WrongPage ||
                    ex.Message == Duplicate || ex.Message == Unavailable || ex.Message == Stale))
                    throw;
                throw new InvalidOperationException(Stale);
            }
        }
    }
}
