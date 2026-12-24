using System.Windows;
using System.Windows.Media;

namespace QuackDroid;

/// <summary>The logo with its rim and antennae in the accent colour. make-icon.ps1 draws the same shapes into duck.ico, in the default accent (green), so that Windows and the open app show the same icon.</summary>
static class Logo
{
    public static readonly Color Tile = Color.FromRgb(0x23, 0x26, 0x2E);
    public static readonly Color Orange = Color.FromRgb(0xFF, 0x8F, 0x1F);

    /// <summary>The accent's hue, as bright and saturated as it needs to be to stand out on the dark tile.</summary>
    public static Color Vivid(Color accent)
    {
        double max = Math.Max(accent.R, Math.Max(accent.G, accent.B)) / 255.0, min = Math.Min(accent.R, Math.Min(accent.G, accent.B)) / 255.0;
        var saturation = max == min ? 0 : (max - min) / (1 - Math.Abs(max + min - 1));
        // A greyish accent stays grey; a colourful one is pushed to full strength so it does not turn pastel.
        if (saturation > .25) saturation = .95;
        double r = accent.R / 255.0, g = accent.G / 255.0, b = accent.B / 255.0, d = max - min;
        var hue = d == 0 ? 0 : max == r ? ((g - b) / d + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        for (var light = .55; ; light += .03)
        {
            var c = (1 - Math.Abs(2 * light - 1)) * saturation;
            var x = c * (1 - Math.Abs(hue % 2 - 1));
            var (cr, cg, cb) = (int)hue switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
            byte Channel(double v) => (byte)Math.Round(Math.Clamp(v + light - c / 2, 0, 1) * 255);
            var result = Color.FromRgb(Channel(cr), Channel(cg), Channel(cb));
            if (Accents.Contrast(result, Tile) >= 4.5 || light >= .95) return result;
        }
    }

    public static DrawingImage Draw(Color accent)
    {
        var colour = new SolidColorBrush(accent);
        var tile = new SolidColorBrush(Tile);
        var group = new DrawingGroup();
        void Add(Brush fill, Geometry shape, Pen pen = null) => group.Children.Add(new GeometryDrawing(fill, pen, shape));
        Pen Line(Brush brush, double width) => new(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var outline = new SolidColorBrush(Color.FromRgb(0x2A, 0x15, 0x12));
        var metal = new SolidColorBrush(Color.FromRgb(0xC9, 0xD1, 0xDC));

        Add(tile, new RectangleGeometry(new Rect(24, 24, 976, 976), 210, 210), new Pen(colour, 48));
        var stalks = Geometry.Parse("M410,380 L310,170 M670,380 L770,170");
        Add(null, stalks, Line(outline, 52));
        Add(null, stalks, Line(metal, 22));
        foreach (var x in (double[])[310, 770]) Add(colour, new EllipseGeometry(new Point(x, 170), 40, 40), new Pen(outline, 20));
        // The duck goes on last: its hair covers the foot of each antenna.
        group.Children.Add(Duck("duck-head.svg", new Rect(162, 230, 746, 746), new Rect(142, 40, 746, 746)));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>Puts the brand drawing's viewBox into a square of the logo.</summary>
    static Drawing Duck(string file, Rect to, Rect box)
    {
        var scale = to.Width / box.Width;
        var placed = new DrawingGroup { Transform = new MatrixTransform(scale, 0, 0, scale, to.X - box.X * scale, to.Y - box.Y * scale) };
        placed.Children.Add(Svg.Load(file));
        return placed;
    }
}
