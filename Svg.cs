using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace QuackDroid;

/// <summary>Shows a brand SVG as it is. Handles what those files contain: a viewBox and plain paths.</summary>
static class Svg
{
    public static Drawing Load(string file)
    {
        using var stream = Application.GetResourceStream(new Uri(file, UriKind.Relative)).Stream;
        var svg = XDocument.Load(stream).Root;
        var box = svg.Attribute("viewBox").Value.Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(new(box[0], box[1], box[2], box[3])) };
        foreach (var p in svg.Elements().Where(x => x.Name.LocalName == "path"))
        {
            string A(string name) => p.Attribute(name)?.Value;
            Brush Fill(string name) => A(name) is null or "none" ? null : (Brush)new BrushConverter().ConvertFromString(A(name));
            var pen = Fill("stroke") is { } stroke
                ? new Pen(stroke, double.Parse(A("stroke-width") ?? "1", CultureInfo.InvariantCulture)) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }
                : null;
            group.Children.Add(new GeometryDrawing(Fill("fill"), pen, Geometry.Parse(A("d"))));
        }
        return group;
    }
}
