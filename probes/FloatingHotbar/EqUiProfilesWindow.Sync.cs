using System.Globalization;
using W = System.Windows;

namespace TeamBar;

public partial class EqUiProfilesWindow
{
    private void ClearSource()
    {
        inspectedSource = null; document = null; capture = null; documentText = "";
        SaveSourcePanel.Visibility = W.Visibility.Collapsed;
        updating = true;
        SyncModes.IsChecked = PreviewOther.IsChecked = false;
        LayoutPicker.ItemsSource = null;
        updating = false;
        PreviewTitle.Text = "Preview the selected character’s UI";
        ProfileDetails.Text = CanvasSourceHint.Text = "";
        RefreshPreview();
    }

    private async void ExportCopy_Click(object sender, W.RoutedEventArgs e)
    {
        if (selectedProfile is not { } selected || LayoutPicker.SelectedItem is not string layoutKey) return;
        await RunBusy(async () =>
        {
            string name = await Task.Run(() => coordinator.Store.ExportNamed(selected.Metadata.Id, layoutKey));
            if (closed) return;
            ShowProfile(selected);
            SetStatus($"Verified the named copy in EQ · {name}");
        });
    }

    private void SyncModes_Changed(object sender, W.RoutedEventArgs e)
    {
        if (!initialized || updating) return;
        bool enabled = SyncModes.IsChecked == true;
        SyncPanel.Visibility = enabled ? W.Visibility.Visible : W.Visibility.Collapsed;
        updating = true;
        PreviewOther.IsChecked = false;
        if (enabled)
        {
            InspectRestore.IsChecked = false;
            AssignOnSave.IsChecked = saveBinding is not null && presetName is not null &&
                string.Equals(TeamBarApplication.Current?.ActiveGameViewName, presetName, StringComparison.OrdinalIgnoreCase);
        }
        updating = false;
        if (enabled) SuggestOtherMode();
        RefreshPreview();
    }

    private void SuggestOtherMode()
    {
        bool wantMax = LayoutPicker.SelectedItem as string == "Windowed";
        OtherModeLabel.Text = wantMax ? "Maximized client" : "Windowed client";
        Size? suggested = null;
        string hint = "Enter the other mode’s game area, excluding the Windows frame.";
        if (capture is { } live && TeamBarApplication.Current?.ActiveGameViewSession?.OriginalUiState(live.Client) is { } original &&
            original.Maximized == wantMax)
        {
            suggested = original.Size;
            hint = "Using the original client size recorded before this screen layout.";
        }
        else if (wantMax && document is not null && TryCanvas(out int width, out int height))
        {
            var sizes = document.LayoutKeys.Select(key => EqUiLayoutParser.TryGetLayoutSize(key, out var size) ? size : Size.Empty)
                .Where(s => !s.IsEmpty && Math.Abs(s.Width - width) <= 64 && Math.Abs(s.Height - height) <= 128)
                .OrderBy(s => Math.Abs(s.Width - width) + Math.Abs(s.Height - height)).ToArray();
            if (sizes.Length > 0)
            {
                suggested = sizes[0];
                hint = "Nearest saved size suggested. Verify the maximized client size before saving.";
            }
        }
        updating = true;
        OtherWidth.Text = suggested?.Width.ToString(CultureInfo.InvariantCulture) ?? "";
        OtherHeight.Text = suggested?.Height.ToString(CultureInfo.InvariantCulture) ?? "";
        PreviewOther.IsChecked = false;
        SyncHint.Text = hint + " Sync keeps panel sizes and edge spacing. Team Bar retains the original INI.";
        updating = false;
    }

    private EqUiLayoutPreview BuildSyncPreview(string key, int width, int height)
    {
        if (!int.TryParse(OtherWidth.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int otherWidth) ||
            !int.TryParse(OtherHeight.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int otherHeight))
            throw new InvalidDataException("Enter both dimensions of the other client area to preview sync.");
        bool maximized = key != "Windowed";
        if (capture is { } live && (live.Maximized != maximized || width != live.Width || height != live.Height))
            throw new InvalidDataException("Choose the current window mode and detected client size as the source for sync.");
        if (maximized && key != $"{width}x{height}")
            throw new InvalidDataException("The selected saved resolution must match the maximized client size.");
        var sync = maximized ? new EqUiSyncSettings(width, height, otherWidth, otherHeight, true)
            : new EqUiSyncSettings(otherWidth, otherHeight, width, height);
        string text = sync.Render(documentText);
        var mode = sync.ForMode("", PreviewOther.IsChecked == true ? !maximized : maximized);
        var result = EqUiGameplayGeometry.Preview(text, mode.LayoutKey, mode.Width, mode.Height);
        syncPreview = sync;
        return result;
    }
}
