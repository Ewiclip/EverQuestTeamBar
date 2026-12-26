using System.Globalization;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using W = System.Windows;

namespace TeamBar;

public partial class GameViewResolutionWindow : W.Window
{
    private sealed record Choice(string Label, GameViewResolution? Size, string? Snapshot = null, string? LayoutKey = null);
    private readonly GameViewResolution? current;
    private readonly GameViewClientResolution[] clients;
    private readonly EqUiLayoutBinding[] assigned;
    private readonly EqUiProfileStore? library;
    private bool filling;
    private int revision;
    private bool closed;
    internal GameViewResolution? Chosen { get; private set; }

    internal GameViewResolutionWindow(W.Window owner, GameViewResolution? value, EqUiLayoutBinding[]? bindings,
        EqUiProfileStore? store = null, GameViewClientResolution[]? clients = null)
    {
        Owner = owner;
        Topmost = owner.Topmost;
        Resources.MergedDictionaries.Add(owner.Resources);
        InitializeComponent();
        Icon = AppBranding.WindowIcon;
        current = value;
        this.clients = clients ?? [];
        assigned = bindings ?? [];
        var area = Screen.FromHandle(new W.Interop.WindowInteropHelper(owner).Handle).WorkingArea;
        var dpi = M.VisualTreeHelper.GetDpi(owner);
        Height = Math.Clamp(area.Height / dpi.DpiScaleY - 24, MinHeight, Height);
        Width = Math.Clamp(area.Width / dpi.DpiScaleX - 24, MinWidth, Width);
        Invalid.Text = GameViewResolution.RangeHint;
        Confirm.IsEnabled = Sources.IsEnabled = PixelWidth.IsEnabled = PixelHeight.IsEnabled = false;
        try { library = store ?? new EqUiProfileStore(); }
        catch (Exception ex) when (Unavailable(ex)) { ReportLibraryError(); }
        Closed += (_, _) => closed = true;
        Loaded += FillSources;
    }

    private static bool Unavailable(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or OverflowException or System.Text.Json.JsonException;

    private void ReportLibraryError()
    {
        LibraryMessage.Text = "Some saved UIs could not be read. You can still enter a resolution.";
        LibraryMessage.Visibility = W.Visibility.Visible;
    }

    private async void FillSources(object sender, W.RoutedEventArgs e)
    {
        Loaded -= FillSources;
        EqUiProfileMetadata[] saved = [];
        if (library is not null)
        {
            try
            {
                saved = await Task.Run(library.List);
                if (library.ListWarnings.Length != 0) ReportLibraryError();
            }
            catch (Exception ex) when (Unavailable(ex)) { ReportLibraryError(); }
        }
        if (closed) return;
        List<Choice> choices = [];
        foreach (var binding in assigned)
        {
            var dimensions = new GameViewResolution(binding.Width, binding.Height);
            var entry = saved.FirstOrDefault(p => p.Id == binding.SnapshotId);
            if (dimensions.Valid)
                choices.Add(new($"{dimensions}  ·  Assigned UI  ·  {entry?.Name ?? binding.LayoutKey}", dimensions, binding.SnapshotId, binding.LayoutKey));
        }
        var monitors = GameViewMonitor.Connected();
        foreach (var client in clients)
            if (client.Label(monitors) is { } label) choices.Add(new(label, client.Size));
        foreach (var monitor in monitors.OrderByDescending(m => m.Primary))
        {
            var dimensions = new GameViewResolution(monitor.Bounds.Width, monitor.Bounds.Height);
            if (dimensions.Valid)
                choices.Add(new($"{MonitorIdentification.Label(monitor.Device)}  ·  Full display  ·  {dimensions}", dimensions));
        }
        foreach (var profile in saved)
        {
            var dimensions = new GameViewResolution(profile.ClientWidth ?? 0, profile.ClientHeight ?? 0);
            if (profile.ExportLayoutKey is { } key && EqUiLayoutParser.TryGetLayoutSize(key, out var size))
                dimensions = new(size.Width, size.Height);
            if (!dimensions.Valid || choices.Any(c => c.Snapshot == profile.Id && c.Size == dimensions)) continue;
            choices.Add(new($"{dimensions}  ·  {profile.Character}  ·  {profile.Name}", dimensions, profile.Id, profile.ExportLayoutKey));
        }
        GameViewResolution[] presets = [new(1920, 1080), new(2560, 1440), new(3440, 1440), new(3840, 2160)];
        foreach (var size in presets)
            if (!choices.Any(c => c.Size == size)) choices.Add(new(size.ToString(), size));
        if (current != null && !choices.Any(c => c.Size == current)) choices.Insert(0, new($"Configured size  ·  {current}", current));
        choices.Add(new("Custom size", null));
        Sources.ItemsSource = choices;
        Sources.IsEnabled = PixelWidth.IsEnabled = PixelHeight.IsEnabled = true;
        Sources.SelectedItem = current == null ? choices[0] : choices.First(c => c.Size == current);
    }

    private async void Source_Changed(object sender, C.SelectionChangedEventArgs e)
    {
        int request = ++revision;
        if (Sources.SelectedItem is not Choice choice) return;
        if (choice.Size is not { } size) { RefreshSize(); return; }
        filling = true;
        PixelWidth.Text = size.Width.ToString(CultureInfo.InvariantCulture);
        PixelHeight.Text = size.Height.ToString(CultureInfo.InvariantCulture);
        filling = false;
        RefreshSize();
        if (choice.Snapshot is not { } id || library == null) return;
        PreviewHint.Text = "Reading saved UI…";
        try
        {
            var preview = await Task.Run(() =>
            {
                var document = EqUiLayoutParser.Parse(library.Load(id).Text);
                string key = choice.LayoutKey ?? document.LayoutKeys.FirstOrDefault(k => k == $"{size.Width}x{size.Height}") ?? "Windowed";
                return EqUiGameplayGeometry.Preview(document, key, size.Width, size.Height);
            });
            if (closed || revision != request) return;
            foreach (var panel in preview.Windows.Where(p => p.Visibility != EqUiWindowVisibility.Hidden && !p.Offscreen))
            {
                if (panel.Bounds is not { Width: > 0, Height: > 0 } bounds) continue;
                var outline = new C.Border
                {
                    Width = bounds.Width, Height = bounds.Height, ToolTip = panel.Label,
                    BorderThickness = new W.Thickness(Math.Max(1, Math.Min(size.Width, size.Height) / 120d))
                };
                outline.SetResourceReference(C.Border.BorderBrushProperty, panel.PartlyOffscreen ? "Error" : "Accent");
                outline.SetResourceReference(C.Border.BackgroundProperty, "Surface");
                C.Canvas.SetLeft(outline, bounds.X);
                C.Canvas.SetTop(outline, bounds.Y);
                Picture.Children.Add(outline);
            }
            PreviewHint.Text = Picture.Children.Count > 0
                ? "Saved UI preview. Only the resolution will be used. Existing UI assignments stay unchanged."
                : "No visible HUD positions in this copy. Only the resolution will be used.";
        }
        catch (Exception error) when (Unavailable(error))
        {
            if (revision == request && !closed) PreviewHint.Text = "Preview unavailable. You can still use these dimensions.";
        }
    }

    private void Pixels_Changed(object sender, C.TextChangedEventArgs e)
    {
        if (filling || Sources.SelectedIndex < 0) return;
        if (Sources.SelectedItem is Choice { Size: not null }) Sources.SelectedIndex = Sources.Items.Count - 1;
        else RefreshSize();
    }

    private void RefreshSize()
    {
        int.TryParse(PixelWidth.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int width);
        int.TryParse(PixelHeight.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int height);
        var size = new GameViewResolution(width, height);
        Confirm.IsEnabled = size.Valid;
        Invalid.Visibility = size.Valid ? W.Visibility.Collapsed : W.Visibility.Visible;
        Picture.Children.Clear();
        Picture.Width = size.Valid ? width : 1;
        Picture.Height = size.Valid ? height : 1;
        Picture.Visibility = size.Valid ? W.Visibility.Visible : W.Visibility.Hidden;
        PreviewCaption.Text = size.Valid ? $"{size}  ·  {(double)width / height:0.##}∶1" : "Resolution preview";
        PreviewHint.Text = "Choose a saved UI to preview its window positions. This setting changes the resolution only.";
        Chosen = size.Valid ? size : null;
    }

    private void Confirm_Click(object sender, W.RoutedEventArgs e)
    {
        if (Chosen is not null) DialogResult = true;
    }
}
