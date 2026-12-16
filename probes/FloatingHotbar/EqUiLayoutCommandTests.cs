using System.Text;
using System.Text.Json;

namespace TeamBar;

internal static class EqUiLayoutCommandTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool condition, string description)
        { if (!condition) throw new InvalidOperationException(description); checks.Add(description); }
        void Reject(Action action, string description)
        {
            try { action(); }
            catch (InvalidDataException) { checks.Add(description); return; }
            throw new InvalidOperationException(description);
        }
        const string filename = "UI_TeamBar_0123456789abcdef0123456789abcdef_xegony.ini";
        var command = EqUiLayoutCommand.Create("Windowed", filename);
        var client = new DetectedClient(123, 456, 789, 0, new("Alder", 16, 130)) { ExecutablePath = @"D:\Custom EQ\eqgame.exe" };
        Check(command.Text == "/copylayout windowed " + filename && EqUiLayoutCommand.Create("3440x1440", filename).Layout == "3440x1440",
            "Windowed keys normalize to EQ command syntax and resolution keys retain exact dimensions.");
        foreach (string file in new[] { "UI_Alder_xegony.ini", "../" + filename, filename + "\n/quit", filename + " extra",
            filename.Replace("xegony", "xegony/other"), filename.Replace("0123456789abcdef0123456789abcdef", "not-an-id") })
            Reject(() => EqUiLayoutCommand.Create("windowed", file), "Reject filename injection or a non-generated path: " + file.Replace("\n", "\\n"));
        foreach (string layout in new[] { "restore", "windowed /quit", "1x1", "100000x999", "1920X1080", "1920x1080\r" })
            Reject(() => EqUiLayoutCommand.Create(layout, filename), "Reject unsupported or injected layout key: " + layout.Replace("\r", "\\r"));

        EqUiLayoutCommand.Result Run(Fake fake, CancellationToken token = default, EqUiLayoutCommand.Command? value = null) =>
            EqUiLayoutCommand.ExecuteAsync(client, value ?? command, fake, token).GetAwaiter().GetResult();
        var good = new Fake(client);
        var goodResult = Run(good);
        Check(goodResult.Submitted && goodResult.ContinueBatch && goodResult.CompletedInputStamp == 1234
            && good.Typed == command.Text && good.Submits == 1 && good.FocusClicks == 1 && good.Activations == 1,
            "The exact generated command is submitted once only after an empty chat input receives focus and every character is read back.");
        Check(good.Restores == 1, "A completed request restores its owned foreground context once.");
        var alreadyFocused = new Fake(client); alreadyFocused.Current = alreadyFocused.Current with { Focus = 1000 };
        Check(Run(alreadyFocused).Submitted && alreadyFocused.FocusClicks == 0,
            "An already-focused empty chat input does not receive an unnecessary mouse click.");

        foreach (var alter in new Func<EqUiLayoutCommand.State, EqUiLayoutCommand.State>[]
        {
            state => state with { HasDraft = true },
            state => state with { Input = state.Input with { Text = "private draft" } },
            state => state with { OtherTextInputFocused = true },
            state => state with { HeldInput = true },
            state => state with { Available = false },
            state => state with { Client = client with { ProcessId = 124 } },
            state => state with { Client = client with { StartedUtcTicks = 457 } },
            state => state with { Client = client with { Window = 790 } },
            state => state with { Client = client with { Character = new("Alder", 10, 130) } },
            state => state with { Client = client with { UserAssigned = true } },
            state => state with { Client = client with { ClientChannel = "Beta" } },
            state => state with { Client = client with { ExecutablePath = @"D:\Other\eqgame.exe" } },
        })
        {
            var fake = new Fake(client); fake.Current = alter(fake.Current);
            Check(!Run(fake).Submitted && fake.Typed.Length == 0 && fake.Submits == 0 && fake.Activations == 0,
                "Drafts, held input, unavailable windows, and changed identities or installation paths cannot start command entry.");
        }
        var forged = new Fake(client);
        Check(!Run(forged, value: command with { Text = "/quit" }).Submitted && forged.Reads == 0 && forged.Submits == 0,
            "A forged Command record cannot bypass strict command construction.");
        var deniedFocus = new Fake(client) { AllowActivation = false };
        Check(!Run(deniedFocus).Submitted && deniedFocus.Typed.Length == 0 && deniedFocus.FocusClicks == 0,
            "Rejected Windows activation sends neither a chat click nor keyboard input.");
        var missingFocus = new Fake(client) { AllowFocus = false };
        Check(!Run(missingFocus).Submitted && missingFocus.FocusClicks == 1 && missingFocus.Typed.Length == 0,
            "An unconfirmed chat click is not retried and cannot trigger blind typing.");
        var ignoredKey = new Fake(client) { IgnoreCharacters = true };
        Check(!Run(ignoredKey).Submitted && ignoredKey.CharacterCalls == 1 && ignoredKey.Submits == 0,
            "An unobserved key times out without replaying the character or submitting a partial command.");

        foreach (var alter in new Func<EqUiLayoutCommand.State, EqUiLayoutCommand.State>[]
        {
            state => state with { Foreground = 9999 }, state => state with { Focus = 2222 },
            state => state with { InputVersion = 1 }, state => state with { Available = false },
            state => state with { HeldInput = true }, state => state with { Input = state.Input with { Text = "/quit" } },
            state => state with { Client = client with { StartedUtcTicks = 999 } }
        })
        {
            var fake = new Fake(client) { AfterCharacter = self => self.Current = alter(self.Current) };
            var result = Run(fake);
            Check(!result.Submitted && result.DraftMayRemain && fake.CharacterCalls == 1 && fake.Submits == 0,
                "Focus, text, physical-input, geometry, or session changes stop a partial command without clearing or submitting it.");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var fake = new Fake(client) { AfterCharacter = _ => cancellation.Cancel() };
            var result = Run(fake, cancellation.Token);
            Check(!result.Submitted && result.DraftMayRemain && fake.Submits == 0,
                "Cancellation during typing leaves an honest partial-draft result and never sends Return.");
        }
        var releaseFailure = new Fake(client) { FailAfterSubmit = true };
        Check(Run(releaseFailure).Submitted && releaseFailure.Submits == 1,
            "A failure after Return begins is reported as a sent command with an unconfirmed result, never as safely unsubmitted or retried.");
        foreach (var interrupt in new Action<Fake>[]
        {
            self => self.Current = self.Current with { InputVersion = 1 },
            self => self.Current = self.Current with { Foreground = 9999 },
            self => self.Current = self.Current with { HeldInput = true },
            self => self.Current = self.Current with { Available = false },
            self => self.Current = self.Current with { Client = client with { StartedUtcTicks = 999 } }
        })
        {
            var fake = new Fake(client) { AfterSubmit = interrupt };
            var result = Run(fake);
            Check(result.Submitted && !result.ContinueBatch && fake.Submits == 1,
                "Input, focus, held controls, geometry, or session changes after Return preserve submission status but stop the remaining batch.");
        }
        using (var cancelledAfterSubmit = new CancellationTokenSource())
        {
            var fake = new Fake(client) { AfterSubmit = _ => cancelledAfterSubmit.Cancel() };
            var result = Run(fake, cancelledAfterSubmit.Token);
            Check(result.Submitted && !result.ContinueBatch && fake.Submits == 1,
                "Cancellation after Return cannot replay the command or permit another recipient to steal focus.");
        }
        var postReturn = new Fake(client) { FailCompletion = true };
        Check(Run(postReturn) is { Submitted: true, ContinueBatch: false, CompletedInputStamp: null } && postReturn.Submits == 1,
            "Unavailable final input/session verification stops continuation without changing an already-sent command into an unsubmitted result.");

        byte[] data = new byte[128];
        byte[] Read(ulong address, int length) => data.AsSpan(checked((int)(address - 0x10000)), length).ToArray();
        void Text(string text, bool unicode)
        {
            Array.Clear(data); BitConverter.GetBytes(100).CopyTo(data, 4); BitConverter.GetBytes(text.Length).CopyTo(data, 8);
            BitConverter.GetBytes(unicode ? 1 : 0).CopyTo(data, 12);
            (unicode ? Encoding.Unicode : Encoding.Latin1).GetBytes(text).CopyTo(data, 24);
        }
        Text("/copylayout", false);
        Check(EqUiChatReader.ReadText(Read, 0x10000) == "/copylayout", "The reviewed CXStr layout decodes an exact ASCII command prefix.");
        Text("private é draft", true);
        Check(EqUiChatReader.ReadText(Read, 0x10000) == "private é draft",
            "Unicode drafts remain nonempty and cannot be mistaken for a safe blank input.");
        BitConverter.GetBytes(1).CopyTo(data, 4);
        Reject(() => EqUiChatReader.ReadText(Read, 0x10000), "A text length beyond the verified capacity is rejected.");
        Text("x", false); data[25] = 9;
        Reject(() => EqUiChatReader.ReadText(Read, 0x10000), "An unterminated chat buffer is rejected.");
        Text("x", false); int reads = 0;
        Reject(() => EqUiChatReader.ReadText((address, length) =>
        { var bytes = Read(address, length); if (++reads == 3) bytes[8]++; return bytes; }, 0x10000),
            "A changing text header cannot be accepted as an exact readback.");
        byte[] hover = new byte[0x50]; BitConverter.GetBytes(1000UL).CopyTo(hover, 0x10);
        BitConverter.GetBytes(50).CopyTo(hover, 0x44); BitConverter.GetBytes(80).CopyTo(hover, 0x48);
        Check(EqUiChatReader.MatchesHover(hover, 1000, 50, 80), "EQ's verified mouse hit-test and point must identify the exact chat input before clicking.");
        Check(!EqUiChatReader.MatchesHover(hover, 1001, 50, 80) && !EqUiChatReader.MatchesHover(hover, 1000, 51, 80),
            "An in-game window covering the chat input or a stale mouse point cannot authorize the click.");
        BitConverter.GetBytes(999UL).CopyTo(hover, 0);
        Check(!EqUiChatReader.MatchesHover(hover, 1000, 50, 80), "An active game mouse capture prevents a chat click even when hover still matches.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        File.WriteAllText(output, JsonSerializer.Serialize(new { passed = true, checks = checks.Count, details = checks,
            gameInputSent = false, processMemoryWritten = false }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class Fake : EqUiLayoutCommand.ITransport
    {
        internal EqUiLayoutCommand.State Current;
        internal bool AllowActivation = true, AllowFocus = true, IgnoreCharacters, FailAfterSubmit, FailCompletion;
        internal Action<Fake>? AfterCharacter, AfterSubmit;
        private readonly DetectedClient originalClient;
        internal int Reads, Activations, FocusClicks, CharacterCalls, Submits, Restores;
        internal string Typed = "";
        public bool SubmissionStarted { get; private set; }
        internal Fake(DetectedClient client)
        {
            originalClient = client;
            Current = new(client, 111, true, false, 0, 0, false, false, new(1000, 10, 20, 300, 40, ""));
        }
        public ValueTask<EqUiLayoutCommand.State> ReadAsync(ulong? input, CancellationToken cancellation)
        { cancellation.ThrowIfCancellationRequested(); Reads++; return ValueTask.FromResult(Current); }
        public ValueTask<bool> ActivateAsync(EqUiLayoutCommand.State previous, CancellationToken cancellation)
        { Activations++; if (AllowActivation) Current = Current with { Foreground = (nint)Current.Client.Window }; return ValueTask.FromResult(AllowActivation); }
        public ValueTask FocusAsync(EqUiLayoutCommand.State previous, CancellationToken cancellation)
        { FocusClicks++; if (AllowFocus) Current = Current with { Focus = Current.Input.Address }; return ValueTask.CompletedTask; }
        public ValueTask CharacterAsync(char value, CancellationToken cancellation)
        {
            CharacterCalls++; Typed += value;
            if (!IgnoreCharacters) Current = Current with { Input = Current.Input with { Text = Current.Input.Text + value } };
            AfterCharacter?.Invoke(this); return ValueTask.CompletedTask;
        }
        public ValueTask SubmitAsync(CancellationToken cancellation)
        {
            Submits++; SubmissionStarted = true;
            AfterSubmit?.Invoke(this);
            if (FailAfterSubmit) throw new InvalidOperationException("Fixture release failure after Return.");
            return ValueTask.CompletedTask;
        }
        public ValueTask DelayAsync(CancellationToken cancellation) { cancellation.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
        public void RestoreFocusIfOwned()
        {
            Restores++;
            if (Current.Foreground == (nint)originalClient.Window && Current.InputVersion == 0)
                Current = Current with { Foreground = 111 };
        }
        public ValueTask<EqUiLayoutCommand.Completion> CompleteAsync(CancellationToken cancellation)
        {
            if (FailCompletion) throw new InvalidOperationException("Fixture final reading unavailable.");
            return ValueTask.FromResult(new EqUiLayoutCommand.Completion(!cancellation.IsCancellationRequested
                && Current.InputVersion == 0 && Current.Foreground == 111 && !Current.HeldInput && Current.Available
                && Identity.Same(originalClient, Current.Client), 1234));
        }
        public void Dispose() { }
    }
}
