using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;

namespace SnapForge
{
    /// <summary>
    /// Finds the UI pieces inside a window (panels, toolbars, lists, buttons…) so the capture overlay can
    /// highlight them on hover. Uses UI Automation plus child HWNDs, walked on a background thread with limits.
    /// </summary>
    public sealed class UiElementCache
    {
        const int MaxElements = 6000, MaxDepth = 40; // web pages nest far deeper than desktop UI
        static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(2.5);

        readonly ConcurrentDictionary<IntPtr, List<Int32Rect>> _done = new ConcurrentDictionary<IntPtr, List<Int32Rect>>();
        readonly ConcurrentDictionary<IntPtr, bool> _started = new ConcurrentDictionary<IntPtr, bool>();

        /// <summary>Raised (on a worker thread) when a window's elements become available.</summary>
        public event Action<IntPtr> Ready;

        /// <summary>Element rectangles (absolute physical screen coords) or null while still scanning.</summary>
        public List<Int32Rect> Get(IntPtr hwnd, Int32Rect windowAbs)
        {
            if (_done.TryGetValue(hwnd, out var list)) return list;
            if (_started.TryAdd(hwnd, true))
            {
                Task.Run(async () =>
                {
                    List<Int32Rect> rects;
                    try { rects = Scan(hwnd, windowAbs); } catch { rects = new List<Int32Rect>(); }
                    _done[hwnd] = rects;
                    Ready?.Invoke(hwnd);

                    // Browsers (Chromium, Firefox) only build their full page tree after the first
                    // accessibility request, so look again shortly and use the richer result.
                    foreach (var wait in new[] { 1500, 2500 })
                    {
                        await Task.Delay(wait);
                        if (_closed) return;
                        List<Int32Rect> again;
                        try { again = Scan(hwnd, windowAbs); } catch { continue; }
                        if (_closed) return;
                        if (!_done.TryGetValue(hwnd, out var current) || again.Count > current.Count)
                        {
                            _done[hwnd] = again;
                            Ready?.Invoke(hwnd);
                        }
                    }
                });
            }
            return null;
        }

        volatile bool _closed;

        /// <summary>
        /// Stops follow-up rescans and drops the Ready subscriber (call when the overlay closes), so pending
        /// rescans don't keep the closed overlay and its full-screen screenshot alive.
        /// </summary>
        public void Close()
        {
            _closed = true;
            Ready = null;
            _done.Clear();
        }

        /// <summary>Diagnostics from the most recent scan.</summary>
        public static string LastStats;

        /// <summary>Synchronous scan (used by tests).</summary>
        public static List<Int32Rect> Scan(IntPtr hwnd, Int32Rect windowAbs)
        {
            int maxDepthSeen = 0, offscreen = 0, skippedType = 0;
            bool depthCut = false;
            var offscreenRects = new List<Rect>();
            var seen = new HashSet<(int, int, int, int)>();
            var list = new List<Int32Rect>();
            void Add(int x, int y, int w, int h)
            {
                // Clip to the window, ignore slivers and the window itself.
                int x1 = Math.Max(x, windowAbs.X), y1 = Math.Max(y, windowAbs.Y);
                int x2 = Math.Min(x + w, windowAbs.X + windowAbs.Width), y2 = Math.Min(y + h, windowAbs.Y + windowAbs.Height);
                int cw = x2 - x1, ch = y2 - y1;
                if (cw < 16 || ch < 12) return;
                if (cw >= windowAbs.Width - 4 && ch >= windowAbs.Height - 4) return;
                if (seen.Add((x1, y1, cw, ch))) list.Add(new Int32Rect(x1, y1, cw, ch));
            }

            // 1. Child HWNDs (classic Win32 / WinForms apps).
            Native.EnumChildWindows(hwnd, (h, l) =>
            {
                if (Native.IsWindowVisible(h) && Native.GetWindowRect(h, out var r))
                    Add(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                return list.Count < MaxElements;
            }, IntPtr.Zero);

            // 2. UI Automation tree (WPF, UWP, Chromium/Electron, Office…), breadth-first with limits.
            var sw = Stopwatch.StartNew();
            var cr = new CacheRequest();
            cr.Add(AutomationElement.BoundingRectangleProperty);
            cr.Add(AutomationElement.IsOffscreenProperty);
            cr.Add(AutomationElement.ControlTypeProperty);
            AutomationElement root;
            using (cr.Activate()) root = AutomationElement.FromHandle(hwnd);
            var walker = TreeWalker.ControlViewWalker;
            var queue = new Queue<(AutomationElement el, int depth)>();
            queue.Enqueue((root, 0));
            int visited = 0;
            while (queue.Count > 0 && visited < MaxElements && sw.Elapsed < MaxTime)
            {
                var (el, depth) = queue.Dequeue();
                if (depth > maxDepthSeen) maxDepthSeen = depth;
                if (depth >= MaxDepth) { depthCut = true; continue; }
                AutomationElement child;
                try { child = walker.GetFirstChild(el, cr); } catch { continue; }
                while (child != null && visited < MaxElements && sw.Elapsed < MaxTime)
                {
                    visited++;
                    try
                    {
                        var r = (Rect)child.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                        bool off = (bool)child.GetCachedPropertyValue(AutomationElement.IsOffscreenProperty);
                        var type = child.GetCachedPropertyValue(AutomationElement.ControlTypeProperty) as ControlType;
                        if (off) offscreen++;
                        bool hasRect = !r.IsEmpty && r.Width > 0 && r.Height > 0;
                        if (hasRect)
                        {
                            // Bare labels and icons are rarely what you want to capture; their button/panel is.
                            if (type == ControlType.Text || type == ControlType.Image) skippedType++;
                            else if (off) offscreenRects.Add(r);
                            else Add((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                        }
                        // Always look inside containers: browsers (Firefox especially) mark some outer
                        // containers off-screen or give them no bounds although their content is visible.
                        // Only skip subtrees that are clearly outside the window.
                        bool outside = hasRect && (r.Right <= windowAbs.X || r.Bottom <= windowAbs.Y ||
                                                   r.Left >= windowAbs.X + windowAbs.Width || r.Top >= windowAbs.Y + windowAbs.Height);
                        if (!outside) queue.Enqueue((child, depth + 1));
                    }
                    catch { }
                    try { child = walker.GetNextSibling(child, cr); } catch { child = null; }
                }
            }
            // Some apps (Firefox-based browsers) flag nearly everything "off-screen", even visible page content.
            // When the flag is clearly unreliable, fall back to position: anything inside the window counts.
            bool distrustOffscreen = visited > 20 && offscreen > visited * 0.7;
            if (distrustOffscreen)
                foreach (var r in offscreenRects)
                    Add((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));

            string stop = sw.Elapsed >= MaxTime ? "time limit" : visited >= MaxElements ? "element limit" : depthCut ? "depth limit" : "complete";
            LastStats = $"{list.Count} rects, {visited} visited, depth {maxDepthSeen}, {offscreen} offscreen{(distrustOffscreen ? " (flag ignored)" : "")}, {skippedType} text/image, {sw.ElapsedMilliseconds} ms, stopped: {stop}";
            return list;
        }
    }
}
