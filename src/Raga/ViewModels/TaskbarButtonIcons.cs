using System.Windows.Media;

namespace Raga.ViewModels;

internal static class TaskbarButtonIcons
{
    public static readonly DrawingImage Previous = CreateIcon("M 3,3 L 5,3 L 5,13 L 3,13 Z M 13,3 L 6,8 L 13,13 Z");
    public static readonly DrawingImage Play = CreateIcon("M 4,2 L 13,8 L 4,14 Z");
    public static readonly DrawingImage Pause = CreateIcon("M 3,2 L 6,2 L 6,14 L 3,14 Z M 10,2 L 13,2 L 13,14 L 10,14 Z");
    public static readonly DrawingImage Next = CreateIcon("M 3,3 L 10,8 L 3,13 Z M 11,3 L 13,3 L 13,13 L 11,13 Z");

    private static DrawingImage CreateIcon(string geometryData)
    {
        var geometry = Geometry.Parse(geometryData);
        var drawing = new GeometryDrawing(Brushes.White, null, geometry);
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
