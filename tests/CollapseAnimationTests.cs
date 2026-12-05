using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinIsland;

internal static class CollapseAnimationTests
{
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    public static async Task Run(Action<bool, string> check)
    {
        var window = new IslandWindow(false) { IsHitTestVisible = false, Title = "WinIsland collapse regression" };
        try
        {
            window.Show();
            window.SetExpanded(true, false);
            await Task.Delay(80);
            window.UpdateLayout();
            var hwnd = new WindowInteropHelper(window).Handle;
            GetWindowRect(hwnd, out var originalBounds);
            Point originalCenter = window.Island.PointToScreen(new Point(200, 0));
            double previousWidth = window.IslandClip.Rect.Width;
            bool stableWindow = true, stableCenter = true, monotonic = true;
            int frames = 0, compactFrames = 0;
            var clock = Stopwatch.StartNew();
            EventHandler sample = (_, _) =>
            {
                GetWindowRect(hwnd, out var bounds);
                stableWindow &= bounds.Equals(originalBounds);
                var center = window.Island.PointToScreen(new Point(200, 0));
                stableCenter &= Math.Abs(center.X - originalCenter.X) < 1;
                double width = window.IslandClip.Rect.Width;
                monotonic &= width <= previousWidth + 0.01;
                previousWidth = width;
                frames++;
                if (clock.ElapsedMilliseconds >= 280 && Math.Abs(width - 190) < 0.01) compactFrames++;
            };
            CompositionTarget.Rendering += sample;
            try
            {
                window.SetExpanded(false);
                await Task.Delay(750);
            }
            finally { CompositionTarget.Rendering -= sample; }
            check(frames >= 2 && compactFrames > 0, "Collapse regression observes animation and settled frames");
            check(stableWindow, "Native window never resizes or moves at the end of a collapse");
            check(stableCenter, "Pill stays centered throughout collapse and settling");
            check(monotonic, "Pill width never rebounds during collapse or settling");
            check(window.IslandClip.Rect == new Rect(105, 0, 190, 34), "Collapse finishes at exactly 190 by 34 DIPs");
            check(!window.IslandClip.HasAnimatedProperties, "Collapse releases its animation clocks");
            var bitmap = new RenderTargetBitmap(400, 160, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var pixels = new byte[400 * 160 * 4];
            bitmap.CopyPixels(pixels, 400 * 4, 0);
            int minX = 400, minY = 160, maxX = -1, maxY = -1;
            for (int y = 0; y < 160; y++)
                for (int x = 0; x < 400; x++)
                    if (pixels[(y * 400 + x) * 4 + 3] != 0)
                    {
                        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                        minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    }
            check(minX == 105 && maxX == 294 && minY == 0 && maxY == 33,
                "Rendered pill is 190 by 34 pixels with zero alpha everywhere outside it");
        }
        finally { window.Close(); }
    }
}
