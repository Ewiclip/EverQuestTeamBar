using System.Globalization;
using System.Windows.Data;

namespace TeamBar;

public sealed class ButtonIconPreviewConverter : IValueConverter
{
    public double Size { get; set; } = 22;
    public string EmptyGlyph { get; set; } = "";

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string? key = value as string;
        if (key is null && EmptyGlyph.Length == 0) return null;
        return OverlayButtonEditor.IconPreview(key, Size, key is null ? EmptyGlyph : "◇");
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
