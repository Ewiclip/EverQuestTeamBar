namespace TeamBar;

internal static partial class GameViewRuntimeTests
{
    internal static void RunConditionalTransitions(string output)
    {
        var checks = new List<string>();
        void Check(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
        var screen = Screen.PrimaryScreen ?? throw new InvalidOperationException("A display is required.");
        var area = PreferredArea(screen);
        using var first = new Source(Color.Teal, new(area.Left + 10, area.Top + 10), framed: true);
        using var second = new Source(Color.Maroon, new(area.Left + 30, area.Top + 30), framed: true);
        first.Open(); second.Open();
        Source[] windows = [first, second];
        var original = windows.Select(w => (w.Bounds, w.ClientSize)).ToArray();
        var sources = windows.Select(w => (w.Handle, Environment.ProcessId)).ToArray();
        string[] names = ["First", "Second"];
        Rectangle[] slots = [new(area.Left + 40, area.Top + 40, 460, 280), new(area.Left + 530, area.Top + 40, 390, 250)];
        var placements = new GameViewPlacements(false);
        try
        {
            foreach (bool hidden in new[] { false, true, false })
            {
                var ordered = sources.Select(s => windows.Single(w => w.Handle == s.Handle)).ToArray();
                var clients = placements.PrepareSources(sources, names, slots, hideTitleBars: hidden, overlapRendererRefreshes: true);
                Check(ordered.Select((w, i) => placements.MatchesActiveSlot(w.Handle, slots[i]) &&
                    clients[i] == GameViewPlacements.ClientBounds(w.Handle, Environment.ProcessId)).All(v => v),
                    $"Title hidden {hidden}: both same-process sources fit through the shared coordinator without worker deadlock.");
                foreach (var w in windows) w.ResizeTrace = [];
                placements.PrepareSources(sources, names, slots, hideTitleBars: hidden);
                Check(windows.All(w => w.ResizeTrace!.Count == 0),
                    $"Title hidden {hidden}: identical requests emit no sizing or renderer commands.");
                var sizes = ordered.Select(w => w.ClientSize).ToArray();
                var moved = slots.Select(r => r with { Y = r.Y + 18 }).ToArray();
                placements.PrepareSources(sources, names, moved, hideTitleBars: hidden);
                Check(ordered.Select((w, i) => w.ClientSize == sizes[i] && placements.MatchesActiveSlot(w.Handle, moved[i]) &&
                    !w.ResizeTrace!.Any(s => s.Message == SystemCommand)).All(v => v),
                    $"Title hidden {hidden}: moving slots retains client resolution without a renderer cycle.");
                foreach (var w in windows) w.ResizeTrace = [];
                slots = moved.Select(r => r with { Width = r.Width + 20 }).ToArray();
                placements.PrepareSources(sources, names, slots, hideTitleBars: hidden);
                Check(ordered.Select((w, i) => placements.MatchesActiveSlot(w.Handle, slots[i]) &&
                    w.ResizeTrace!.Count(s => s.Message == SystemCommand && (s.Parameter & 0xfff0) == RestoreCommand) == 1).All(v => v),
                    $"Title hidden {hidden}: changed client sizes receive one renderer refresh each.");
                sources = sources.Reverse().ToArray(); names = names.Reverse().ToArray();
                placements.PrepareSources(sources, names, slots, hideTitleBars: hidden, overlapRendererRefreshes: true);
                Check(sources.Select((s, i) => placements.MatchesActiveSlot(s.Handle, slots[i])).All(v => v),
                    $"Title hidden {hidden}: swapping assignments uses the same final slot verification.");
            }
            var beforeFailure = windows.Select(w => (w.Bounds, w.ClientSize)).ToArray();
            var refusing = windows.Single(w => w.Handle == sources[^1].Handle);
            refusing.RefuseResize = true;
            bool refused = false;
            try { placements.PrepareSources(sources, names, slots.Select(r => r with { Width = r.Width + 80 }).ToArray()); }
            catch (InvalidOperationException) { refused = true; }
            finally { refusing.RefuseResize = false; }
            Check(refused && windows.Select((w, i) => (w.Bounds, w.ClientSize) == beforeFailure[i]).All(v => v),
                "A later source refusing its new size restores every source to the previously committed layout.");
            Check(windows.All(w => w.Input.Count == 0), "The coordinator sends no mouse or keyboard input.");
        }
        finally { placements.Restore(); }
        Check(windows.Select((w, i) => (w.Bounds, w.ClientSize) == original[i]).All(v => v),
            "Ending the layout restores both original frames and client resolutions.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false,
            scope = "Owned native fixtures only; no game windows are discovered or controlled." });
    }
}
