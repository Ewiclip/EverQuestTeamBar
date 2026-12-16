namespace TeamBar;

internal static class EqUiLayoutParserTests
{
    internal static void Run(string output)
    {
        var checks = new List<string>();
        void Check(bool condition, string description)
        { if (!condition) throw new InvalidOperationException(description); checks.Add(description); }
        void Reject<T>(Action action, string description) where T : Exception
        {
            try { action(); }
            catch (T) { checks.Add(description); return; }
            throw new InvalidOperationException(description);
        }
        const string fixture = """
            ; Saved game UI fixture. No real character data.
            [Main]
            UISkin=dark_example
            [PlayerWindow]
            Show=1
            XPos1920x1080=1700
            YPos1920x1080=900
            Width1920x1080=160
            Height1920x1080=100
            XPosWindowed=20
            YPosWindowed=30
            WidthWindowed=160
            HeightWindowed=28
            MinimizedWindowed=1
            RestoreXPosWindowed=40
            RestoreYPosWindowed=60
            RestoreWidthWindowed=160
            RestoreHeightWindowed=100
            [HotButtonWnd2]
            Show=0
            XPosWindowed=40
            YPosWindowed=850
            WidthWindowed=500
            HeightWindowed=45
            [UnknownWindow]
            XPosWindowed=600
            YPosWindowed=500
            WidthWindowed=200
            HeightWindowed=100
            [InventoryWindow]
            XPosWindowed=300
            YPosWindowed=200
            [IgnoredPreferences]
            WidthFilter=400
            HeightHigh=100
            XPosHint=2
            """;
        var document = EqUiLayoutParser.Parse(fixture);
        Check(document.Skin == "dark_example" && !document.HasErrors &&
            document.LayoutKeys.SequenceEqual(["Windowed", "1920x1080"]),
            "Saved skin and independent resolution/windowed layout keys are discovered without mistaking unrelated preferences for geometry.");
        var preview = document.Preview("windowed", 1600, 900);
        var player = preview.Windows.Single(w => w.Section == "PlayerWindow");
        Check(player.Bounds == new Rectangle(20, 30, 160, 28) && player.Minimized == true &&
            player.Visibility == EqUiWindowVisibility.Shown && player.Label == "Player",
            "A minimized visible window uses its selected saved rectangle and records its state without substituting Restore geometry.");
        Check(preview.Windows.Single(w => w.Section == "HotButtonWnd2").Visibility == EqUiWindowVisibility.Hidden,
            "Explicitly hidden windows remain classified as hidden for the preview's optional visibility toggle.");
        Check(preview.Windows.Single(w => w.Section == "UnknownWindow").Visibility == EqUiWindowVisibility.Unknown,
            "A missing Show flag remains unknown instead of pretending the window is currently visible.");
        var inventory = preview.Windows.Single(w => w.Section == "InventoryWindow");
        Check(inventory.Bounds is null && inventory.Warnings.Length > 0 && !inventory.HasErrors,
            "Fixed skin windows with missing saved dimensions are reported without invented bounds.");
        var restore = document.Preview("Windowed", 1600, 900, useRestoreBounds: true);
        Check(restore.UseRestoreBounds && restore.Windows.Single(w => w.Section == "PlayerWindow").Bounds == new Rectangle(40, 60, 160, 100),
            "Restore rectangles are an explicit alternative preview and do not change the ordinary preview.");
        Check(restore.Windows.Single(w => w.Section == "HotButtonWnd2").Bounds is null && player.Bounds == new Rectangle(20, 30, 160, 28),
            "Missing Restore rectangles do not silently fall back to current coordinates or mutate an earlier preview.");
        var native = document.Preview("1920x1080", 1920, 1080);
        Check(native.Windows.Single(w => w.Section == "PlayerWindow").Bounds == new Rectangle(1700, 900, 160, 100) &&
            native.Windows.Single(w => w.Section == "PlayerWindow").Minimized is null,
            "Resolution-specific coordinates and minimized state do not inherit the shared windowed values.");
        Check(document.Preview("1920x1080", 1919, 1080).Warnings.Any(w => w.Contains("Positions are shown unchanged")),
            "Even a one-pixel destination difference is disclosed without guessing EQ's translation or scaling.");
        Check(EqUiLayoutParser.TryGetLayoutSize("1920X1080", out var size) && size == new Size(1920, 1080) &&
            !EqUiLayoutParser.TryGetLayoutSize("Windowed", out _) && !EqUiLayoutParser.TryGetLayoutSize("99999x900", out _),
            "Only bounded explicit resolution keys can supply a canvas size; Windowed has no invented resolution.");
        Reject<ArgumentException>(() => document.Preview("1366x768", 1366, 768), "A layout absent from the INI cannot be previewed by borrowing another layout.");
        Reject<ArgumentOutOfRangeException>(() => document.Preview("Windowed", 0, 900), "A windowed preview requires an explicit valid canvas size.");

        static string RectangleIni(string x, string y, string width, string height) =>
            $"[Main]\nUISkin=default\n[TargetWindow]\nShow=1\nXPosWindowed={x}\nYPosWindowed={y}\nWidthWindowed={width}\nHeightWindowed={height}\n";
        static EqUiLayoutWindow Window(string ini) => EqUiLayoutParser.Parse(ini).Preview("Windowed", 1600, 900).Windows.Single();
        var partial = Window(RectangleIni("-1", "800", "200", "200"));
        Check(partial.PartlyOffscreen && !partial.Offscreen && partial.Bounds == new Rectangle(-1, 800, 200, 200),
            "Partly clipped positions retain their actual coordinates so the preview can expose the misplaced edge.");
        var outside = Window(RectangleIni("1600", "0", "200", "100"));
        Check(outside.Offscreen && !outside.PartlyOffscreen && outside.Warnings.Length != 0,
            "A rectangle exactly beyond the right edge is completely offscreen.");
        Check(Window(RectangleIni("-200", "0", "200", "100")).Offscreen &&
            !Window(RectangleIni("1400", "800", "200", "100")).HasIssues,
            "Edge intersection rules distinguish an invisible boundary contact from a rectangle exactly fitting the canvas.");
        foreach (var invalid in new[]
        {
            RectangleIni("2147483648", "0", "100", "100"), RectangleIni("0", "0", "0", "100"),
            RectangleIni("0", "0", "100", "-1"), RectangleIni("0", "0", "99999", "100"),
            RectangleIni("1000001", "0", "100", "100"), RectangleIni("1.5", "0", "100", "100")
        })
        {
            var invalidWindow = Window(invalid);
            Check(invalidWindow.Bounds is null && invalidWindow.HasErrors, "Invalid or overflowing geometry is reported and not drawn: " +
                invalid.Split('\n').First(line => line.StartsWith("XPos", StringComparison.Ordinal)) + "; " +
                invalid.Split('\n').First(line => line.StartsWith("Width", StringComparison.Ordinal)) + "; " +
                invalid.Split('\n').First(line => line.StartsWith("Height", StringComparison.Ordinal)));
        }
        string clean = RectangleIni("10", "20", "100", "80");
        Check(Window(clean + "xposwindowed=40\n").Bounds is null && Window(clean + "xposwindowed=40\n").HasErrors,
            "Conflicting duplicate keys are case-insensitively ambiguous; neither the first nor last rectangle is claimed as correct.");
        var repeated = Window(clean + "xposwindowed=10\n");
        Check(repeated.Bounds == new Rectangle(10, 20, 100, 80) && !repeated.HasErrors && repeated.Warnings.Length > 0,
            "Identical duplicate geometry values are drawn once with a warning.");
        var repeatedSection = Window(clean + "[targetwindow]\nYPosWindowed=20\n");
        Check(repeatedSection.Bounds is null && repeatedSection.HasErrors,
            "Repeated sections never merge into a seemingly authoritative preview rectangle.");
        var conflictingShow = Window(clean + "Show=0\n");
        Check(conflictingShow.Visibility == EqUiWindowVisibility.Unknown && conflictingShow.HasErrors,
            "Conflicting saved visibility remains unknown and is reported independently of usable geometry.");
        var invalidShow = Window(clean.Replace("Show=1", "Show=maybe", StringComparison.Ordinal));
        Check(invalidShow.Visibility == EqUiWindowVisibility.Unknown && invalidShow.Warnings.Length > 0,
            "Malformed visibility is not treated as a false or true value.");
        var aliased = EqUiLayoutParser.Parse("\uFEFF[main] ; comment\r\n uIsKiN = dark_example\r\n[PlayerWindow]\r\nshow=true\r\nxpos01920X01080=5\r\nYPos1920x1080=6\r\nWidth1920x1080=7\r\nHeight1920x1080=8\r\n");
        Check(aliased.LayoutKeys.SequenceEqual(["1920x1080"]) && aliased.Preview("1920x1080", 1920, 1080).Windows[0].Bounds == new Rectangle(5, 6, 7, 8),
            "BOM, CRLF, whitespace, case and numeric resolution spelling normalize to one exact layout key.");
        var skinConflict = EqUiLayoutParser.Parse(clean + "[Main]\nUISkin=another\n");
        Check(skinConflict.Skin is null && skinConflict.HasErrors, "A repeated Main section cannot silently select a different UI skin.");
        Check(EqUiLayoutParser.Parse("[Window]\nWidthFilter=1\nHeightHigh=2\n").HasErrors,
            "A preferences-only INI is not represented as a usable layout.");
        var sparse = EqUiLayoutParser.Parse("[Main]\nUISkin=default\n[InventoryWindow]\nXPosWindowed=1\nYPosWindowed=2\n").Preview("Windowed", 800, 600);
        Check(!sparse.HasUsableWindows && sparse.Warnings.Length > 0, "A preview with no complete rectangles explicitly reports that limitation.");
        Reject<InvalidDataException>(() => EqUiLayoutParser.Parse("[Main]\nUISkin=default\0"), "Decoded NUL input is rejected before geometry parsing.");
        Reject<InvalidDataException>(() => EqUiLayoutParser.Parse(new string('x', EqUiLayoutParser.MaximumTextLength + 1)), "Oversized INI text is rejected before allocation-heavy parsing.");
        Reject<InvalidDataException>(() => EqUiLayoutParser.Parse("[Main]\nUISkin=" + new string('a', 16384)), "A pathological single line is bounded.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, gameInputSent = false, gameFilesRead = false,
            scope = "Synthetic INI geometry only; no EQ files or live windows changed." });
    }
}
