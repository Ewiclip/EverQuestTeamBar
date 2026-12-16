#if !TEAMBAR_PUBLIC_RELEASE
using C = System.Windows.Controls;
using M = System.Windows.Media;
using W = System.Windows;

namespace TeamBar;

public partial class EqUiProfilesWindow
{
    internal static void RunUiTests(string output)
    {
        var checks = new List<string>();
        void Check(bool passed, string name) { if (!passed) throw new InvalidOperationException(name); checks.Add(name); }
        string root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "ui-preview-fixture-" + Guid.NewGuid().ToString("N"))).FullName;
        string installation = Directory.CreateDirectory(Path.Combine(root, "Example game")).FullName;
        string sourcePath = Path.Combine(installation, "UI_Caster_Example_SHM.ini");
        string teamPath = Path.Combine(root, "team.json");
        TeamEditing.Save(teamPath, new TeamDefinition(1, [new("caster", "Caster")], [new("caster-shm", "caster", "Shaman")], []), []);
        const string sourceText = """
            [Main]
            UISkin=dark_example
            [PlayerWindow]
            XPosWindowed=24
            YPosWindowed=22
            WidthWindowed=220
            HeightWindowed=80
            RestoreXPosWindowed=30
            RestoreYPosWindowed=25
            RestoreWidthWindowed=220
            RestoreHeightWindowed=80
            XPos1920x1080=24
            YPos1920x1080=22
            Width1920x1080=220
            Height1920x1080=80
            Show=1
            [TargetWindow]
            XPosWindowed=380
            YPosWindowed=22
            WidthWindowed=280
            HeightWindowed=90
            Show=1
            [MainChat]
            XPosWindowed=24
            YPosWindowed=500
            WidthWindowed=600
            HeightWindowed=275
            Show=1
            [HotButtonWnd]
            XPosWindowed=680
            YPosWindowed=640
            WidthWindowed=420
            HeightWindowed=120
            Show=1
            [Chat 3]
            XPosWindowed=950
            YPosWindowed=40
            WidthWindowed=190
            HeightWindowed=100
            [HotButtonWnd2]
            XPosWindowed=4300
            YPosWindowed=50
            WidthWindowed=180
            HeightWindowed=100
            Show=1
            [BuffWindow]
            XPosWindowed=1090
            YPosWindowed=350
            WidthWindowed=250
            HeightWindowed=180
            Show=1
            [HotButtonWnd4]
            XPosWindowed=400
            YPosWindowed=240
            WidthWindowed=250
            HeightWindowed=180
            Show=0
            [InventoryWindow]
            XPosWindowed=350
            YPosWindowed=200
            WidthWindowed=200
            HeightWindowed=200
            Show=1
            [HotButtonWnd5]
            XPosWindowed=350
            YPosWindowed=200
            Show=1
            """;
        File.WriteAllText(sourcePath, sourceText);
        var store = new EqUiProfileStore(Path.Combine(root, "snapshots"), Path.GetFullPath);
        var saved = store.Save("Main screen · caster", sourcePath, 1200, 800);
        var owner = new SetupWindow(teamPath, Path.Combine(root, "unused-controller.exe"), () => new([], []), true,
            new MemoryUserSettingsStore(), () => []);
        EqUiLayoutBinding? assigned = null;
        var window = new EqUiProfilesWindow(owner, new(store), "Three characters", binding => assigned = binding, autoDiscovery: false);
        var content = (W.FrameworkElement)window.Content;
        if (content is C.Panel panel) panel.Background = window.Background;
        void Layout(double width = 1236, double height = 870)
        {
            content.Measure(new(width, height)); content.Arrange(new W.Rect(0, 0, width, height)); content.UpdateLayout();
            W.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, W.Threading.DispatcherPriority.ContextIdle);
            window.DrawPreview();
            content.UpdateLayout();
        }
        void Capture(string destination, int width, int height)
        {
            var bitmap = new M.Imaging.RenderTargetBitmap(width, height, 96, 96, M.PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new M.Imaging.PngBitmapEncoder(); encoder.Frames.Add(M.Imaging.BitmapFrame.Create(bitmap));
            using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            encoder.Save(file);
        }
        try
        {
            Check(!window.ApplyProfile.IsEnabled && !window.AssignProfile.IsEnabled && !window.SaveSnapshot.IsEnabled,
                "A blank manager cannot save, load or assign a profile.");
            window.SavedProfiles.ItemsSource = new[] { new SavedChoice(saved.Metadata) };
            window.EmptyProfiles.Visibility = W.Visibility.Collapsed;
            window.ShowProfile(saved);
            Layout();
            Check(window.preview is { CanvasWidth: 1200, CanvasHeight: 800 } && window.WindowRows.Items.Count == 8,
                "A selected snapshot uses its recorded preview size and hides saved-hidden windows by default.");
            window.ShowProfile(saved with { Metadata = saved.Metadata with { ClientWidth = 1920, ClientHeight = 1080 } });
            Check(window.preview is { LayoutKey: "1920x1080", CanvasWidth: 1920, CanvasHeight: 1080 } &&
                window.CanvasSourceHint.Text.Contains("match the recorded client size", StringComparison.Ordinal),
                "An exact resolution-specific saved layout is preferred over unrelated Windowed coordinates when its recorded client size matches.");
            window.LayoutPicker.SelectedItem = "Windowed";
            window.RefreshPreview();
            Check(window.preview?.LayoutKey == "Windowed",
                "An explicit source-layout choice is retained during redraw instead of being replaced by the automatic default.");
            window.ShowProfile(saved);
            Check(window.preview!.Windows.Single(item => item.Section == "HotButtonWnd2").Offscreen &&
                window.preview.Windows.Single(item => item.Section == "BuffWindow").PartlyOffscreen &&
                window.preview.Windows.Single(item => item.Section == "HotButtonWnd5").Bounds is null &&
                !window.preview.Windows.Any(item => item.Section == "InventoryWindow"),
                "Only gameplay panels appear. Outside, clipped and incomplete panels remain distinguishable.");
            Check(window.WindowRows.Items.OfType<WindowChoice>().Any(row => row.Window.Visibility == EqUiWindowVisibility.Unknown) &&
                window.AssignProfile.IsEnabled && !window.ApplyProfile.IsEnabled,
                "Unknown visibility is shown while loading remains unavailable without a matching character.");
            window.ShowHidden.IsChecked = true;
            Check(window.WindowRows.Items.Count == 9, "Showing hidden windows adds their rows without inventing visibility.");
            window.ShowHidden.IsChecked = false;
            window.CanvasWidthField.Text = "800"; window.CanvasHeightField.Text = "600";
            Check(window.preview is { CanvasWidth: 800, CanvasHeight: 600 } &&
                window.preview.Windows.Single(item => item.Section == "PlayerWindow").Bounds?.X == 24,
                "Changing destination size preserves the saved coordinates instead of scaling them.");
            window.LayoutPicker.SelectedItem = "1920x1080";
            window.CanvasWidthField.Text = "1100"; window.CanvasHeightField.Text = "700";
            window.RefreshPreview();
            Check(window.preview is { LayoutKey: "1920x1080", CanvasWidth: 1100, CanvasHeight: 700 },
                "A numeric source layout can be reviewed on a different destination size, which ordinary redraws preserve.");
            window.AssignProfile_Click(window, new());
            Check(assigned is { LayoutKey: "1920x1080", Width: 1100, Height: 700 } && assigned.SnapshotId == saved.Metadata.Id,
                "Assigning records the selected snapshot, source geometry and reviewed destination without sending game input.");
            window.InspectRestore.IsChecked = true;
            Check(!window.AssignProfile.IsEnabled && !window.ApplyProfile.IsEnabled,
                "Restore geometry is inspection only and cannot be assigned or loaded.");
            window.ShowProfile(saved with { Metadata = saved.Metadata with { ClientWidth = null, ClientHeight = null } });
            Check(window.preview is null && !window.AssignProfile.IsEnabled && window.CanvasWidthField.Text.Length == 0,
                "A Windowed snapshot with no recorded client size has no invented canvas.");
            window.ShowProfile(saved with { Text = sourceText.Replace("XPosWindowed=24", "XPosWindowed=bad", StringComparison.Ordinal) });
            Check(window.preview is { HasErrors: true } && !window.ApplyProfile.IsEnabled && !window.AssignProfile.IsEnabled,
                "Malformed saved geometry is available for inspection but cannot be applied or assigned.");
            window.ShowProfile(saved);
            window.CanvasWidthField.Text = "0";
            Check(window.preview is null && !window.AssignProfile.IsEnabled && !window.ApplyProfile.IsEnabled,
                "An invalid canvas size disables dependent actions.");
            window.ShowProfile(saved);
            var client = new DetectedClient(123, 456, 789, 0, new("Caster", 10, 130));
            var current = new EqUiCurrentCharacter(client, installation, [sourcePath], 1200, 800);
            window.characters = [current];
            window.CharacterPicker.ItemsSource = new[] { new CharacterChoice(current) };
            window.CharacterPicker.SelectedIndex = 0;
            Check(window.ApplyProfile.IsEnabled, "A valid profile can be loaded only after its matching recipient is selected.");
            window.inspectedSource = store.Inspect(sourcePath); window.selectedProfile = null;
            window.SnapshotName.Text = ""; window.UpdateButtons();
            Check(!window.SaveSnapshot.IsEnabled && !window.ApplyProfile.IsEnabled,
                "An unsaved source with an empty name cannot be saved or loaded.");
            window.SnapshotName.Text = "New copy";
            Check(window.SaveSnapshot.IsEnabled, "A named, explicitly inspected source enables saving a new snapshot.");
            window.capture = current with { Width = 1920, Height = 1080 };
            window.SetDocument(sourceText, 1920, 1080);
            Check(window.SaveSnapshot.IsEnabled && window.LayoutPicker.SelectedItem as string == "Windowed" &&
                window.NameHint.Text.Contains("Windowed only", StringComparison.Ordinal),
                "A restored client uses Windowed even if a numeric layout matches its dimensions.");
            window.LayoutPicker.SelectedItem = "1920x1080";
            Check(!window.SaveSnapshot.IsEnabled, "A different preview cannot replace the active layout when saving.");
            window.capture = window.capture with { Maximized = true };
            window.SetDocument(sourceText, 1920, 1080);
            Check(window.SaveSnapshot.IsEnabled && window.LayoutPicker.SelectedItem as string == "1920x1080",
                "The maximized client picks its exact numeric layout.");
            window.capture = window.capture with { Height = 1079 };
            window.SetDocument(sourceText, 1920, 1079);
            Check(!window.SaveSnapshot.IsEnabled && window.NameHint.Text.Contains("1920x1079", StringComparison.Ordinal),
                "Missing maximized positions do not silently fall back to another resolution.");
            window.ShowProfile(saved with { Metadata = saved.Metadata with { ClientWidth = 1920, ClientHeight = 1080, ExportLayoutKey = "Windowed" } });
            Check(window.LayoutPicker.SelectedItem as string == "Windowed", "The recorded source mode wins on reopening.");
            window.ShowProfile(saved);
            window.SourceHint.Text = "Synthetic example · no game process or input used";
            window.SetStatus("Example preview. Orange rows need attention; select any rectangle to find its details.");
            Layout();
            string imagePath = Path.Combine(root, "ui-profile-preview.png");
            var viewport = window.Diagram.Children.OfType<C.Canvas>().Single();
            Check(viewport.ActualWidth > 100 && viewport.ActualHeight > 100 &&
                viewport.Children.OfType<W.Shapes.Rectangle>().Count(shape => shape.ActualWidth > 10 && shape.ActualHeight > 10) >= 6 &&
                viewport.Children.OfType<C.TextBlock>().Any(label => label.ActualWidth > 10 && label.ActualHeight > 0),
                "The preview has a measured viewport, arranged rectangles and labels, not only a valid data model.");
            Check(Equals(window.SavedProfiles.Background, window.Brush("Field", M.Colors.White)) &&
                Equals(window.ShowHidden.Foreground, window.Brush("Text", M.Colors.White)),
                "Saved lists and checkbox labels use the current application theme.");
            Capture(imagePath, 1236, 870);
            window.ProfileScroll.ScrollToBottom(); Layout();
            string detailsImagePath = Path.Combine(root, "ui-profile-details.png");
            Capture(detailsImagePath, 1236, 870);
            Layout(936, 650);
            window.ProfileScroll.ScrollToTop(); Layout(936, 650);
            string compactImagePath = Path.Combine(root, "ui-profile-compact.png");
            Capture(compactImagePath, 936, 650);
            window.ProfileScroll.ScrollToBottom(); Layout(936, 650);
            string compactDetailsImagePath = Path.Combine(root, "ui-profile-compact-details.png");
            Capture(compactDetailsImagePath, 936, 650);
            Check(content.DesiredSize.Width <= 936.1 && content.DesiredSize.Height <= 650.1,
                "The compact manager keeps a bounded viewport with scroll access to the preview and actions.");
            Check(File.ReadAllText(sourcePath) == sourceText && store.List().Length == 1,
                "Inspecting, changing the preview and assigning a preset leave the fixture source and snapshot store unchanged.");
            const string syncText = "[Main]\nUISkin=dark_example\n[HotButtonWnd6]\nXPosWindowed=3432\nYPosWindowed=3970\nWidthWindowed=661\nHeightWindowed=63\nShow=1\n";
            File.WriteAllText(sourcePath, syncText);
            window.inspectedSource = store.Inspect(sourcePath);
            window.selectedProfile = null;
            window.SaveSourcePanel.Visibility = W.Visibility.Visible;
            window.SnapshotName.Text = "Three characters";
            window.SetDocument(syncText, 3438, 1360);
            window.SyncModes.IsChecked = true;
            Check(!window.SaveSnapshot.IsEnabled && !window.InspectRestore.IsEnabled,
                "Sync without a destination size cannot save or use restore coordinates.");
            window.OtherWidth.Text = "3440"; window.OtherHeight.Text = "1369";
            window.PreviewOther.IsChecked = true;
            Check(window.SaveSnapshot.IsEnabled && window.preview?.LayoutKey == "3440x1369" &&
                window.preview.Windows.Single().Bounds == new Rectangle(2776,1243,661,63) &&
                window.LayoutPicker.SelectedItem as string == "Windowed",
                "Reviewing the opposite mode keeps the source choice and renders translated positions.");
            window.AssignOnSave.IsChecked = true;
            assigned = null;
            // A normal button click runs inside WPF's dispatcher. This fixture
            // has no Application.Run loop, so install its continuation context.
            var priorContext = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new W.Threading.DispatcherSynchronizationContext(window.Dispatcher));
                window.SaveSnapshot_Click(window, new());
            }
            finally { SynchronizationContext.SetSynchronizationContext(priorContext); }
            var deadline = Environment.TickCount64 + 10000;
            while (window.busy && Environment.TickCount64 < deadline)
            {
                W.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, W.Threading.DispatcherPriority.ContextIdle);
                Thread.Sleep(5);
            }
            Check(!window.busy && window.selectedProfile?.Metadata.Sync is not null &&
                assigned is { LayoutKey: "Windowed", Width: 3438, Height: 1360 } &&
                assigned.SnapshotId == window.selectedProfile.Metadata.Id &&
                File.ReadAllText(sourcePath) == syncText &&
                window.selectedProfile.Metadata.ExportLayoutKey == "Windowed" &&
                store.ExportName(window.selectedProfile.Metadata) is { } alias &&
                File.ReadAllText(Path.Combine(installation, alias)) == syncText,
                "An opted-in save creates the named copies and attaches the correct source mode without changing EQ.");
            window.LayoutPicker.SelectedItem = "3440x1369";
            Check(window.preview is { CanvasWidth: 3440, CanvasHeight: 1369 } && !window.CanvasWidthField.IsEnabled,
                "Saved synced profiles retain their reviewed canvas sizes.");
            CollectorFormat.WriteNew(output, new { passed = true, checks, imagePath, detailsImagePath, compactImagePath, compactDetailsImagePath, gameInputSent = false, gameFilesRead = false,
                scope = "Fixture-only WPF layout; no windows were shown and no game discovery or activation was invoked." });
        }
        finally { window.Close(); owner.Close(); }
    }
}
#endif
