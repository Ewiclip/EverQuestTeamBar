using W = System.Windows;
namespace TeamBar;

public partial class ButtonSequenceEditor
{
    // A null action explains a rejected drop. Only actionable sites get outlines.
    private sealed record DropSite(W.FrameworkElement Element, string Hint, Action? Apply,
        bool Trash = false, string? RightHint = null, Action? RightApply = null);

    private DropSite? PlanDrop(RuleHit from, RuleHit to)
    {
        if (from.Strip != to.Strip || from.Row.Target != to.Row.Target ||
            !rows.Contains(from.Row) || !rows.Contains(to.Row)) return null;
        var source = from.Ability;
        if (from.Row == to.Row)
        {
            if (from.Entry < 0 || to.Entry < 0 || from.Entry == to.Entry) return null;
            return new(to.Tile!, $"Move to priority {to.Entry + 1}", () =>
            {
                var order = source!.Entries.ToList();
                if (AbilityStep.MoveEntry(order, from.Entry, to.Entry))
                    from.Row.Chord = (source with { Entries = order.ToArray() }).Key;
            });
        }
        if (from.Delay)
        {
            if (to.Entry >= 0 || from.Row.PauseAfterMilliseconds <= 0 || to.Row.PauseAfterMilliseconds < 0 ||
                from.Row.PauseAfterMilliseconds == to.Row.PauseAfterMilliseconds) return null;
            return new(to.Button, to.Row.PauseAfterMilliseconds > 0 ? "Swap delays" : "Move delay after this step", () =>
            {
                from.Row.SwapDelayWith(to.Row);
                ShowButtonKeys();
            });
        }

        bool individual = from.Entry >= 0 || source?.Mode == AbilityMode.Single;
        if (to.Entry >= 0) return individual ? InsertInList(from, to) : null;
        // Only whole steps can move in the outer sequence. A numbered entry
        // can move within or between lists, or be removed using the trash.
        if (from.Entry >= 0) return null;
        W.FrameworkElement target = individual ? to.Tile ?? to.Button : to.Button;
        bool after = rows.IndexOf(from.Row) < rows.IndexOf(to.Row);
        return new(target, after ? "Move step here, after this action" : "Move step here, before this action",
            () => MoveRule(from.Row, rows.IndexOf(to.Row) + (after ? 1 : 0)));
    }

    private DropSite InsertInList(RuleHit from, RuleHit to)
    {
        var source = from.Ability!;
        var entry = source.Entries[Math.Max(0, from.Entry)];
        var list = to.Ability!;
        var tile = to.Tile!;
        if (list.Entries.Length >= AbilityStep.Limit) return new(tile, "This priority list is full.", null);
        if (list.Entries.Any(e => e.Kind == entry.Kind && e.Id == entry.Id))
            return new(tile, "Already in this priority list.", null);
        bool removeSource = source.Entries.Length == 1;
        int wait = removeSource ? from.Row.PauseAfterMilliseconds : 0;
        if (from.Row.PauseAfterMilliseconds < 0 || to.Row.PauseAfterMilliseconds < 0) return new(tile, "Correct the delay first.", null);
        if (wait > 0 && to.Row.PauseAfterMilliseconds > 0)
            return new(tile, "Both steps have delays. Move one clock first.", null);

        if (entry.NeedsTrackedEffect(list.Mode)) return new(tile, "Select an effect before adding this to First missing.", null);

        // Validate and serialize just the chosen placement, before mutating either row.
        void Transfer(int at)
        {
            var entries = list.Entries.ToList();
            entries.Insert(at, entry);
            string combined = (list with { Entries = entries.ToArray() }).Key;
            rows[rows.IndexOf(to.Row)] = CreateRow(to.Row.Target, combined, wait + to.Row.PauseAfterMilliseconds);
            RemoveSource(from);
            FinishSequenceChange();
        }
        string Hint(int at) => $"Insert at priority {at + 1}" + (wait > 0 ? " · Delay moves to the list" : "");
        return new(tile, Hint(to.Entry), () => Transfer(to.Entry),
            RightHint: Hint(to.Entry + 1), RightApply: () => Transfer(to.Entry + 1));
    }

    private void RemoveSource(RuleHit from)
    {
        if (from.Entry >= 0 && from.Ability is { Entries.Length: > 1 } list)
        {
            var remaining = list.Entries.ToList();
            remaining.RemoveAt(from.Entry);
            rows[rows.IndexOf(from.Row)] = CreateRow(from.Row.Target,
                (list with { Entries = remaining.ToArray() }).Key, from.Row.PauseAfterMilliseconds);
        }
        else rows.Remove(from.Row);
    }

    private DropSite TrashSite(RuleHit from, InlineSequenceRow view)
    {
        string what = from.Delay ? "delay" : from.Entry >= 0 ? from.Ability!.Entries[from.Entry].Name :
            from.Ability is { Mode: not AbilityMode.Single } ? "entire priority list" : "step";
        bool withDelay = !from.Delay && from.Row.PauseAfterMilliseconds > 0 &&
            (from.Entry < 0 || from.Ability!.Entries.Length == 1);
        return new(view.Trash, $"Remove {what}" + (withDelay ? " and its delay" : ""), () =>
        {
            if (from.Delay) from.Row.PauseSeconds = "0";
            else RemoveSource(from);
            FinishSequenceChange();
        }, Trash: true);
    }
}
