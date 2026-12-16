using System.Text.RegularExpressions;

namespace TeamBar;

// Only the staged, generated profile filename is accepted. This is deliberately
// not a general-purpose chat/macro sender.
internal static class EqUiLayoutCommand
{
    internal sealed record Command(string Layout, string Filename, string Text);
    internal sealed record Result(bool Submitted, string Message, bool DraftMayRemain = false,
        bool ContinueBatch = true, uint? CompletedInputStamp = null);
    internal sealed record Completion(bool ContinueBatch, uint? InputStamp);
    internal sealed record ChatInput(ulong Address, int Left, int Top, int Right, int Bottom, string Text);
    internal sealed record State(DetectedClient Client, nint Foreground, bool Available, bool HeldInput,
        long InputVersion, ulong Focus, bool OtherTextInputFocused, bool HasDraft, ChatInput Input);

    internal interface ITransport : IDisposable
    {
        bool SubmissionStarted { get; }
        ValueTask<State> ReadAsync(ulong? input, CancellationToken cancellation);
        ValueTask<bool> ActivateAsync(State previous, CancellationToken cancellation);
        ValueTask FocusAsync(State previous, CancellationToken cancellation);
        ValueTask CharacterAsync(char value, CancellationToken cancellation);
        ValueTask SubmitAsync(CancellationToken cancellation);
        ValueTask DelayAsync(CancellationToken cancellation);
        ValueTask<Completion> CompleteAsync(CancellationToken cancellation);
        void RestoreFocusIfOwned();
    }

    internal static Command Create(string layout, string filename)
    {
        if (!Regex.IsMatch(filename ?? "", @"\AUI_TeamBar_[0-9a-f]{32}_[A-Za-z][A-Za-z0-9]{0,63}\.ini\z",
            RegexOptions.CultureInvariant))
            throw new InvalidDataException("Only a generated Team Bar UI profile can be loaded.");
        if (string.Equals(layout, "windowed", StringComparison.OrdinalIgnoreCase)) layout = "windowed";
        else
        {
            var size = Regex.Match(layout ?? "", @"\A([1-9][0-9]{1,4})x([1-9][0-9]{1,4})\z", RegexOptions.CultureInvariant);
            if (!size.Success || !int.TryParse(size.Groups[1].Value, out int width) || !int.TryParse(size.Groups[2].Value, out int height)
                || width is < 32 or > 32768 || height is < 32 or > 32768)
                throw new InvalidDataException("Select a saved windowed or resolution-specific layout.");
        }
        return new(layout!, filename!, $"/copylayout {layout} {filename}");
    }

    // Called by the explicit Apply button while the coordinator owns its input
    // and screen-layout lease. No background timer or automatic retry calls it.
    internal static async Task<Result> ApplyAsync(DetectedClient client, string filename, string layout,
        CancellationToken cancellation, Func<bool>? stillAllowed = null)
    {
        try
        {
            var command = Create(layout, filename);
            using var transport = new EqUiChatInput(client, stillAllowed ?? (() => true));
            return await ExecuteAsync(client, command, transport, cancellation);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return new(false, "The UI layout command was not sent: " + error.Message, ContinueBatch: false); }
    }

    internal static async Task<Result> ExecuteAsync(DetectedClient expected, Command command, ITransport transport,
        CancellationToken cancellation)
    {
        // Core restores its owned foreground in finally. Capture the final
        // input stamp afterwards, including our key release/cursor restoration,
        // so another recipient cannot establish a fresh baseline over user input.
        var result = await ExecuteCoreAsync(expected, command, transport, cancellation);
        if (!result.Submitted) return result with { ContinueBatch = false };
        try
        {
            var completion = await transport.CompleteAsync(cancellation);
            return result with { ContinueBatch = completion.ContinueBatch && !cancellation.IsCancellationRequested,
                CompletedInputStamp = completion.InputStamp };
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidDataException or IOException
            or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return result with { ContinueBatch = false, CompletedInputStamp = null }; }
    }

    private static async Task<Result> ExecuteCoreAsync(DetectedClient expected, Command command, ITransport transport,
        CancellationToken cancellation)
    {
        bool draft = false;
        try
        {
            // Revalidate even fixture-created records; callers cannot turn this
            // narrowly scoped command path into arbitrary chat or game actions.
            if (Create(command.Layout, command.Filename) != command)
                throw new InvalidDataException("The prepared UI command changed.");
            if (expected.UserAssigned || expected.ProcessId <= 0 || expected.Window == 0 || expected.StartedUtcTicks <= 0
                || expected.ClientChannel != "Live" || expected.Character.ClassId is < 1 or > 16)
                throw new InvalidDataException("Loading a UI profile requires a verified Live character.");
            cancellation.ThrowIfCancellationRequested();
            State before = await transport.ReadAsync(null, cancellation);
            long version = before.InputVersion;
            void Guard(State state, bool foreground)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!Identity.Same(expected, state.Client) || state.Client.UserAssigned
                    || !MemoryReader.MatchesExecutablePath(expected.ExecutablePath ?? "", state.Client.ExecutablePath ?? ""))
                    throw new InvalidDataException("The character, persona or game session changed.");
                if (!state.Available || state.HeldInput || state.InputVersion != version)
                    throw new InvalidDataException("Input or the game window changed. Release the controls and try Apply again.");
                if (foreground && state.Foreground != (nint)expected.Window)
                    throw new InvalidDataException("Another window became active. No further keys were sent.");
            }
            Guard(before, false);
            if (before.HasDraft || before.Input.Text.Length != 0 || before.OtherTextInputFocused)
                throw new InvalidDataException("Finish or cancel the current EQ text entry before loading a UI profile.");
            if (!await transport.ActivateAsync(before, cancellation))
                throw new InvalidDataException("Windows could not activate this character. Restore its window and try Apply again.");
            ulong input = before.Input.Address;
            State active = await transport.ReadAsync(input, cancellation);
            Guard(active, true);
            if (active.HasDraft || active.Input.Text.Length != 0 || active.OtherTextInputFocused)
                throw new InvalidDataException("EQ text entry changed before the command started.");
            if (active.Focus != input)
            {
                await transport.FocusAsync(active, cancellation);
                active = await WaitAsync("", true);
            }
            else if (active.Input.Text.Length != 0)
                throw new InvalidDataException("The selected chat input is not empty.");

            string prefix = "";
            foreach (char value in command.Text)
            {
                var state = await transport.ReadAsync(input, cancellation);
                Guard(state, true);
                if (state.Focus != input || state.Input.Text != prefix)
                    throw new InvalidDataException("The chat input changed. The partial command was left unsubmitted.");
                draft = true;
                await transport.CharacterAsync(value, cancellation);
                prefix += value;
                await WaitAsync(prefix, false);
            }
            var final = await transport.ReadAsync(input, cancellation);
            Guard(final, true);
            if (final.Focus != input || final.Input.Text != command.Text)
                throw new InvalidDataException("The complete UI command could not be verified. It was not submitted.");
            await transport.SubmitAsync(cancellation);
            // Return is never replayed, even if the window closes or the read
            // afterwards fails. Submission is not proof of the final geometry.
            draft = false;
            return new(true, "The saved UI layout command was sent to " + expected.Character.Name + ".");

            async ValueTask<State> WaitAsync(string text, bool focusing)
            {
                for (int attempt = 0; attempt < 25; attempt++)
                {
                    await transport.DelayAsync(cancellation);
                    var state = await transport.ReadAsync(input, cancellation);
                    Guard(state, true);
                    if (state.Focus == input && state.Input.Text == text) return state;
                    if (!focusing && (state.Focus != input || state.Input.Text != text[..^1]))
                        throw new InvalidDataException("EQ text entry changed while typing. The command was not submitted.");
                    if (focusing && state.Input.Text.Length != 0)
                        throw new InvalidDataException("The selected chat input acquired a draft before typing.");
                }
                throw new InvalidDataException("EQ did not confirm the expected chat input. The command was not submitted.");
            }
        }
        catch (OperationCanceledException)
        { return transport.SubmissionStarted ? Unconfirmed() : new(false, "Loading the UI layout was cancelled." + (draft ? " A partial command may remain in EQ; it was not submitted." : ""), draft); }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return transport.SubmissionStarted ? Unconfirmed() : new(false, error.Message + (draft ? " A partial command may remain in EQ; it was not submitted." : ""), draft); }
        finally
        {
            try { transport.RestoreFocusIfOwned(); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
        }
        Result Unconfirmed() => new(true, "The UI layout command was sent; its result could not be confirmed. Check the game before trying again.");
    }
}
