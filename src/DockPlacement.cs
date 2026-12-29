using System;
using System.Drawing;

namespace PokeCatchLauncher
{
    internal static class DockPlacement
    {
        // All rectangles use signed physical desktop coordinates, including monitors
        // above and to the left of the primary. Only the palette dimensions are DIPs.
        internal static Rectangle Calculate(Rectangle frame, Rectangle work, uint dpi, out bool compact)
        {
            var visible = Rectangle.Intersect(frame, work);
            int Pixels(int dip) => (int)Math.Round(dip * dpi / 96.0);
            int rail = Pixels(80);
            compact = visible.Height < Pixels(380) || frame.Left - work.Left < rail;
            if (visible.Width <= 0 || visible.Height <= 0) return Rectangle.Empty;
            if (!compact) return new Rectangle(frame.Left - rail, visible.Top, rail, visible.Height);

            int width = Math.Min(Pixels(32), work.Width);
            int height = Math.Min(Pixels(152), work.Height);
            int left = Math.Min(visible.Left, work.Right - width);
            int top = Math.Max(work.Top, Math.Min(visible.Top + (visible.Height - height) / 2, work.Bottom - height));
            return new Rectangle(left, top, width, height);
        }
    }
}
