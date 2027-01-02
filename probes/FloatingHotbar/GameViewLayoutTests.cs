using System.Text.Json;

internal static class GameViewLayoutTests
{
    internal static void Run(string output)
    {
        string root = Path.GetFullPath(output) + ".fixtures";
        if (File.Exists(output) || Directory.Exists(root)) throw new IOException("Choose a new game layout test output.");
        Directory.CreateDirectory(root);
        var checks = new List<string>();
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            checks.Add(description);
        }
        void Reject<T>(Action action, string description) where T : Exception
        {
            try { action(); }
            catch (T) { checks.Add(description); return; }
            throw new InvalidOperationException(description);
        }

        // Touch WPF just as the installed application does. No test-only DPI
        // initialization here: the production startup order is what matters.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Check(Application.HighDpiMode == HighDpiMode.PerMonitorV2,
            $"Startup establishes per-monitor V2 coordinates before WPF initializes (actual {Application.HighDpiMode}).");
        string liveFolder = Path.Combine(root, "Custom Live Folder");
        TeamBar.EqInstallationDiscoveryTests.Run(root, Check);
        TeamBar.EqDesktopShortcutTests.Run(root, Check);
        Directory.CreateDirectory(liveFolder);
        string channelFile = Path.Combine(liveFolder, "LaunchPad.ini");
        File.WriteAllText(channelFile, "[Settings]\nid=eq\nappName=EverQuest\n");
        Reject<InvalidDataException>(() => TeamBar.ScreenInstallation.Validate(liveFolder), "An alternate folder must contain eqgame.exe.");
        File.WriteAllBytes(Path.Combine(liveFolder, "eqgame.exe"), []);
        var customLive = TeamBar.EqInstallationDiscovery.FromLiveDirectory(liveFolder);
        var previewSession = new GameSession(101, 1001, 201, 0, "Custom Live") { Installation = customLive };
        Check(TeamBar.GameViewSession.CanUsePreviewInput(previewSession),
            "A validated Live client in a custom folder can use fixed-preview clicks.");
        Check(!TeamBar.GameViewSession.CanUsePreviewInput(previewSession with { Installation = customLive with { Channel = "Beta" } }) &&
            !TeamBar.GameViewSession.CanUsePreviewInput(previewSession with { Installation = null }),
            "Beta and unverified installations remain excluded from fixed-preview input.");
        var store = new TeamBar.LocalUserSettingsStore(Path.Combine(root, "install-preferences.json"));
        store.SaveIconDirectory(root);
        store.SaveScreenDirectory(liveFolder + Path.DirectorySeparatorChar);
        var savedFolder = store.Load();
        Check(savedFolder.ScreenGameDirectory == liveFolder && savedFolder.IconGameDirectory == root &&
            !savedFolder.EnableScreenDetection && !savedFolder.EnableDataCollection && !savedFolder.EnableSpellBarData,
            "Selecting a Live layout folder preserves the artwork override and optional reader preferences.");
        foreach (var channel in new[] { "test", "beta" })
        {
            File.WriteAllText(channelFile, $"[Other]\nenvironment=live\n[Settings]\nappName=EverQuest\nid=eq\nenvironment={channel}\n");
            Reject<InvalidDataException>(() => TeamBar.ScreenInstallation.Validate(liveFolder), $"The {channel} launch channel is rejected.");
        }
        File.WriteAllText(channelFile, "[Other]\nid=eq\n[Settings]\nappName=EverQuest\n");
        Reject<InvalidDataException>(() => TeamBar.ScreenInstallation.Validate(liveFolder), "A game ID outside the launcher Settings section is ignored.");
        Check(TeamBar.ScreenInstallation.RecoveryName("layout", TeamBar.ScreenInstallation.Original) == "layout.json" &&
            TeamBar.ScreenInstallation.RecoveryName("layout", liveFolder) == TeamBar.ScreenInstallation.RecoveryName("layout", liveFolder.ToUpperInvariant()) &&
            TeamBar.ScreenInstallation.RecoveryName("layout", liveFolder) != TeamBar.ScreenInstallation.RecoveryName("layout", root),
            "Layout recovery remains compatible with previous installs and isolates each selected folder.");

        var monitor = new Rectangle(0, 0, 3440, 1440);
        var parked = new Rectangle(0, -31, 1720, 1479);
        var workspaceNormal = new Rectangle(-20, -71, 1720, 1479);
        var parkedClient = new Rectangle(8, 0, 1704, 1440);
        var restore = TeamBar.GameViewPlacements.ReachableRestoreBounds(parked, workspaceNormal, parkedClient, 0, [monitor]);
        Check(restore == (new Rectangle(0, 0, 1720, 1479), new Rectangle(-20, -40, 1720, 1479)),
            "A known parked title bar gets an on-screen restore point while retaining the normal placement's workspace offset.");
        Check(TeamBar.GameViewPlacements.ReachableRestoreBounds(parked, workspaceNormal, parkedClient, 0,
            [monitor, new Rectangle(0, -1440, 3440, 1440)]) == (parked, workspaceNormal),
            "A title bar visible on a monitor above keeps its original placement.");
        // A region-clipped ultrawide EQ window on the monitor above the primary.
        var outer = new Rectangle(6, -1471, 3456, 967);
        var painted = new Rectangle(13, -1471, 3442, 960);
        var client = new Rectangle(14, -1440, 3440, 928);
        var crop = new Rectangle(8, 31, 3440, 928);
        Check(TeamBar.GameViewWindows.ClientThumbnailCrop(painted.Size, outer, client) == crop
            && TeamBar.GameViewWindows.ClientThumbnailCrop(outer.Size, outer, client) == crop
            && TeamBar.GameViewWindows.ClientThumbnailCrop(client.Size, outer, client) == crop,
            "Explicit DWM source rectangles use the HWND-relative client offset (8,31) for painted, outer and client-sized bitmaps.");
        Check(TeamBar.GameViewWindows.ThumbnailBounds(outer.Size, outer, painted, painted, client) == outer
            && TeamBar.GameViewWindows.ThumbnailBounds(client.Size, outer, painted, painted, client) == client
            && TeamBar.GameViewWindows.ThumbnailBounds(painted.Size, outer, outer, painted, client) == painted,
            "Whole-picture thumbnails retain their exact outer, client and visible-frame bounds.");
        Reject<InvalidOperationException>(() => TeamBar.GameViewWindows.ClientThumbnailCrop(new Size(1720, 480), outer, client),
            "A stale thumbnail smaller than the client cannot provide an explicit game crop.");
        Reject<InvalidOperationException>(() => TeamBar.GameViewWindows.ClientThumbnailCrop(Size.Empty, outer, client),
            "A zero-sized thumbnail cannot provide an explicit game crop.");
        Reject<InvalidOperationException>(() => TeamBar.GameViewWindows.ClientThumbnailCrop(painted.Size, outer, new Rectangle(0, 1000, 3440, 928)),
            "A disjoint client cannot supply a crop for this window.");
        Reject<InvalidOperationException>(() => TeamBar.GameViewWindows.ThumbnailBounds(new Size(1720, 480), outer, painted, painted, client),
            "An unrelated compositor size on an unclipped framed window is rejected without silently dropping the visible caption.");
        var corner = GameViewGeometry.Slots(GameViewKind.Corner, monitor, 3);
        Check(TeamBar.GameViewPlacements.OriginBeforeMaximize(new Size(1720, 1440), new Rectangle(-2560, -180, 2560, 1440))
            == new Point(-2140, -180), "A restored half-screen game moves onto the destination monitor before loading its maximized UI.");
        Check(TeamBar.GameViewPlacements.OriginBeforeMaximize(new Size(3440, 1440), new Rectangle(14, -1080, 1920, 1080))
            == new Point(-746, -1260), "A frame larger than its destination is centered across the smaller display without requesting a resize.");
        Check(corner.SequenceEqual([new(0, 0, 2294, 960), new(0, 960, 1146, 480), new(1146, 960, 1146, 480)]),
            "Three-slot corner matches the measured ultrawide arrangement.");
        Check(GameViewGeometry.Slots(GameViewKind.Corner, monitor, 2).SequenceEqual(corner.Take(2)),
            "The two-client corner retains both measured slot positions.");
        var offset = new Rectangle(-1919, -97, 1919, 1079);
        var halves = GameViewGeometry.Slots(GameViewKind.EqualSplit, offset, 2);
        Check(halves.SequenceEqual([new(-1919, -97, 959, 1079), new(-960, -97, 960, 1079)]),
            "An odd-sized monitor with a negative origin splits without a seam.");
        Reject<InvalidDataException>(() => GameViewGeometry.Slots(GameViewKind.EqualSplit, monitor, 7), "More than six anticipated slots is rejected.");
        var pair = GameViewGeometry.Slots(GameViewKind.Corner, offset, 2);
        Check(pair[0].Left == offset.Left && pair[0].Bottom == pair[1].Top && !pair.Any(s => s.Contains(offset.Right - 1, offset.Bottom - 1)),
            "A corner layout on a negative-origin display leaves its lower-right desktop accessible.");
        Reject<ArgumentOutOfRangeException>(() => GameViewGeometry.Slots(GameViewKind.Corner, Rectangle.Empty, 2),
            "A layout cannot be applied to an empty display.");
        foreach (var kind in Enum.GetValues<GameViewKind>())
        foreach (var edge in Enum.GetValues<GameViewEdge>())
        for (int count = 1; count <= 6; count++)
        {
            if (kind == GameViewKind.Custom || !GameViewGeometry.SupportsCount(kind, count)) continue;
            var cells = GameViewGeometry.Slots(kind, offset, count, edge);
            if (kind == GameViewKind.Stacked)
            {
                if (cells.Length != count || cells.Any(c => c != offset))
                    throw new InvalidOperationException("Each stack layer must fill the monitor.");
                continue;
            }
            if (cells.Length != count || cells.Any(c => c.Width < 1 || c.Height < 1 || !offset.Contains(c)) ||
                cells.Where((cell, i) => cells.Skip(i + 1).Any(cell.IntersectsWith)).Any())
                throw new InvalidOperationException($"{kind}/{edge} has invalid or overlapping geometry for {count} slots.");
        }
        Check(true, "Stacked fills the same screen for every layer. Other presets keep distinct nonempty rectangles.");
        {
            // Two 1080p monitors and a TV above the second. At 150%, a 1920x1080
            // TV would appear as 1280x720 to a virtualized caller.
            var tv = new Rectangle(-1920, -1080, 1920, 1080);
            GameViewMonitor[] displays = [new("Main", new(0,0,1920,1080), new(0,0,1920,1032), true),
                new("Left", new(-1920,0,1920,1080), new(-1920,0,1920,1032)),
                new("TV", tv, tv with { Height = 1008 })];
            var draft = new TeamBar.GameViewInlineDraft(null, displays) { HideTitleBars = true };
            var screen = draft.Screens.Single(s => s.Device == "TV");
            draft.Configure(screen, 2, GameViewKind.EqualSplit, GameViewEdge.Bottom);
            draft.Assign(screen, 0, "Alder");
            draft.Assign(screen, 1, "Runa");
            TeamBar.GameViewClientResolution[] clients = [new("Alder", tv, new(1920,1080)), new("Runa", tv, new(1920,1080))];
            var layout = draft.Build("TV");
            var cells = GameViewGeometry.Slots(layout, displays);
            TeamBar.GameViewSourceUi?[] sources = [new(tv.Size, false), new(tv.Size, false)];
            var fitted = TeamBar.GameViewSourceUi.FitViews(layout, cells, sources);
            Check(fitted.SequenceEqual([new(-1920,-810,960,540), new(-960,-810,960,540)]) &&
                fitted.SequenceEqual(draft.PreviewSlots(screen, clients: clients).Select(s => s.Bounds)),
                "Two fitted views span the TV in physical pixels in both preview and playback.");
            var cover = TeamBar.GameViewRendererArea.Resolve(TeamBar.GameViewSourceUi.Envelope(sources)!,
                cells[0], displays.Select(d => d.Bounds), sources, tv.Location);
            Check(cover == tv && GameViewGeometry.Slots(layout with { AvoidTaskbar = true }, displays)
                .Aggregate(Rectangle.Union) == displays[2].WorkArea,
                "The full-size background stays on the TV while the slots honor its physical work area.");
        }
        {
            var panel = new GameViewMonitor("Fit", new(-3440, 0, 3440, 1440), new(-3440, 0, 3440, 1392));
            var draft = new TeamBar.GameViewInlineDraft(null, [panel]) { HideTitleBars = true };
            var screen = draft.Screens.Single();
            draft.Configure(screen, 4, GameViewKind.MainStrip, GameViewEdge.Bottom);
            draft.Assign(screen, 0, "Bard");
            TeamBar.GameViewClientResolution[] clients = [new("Bard", panel.Bounds, new(3440, 1369))];
            var centered = draft.PreviewSlots(screen, clients: clients);
            screen.SetOffset(0, new(-100, 0));
            var leftFit = draft.PreviewSlots(screen, clients: clients);
            screen.SetOffset(0, new(100, 0));
            var rightFit = draft.PreviewSlots(screen, clients: clients);
            Check(centered[0].Travel.Width > 900 && leftFit[0].Bounds.Left == panel.Bounds.Left &&
                rightFit[0].Bounds.Right == panel.Bounds.Right && centered[0].Bounds.Size == rightFit[0].Bounds.Size &&
                leftFit.Skip(1).SequenceEqual(rightFit.Skip(1)), "A four-box master slides to either edge without changing the preview strip.");
            var file = Path.Combine(root, "positions.json");
            GameViewLayouts.Save(file, draft.Build("Position"));
            var stored = GameViewLayouts.Load(file).Single();
            var raw = GameViewGeometry.Slots(stored, [panel]);
            Check(GameViewLayouts.FileVersion([stored]) == 10 &&
                TeamBar.GameViewSourceUi.FitViews(stored, raw, [new(new(3440,1369),false), null,null,null])
                    .SequenceEqual(rightFit.Select(s => s.Bounds)), "The saved position is identical in the runtime layout and preview.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(stored, 9), "Older schemas reject saved positions.");
            Reject<InvalidDataException>(() => GameViewGeometry.ValidateScreen(screen.Plan with { Offsets = [new(110,0),default,default,default] }),
                "Invalid positions cannot escape the monitor.");
            draft.Configure(screen, 4, GameViewKind.Stacked, GameViewEdge.Bottom);
            draft.AvoidTaskbar = true;
            var stack = draft.Build("Stack");
            Check(stack.OverlappingSlots().Count == 4 && stack.ScreenPlans[0].Offsets == null &&
                GameViewGeometry.Slots(stack, [panel]).All(s => s == panel.WorkArea) &&
                GameViewGeometry.Slots(screen.Plan, panel.Bounds, new(1920,1080), true, 0, true).Distinct().Count() == 1,
                "Stacked respects the work area, removes old offsets and keeps scaled layers together.");
            screen.SetOffset(0, new(0,100));
            clients = [new("Bard", panel.Bounds, new(3440, 960))];
            Check(draft.PreviewSlots(screen, clients: clients)[0].Bounds.Bottom == panel.WorkArea.Bottom,
                "Wide sources can move vertically without covering the taskbar.");
        }
        CheckCustomScreens();

        void CheckCustomScreens()
        {
            var panel = new GameViewMonitor("Custom", offset, offset with { Y = offset.Y + 40, Height = offset.Height - 40 }, true);
            var draft = new TeamBar.GameViewInlineDraft(null, [panel]) { AlwaysOnTop = true, HideTitleBars = true };
            Check(draft.PreserveCurrentUi && !draft.MatchMasterResolution && draft.ScaledMaster == null,
                "New inline layouts preserve the individual UI resolution of each window.");
            draft.PreserveCurrentUi = false;
            draft.MatchMasterResolution = true;
            var screen = draft.Screens.Single();
            var geometry = new GameViewCustom(1920, 1080, [new(0, 0, 960, 1080), new(960, 0, 960, 1080), new(960, 0, 960, 1080)]);
            var owner = new GameViewWindow(11, 1001, 91);
            draft.ConfigureCustom(screen, geometry, ["Warrior", "Cleric", ""], [null, owner, null], [-1, -1, -1]);
            draft.SetMaster(screen, 1);
            geometry.Slots[0] = Rectangle.Empty;
            var initial = draft.Build("Stacked");
            Check(GameViewGeometry.Slots(initial, [panel]).SequenceEqual([halves[0], halves[1], halves[1]]) &&
                initial.ScreenPlans[0].MonitorId is null && initial.HideTitleBars && initial.AlwaysOnTop,
                "Custom geometry survives closing the designer, uses shared edges on odd negative-origin displays and permits full overlap.");
            var path = Path.Combine(root, "custom.json");
            GameViewLayouts.Save(path, initial);
            var reloaded = GameViewLayouts.Load(path).Single();
            Check(GameViewLayouts.FileVersion([reloaded]) == 6 && reloaded.ScreenPlans.SequenceEqual(initial.ScreenPlans) &&
                reloaded.Windows![1] == owner && reloaded.MasterSlot == 1,
                "Custom screen positions, manual assignments and swap destinations round-trip through the version 6 file.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(reloaded, 5), "Older layout file versions cannot contain custom arrangements.");
            var plan = reloaded.ScreenPlans.Single();
            var custom = plan.Custom!;
            Reject<InvalidDataException>(() => GameViewGeometry.Slots(plan with { Custom = null }, offset), "Missing custom positions are rejected.");
            Reject<InvalidDataException>(() => GameViewGeometry.Slots(plan with { Count = 2 }, offset), "Custom position counts must match their screen.");
            Reject<InvalidDataException>(() => GameViewGeometry.Slots(plan with { Kind = GameViewKind.Rows }, offset), "Standard presets reject stray custom positions.");
            Reject<InvalidDataException>(() => GameViewGeometry.Slots(plan with { Custom = custom with { Width = 0 } }, offset), "Empty custom reference sizes are rejected.");
            var wide = new TeamBar.GameViewResolution(3440, 1440);
            var locked = custom with { AspectRatios = [wide, null, null] };
            var screenWithLock = plan with { Custom = locked };
            var layoutWithLock = reloaded with { Screens = [screenWithLock] };
            var aspectPath = Path.Combine(root, "aspect.json");
            GameViewLayouts.Save(aspectPath, layoutWithLock);
            var restored = GameViewLayouts.Load(aspectPath).Single();
            Check(locked != custom && GameViewLayouts.FileVersion([restored]) == 7 && restored.ScreenPlans.Single() == screenWithLock,
                "Aspect locks belong to individual windows and retain the reference resolution on save and reload.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(layoutWithLock, 6), "Older layout formats cannot silently lose aspect locks.");
            Reject<InvalidDataException>(() => GameViewGeometry.ValidateScreen(plan with { Custom = custom with { AspectRatios = [wide] } }),
                "Custom aspect ratio counts must match their window count.");
            Reject<InvalidDataException>(() => GameViewGeometry.ValidateScreen(plan with { Custom = custom with { AspectRatios = [null, new(0, 1), null] } }),
                "Zero aspect ratio dimensions are rejected.");
            var changed = GameViewGeometry.Slots(screenWithLock, new(-3440, -1080, 3440, 1080));
            Check(changed[0] == new Rectangle(-3440, -900, 1720, 720) && changed[1] == new Rectangle(-1720, -1080, 1720, 1080),
                "On a different monitor shape, only locked slots fit the saved ratio inside their allocated space.");
            var resized = TeamBar.GameViewCustomAspect.Resize(new Size(1720, 720), new Size(1920, 900), wide, false, 900);
            Check(resized == new Size(1920, 804) && TeamBar.GameViewCustomAspect.Fit(new Rectangle(0, 0, 959, 401), wide).Width == 959,
                "An aspect-constrained size fits the canvas and a saved rounded width survives reopening.");
            foreach (var invalid in new Rectangle[] { new(-1, 0, 100, 100), new(0, 0, 0, 1), new(0, 2, 100, 1080), new(int.MaxValue, 0, 10, 10) })
                Reject<InvalidDataException>(() => GameViewGeometry.Slots(plan with { Count = 1, Custom = custom with { Slots = [invalid] } }, offset),
                    $"Invalid custom slot {invalid} is rejected before scaling.");
            for (int count = 1; count <= 6; count++)
            {
                var stack = plan with { Count = count, Custom = custom with { Slots = Enumerable.Repeat(new Rectangle(0, 0, 1920, 1080), count).ToArray() } };
                Check(GameViewGeometry.Slots(stack, offset).SequenceEqual(Enumerable.Repeat(offset, count)),
                    $"A custom stack of {count} windows occupies the selected display.");
            }

            var adjacent = new GameViewMonitor("Adjacent", monitor, monitor);
            draft = new TeamBar.GameViewInlineDraft(reloaded, [panel, adjacent]) { AvoidTaskbar = true };
            screen = draft.Screens[0];
            draft.Configure(draft.Screens[1], 1, GameViewKind.Rows, GameViewEdge.Bottom);
            draft.Assign(draft.Screens[1], 0, "Ranger");
            var revised = new GameViewCustom(1920, 1080, [new(120, 20, 1200, 900), new(800, 440, 1120, 640)]);
            Reject<InvalidDataException>(() => draft.ConfigureCustom(screen, revised, ["Cleric", "Ranger"], [owner, null], [1, -1]),
                "Editing one custom screen cannot take a different screen's character reservation.");
            Check(screen.Count == 3 && draft.MasterSeat == 1 && screen.Windows[1] == owner,
                "An invalid custom edit leaves previous seats intact.");
            draft.ConfigureCustom(screen, revised, ["Cleric", ""], [owner, null], [1, -1]);
            var edited = draft.Build("Stacked");
            var preview = draft.PreviewSlots(screen);
            Check(edited.MasterSlot == 0 && edited.Characters.SequenceEqual(["Cleric", "", "Ranger"]) && edited.Windows![0] == owner &&
                preview[0].SwapTarget && preview[0].Bounds.IntersectsWith(preview[1].Bounds) && preview.All(s => panel.WorkArea.Contains(s.Bounds)) &&
                GameViewGeometry.Slots(edited, [panel, adjacent]).SequenceEqual([preview[0].Bounds, preview[1].Bounds, monitor]),
                "Removing a preceding seat preserves the master. Mixed screen preview and running slots use the same taskbar-adjusted geometry.");
            draft.ConfigureCustom(screen, revised with { Slots = [revised.Slots[1]] }, [""], [null], [1]);
            Check(!draft.SwapOnClick && draft.MasterScreen is null, "Removing the custom master disables swapping.");
            draft.Configure(screen, 1, GameViewKind.EqualSplit, GameViewEdge.Bottom);
            Check(screen.Plan.Custom is null && GameViewLayouts.FileVersion([draft.Build("Preset")]) == 3,
                "Returning to a built-in arrangement clears custom data and uses the previous file format.");
        }
        var grid = GameViewGeometry.Slots(GameViewKind.Grid, offset, 5);
        Check(grid[0].Top == offset.Top && grid[2].Right == offset.Right && grid[3].Top == grid[0].Bottom &&
            grid[4].Bottom == offset.Bottom && grid.All(c => !c.Contains(offset.Right - 1, offset.Bottom - 1)),
            "A five-slot grid numbers rows from the top left and leaves the unused sixth cell available to the desktop.");
        foreach (var edge in Enum.GetValues<GameViewEdge>())
        {
            var cells = GameViewGeometry.Slots(GameViewKind.MainStrip, offset, 4, edge);
            bool adjacent = cells.Skip(1).All(preview => edge switch
            {
                GameViewEdge.Top => preview.Bottom == cells[0].Top && preview.Top == offset.Top,
                GameViewEdge.Bottom => preview.Top == cells[0].Bottom && preview.Bottom == offset.Bottom,
                GameViewEdge.Left => preview.Right == cells[0].Left && preview.Left == offset.Left,
                _ => preview.Left == cells[0].Right && preview.Right == offset.Right
            });
            Check(adjacent, $"The main view and {edge} strip use the selected edge.");
        }
        Reject<ArgumentOutOfRangeException>(() => GameViewGeometry.Slots(GameViewKind.Rows, new Rectangle(0, 0, 100, 2), 6),
            "A monitor too short to fit a row for each character is rejected.");

        ScaledPresets(Check);
        ScaledRendererAreas(Check);
        Reject<InvalidOperationException>(() => TeamBar.GameViewRendererArea.Resolve(new(2560, 1440), new(100, 40, 900, 500),
            [new(-1920, 0, 1920, 1080), new(0, 0, 1920, 1080), new(1920, 0, 1920, 1080)]),
            "A wider renderer on a middle screen cannot cover either neighboring monitor.");
        string profile = Path.Combine(root, "profiles", "team.json");
        string unrelated = Path.Combine(root, "other-team.json");
        string sidecar = GameViewLayouts.PathFor(profile);
        var original = new GameViewLayout("Raid", GameViewKind.Corner, "Display 1", true, ["Tank", "Cleric"]);
        var second = new GameViewLayout("Duo", GameViewKind.EqualSplit, "Display 2", false, ["Druid", "Bard"]);
        {
            var scaledMonitor = new GameViewMonitor("Display 2", new(0, 0, 3440, 1440), new(0, 0, 3440, 1392));
            var draft = new TeamBar.GameViewInlineDraft(second, [scaledMonitor])
                { ScaledMaster = new(3440, 1440), MatchMasterResolution = false };
            var screen = draft.Screens.Single();
            draft.SetMaster(screen, 1);
            var scaled = draft.Build("Scaled duo");
            var scaledPath = Path.Combine(root, "scaled.json");
            GameViewLayouts.Save(scaledPath, scaled);
            var restored = GameViewLayouts.Load(scaledPath).Single();
            Check(GameViewLayouts.FileVersion([restored]) == 7 &&
                restored.ScaledMaster == draft.ScaledMaster && restored.MasterSlot == 1 && restored.DisplayMasterIndex == 1 &&
                restored.SwapTargetIndex == -1 && restored.MasterIndex == -1 && !restored.MatchMasterResolution &&
                draft.PreviewSlots(screen)[1].SwapTarget,
                "A scaled fixed master keeps its own dimensions and visible star without enabling Quick Swap, swap buttons or matching.");
            var again = new TeamBar.GameViewInlineDraft(restored, [scaledMonitor]);
            Check(again.ScaledMaster == draft.ScaledMaster && again.MasterSeat == 1,
                "Reopening the inline editor restores the master and scaled client size.");
            var preservePath = Path.Combine(root, "preserve.json");
            var preserve = restored with { PreserveCurrentUi = true, ScaledMaster = null };
            GameViewLayouts.Save(preservePath, preserve);
            var preserved = GameViewLayouts.Load(preservePath).Single();
            var reopened = new TeamBar.GameViewInlineDraft(preserved, [scaledMonitor]);
            Check(GameViewLayouts.FileVersion([preserved]) == 8 &&
                reopened.Build("Preserved") is { PreserveCurrentUi: true, DisplayMasterIndex: 1,
                    SwapTargetIndex: -1, MatchMasterResolution: false, ScaledMaster: null } &&
                reopened.PreviewSlots(reopened.Screens.Single())[1].SwapTarget,
                "A preserved UI layout round-trips its star separately from swapping and custom scaling.");
            var previewScreen = reopened.Screens.Single();
            reopened.HideTitleBars = true;
            var assignedWindow = new GameViewWindow(10, 100, 200);
            TeamBar.GameViewClientResolution[] liveSizes = [
                new("DRUID", scaledMonitor.Bounds, new(1920, 1080)) { Window = assignedWindow },
                new("Bard", scaledMonitor.Bounds, new(1600, 1200))
            ];
            var unfitted = reopened.PreviewSlots(previewScreen).Select(slot => slot.Bounds).ToArray();
            var linked = reopened.PreviewSlots(previewScreen, clients: liveSizes).Select(slot => slot.Bounds).ToArray();
            Check(reopened.MaintainAspectRatio && linked[0].Width == linked[1].Width && linked[0].Height < linked[1].Height &&
                linked.SequenceEqual(TeamBar.GameViewSourceUi.FitViews(reopened.Build("Fit"), unfitted,
                    [new TeamBar.GameViewSourceUi(new(1920, 1080), false), new TeamBar.GameViewSourceUi(new(1600, 1200), false)])),
                "Preserve fits each assigned character by default and uses runtime geometry in the overview.");
            Check(TeamBar.GameViewClientResolution.ForSlot(liveSizes, "", assignedWindow) == liveSizes[0].Size &&
                TeamBar.GameViewClientResolution.ForSlot([liveSizes[0] with { PreservedSize = new(3440, 1440) }], "Druid", null)
                    is { Width: 3440, Height: 1440 } &&
                TeamBar.GameViewClientResolution.ForSlot(liveSizes, "Absent", null) == null &&
                TeamBar.GameViewClientResolution.ForSlot([liveSizes[0], liveSizes[0] with { Window = null }], "Druid", null) == null,
                "Explicit window assignments resolve without guessing the size of an offline or ambiguous character.");
            reopened.MaintainAspectRatio = false;
            var stretchPath = Path.Combine(root, "stretch.json");
            GameViewLayouts.Save(stretchPath, reopened.Build("Stretch"));
            var stretch = GameViewLayouts.Load(stretchPath).Single();
            Check(GameViewLayouts.FileVersion([stretch]) == 9 && stretch.PreserveCurrentUi &&
                !new TeamBar.GameViewInlineDraft(stretch, [scaledMonitor]).MaintainAspectRatio &&
                reopened.PreviewSlots(previewScreen, clients: liveSizes).Select(s => s.Bounds).SequenceEqual(unfitted),
                "Turning off the ratio fills every slot without changing the saved source resolutions.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(stretch, 8),
                "A file that predates stretch mode cannot silently enable it.");
            var fixedMatch = new TeamBar.GameViewInlineDraft(restored with { ScaledMaster = null, MatchMasterResolution = true }, [scaledMonitor]);
            Check(fixedMatch.PreviewSlots(fixedMatch.Screens.Single())[1].SwapTarget &&
                fixedMatch.Build("Fixed") is { DisplayMasterIndex: 1, MasterIndex: -1, SwapTargetIndex: -1 },
                "An existing Match master remains starred even with both swap controls disabled.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(preserve, 7),
                "Earlier layout file versions cannot silently lose the individual UI preference.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(preserve with { MatchMasterResolution = true }),
                "Preserve current UI cannot also force matching the master.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(preserve with { ScaledMaster = new(1920, 1080) }),
                "Preserve current UI cannot also request a custom size.");
            Reject<InvalidDataException>(() => GameViewLayouts.Normalize(restored, 6),
                "Older screen files cannot silently acquire scaled masters.");
            foreach (var invalid in new TeamBar.GameViewResolution[] { new(0, 1080), new(1920, 359), new(8193, 1080), new(1920, int.MaxValue) })
                Reject<InvalidDataException>(() => GameViewLayouts.Save(scaledPath, scaled with { ScaledMaster = invalid }),
                    $"Invalid master resolution {invalid} is rejected.");
            Check(GameViewLayouts.Load(scaledPath).Single().ScaledMaster == draft.ScaledMaster,
                "Invalid dimensions leave the last saved resolution intact.");
            GameViewLayouts.Save(scaledPath, restored with { ScaledMaster = null });
            Check(GameViewLayouts.FileVersion(GameViewLayouts.Load(scaledPath)) == 3 &&
                !File.ReadAllText(GameViewLayouts.PathFor(scaledPath)).Contains("ScaledMaster"),
                "Turning off scaling preserves the stored master destination and drops the unused setting.");
        }
        Check(GameViewLayouts.Load(profile).Length == 0, "An existing profile without layouts opens with an empty list.");
        GameViewLayouts.Save(profile, original);
        GameViewLayouts.Save(profile, second);
        GameViewLayouts.Save(profile, original with { Name = " raid ", SwapOnClick = false, Characters = ["Cleric", "Tank", "Bard"] });
        var saved = GameViewLayouts.Load(profile);
        Check(saved.Length == 2 && saved[0].Name == "raid" && !saved[0].SwapOnClick
            && saved[0].Characters.SequenceEqual(["Cleric", "Tank", "Bard"]), "Saving a matching layout name updates the existing slot order and swap mode.");
        Check(saved[1].Name == second.Name && saved[1].Kind == second.Kind && saved[1].Monitor == second.Monitor
            && saved[1].Characters.SequenceEqual(second.Characters), "Saving one layout preserves its named sibling.");
        Check(!File.Exists(profile) && GameViewLayouts.Load(unrelated).Length == 0, "Layout storage is independent of team profiles and other teams.");

        var bard = new GameSession(11, 1001, 91, 0, "Window A");
        var druid = new GameSession(12, 1002, 92, 0, "Window B");
        var mixed = new GameViewLayout("Desk", GameViewKind.Rows, "Left", true, ["", "Bard", "", "", "Druid", "", "", ""])
        {
            Screens = [new("Left", GameViewKind.Rows, 2, MonitorId: "Panel A"), new("Upper", GameViewKind.MainStrip, 6, GameViewEdge.Right, "Panel B")],
            MasterSlot = 4, Windows = [null, GameViewWindow.From(bard), null, null, GameViewWindow.From(druid), null, null, null],
            AvoidTaskbar = true, AlwaysOnTop = true, MatchMasterResolution = false, HideTitleBars = true
        };
        string deskProfile = Path.Combine(root, "desk.json");
        GameViewLayouts.Save(deskProfile, mixed);
        var desk = GameViewLayouts.Load(deskProfile).Single();
        Check(!desk.MatchMasterResolution, "A saved multi-monitor preset restores its per-slot resolution preference.");
        Check(desk.HideTitleBars, "A multi-monitor preset saves one title bar preference for the whole layout.");
        Check(!desk.AddSwapButton && desk.SwapButtonStyle == GameViewSwapButtonStyle.CharacterName && desk.SwapButtonLabel("Bard") == "Bard",
            "Existing presets keep their Quick Swap behavior and start with character-name buttons disabled.");
        using (var document = JsonDocument.Parse(File.ReadAllText(GameViewLayouts.PathFor(deskProfile))))
            Check(document.RootElement.GetProperty("Version").GetInt32() == 3,
                "A screen plan uses v3 so older Team Bar builds cannot overwrite its monitor assignments.");
        Check(desk.ScreenPlans.SequenceEqual(mixed.ScreenPlans) && desk.MasterIndex == 4 && desk.SwapOnClick &&
            desk.Characters.SequenceEqual(mixed.Characters) && desk.Windows!.SequenceEqual(mixed.Windows!) &&
            desk.AvoidTaskbar && desk.AlwaysOnTop,
            "A multi-monitor layout saves screen order, independent arrangements, master seat and all eight home slots.");
        var assignments = desk.Resolve([druid, bard], []);
        Check(assignments[1] == bard && assignments[4] == druid && assignments.Count(a => a is not null) == 2,
            "An explicit window on the second screen keeps its home slot across restart, including empty slots before it.");
        var upper = new Rectangle(401, -1717, 2561, 1439);
        Rectangle? Area(string device) => device switch { "Left" => offset, "Upper" => upper, _ => null };
        var deskSlots = GameViewGeometry.Slots(desk, Area);
        Check(deskSlots.SequenceEqual(GameViewGeometry.Slots(GameViewKind.Rows, offset, 2)
                .Concat(GameViewGeometry.Slots(GameViewKind.MainStrip, upper, 6, GameViewEdge.Right))),
            "Each monitor uses its own physical area and arrangement across gaps, unequal sizes and negative desktop coordinates.");
        Check(GameViewGeometry.Slots(desk with { SwapOnClick = false, MasterSlot = null }, Area).SequenceEqual(deskSlots),
            "Fixed and master-swap policies use the same home slot geometry.");
        var leftPanel = new GameViewMonitor("Upper", offset, offset with { Height = offset.Height - 40 }, MonitorId: "panel a");
        var upperPanel = new GameViewMonitor("Left", upper, upper with { Height = upper.Height - 48 }, MonitorId: "Panel B");
        GameViewMonitor[] renumbered = [upperPanel, leftPanel];
        var spareBounds = new Rectangle(upper.Right + 60, 20, 1080, 1920);
        var sparePanel = new GameViewMonitor("Portrait", spareBounds, spareBounds, MonitorId: "Panel C");
        Check(GameViewGeometry.Slots(desk, [sparePanel, upperPanel, leftPanel]).SequenceEqual(GameViewGeometry.Slots(desk, renumbered)),
            "Connecting or removing an unused monitor leaves all active screen slots and the master in place.");
        Check(GameViewMonitor.Find(desk.ScreenPlans[0], renumbered) == leftPanel &&
            GameViewGeometry.Slots(desk with { AvoidTaskbar = false }, renumbered).SequenceEqual(deskSlots),
            "Selected monitors keep their home slots when Windows exchanges their display numbers and enumeration order.");
        Check(GameViewGeometry.Slots(desk, renumbered).SequenceEqual(GameViewGeometry.Slots(GameViewKind.Rows, leftPanel.WorkArea, 2)
            .Concat(GameViewGeometry.Slots(GameViewKind.MainStrip, upperPanel.WorkArea, 6, GameViewEdge.Right))),
            "The taskbar setting uses each resolved physical monitor's working area.");
        Reject<InvalidOperationException>(() => GameViewGeometry.Slots(desk, [upperPanel]),
            "A different panel reusing the disconnected panel's old display number cannot take over its slots.");
        Check(GameViewMonitor.Find(desk.ScreenPlans[0], [leftPanel, leftPanel with { Device = "Third" }]) is null,
            "An ambiguous monitor identity is not guessed.");
        Check(GameViewMonitor.Find(desk.ScreenPlans[0] with { MonitorId = null }, renumbered) == upperPanel,
            "Older layouts without a physical ID still resolve by their saved Windows display name.");
        var reusedNumber = desk with { Screens = [desk.ScreenPlans[0], desk.ScreenPlans[1] with { Monitor = "Left" }] };
        Check(GameViewGeometry.Slots(reusedNumber, renumbered).SequenceEqual(GameViewGeometry.Slots(desk, renumbered)),
            "Two known panels can retain the same historical display number during reconnection without losing assignments.");
        Reject<InvalidOperationException>(() => GameViewGeometry.Slots(desk, name => name == "Upper" ? null : Area(name)),
            "A disconnected selected monitor is reported without remapping its seats to another monitor.");
        Reject<InvalidOperationException>(() => GameViewGeometry.Slots(desk, _ => upper),
            "Mirrored or overlapping screen areas cannot place two clients into the same desktop space.");
        var deskBytes = File.ReadAllBytes(GameViewLayouts.PathFor(deskProfile));
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with { MasterSlot = null }),
            "Swapping across screens requires an explicit master destination.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with { MasterSlot = 8 }),
            "The master slot must belong to a selected screen.");
        var fixedProfile = Path.Combine(root, "fixed.json");
        GameViewLayouts.Save(fixedProfile, desk with { SwapOnClick = false });
        var fixedDesk = GameViewLayouts.Load(fixedProfile).Single();
        Check(fixedDesk.MasterIndex == -1 && (fixedDesk with { SwapOnClick = true }).MasterIndex == 4,
            "Disabling swapping retains the chosen destination through a save and reload.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with
            { Screens = [desk.ScreenPlans[0], desk.ScreenPlans[1] with { Monitor = " left ", MonitorId = null }] }),
            "A name-only screen assignment cannot ambiguously reuse another monitor's display number.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with
            { Screens = [desk.ScreenPlans[0], desk.ScreenPlans[1] with { MonitorId = " PANEL A " }] }),
            "Distinct display numbers cannot reserve the same physical monitor twice.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with
            { Screens = [desk.ScreenPlans[0], desk.ScreenPlans[1] with { Count = 5 }] }),
            "The sum of the screen capacities must match the character and window assignments.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with
            { Characters = ["Bard", "", "", "", "", "", "", "bard"] }),
            "A character cannot be assigned to seats on two different screens.");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(deskProfile, desk with
            { Windows = [GameViewWindow.From(bard), null, GameViewWindow.From(bard), null, null, null, null, null] }),
            "Two slots on different screens cannot explicitly claim the same EQ window.");
        Check(File.ReadAllBytes(GameViewLayouts.PathFor(deskProfile)).SequenceEqual(deskBytes),
            "Validation failures leave a saved multi-monitor layout intact.");
        var manualSwap = desk with { Name = "Button swap", SwapOnClick = false, AddSwapButton = true,
            SwapButtonStyle = GameViewSwapButtonStyle.CustomText, SwapButtonText = " Play {character} " };
        GameViewLayouts.Save(deskProfile, manualSwap);
        var buttonPreset = GameViewLayouts.Load(deskProfile).Single(l => l.Name == manualSwap.Name);
        Check(buttonPreset.MasterIndex == -1 && buttonPreset.SwapTargetIndex == 4 && buttonPreset.SwapButtonLabel("Druid") == "Play Druid" &&
            GameViewLayouts.FileVersion([buttonPreset]) == 4, "Button-only swapping saves its star, independent mode and character text template.");
        Reject<InvalidDataException>(() => GameViewLayouts.Normalize(buttonPreset with { MasterSlot = null }),
            "Button-only swapping across monitors requires a starred destination.");
        Reject<InvalidDataException>(() => GameViewLayouts.Normalize(buttonPreset with { SwapButtonText = "one\ntwo" }),
            "Custom swap button text must be one line.");
        GameViewLayouts.Save(deskProfile, original with { Name = "Second seat master", MasterSlot = 1 });
        var alongside = GameViewLayouts.Load(deskProfile);
        var secondSeatMaster = alongside.Single(l => l.Name == "Second seat master");
        Check(alongside[0].ScreenPlans.SequenceEqual(desk.ScreenPlans) && secondSeatMaster.ScreenPlans.Length == 1 && secondSeatMaster.MasterIndex == 1,
            "A single-screen preset can choose its second slot as master alongside a multi-screen preset.");
        static DetectedClient Identity(GameSession w, string name) => new(w.ProcessId, w.StartedUtcTicks, w.Window, w.Left, new(name, 1, 100));
        var party = new GameViewLayout("Five slots", GameViewKind.MainStrip, "Display 1", false, ["Bard", "", "Druid", "", ""])
            { Edge = GameViewEdge.Left, AvoidTaskbar = true };
        GameViewLayouts.Save(profile, party);
        var empty = party with { Name = "Unassigned", Characters = new string[] { "", "", "", "", "" } };
        GameViewLayouts.Save(profile, empty);
        var updated = GameViewLayouts.Load(profile);
        Check(updated[2].Characters.SequenceEqual(party.Characters) && updated[2].Edge == party.Edge && updated[2].AvoidTaskbar &&
            updated[3].Resolve([bard, druid], [Identity(bard, "Bard"), Identity(druid, "Druid")]).All(s => s is null),
            "Slot capacity, unassigned seats, strip edge and taskbar preference survive a save without claiming open games.");
        var alone = party.Resolve([druid], [Identity(druid, "Druid")]);
        Check(alone.SequenceEqual(new GameSession?[] { null, null, druid, null, null }), "A lone online character stays in its third slot.");
        var both = party.Resolve([druid, bard], [Identity(bard, "BARD"), Identity(druid, "Druid")], alone);
        Check(both.SequenceEqual(new GameSession?[] { bard, null, druid, null, null }), "A login fills its saved slot while existing and empty seats stand still.");
        var conflicting = party with { Windows = [null, GameViewWindow.From(bard), null, null, null] };
        Check(conflicting.Resolve([bard, druid], [Identity(bard, "Bard"), Identity(druid, "Druid")])
            .SequenceEqual(new GameSession?[] { null, bard, druid, null, null }), "An explicit manual assignment takes priority over a competing name match.");
        var samePidNewProcess = bard with { StartedUtcTicks = 1004 };
        Check(conflicting.Resolve([samePidNewProcess], []).All(s => s is null), "A reused process ID cannot claim a manual slot from a previous game session.");
        var twins = new[] { Identity(bard, "Bard"), Identity(druid, "Bard") };
        Check(party.Resolve([bard, druid], twins)[0] is null && party.Resolve([bard, druid], twins, both)[0] == bard,
            "A name shared by two games needs a manual selection unless the same game already holds that slot.");

        bool detectionEnabled = true;
        var cache = new GameViewRosterCache(party, () => detectionEnabled);
        GameSession[] opened = [bard, druid];
        Discovery identified = new([Identity(bard, "Bard"), Identity(druid, "Druid")], []);
        Discovery UnexpectedScan() => throw new InvalidOperationException("This seat assignment does not need identity discovery.");
        var namedPin = new GameViewRosterCache(party with { Windows = [GameViewWindow.From(bard), null, null, null, null] }, () => true);
        Check(new GameViewRosterCache(empty, () => true).ResolveOpenWindows(opened, UnexpectedScan, []).All(c => c is null) &&
            namedPin.ResolveOpenWindows([bard], UnexpectedScan, [])[0] == bard &&
            cache.ResolveOpenWindows([], UnexpectedScan, []).All(c => c is null),
            "Empty layouts, empty rosters, and fully claimed live windows skip character discovery.");
        Check(namedPin.ResolveOpenWindows([druid], () => identified, [])[2] == druid &&
            namedPin.ResolveOpenWindows([samePidNewProcess], () => new([Identity(samePidNewProcess, "Bard")], []), [])[0] == samePidNewProcess,
            "An available window still resolves a name after another client leaves or an explicit window's process restarts.");
        Discovery interrupted = new([Identity(druid, "Druid")], ["Character identity unavailable"]);
        Discovery loading = new([], []);
        var initialSeats = cache.ResolveOpenWindows(opened, () => identified, []);
        var zoning = initialSeats;
        for (int pass = 0; pass < 30; pass++)
            zoning = cache.ResolveOpenWindows(opened, () => pass % 2 == 0 ? interrupted : loading, zoning);
        Check(zoning.SequenceEqual(both) && cache.ResolveOpenWindows(opened, () => identified, zoning).SequenceEqual(both),
            "Long zoning with read errors, clean empty scans and returning identities keeps both occupied slots in place.");
        var movedBard = bard with { Left = bard.Left + 12 };
        Check(cache.Resolve([movedBard, druid], interrupted, zoning)[0] == movedBard,
            "During zoning the assignment uses the latest live window data, never a cached session snapshot.");
        Check(cache.Resolve([druid, samePidNewProcess], interrupted, initialSeats)[0] is null,
            "A restarted process cannot inherit an assignment from the old PID.");
        cache.Resolve(opened, identified, initialSeats);
        Check(cache.Resolve([bard with { Window = 999 }, druid], interrupted, initialSeats)[0] is null,
            "A new HWND needs a fresh character identification even in the same process.");
        cache.Resolve(opened, identified, initialSeats);
        Check(cache.ResolveOpenWindows([druid], () => interrupted, initialSeats).SequenceEqual(alone) &&
            cache.Resolve(opened, interrupted, initialSeats)[0] is null,
            "A closed window immediately loses its slot and cannot reclaim it on stale information.");
        cache.Resolve(opened, identified, initialSeats);
        Check(cache.Resolve(opened, new([Identity(bard, "Warrior")], ["Unrelated read failure"]), initialSeats)[0] is null,
            "A positively identified different character immediately vacates the former character's seat.");
        cache.Resolve(opened, identified, initialSeats);
        Check(cache.Resolve(opened, new([Identity(druid, "Bard")], []), initialSeats)
            .SequenceEqual(new GameSession?[] { druid, null, null, null, null }),
            "A character identified on a different window immediately takes its assigned slot without duplicating a window.");
        cache.Resolve(opened, identified, initialSeats);
        detectionEnabled = false;
        Check(cache.Resolve(opened, loading, initialSeats).All(c => c is null),
            "Disabling character detection clears automatic placements.");
        detectionEnabled = true;
        Check(cache.Resolve(opened, new([Identity(bard, "Bard") with { UserAssigned = true }], []), initialSeats)[0] == bard &&
            cache.Resolve(opened, loading, initialSeats)[0] is null,
            "Revoking a manual character assignment does not leave it cached as a zoning character.");
        Check(new GameViewRosterCache(party, () => true).Resolve(opened, interrupted, initialSeats)[0] is null,
            "The cache cannot assign a previously unseen character from a stale previous-seat hint.");

        string oldProfile = Path.Combine(root, "original.json");
        string oldSidecar = GameViewLayouts.PathFor(oldProfile);
        var originalBytes = """{"Version":1,"Layouts":[{"Name":"Original","Kind":"EqualSplit","Monitor":"Display 1","SwapOnClick":true,"Characters":["Warrior","Druid"],"Windows":[{"ProcessId":11,"StartedUtcTicks":1001,"Window":91},null]}]}""";
        File.WriteAllText(oldSidecar, originalBytes);
        var legacy = GameViewLayouts.Load(oldProfile).Single();
        Check(legacy.MatchMasterResolution && !legacy.PreserveCurrentUi,
            "Legacy presets without a resolution preference keep matching the master.");
        Check(File.ReadAllText(oldSidecar) == originalBytes && legacy.Windows?[0] == GameViewWindow.From(bard) &&
            legacy.Characters.SequenceEqual(["Warrior", "Druid"]) && legacy.SwapOnClick && !legacy.AvoidTaskbar && !legacy.AlwaysOnTop &&
            GameViewGeometry.Slots(legacy.Kind, offset, legacy.Characters.Length, legacy.Edge).SequenceEqual(halves),
            "Opening a v1 layout preserves its resolution, order, manual window and original file.");
        GameViewLayouts.Save(oldProfile, empty);
        using (var doc = JsonDocument.Parse(File.ReadAllText(oldSidecar)))
            Check(doc.RootElement.GetProperty("Version").GetInt32() == 2 && GameViewLayouts.Load(oldProfile)[0].Windows?[0] == GameViewWindow.From(bard),
                "The next save atomically upgrades to v2 while preserving the legacy layout beside new empty slots.");
        string frameProfile = Path.Combine(root, "frames.json");
        File.WriteAllText(GameViewLayouts.PathFor(frameProfile), """
            {"Version":2,"Layouts":[
              {"Name":"Fixed","Kind":"EqualSplit","Monitor":"Display 1","ShowTitleBars":false,"SwapOnClick":false,"Characters":["",""]},
              {"Name":"Swap","Kind":"Corner","Monitor":"Display 1","ShowTitleBars":true,"SwapOnClick":true,"Characters":["",""]}]}
            """);
        var frames = GameViewLayouts.Load(frameProfile);
        Check(frames.All(layout => !layout.HideTitleBars),
            "Existing presets keep their title bars regardless of their obsolete ShowTitleBars setting.");
        Check(frames[0].ScreenPlans.SequenceEqual([new GameViewScreen("Display 1", GameViewKind.EqualSplit, 2)]) &&
            frames[0].MasterIndex == -1 && frames[1].MasterIndex == 0, "Single-monitor saves keep their original fixed or first-seat master behavior.");
        GameViewLayouts.Save(frameProfile, frames[1] with { AlwaysOnTop = true });
        frames = GameViewLayouts.Load(frameProfile);
        Check(!File.ReadAllText(GameViewLayouts.PathFor(frameProfile)).Contains("ShowTitleBars") &&
            !frames[0].SwapOnClick && frames[1].SwapOnClick && frames[1].AlwaysOnTop,
            "Resaving a legacy layout retires its frame override and preserves both presets' swap settings.");
        var good = File.ReadAllBytes(sidecar);
        Reject<InvalidDataException>(() => GameViewLayouts.Save(profile, original with { Characters = ["Tank", "tank"] }),
            "A second assignment of the same character is rejected.");
        using (File.Open(sidecar + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Reject<IOException>(() => GameViewLayouts.Save(profile, original), "A competing writer cannot overwrite the layouts.");
        Check(File.ReadAllBytes(sidecar).SequenceEqual(good), "Failed saves preserve the existing layout file.");

        TeamEditing.Save(profile, new(1, [], [], []), []);
        var positions = new GameViewSwapButtonPositions(profile);
        var upperOffset = new RelativePosition(.26, .81);
        positions.Save(buttonPreset, 4, upperOffset); // third slot on the second monitor
        new GameViewSwapButtonPositions(profile).Save(buttonPreset, 0, new(.5, .5));
        positions.Save(buttonPreset, 5, new(.1, .2));
        var reordered = buttonPreset with { Screens = [buttonPreset.ScreenPlans[1] with { Monitor = "Renumbered" }, buttonPreset.ScreenPlans[0]] };
        Check(positions.Read(reordered, 2) == upperOffset && positions.Read(reordered, 6) == new RelativePosition(.5, .5) &&
            positions.Read(reordered with { Name = "Other preset" }, 2) is null,
            "A dragged position stays on its slot after a monitor reorder or renumber and preserves other writers' placements.");
        Reject<ArgumentOutOfRangeException>(() => positions.Save(buttonPreset, 0, new(double.NaN, .5)), "Invalid button positions cannot replace saved positions.");
        var imported = Path.Combine(root, "imported");
        TeamBar.ProfileMigration.CopyValidatedLibrary(Path.GetDirectoryName(profile)!, imported, normalize: true);
        Check(File.ReadAllBytes(GameViewLayouts.PathFor(Path.Combine(imported, "team.json"))).SequenceEqual(good),
            "A profile import preserves named layouts, slot order and mode.");
        Check(!File.Exists(GameViewLayouts.PathFor(Path.Combine(imported, "team.json")) + ".lock"),
            "The transient writer lock stays out of a profile import.");
        Check(new GameViewSwapButtonPositions(Path.Combine(imported, "team.json")).Read(reordered, 2) == upperOffset,
            "Profile imports carry swap button positions across restarts.");

        File.WriteAllText(sidecar, """{"Version":99,"Layouts":[]}""");
        Reject<InvalidDataException>(() => GameViewLayouts.Save(profile, original), "An unsupported data version cannot be overwritten.");
        Check(File.ReadAllText(sidecar).Contains("\"Version\":99", StringComparison.Ordinal), "The unsupported sidecar survives the failed save.");
        File.WriteAllText(sidecar, "{");
        Reject<InvalidDataException>(() => GameViewLayouts.Load(profile), "A corrupt sidecar is reported.");
        EqLaunchPositionTests.Run(root, Check);
        TeamBar.LayoutLabProfileMigrationTests.Run(root, Check);
        GameViewLaunchGuardTests.Run(root, Check);
        using var result = File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(result, new { passed = true, checks });
    }

    private static void ScaledRendererAreas(Action<bool, string> check)
    {
        var panel = new Rectangle(0, 0, 3440, 1440);
        var upper = new Rectangle(14, -1440, 3440, 1440);
        var left = new Rectangle(-1920, 0, 1920, 1080);
        var right = new Rectangle(3440, 0, 1920, 1080);
        var master = new Rectangle(627, 0, 2185, 947);
        var upperRight = new Rectangle(3454, -1440, 3440, 1440);
        var clientSize = new Size(3440, 1369);
        var normal = new TeamBar.GameViewSourceUi(clientSize, false);
        var a = new TeamBar.GameViewSourceUi(clientSize, true,
            TeamBar.GameViewSourceUi.MeasureInset(new(14, -1417), upper.Location));
        var b = new TeamBar.GameViewSourceUi(clientSize, true,
            TeamBar.GameViewSourceUi.MeasureInset(new(3454, -1417), upperRight.Location));
        TeamBar.GameViewSourceUi?[] sources = [normal, a, b];
        var parking = TeamBar.GameViewRendererArea.Resolve(new(3440, 1369), new(514, 0, 2412, 960),
            [panel, upper, upperRight], sources, panel.Location);
        check(parking == new Rectangle(0, 23, 3440, 1369) &&
            sources.All(s => s?.Inside(parking, panel.Location) == parking),
            "Two maximized clients from offset upper screens keep the 23 px caption inset on the starred display.");
        check(TeamBar.GameViewRendererArea.Resolve(new(3440, 1369), upper, [panel, upper, upperRight],
            [b, normal, a], upper.Location) == new Rectangle(14, -1417, 3440, 1369),
            "Reordering preserved sources keeps the anchor relative to the destination, including negative coordinates.");
        var inset = TeamBar.GameViewSourceUi.MeasureInset(new(55, -1403), new(55, -1440));
        var framed = new TeamBar.GameViewSourceUi(new(3200, 1300), true, inset);
        var work = new Point(0, 48);
        var envelope = TeamBar.GameViewRendererArea.Resolve(new(3440, 1440), master,
            [panel], [framed, new TeamBar.GameViewSourceUi(panel.Size, false)], work);
        check(envelope == panel && framed.Inside(envelope, work) == new Rectangle(0, 85, 3200, 1300),
            "A different caption inset and a top taskbar are respected inside a larger preserved area.");
        check(TeamBar.GameViewRendererArea.Resolve(new(3440, 1440), master, [upper, right, panel, left]) == panel,
            "The full ultrawide EQ renderer stays on the starred display despite an offset monitor above it.");
        check(TeamBar.GameViewRendererArea.Resolve(new(1280, 720), new(-1000, 700, 1100, 380), [panel, left]) ==
            new Rectangle(-1280, 360, 1280, 720),
            "A slot crossing screens keeps its entire renderer on the display with the largest overlap.");
        check(TeamBar.GameViewRendererArea.Resolve(new(1280, 720), new(3800, 1400, 700, 300), [panel, right]) ==
            new Rectangle(3510, 360, 1280, 720),
            "An outlying slot uses the nearest connected display.");
        check(TeamBar.GameViewRendererArea.Resolve(new(3840, 2160), master, [left, upper, panel]) ==
            new Rectangle(0, 0, 3840, 2160),
            "An oversized renderer extends into unused desktop space while its upper left stays reachable.");
        check(TeamBar.GameViewRendererArea.Resolve(new(3840, 2160), master, [upper, panel, right]) ==
            new Rectangle(-400, 0, 3840, 2160),
            "An oversized renderer keeps full display coverage and avoids the right monitor.");
        var lowerRight = new Rectangle(3440, 1000, 1920, 1080);
        check(TeamBar.GameViewRendererArea.Resolve(new(3840, 1440), master, [left, panel, lowerRight]) ==
            new Rectangle(0, -440, 3840, 1440),
            "An offset neighboring display limits overscan without leaving only a corner of the renderer on screen.");
    }

    private static void ScaledPresets(Action<bool, string> check)
    {
        var panel = new GameViewMonitor("Wide", new(0, 0, 3440, 1440), new(0, 0, 3440, 1392), true);
        var layout = new GameViewLayout("Scaled strip", GameViewKind.MainStrip, panel.Device, false,
            ["Cleric", "Ranger", "Bard"]) { ScaledMaster = new(3440, 1440) };
        var source = panel.Bounds.Size;
        bool Fills(Rectangle slot, Size frame)
        {
            var client = new Rectangle(Point.Empty, slot.Size - frame);
            return !client.IsEmpty && TeamBar.InteractiveView.Fit(source, client) == client;
        }
        var actual = GameViewGeometry.Slots(layout, [panel]);
        var frame = GameViewScaledPreset.CaptionFrame(panel.Bounds);
        var draft = new TeamBar.GameViewInlineDraft(layout, [panel]);
        check(actual.All(r => Fills(r, frame)) && frame.Height > frame.Width &&
            actual[0].Bottom == actual[1].Top && actual[1].Right == actual[2].Left &&
            Math.Abs(actual[0].Left + actual[0].Right - panel.Bounds.Width) <= 1 &&
            Math.Abs(actual[1].Left + actual[2].Right - panel.Bounds.Width) <= 1 &&
            draft.PreviewSlots(draft.Screens.Single()).Select(s => s.Bounds).SequenceEqual(actual),
            "The captioned ultrawide preset centers both rows, with tight client fits and identical preview and applied geometry.");
        var packed = GameViewGeometry.Slots(layout with { HideTitleBars = true }, [panel]);
        check(packed.SequenceEqual([new(573, 0, 2293, 960), new(573, 960, 1147, 480), new(1720, 960, 1147, 480)]),
            "The 3440 × 1440 borderless strip uses the full height without painting black bars on either side of the master.");

        var odd = new GameViewMonitor("Side", new(-1919, -241, 1919, 1079), new(-1919, -241, 1919, 1031));
        foreach (var edge in Enum.GetValues<GameViewEdge>())
        {
            var strip = layout with { Monitor = odd.Device, Edge = edge, HideTitleBars = true, AvoidTaskbar = true,
                SwapOnClick = true, MasterSlot = 0 };
            var cells = GameViewGeometry.Slots(strip, [odd]);
            bool aligned = edge switch
            {
                GameViewEdge.Top => cells[1].Bottom == cells[0].Top && cells[1].Right == cells[2].Left,
                GameViewEdge.Bottom => cells[1].Top == cells[0].Bottom && cells[1].Right == cells[2].Left,
                GameViewEdge.Left => cells[1].Right == cells[0].Left && cells[1].Bottom == cells[2].Top,
                _ => cells[1].Left == cells[0].Right && cells[1].Bottom == cells[2].Top
            };
            check(aligned && cells.All(c => odd.WorkArea.Contains(c) && Fills(c, Size.Empty)),
                $"The scaled {edge} strip stays packed at negative coordinates, leaving the taskbar clear with Quick Swap enabled.");
        }

        var tall = GameViewGeometry.Slots(new GameViewScreen("Tall", GameViewKind.MainStrip, 2),
            new(0, 0, 1920, 1800), new(1920, 1080), hideTitleBars: true);
        check(tall.SequenceEqual([new(0, 0, 1920, 1080), new(320, 1080, 1280, 720)]),
            "A width-limited master gives its unused height to the preview row.");
        var grid = GameViewGeometry.Slots(new GameViewScreen("Tall", GameViewKind.Grid, 5),
            new(0, 0, 1920, 1800), new(1920, 1080), hideTitleBars: true);
        check(grid[0].Size == new Size(960, 540) && grid[0].Right == grid[1].Left &&
            grid[2].Top == grid[0].Bottom && grid[4].Left == 480,
            "A tall scaled grid uses two columns for larger views and centers the final row.");

        var mixed = layout with { MatchMasterResolution = false, HideTitleBars = true, MasterSlot = 2,
            Kind = GameViewKind.EqualSplit, Screens = [new(odd.Device, GameViewKind.Rows, 1), new(panel.Device, GameViewKind.EqualSplit, 2)] };
        var native = GameViewGeometry.Slots(mixed with { ScaledMaster = null }, [odd, panel]);
        var fitted = GameViewGeometry.Slots(mixed, [odd, panel]);
        check(fitted[0] == native[0] && fitted[1] == native[1] && fitted[2] == new Rectangle(1720, 360, 1720, 720),
            "With matching off, only the chosen master on the second display is fitted.");
        var custom = new GameViewScreen("Wide", GameViewKind.Custom, 2)
            { Custom = new(3440, 1440, [new(0, 0, 2000, 1250), new(800, 80, 1800, 1110)]) };
        check(GameViewGeometry.Slots(custom, panel.Bounds, layout.ScaledMaster).SequenceEqual(custom.Custom!.Slots),
            "Scaled presets leave overlapping custom window sizes and positions untouched.");
    }
}
