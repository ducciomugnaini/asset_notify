using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace AssetNotify;

internal static class TrayIcon
{
    public static Icon Create(Size size)
    {
        using var bitmap = new Bitmap(size.Width, size.Height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.ScaleTransform(size.Width / 32f, size.Height / 32f);
            using var rim = new SolidBrush(Color.FromArgb(123, 69, 12));
            using var gold = new SolidBrush(Color.FromArgb(255, 202, 68));
            graphics.FillEllipse(rim, 1, 1, 30, 30);
            graphics.FillEllipse(gold, 3, 3, 26, 26);

            using var font = new Font(FontFamily.GenericSansSerif, 22, FontStyle.Bold, GraphicsUnit.Pixel);
            using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            graphics.DrawString("$", font, Brushes.Black, new RectangleF(0, 0, 32, 32), centered);
        }

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
