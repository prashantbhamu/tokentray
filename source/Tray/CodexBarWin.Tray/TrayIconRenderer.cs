using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace CodexBarWin.Tray;
internal static class TrayIconRenderer
{
    internal static readonly Color CodexColor = Color.FromArgb(21, 21, 21);
    internal static readonly Color ClaudeColor = Color.FromArgb(232, 119, 34);
    internal static readonly Color GeminiColor = Color.FromArgb(22, 163, 74);
    // Outline of a bar while its login needs renewal (expired, rejected or signed out).
    internal static readonly Color ExpiredColor = Color.FromArgb(128, 133, 142);
    private static readonly Color Track = Color.FromArgb(211, 215, 221);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
    public static Icon Build(WeeklyIconState state, out nint handle)
    {
        using var bitmap = Render(state, Math.Clamp(SystemInformation.SmallIconSize.Width, 16, 64));
        handle = bitmap.GetHicon();
        return Icon.FromHandle(handle);
    }
    internal static Bitmap Render(WeeklyIconState state, int size)
    {
        IReadOnlyList<TrayBarEntry> bars = state.ActiveBars;
        using var high = new Bitmap(size * 4, size * 4, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(high))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size * 4f / 64f, size * 4f / 64f);
            float outline = Math.Max(2f, 48f / size);
            (float[] positions, float width) = BarGeometry(bars.Count);
            for (int i = 0; i < bars.Count && i < positions.Length; i++)
            {
                TrayBarEntry bar = bars[i];
                Color color = bar.NeedsLogin ? ExpiredColor : ProviderColor(bar.ProviderId);
                DrawBar(g, positions[i], width, bar.Fraction, color, outline);
            }
        }
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(high, new Rectangle(0, 0, size, size), 0, 0, high.Width, high.Height, GraphicsUnit.Pixel);
        }
        return bitmap;
    }
    internal static Color ProviderColor(string providerId) => providerId switch
    {
        "codex" => CodexColor,
        "claude" => ClaudeColor,
        "gemini" => GeminiColor,
        _ => ExpiredColor
    };
    private static (float[] Positions, float Width) BarGeometry(int count) => count switch
    {
        1 => (new[] { 18f }, 28f),
        2 => (new[] { 4f, 36f }, 24f),
        _ => (new[] { 2f, 24f, 46f }, 16f)
    };
    private static void DrawBar(Graphics g, float x, float width, double? fraction, Color color, float outline)
    {
        const float top = 2, height = 60, radius = 3;
        using var path = new GraphicsPath();
        path.AddArc(x, top, radius * 2, radius * 2, 180, 90);
        path.AddArc(x + width - radius * 2, top, radius * 2, radius * 2, 270, 90);
        path.AddArc(x + width - radius * 2, top + height - radius * 2, radius * 2, radius * 2, 0, 90);
        path.AddArc(x, top + height - radius * 2, radius * 2, radius * 2, 90, 90);
        path.CloseFigure();
        using var track = new SolidBrush(Track);
        g.FillPath(track, path);
        var saved = g.Save();
        g.SetClip(path, CombineMode.Intersect);
        if (fraction.HasValue && fraction.Value > 0)
        {
            float filled = height * (float)Math.Clamp(fraction.Value, 0, 1);
            using var progress = new SolidBrush(color);
            g.FillRectangle(progress, x, top + height - filled, width, filled);
        }
        // Clip the stroke inside the bar so its outer size and clear gap stay unchanged.
        // Always outline the gray track, even at zero usage or when data is unavailable.
        using var border = new Pen(color, outline * 2) { LineJoin = LineJoin.Round };
        g.DrawPath(border, path);
        g.Restore(saved);
    }
    public static void Destroy(nint handle) { if (handle != IntPtr.Zero) DestroyIcon(handle); }
}
