using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace PokeCatchLauncher
{
    internal sealed partial class Browser
    {
        // The relay can wait 4.5 seconds for the online page. During that time a newly
        // opened tab may still have the loopback address in place of its final title.
        readonly Dictionary<string, DateTime> openingUntil = new Dictionary<string, DateTime>();

        internal async Task ShowPlannerAsync(string id, IntPtr target, int pid, string url)
        {
            using (var stop = new CancellationTokenSource())
            {
                var token = stop.Token;
                var probe = Task.Run(() =>
                {
                    if (!Scan().TryGetValue(id, out var current) || current.Pid != pid || current.AppMode ||
                        !current.Windows.Contains(target) || !Native.BelongsTo(target, pid))
                        throw new InvalidOperationException("账号窗口已变化，请重新打开该账号的侧栏。");
                    return PlannerTabs.Select(target, pid, token);
                });
                if (await Task.WhenAny(probe, Task.Delay(3500, token)) != probe)
                {
                    stop.Cancel();
                    throw new InvalidOperationException("Edge 没有及时响应，请稍后重试，或在启动器的「···」选择「重新打开助手页面」。");
                }
                stop.Cancel();
                if (await probe)
                {
                    openingUntil.Remove(id);
                    return;
                }
            }
            if (openingUntil.TryGetValue(id, out var until) && until > DateTime.UtcNow) return;
            if (!Native.BelongsTo(target, pid)) throw new InvalidOperationException("该账号窗口已关闭。");
            openingUntil[id] = DateTime.UtcNow.AddSeconds(6);
            try { await Task.Run(() => OpenPlanner(id, url)); }
            catch { openingUntil.Remove(id); throw; }
        }
    }

    internal static class PlannerTabs
    {
        // Edge can append a memory-use reading to a native tab's accessible name.
        // The title is used only to focus an existing tab, never for account authorization.
        static readonly string[] Titles = { "PokéCatch · 训练家助手", "PokeCatch · 地下通道配队" };
        static readonly Regex MemorySuffix = new Regex(
            @"\A - (?:記憶體使用量|内存使用量|内存使用情况|内存占用量|Memory usage|Memory Usage) - [0-9.,]+ [KMGT]?B\z",
            RegexOptions.CultureInvariant);
        internal static bool IsPlanner(string title) => title != null && Titles.Any(name =>
            title == name || (title.StartsWith(name, StringComparison.Ordinal) &&
            MemorySuffix.IsMatch(title.Substring(name.Length))));

        // Stay in the specified window's native Edge tab strip. Never descend into
        // a web document, invoke a page control or focus an unrelated browser.
        internal static bool Select(IntPtr target, int pid, CancellationToken stop)
        {
            try
            {
                var root = AutomationElement.FromHandle(target);
                if (root == null || root.Current.ProcessId != pid ||
                    root.Current.NativeWindowHandle != unchecked((int)target.ToInt64()) ||
                    !root.Current.ClassName.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal)) return false;
                var walker = TreeWalker.RawViewWalker;
                int remaining = 480;
                IEnumerable<AutomationElement> Children(AutomationElement parent)
                {
                    for (var c = walker.GetFirstChild(parent); c != null; c = walker.GetNextSibling(c))
                    {
                        stop.ThrowIfCancellationRequested();
                        if (--remaining < 0) throw new InvalidOperationException();
                        if (c.Current.ProcessId == pid && c.Current.ControlType != ControlType.Document) yield return c;
                    }
                }
                var strip = root;
                foreach (string part in new[] {"BrowserRootView", "NonClientView", "EdgeBrowserFrameViewWin",
                    "BrowserView", "EdgeTabStripRegionView", "EdgeTabStrip", "EdgeTabContainerImpl"})
                {
                    strip = Children(strip).FirstOrDefault(c => c.Current.ClassName == part);
                    if (strip == null) return false;
                }
                foreach (var tab in Children(strip))
                {
                    if (tab.Current.ControlType != ControlType.TabItem || tab.Current.ClassName != "EdgeTab" ||
                        !IsPlanner(tab.Current.Name) || !tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var p))
                        continue;
                    var item = (SelectionItemPattern)p;
                    var selected = item.Current.IsSelected;
                    if (!tab.Current.IsEnabled || !IsPlanner(tab.Current.Name) || !Native.BelongsTo(target, pid)) return false;
                    stop.ThrowIfCancellationRequested();
                    if (!selected) item.Select();
                    if (Native.BelongsTo(target, pid)) Native.SetForegroundWindow(target);
                    return true;
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException ||
                ex is COMException || ex is ArgumentException) { }
            return false;
        }
    }
}
