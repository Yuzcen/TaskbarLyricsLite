using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

[DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
[DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2

var outPath = args.Length > 0 ? args[0] : "shot.png";
Rectangle rect;
if (args.Length >= 5)
{
    rect = new Rectangle(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]));
}
else
{
    rect = new Rectangle(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
}
using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format24bppRgb);
using (var g = Graphics.FromImage(bmp))
{
    g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size, CopyPixelOperation.SourceCopy);
}
bmp.Save(outPath, ImageFormat.Png);
Console.WriteLine($"saved {outPath} {rect}");
