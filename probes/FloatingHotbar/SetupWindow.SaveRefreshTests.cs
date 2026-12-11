namespace TeamBar;

public partial class SetupWindow
{
    private void TestSavedInputRefresh(Action<bool, string> check)
    {
        var originalPublish = PublishSavedInput;
        string originalName = selected!.Label;
        string buttonPath = StandaloneButtons.PathFor(profilePath, selected.Id);
        bool failing = true;
        int attempts = 0;
        string? adopted = null;
        PublishSavedInput = (_, _, buttons) =>
        {
            attempts++;
            if (failing) throw new IOException("Synthetic live settings refresh failure.");
            adopted = buttons.Single(b => b.Value.Id == selected.Id).Value.Label;
        };
        try
        {
            NameField.Text = "Saved before refresh";
            check(FlushAutoSave() && !selected.Dirty && savedInputRefreshPending && autoSaveTimer.IsEnabled,
                "Settings preserves a committed button and schedules live adoption after a refresh failure.");
            check(StandaloneButtons.Load(profilePath).Single(b => b.Value.Id == selected.Id).Value.Label == "Saved before refresh"
                && SaveState.Text == "Changes saved · live update pending",
                "A failed live update cannot label a successfully saved button as unsaved.");
            NameField.Text = "Newer saved edit";
            check(FlushAutoSave() && !selected.Dirty && savedInputRefreshPending,
                "An edit made during pending adoption commits a new revision before retrying live settings.");
            byte[] buttonBytes = File.ReadAllBytes(buttonPath), profileBytes = File.ReadAllBytes(profilePath);
            var timestamp = new DateTime(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(buttonPath, timestamp); File.SetLastWriteTimeUtc(profilePath, timestamp);
            failing = false;
            long until = Environment.TickCount64 + 8000;
            while (savedInputRefreshPending && Environment.TickCount64 < until) { Settle(); Thread.Sleep(10); }
            check(!savedInputRefreshPending && !autoSaveTimer.IsEnabled && attempts >= 3 && adopted == "Newer saved edit"
                && File.ReadAllBytes(buttonPath).SequenceEqual(buttonBytes) && File.ReadAllBytes(profilePath).SequenceEqual(profileBytes)
                && File.GetLastWriteTimeUtc(buttonPath) == timestamp && File.GetLastWriteTimeUtc(profilePath) == timestamp,
                "Automatic adoption uses the latest committed revision without rewriting either button or profile.");
            var valid = selected;
            var unfinished = new ButtonDraft(new("unfinished-refresh-fixture", "Unfinished", [])) { Dirty = true };
            standaloneDrafts.Add(unfinished);
            try
            {
                ButtonList.SelectedItem = valid; Settle();
                failing = true;
                NameField.Text = "Valid with unfinished";
                bool saved = FlushAutoSave();
                check(!saved && !valid.Dirty && unfinished.Dirty && savedInputRefreshPending && autoSaveTimer.IsEnabled,
                    "An incomplete button does not prevent a valid button from saving while live adoption retries.");
                ButtonList.SelectedItem = unfinished; Settle();
                check(SaveState.Text == "Incomplete changes not saved" && ReviewDraftControl.Visibility == System.Windows.Visibility.Visible,
                    "Navigating while live adoption retries keeps unfinished drafts visible and reviewable.");
            }
            finally
            {
                standaloneDrafts.Remove(unfinished); ButtonList.SelectedItem = valid;
                failing = false; FlushAutoSave();
            }
        }
        finally
        {
            PublishSavedInput = originalPublish;
            NameField.Text = originalName;
            FlushAutoSave();
        }
    }
}
