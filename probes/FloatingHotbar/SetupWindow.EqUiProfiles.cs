using W = System.Windows;
namespace TeamBar;

public partial class SetupWindow
{
    private void EqUiProfiles_Click(object sender, W.RoutedEventArgs e)
    {
        try
        {
            if (OwnedWindows.OfType<EqUiProfilesWindow>().FirstOrDefault() is { } open) { open.Activate(); return; }
            var selected = ScreenLayoutPicker.SelectedItem as GameViewLayout;
            var coordinator = new EqUiProfileCoordinator();
            void Assign(EqUiLayoutBinding binding)
            {
                if (selected is null) throw new InvalidOperationException("Select a screen preset first.");
                var current = GameViewLayouts.Load(profilePath).SingleOrDefault(l => l.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("That screen preset is no longer saved.");
                var metadata = coordinator.Store.Load(binding.SnapshotId).Metadata;
                var retained = (current.UiLayouts ?? []).Where(prior =>
                {
                    var other = coordinator.Store.Load(prior.SnapshotId).Metadata;
                    return !metadata.Character.Equals(other.Character, StringComparison.OrdinalIgnoreCase) ||
                        metadata.Persona is not null && other.Persona is not null && !string.Equals(metadata.Persona, other.Persona, StringComparison.OrdinalIgnoreCase) ||
                        !ScreenInstallation.Same(metadata.Installation, other.Installation);
                }).ToArray();
                var updated = GameViewLayouts.Update(profilePath, current.Name, latest =>
                {
                    if (!System.Text.Json.JsonSerializer.Serialize(current, Program.Json).Equals(System.Text.Json.JsonSerializer.Serialize(latest, Program.Json), StringComparison.Ordinal))
                        throw new InvalidOperationException("This screen preset changed. Reopen the UI profile selector.");
                    return latest with { UiLayouts = [.. retained, binding] };
                });
                screensHost?.UpdateActiveUiBindings(profilePath, updated);
                LoadScreenLayouts(current.Name);
                ScreenFeedback($"Saved UI assigned to {current.Name}." + (metadata.Sync is null
                    ? " It will load on the next explicit Apply layout."
                    : " It will load on Apply layout and End layout."));
            }
            new EqUiProfilesWindow(this, coordinator, selected?.Name, selected is null ? null : Assign).Show();
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }

    private void ClearEqUiProfiles_Click(object sender, W.RoutedEventArgs e)
    {
        try
        {
            if (ScreenLayoutPicker.SelectedItem is not GameViewLayout selected) return;
            var current = GameViewLayouts.Load(profilePath).Single(l => l.Name.Equals(selected.Name, StringComparison.OrdinalIgnoreCase));
            var updated = GameViewLayouts.Update(profilePath, current.Name, latest => latest with { UiLayouts = null });
            screensHost?.UpdateActiveUiBindings(profilePath, updated);
            LoadScreenLayouts(current.Name);
            ScreenFeedback("Saved UIs detached from this screen preset. The saved copies are still available.");
        }
        catch (Exception error) { ScreenFeedback(error.Message, error: true); }
    }
}
