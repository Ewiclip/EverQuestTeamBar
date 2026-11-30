using System.Text.Json;
internal static class ClientSessionTests
{
    internal static void Run()
    {
        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        static void Reject(Action action) { bool rejected = false; try { action(); } catch (InvalidDataException) { rejected = true; } Check(rejected, "Invalid session accepted."); }
        var window = new GameSession(11, 100, 111, 0, "Test window");
        var client = ClientSessions.Assign(window, "Runa", "Shadowknight"); int reads = 0;
        DetectedClient Detector(int pid) { ++reads; throw new InvalidDataException("Detector needs a game update."); }
        DetectedClient Verify(DetectedClient expected) => ClientSessions.Verify(expected, _ => window, Detector);
        Check(Identity.Same(client, Verify(client)) && reads == 0, "Manual verification read game data.");
        window = window with { Left = 3440 }; Check(Verify(client).Left == 3440 && reads == 0, "Manual window movement used detection.");
        Reject(() => Verify(client with { UserAssigned = false })); Check(reads == 1, "Failed automatic detection silently became manual.");
        window = window with { StartedUtcTicks = 101 }; Reject(() => Verify(client)); window = window with { StartedUtcTicks = 100, Window = 222 }; Reject(() => Verify(client));
        window = window with { Window = 111 }; Reject(() => ClientSessions.ValidateAssignments([client, client]));
        Reject(() => ClientSessions.ValidateAssignments([client, client with { ProcessId = 22 }]));
        var team = new TeamDefinition(1, [new("runa", "Runa")], [new("runa-sk", "runa", "Shadowknight")], [new("tap", "Tap", [new(new(CharacterId: "runa"), "5")])]);
        var file = new ClientFile(2, [new("runa-sk", 11, 100)], [client]);
        string executable = Path.Combine(Path.GetTempPath(), "Alternate Live", "eqgame.exe");
        window = window with { Installation = new(Path.GetDirectoryName(executable)!, executable, "Live") };
        var restored = ClientSessions.Restore(team, JsonSerializer.Deserialize<ClientFile>(JsonSerializer.Serialize(file, Program.Json), Program.Json)!, Verify);
        Check(restored.Single().UserAssigned && reads == 1 && Routing.Resolve(team, "tap", file.Clients).Single().Key == "5", "Bindings lost assignment or input routing required detection.");
        Check(restored.Single().ExecutablePath == executable && restored.Single().SupportsNativeInput,
            "Restoring a saved assignment keeps its freshly detected custom Live installation eligible for hotkeys.");
        var assigned = ClientSessions.Assign(window, "Runa", "Shadowknight");
        Check(assigned.ExecutablePath == executable && assigned.SupportsNativeInput,
            "Manual assignments support hotkeys from a custom Live installation without reading character data.");
        var automatic = assigned with { ProcessId = 22, UserAssigned = false,
            ExecutablePath = Path.Combine(Path.GetTempPath(), "Another Live", "eqgame.exe") };
        var beta = automatic with { ProcessId = 33, ClientChannel = "Beta" };
        var discovery = new Discovery([assigned, automatic, beta, beta with { ExecutablePath = MemoryReader.LiveExecutablePath }], ["fixture"]);
        Check(discovery.ForNativeInput().Clients.SequenceEqual(new[] { assigned, automatic }) &&
            discovery.ForNativeInput().Errors.SequenceEqual(discovery.Errors),
            "Input discovery retains automatic and assigned clients across Live folders while excluding Beta even in the original folder.");
        window = window with { Installation = window.Installation! with { Channel = "Beta" } };
        Reject(() => Verify(assigned));
        Reject(() => ClientSessions.Assign(window, "Runa", "Shadowknight"));
        window = window with { Installation = window.Installation! with { Channel = "Live" } };
        Reject(() => ClientSessions.Restore(team, file with { Identities = [client with { ClientChannel = "Beta" }] },
            _ => throw new InvalidOperationException("Restoring a saved Beta assignment must not query the game.")));
        Reject(() => ClientSessions.Restore(team, file with { Identities = [] }, Verify));
        Reject(() => ClientSessions.Restore(team, file with { Identities = [client with { Character = new("Runa", 2, 0) }] }, Verify));
        Reject(() => ClientSessions.Restore(team, file with { Identities = [client with { Character = new("Other", 5, 0) }] }, Verify));
        Reject(() => ClientSessions.Restore(team, file with { Identities = [client with { StartedUtcTicks = 999 }] }, Verify));
        Reject(() => ClientSessions.Restore(team, file with { Identities = [client with { UserAssigned = false }] }, Verify));
    }
}
