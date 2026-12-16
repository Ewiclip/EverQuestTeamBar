namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    private static void TestLegacyDefaultRegion(Action<bool, string> check)
    {
        var area = PreferredArea(Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required."));
        using var game = new Source(Color.Teal, area.Location, framed: true, passive: true, showInactive: true);
        game.Open("Legacy theme-region fixture");
        var originalFrame = game.Bounds;
        var originalClient = game.ClientSize;
        var originalRegion = WindowShape(game.Handle);
        bool originalRendering = ThemedFrame(game.Handle);
        var placements = new GameViewPlacements(false);
        try
        {
            Rectangle[] small = [new(area.Left + 20, area.Top + 40, 480, 300)];
            placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Legacy fixture"], small, hideTitleBars: true);
            object Clip() => RestoreEntries(placements).Single().GetType().GetProperty("SlotClip")!
                .GetValue(RestoreEntries(placements).Single())!;
            var clip = Clip();
            var previousProperty = clip.GetType().GetProperty("PreviousRegion")!;
            check(previousProperty.GetValue(clip) is null, "A new verified theme-default crop does not save a fixed previous-region bitmap.");

            // RGNDATA for the whole frame, as older journals captured it before
            // installing their client-only crop. Only this owned fixture's
            // journal entry is replaced; its actual crop remains untouched.
            var frame = game.Bounds.Size;
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true))
                foreach (int value in new[] { 32, 1, 1, 16, 0, 0, frame.Width, frame.Height, 0, 0, frame.Width, frame.Height })
                    writer.Write(value);
            var legacyRegion = bytes.ToArray();
            previousProperty.SetValue(clip, legacyRegion);
            check(previousProperty.GetValue(clip) is byte[] saved && saved.SequenceEqual(legacyRegion),
                "The fixture contains an older journal's dimension-bound full-frame PreviousRegion.");
            Rectangle[] larger = [small[0] with { Width = 650, Height = 380 }];
            var fitted = placements.PrepareSources([(game.Handle, Environment.ProcessId)], ["Legacy fixture"], larger, hideTitleBars: true);
            check(fitted.Single() == larger[0] && placements.MatchesActiveSlot(game.Handle, larger[0]) &&
                Clip().GetType().GetProperty("PreviousRegion")!.GetValue(Clip()) is null,
                "Resizing an older journal's crop regenerates the native frame instead of carrying its old fixed-size region forward.");
        }
        finally { placements.Restore(); }
        check(game.Bounds == originalFrame && game.ClientSize == originalClient && WindowShape(game.Handle) == originalRegion &&
            ThemedFrame(game.Handle) == originalRendering && RestoreEntries(placements).Length == 0 && game.Input.Count == 0,
            "Legacy-region cleanup restores original geometry, native region, DWM rendering and recovery ownership without input.");
    }
}
