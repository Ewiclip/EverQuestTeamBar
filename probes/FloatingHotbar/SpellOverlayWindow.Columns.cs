using D = System.Drawing;
using System.Windows.Interop;
namespace TeamBar;

internal sealed partial class SpellOverlayWindow
{
    private D.Rectangle? columnPlacement;
    internal D.Rectangle ColumnBounds => wholeBounds;
    internal bool ColumnGestureActive => edit is not null;
    internal SpellOverlayDefinition? ColumnLayoutPreview => edit?.Preview;
    internal Action<SpellOverlayWindow>? ColumnLayoutChanged;
    internal double ColumnDeviceScale(SpellOverlayDefinition definition) => GetDpiForWindow(new WindowInteropHelper(this).EnsureHandle()) / 96.0 * definition.Scale;
    internal D.Size ColumnNaturalSize(SpellOverlayDefinition definition)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        return SpellOverlayLayout.NaturalPixels(naturalSize.Width, naturalSize.Height, GetDpiForWindow(handle) / 96.0, definition.Scale);
    }
    internal void PlaceColumn(SpellOverlayDefinition definition, GameFrame frame, D.Rectangle bounds)
    { columnPlacement = bounds; Place(definition, frame); }
    internal void ClearColumnPlacement() => columnPlacement = null;
    internal void AcceptColumnLayout(SpellOverlayDefinition definition)
    {
        currentDefinition = definition;
        if (columnPlacement is not null) columnPlacement = wholeBounds;
        if (currentState is not null) Render(definition, currentState);
    }
}
