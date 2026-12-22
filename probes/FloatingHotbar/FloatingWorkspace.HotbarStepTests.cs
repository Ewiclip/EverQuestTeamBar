using TeamBar;

internal sealed partial class FloatingWorkspace
{
    internal void HotbarSequenceSelfTest()
    {
        using var permissions = GameDataAccess.FixtureScope(true);
        Start(); EditionWait(() => Ready);
        long now = 10000;
        TapClock = () => now;
        byte page = 0;
        bool haveReturn = true;
        ReadHotbarBindings = _ =>
        {
            byte[] sample = new byte[11];
            sample[0] = sample[1] = page;
            return new GroupHotbutton.SavedBindings([], ["[KeyMaps]", "KEYMAPPING_HOTPAGE1_3_1=1073741828",
                "KEYMAPPING_HOTPAGE2_3_1=1073741828", "KEYMAPPING_HOTPAGE2_1_1=1073741826",
                "KEYMAPPING_HOTPAGE1_1_1=" + (haveReturn ? 1073741826 : 0), "KEYMAPPING_HOT1_5_1=268435491"])
                { Pages = HotbarPages.FromReadings(sample, sample) };
        };
        var button = live.Team.Buttons[0];
        var rules = new[] { new HotbarPageStep(1, 3).Key, new HotbarButtonStep(1, 5).Key,
            "Ctrl+G", new HotbarPageStep(1, 1).Key }.Select(key => button.Rules[0] with { Key = key }).ToArray();
        var team = live.Team with { Buttons = [button with { Rules = rules }] };
        Routing.Validate(team, live.Clients);
        var taps = Routing.Resolve(team, button.Id, live.Clients);
        void Wait() => EditionWait(() => !sequenceReadPending && !tapInFlight);
        void Tick() { now += 110; CheckDelivery(); Wait(); }

        busy = true; BeginTapSequence(taps); Wait();
        page = 2;
        Tick(); Tick();
        StandaloneTests.Check(sequence == 4 && busy && !Failed, "The return key was sent after the two actions.");
        now += 1100; Tick();
        StandaloneTests.Check(sequence == 5 && busy && !Failed, "A missed return key is tried once on the same page.");
        page = 0;
        Tick(); Tick();
        StandaloneTests.Check(sequence == 5 && !busy && !Failed, "The confirmed retry finishes without replaying earlier actions.");

        busy = true; BeginTapSequence(taps); Wait();
        Tick();
        StandaloneTests.Check(sequence == 6 && busy && !Failed, "Wait for page 3 without resending the key.");
        page = 2;
        Tick(); Tick();
        StandaloneTests.Check(sequence == 9 && busy && !Failed, "Press both actions and wait for the return page.");
        page = 0;
        Tick(); Tick();
        StandaloneTests.Check(sequence == 9 && !busy && !Failed, "Verify the return page to finish.");
        haveReturn = false;
        busy = true; BeginTapSequence(taps); Wait(); Tick();
        StandaloneTests.Check(sequence == 9 && !busy && !Failed, "A missing return shortcut must prevent the initial page change.");
        Write("hotbar_sequence_test_pass", new { gameInput = false });
        Close();
    }
}
