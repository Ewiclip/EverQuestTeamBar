using W = System.Windows;
using System.Windows.Controls.Primitives;

namespace TeamBar;

partial class SpellOverlayManagerWindow
{
    private void ResizeInspector(object sender, DragDeltaEventArgs e)
    {
        if (InspectorSize.ActualWidth < 365) return;
        double available = Math.Max(365, DockWorkspaceGrid.ActualWidth - 184 - 24 - 295);
        InspectorSize.MaxWidth = Math.Clamp(InspectorSize.ActualWidth - e.HorizontalChange, 365, available);
        DockWorkspaceGrid.Resources["DockInspectorWidth"] = new W.GridLength(InspectorSize.MaxWidth);
    }

    private void ResetInspector(object sender, W.Input.MouseButtonEventArgs e)
    {
        InspectorSize.MaxWidth = 485;
        DockWorkspaceGrid.Resources["DockInspectorWidth"] = new W.GridLength(.78, W.GridUnitType.Star);
    }
}

partial class OverlayButtonEditor
{
    private void ResizePencil(object sender, DragDeltaEventArgs e)
    {
        var screen = System.Windows.Forms.Screen.FromHandle(new W.Interop.WindowInteropHelper(this).Handle);
        double right = PointToScreen(new(ActualWidth,0)).X;
        double scale = W.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        double limit = Math.Max(410, ActualWidth + (screen.WorkingArea.Right - right) / scale);
        HasBeenMovedByUser = true;
        Width = Math.Clamp(ActualWidth + e.HorizontalChange, 410, limit);
    }
}
