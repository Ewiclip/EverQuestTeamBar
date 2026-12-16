using C = System.Windows.Controls;
using M = System.Windows.Media;
using S = System.Windows.Shapes;
using W = System.Windows;

namespace TeamBar;

public partial class EqUiProfilesWindow
{
    private sealed record WindowChoice(EqUiLayoutWindow Window, M.Brush IssueBrush)
    {
        public string Name => Window.Label;
        public string Geometry => Window.Bounds is { } r ? $"{r.X}, {r.Y} · {r.Width} × {r.Height}" : "No complete rectangle";
        public string Details => string.Join(" ", new[]
        {
            Window.Visibility switch { EqUiWindowVisibility.Hidden => "Hidden in the saved file.", EqUiWindowVisibility.Unknown => "Visibility unknown.", _ => "Shown in the saved file." },
            string.Join(" ", Window.Errors.Concat(Window.Warnings))
        }.Where(text => text.Length > 0));
    }

    private void RefreshPreview()
    {
        if (!initialized || closed) return;
        string? selectedSection = (WindowRows.SelectedItem as WindowChoice)?.Window.Section;
        preview = null;
        syncPreview = null;
        syncError = null;
        if (document is null || LayoutPicker.SelectedItem is not string key)
            PreviewPlaceholder.Text = "Choose a saved profile or preview a character's saved UI file.";
        else if (!TryCanvas(out int width, out int height))
            PreviewPlaceholder.Text = "Enter the intended game client width and height to check the saved positions. No size is assumed for Windowed.";
        else
        {
            preview = EqUiGameplayGeometry.Preview(document, key, width, height, InspectRestore.IsChecked == true);
            if (inspectedSource is not null && SyncModes.IsChecked == true)
            {
                try { preview = BuildSyncPreview(key, width, height); }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException or InvalidOperationException)
                {
                    syncError = error.Message;
                }
            }
            PreviewPlaceholder.Text = "No complete rectangles can be drawn for this selection. See the window details below.";
        }

        var windows = preview?.Windows ?? [];
        var included = windows.Where(window => ShowHidden.IsChecked == true || window.Visibility != EqUiWindowVisibility.Hidden).ToArray();
        var rows = included.OrderBy(window => window.HasErrors ? 0 : window.Offscreen ? 1 : window.PartlyOffscreen ? 2 : window.Bounds is null ? 3 : 4)
            .ThenBy(window => window.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(window => new WindowChoice(window, window.HasErrors || window.Offscreen || window.PartlyOffscreen
                ? new M.SolidColorBrush(M.Color.FromRgb(244, 177, 115)) : Brush("Muted", M.Colors.Gray))).ToArray();
        updating = true;
        try
        {
            WindowRows.ItemsSource = rows;
            WindowRows.SelectedItem = rows.FirstOrDefault(row => row.Window.Section == selectedSection);
        }
        finally { updating = false; }

        if (preview is { } ready)
        {
            int hidden = windows.Count(window => window.Visibility == EqUiWindowVisibility.Hidden);
            PreviewSummary.Text = (syncPreview is not null && PreviewOther.IsChecked == true ? $"Synced {ready.LayoutKey} · " : "") +
                $"{ready.CanvasWidth} × {ready.CanvasHeight} client area · " +
                $"{included.Count(window => window.Bounds.HasValue)} positioned · {included.Count(window => window.Offscreen)} outside · " +
                $"{included.Count(window => window.PartlyOffscreen)} clipped · {included.Count(window => !window.Bounds.HasValue)} unplaced" +
                (ShowHidden.IsChecked != true && hidden > 0 ? $" · {hidden} hidden omitted" : "");
            string[] messages = ready.Errors.Concat(ready.Warnings).ToArray();
            if (syncError is not null) messages = ["Sync unavailable. " + syncError, .. messages];
            if (ready.Windows.Any(window => window.HasErrors)) messages = ["Invalid or ambiguous window values prevent loading this profile. See the highlighted rows.", .. messages];
            if (ready.Windows.Any(window => window.Bounds is null)) messages = [.. messages, "Some skin-sized windows have no complete saved rectangle and cannot be drawn."];
            PreviewWarnings.Text = string.Join(" ", messages);
            PreviewWarnings.ToolTip = PreviewWarnings.Text.Length > 0 ? PreviewWarnings.Text : null;
        }
        else
        {
            PreviewSummary.Text = "Choose a source layout and enter its destination client size.";
            PreviewWarnings.Text = document is null ? "" : string.Join(" ", document.Errors.Concat(document.Warnings));
            PreviewWarnings.ToolTip = PreviewWarnings.Text.Length > 0 ? PreviewWarnings.Text : null;
        }
        UpdateButtons();
        DrawPreview();
    }

    private void DrawPreview()
    {
        if (!initialized || closed) return;
        Diagram.Children.Clear();
        var windows = preview?.Windows.Where(window => ShowHidden.IsChecked == true || window.Visibility != EqUiWindowVisibility.Hidden).ToArray() ?? [];
        PreviewPlaceholder.Visibility = preview is null || windows.All(window => window.Bounds is null || window.Offscreen)
            ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (preview is not { } ready) return;
        if (windows.Any(window => window.Bounds is not null) && windows.All(window => window.Bounds is null || window.Offscreen))
            PreviewPlaceholder.Text = "All positioned windows are outside this client area. Review the highlighted rows before loading.";
        double availableWidth = PreviewHost.ActualWidth - 8, availableHeight = PreviewHost.ActualHeight - 8;
        if (availableWidth <= 0 || availableHeight <= 0) return;
        double scale = Math.Min(availableWidth / ready.CanvasWidth, availableHeight / ready.CanvasHeight);
        double width = ready.CanvasWidth * scale, height = ready.CanvasHeight * scale;
        var viewport = new C.Canvas { Width = width, Height = height, ClipToBounds = true, Background = new M.SolidColorBrush(M.Color.FromRgb(12, 20, 25)) };
        C.Canvas.SetLeft(viewport, (PreviewHost.ActualWidth - width) / 2);
        C.Canvas.SetTop(viewport, (PreviewHost.ActualHeight - height) / 2);
        Diagram.Children.Add(viewport);
        viewport.Children.Add(new S.Rectangle { Width = width, Height = height, Stroke = Brush("Line", M.Colors.DimGray), StrokeThickness = 1, IsHitTestVisible = false });

        string? selected = (WindowRows.SelectedItem as WindowChoice)?.Window.Section;
        foreach (var window in windows.Where(window => window.Bounds.HasValue && !window.Offscreen)
            .OrderBy(window => window.Section == selected ? 1 : 0))
        {
            var rect = window.Bounds!.Value;
            bool highlight = window.Section == selected;
            var color = highlight ? M.Color.FromRgb(255, 222, 129)
                : window.PartlyOffscreen ? M.Color.FromRgb(244, 151, 106)
                : window.Visibility == EqUiWindowVisibility.Unknown ? M.Color.FromRgb(195, 180, 130)
                : window.Visibility == EqUiWindowVisibility.Hidden ? M.Color.FromRgb(126, 140, 150)
                : M.Color.FromRgb(113, 207, 188);
            double rectWidth = Math.Max(1, rect.Width * scale), rectHeight = Math.Max(1, rect.Height * scale);
            var shape = new S.Rectangle
            {
                Width = rectWidth, Height = rectHeight, StrokeThickness = highlight ? 2.5 : 1,
                Stroke = new M.SolidColorBrush(color), Fill = new M.SolidColorBrush(M.Color.FromArgb(highlight ? (byte)66 : (byte)28, color.R, color.G, color.B)),
                ToolTip = new WindowChoice(window, Brush("Text", M.Colors.White)).Name + "\n" +
                    new WindowChoice(window, Brush("Text", M.Colors.White)).Geometry + "\n" +
                    new WindowChoice(window, Brush("Text", M.Colors.White)).Details
            };
            if (window.Visibility != EqUiWindowVisibility.Shown) shape.StrokeDashArray = new M.DoubleCollection([4, 3]);
            shape.MouseLeftButtonDown += (_, e) =>
            {
                var row = WindowRows.Items.OfType<WindowChoice>().FirstOrDefault(item => item.Window.Section == window.Section);
                WindowRows.SelectedItem = row;
                if (row is not null) WindowRows.ScrollIntoView(row);
                e.Handled = true;
            };
            C.Canvas.SetLeft(shape, rect.X * scale); C.Canvas.SetTop(shape, rect.Y * scale);
            viewport.Children.Add(shape);
            if (rectWidth >= 20 && rectHeight >= 10)
            {
                string name = window.Label;
                if (name.Length * 5.5 > rectWidth - 6 || rectHeight < 13)
                    name = name switch
                    {
                        "Extended targets" => "XT", "Target’s target" => "ToT", "Combat abilities" => "Disc",
                        "Mercenary" => "Merc", "EQ menu" => "EQ", _ => name.Replace("Hotbar ", "#", StringComparison.Ordinal)
                    };
                var label = new C.TextBlock
                {
                    Text = name, FontSize = Math.Min(11, rectHeight - 2), Foreground = new M.SolidColorBrush(color),
                    Width = Math.Max(1, rectWidth - 4), Height = Math.Min(rectHeight, 16), TextAlignment = W.TextAlignment.Center,
                    TextTrimming = W.TextTrimming.CharacterEllipsis, IsHitTestVisible = false
                };
                C.Canvas.SetLeft(label, rect.X * scale + 2);
                C.Canvas.SetTop(label, rect.Y * scale + Math.Max(0, (Math.Min(rectHeight, height - rect.Y * scale) - label.Height) / 2));
                viewport.Children.Add(label);
            }
        }
        // Rectangles are replaced as a unit. Complete their arrange pass before
        // an immediate preview capture or a first paint of an unshown window.
        Diagram.UpdateLayout();
    }

    private void PreviewHost_SizeChanged(object sender, W.SizeChangedEventArgs e) => DrawPreview();
    private void WindowRows_Changed(object sender, C.SelectionChangedEventArgs e) { if (!updating) DrawPreview(); }
    private M.Brush Brush(string key, M.Color fallback) => TryFindResource(key) as M.Brush ?? new M.SolidColorBrush(fallback);
}
