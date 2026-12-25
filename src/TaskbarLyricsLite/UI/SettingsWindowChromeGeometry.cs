namespace TaskbarLyricsLite.UI;

/// <summary>Physical-pixel geometry shared by custom window layout and resize hit-testing.</summary>
internal static class SettingsWindowChromeGeometry
{
    public static int ResizeGrip(int dpi) => Math.Max(4, (int)(4 * Math.Max(96, dpi) / 96f));

    // A maximized framed HWND can extend outside rcWork by the invisible resize border.
    // Keep the WebView/client inside the active monitor's working area without changing the HWND.
    public static Rectangle MaximizedClient(Rectangle proposed, Rectangle work)
    {
        var client = Rectangle.Intersect(proposed, work);
        return client.Width > 0 && client.Height > 0 ? client : proposed;
    }
}
