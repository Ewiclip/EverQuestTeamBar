namespace TeamBar;

internal static class EqUiGameplayGeometryTests
{
    internal static void Run()
    {
        const string fixture = """
            [Main]
            UISkin=default
            [InventoryWindow]
            XPosWindowed=82
            YPosWindowed=40
            WidthWindowed=500
            HeightWindowed=750
            Show=1
            [HotButtonWnd6]
            Show=1
            XPosWindowed=3432
            YPosWindowed=3970
            WidthWindowed=661
            HeightWindowed=63
            XPos3440x1369=1045
            YPos3440x1369=827
            Width3440x1369=661
            Height3440x1369=63
            RestoreXPosWindowed=2054
            RestoreYPosWindowed=1910
            RestoreWidthWindowed=200
            RestoreHeightWindowed=32
            [HotButtonWnd7]
            XPosWindowed=926
            YPosWindowed=3781
            WidthWindowed=517
            HeightWindowed=52
            [PlayerWindow]
            XPosWindowed=4
            YPosWindowed=2043
            WidthWindowed=174
            HeightWindowed=100
            [ShortDurationBuffWindow]
            XPosWindowed=2617
            YPosWindowed=0
            WidthWindowed=1122
            HeightWindowed=57
            [TargetWindow]
            Show=0
            XPosWindowed=4
            YPosWindowed=336
            WidthWindowed=174
            HeightWindowed=336
            [CombatAbilityWnd]
            XPosWindowed=198
            YPosWindowed=3485
            [EQMainWnd]
            XPosWindowed=182
            YPosWindowed=63
            [GroupWindow]
            XPosWindowed=5
            YPosWindowed=1915
            WidthWindowed=144
            HeightWindowed=353
            JS.RestoredIniState=0.027106014017008784|0.7119707294538907|172.3809523809524|248.56038411458337
            JS.Maximized3440x1369IniState=0.022819767441860463|0.6544923301680047|157|260
            [TargetOfTargetWindow]
            JS.RestoredIniState=0.026039502479293056|0.5975367647058822|179.04761904761907|57
            [ChatManager]
            NumWindows=2
            NumContainers=5
            ChatWindow0_ContainerIndex=3
            ChatWindow0_ContainerTabIndex=1
            ChatWindow0_ContainerName=Other tab
            ChatWindow1_ContainerIndex=3
            ChatWindow1_ContainerTabIndex=0
            ChatWindow1_ContainerName=Combat
            [Chat 5]
            XPosWindowed=42
            [Chat 3]
            XPosWindowed=2610
            YPosWindowed=3834
            WidthWindowed=458
            HeightWindowed=294
            """;

        static EqUiLayoutPreview Read(string text, bool windowed = true) => windowed
            ? EqUiGameplayGeometry.Preview(text, "Windowed", 3438, 1360)
            : EqUiGameplayGeometry.Preview(text, "3440x1369", 3440, 1369);
        static string Sync(string text, bool toMax = true) => EqUiGameplayGeometry.Synchronize(text,
            toMax ? "Windowed" : "3440x1369", toMax ? 3438 : 3440, toMax ? 1360 : 1369, 3440, 1369, 3438, 1360);
        static void Check(bool ok, string failure)
        { if (!ok) throw new InvalidOperationException(failure); }
        static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("An unsafe UI sync should have been rejected.");
        }
        static EqUiLayoutWindow Panel(EqUiLayoutPreview preview, string section) =>
            preview.Windows.Single(w => w.Section == section);
        static void At(EqUiLayoutPreview preview, string section, int x, int y, int width, int height)
        {
            var panel = Panel(preview, section);
            Check(panel.Bounds == new Rectangle(x, y, width, height), $"Unexpected {section} rectangle in {preview.LayoutKey}: {panel.Bounds}");
        }

        var document = EqUiLayoutParser.Parse(fixture);
        var original = EqUiGameplayGeometry.Preview(document, "windowed", 3438, 1360);
        Check(!original.HasErrors && original.Windows.Length == 10 &&
            !original.Windows.Any(w => w.Section is "InventoryWindow" or "Chat 5"), "Only gameplay sections belong on the HUD.");
        At(original, "HotButtonWnd6", 2774, 1234, 661, 63);
        At(original, "PlayerWindow", 4, 675, 174, 100);
        At(original, "ShortDurationBuffWindow", 1959, 0, 1122, 57);
        At(Read(fixture.Replace("2617", "1642", StringComparison.Ordinal)), "ShortDurationBuffWindow", 1313, 0, 1122, 57);
        At(original, "GroupWindow", 7, 844, 172, 248);
        At(original, "TargetOfTargetWindow", 0, 784, 179, 57);
        At(original, "Chat 3", 1952, 1098, 458, 294);
        At(original, "CombatAbilityWnd", 198, 749, 174, 150);
        At(original, "EQMainWnd", 182, 63, 52, 94);
        Check(Panel(original, "Chat 3") is { Visibility: EqUiWindowVisibility.Unknown, Label: "Combat", PartlyOffscreen: true } &&
            Panel(original, "TargetWindow").Visibility == EqUiWindowVisibility.Hidden, "Unknown chat visibility and hidden flags remain distinct.");
        At(document.Preview("Windowed", 3438, 1360), "HotButtonWnd6", 3432, 3970, 661, 63);
        At(EqUiGameplayGeometry.Preview(document, "Windowed", 3438, 1360, true), "HotButtonWnd6", 1725, 542, 200, 32);
        At(Read(fixture, false), "GroupWindow", 0, 766, 157, 260);

        var synced = Sync(fixture);
        var maximum = Read(synced, false);
        At(maximum, "HotButtonWnd6", 2776, 1243, 661, 63);
        At(maximum, "PlayerWindow", 4, 679, 174, 100);
        At(maximum, "GroupWindow", 7, 853, 172, 248);
        At(maximum, "TargetOfTargetWindow", 0, 788, 179, 57);
        Check(maximum.Windows.Length == 9 && !maximum.Windows.Any(w => w.Section == "TargetWindow"),
            "Hidden windows and unrelated panels are not rewritten.");
        Check(Sync(synced) == synced, "Saving the same arrangement twice must not drift or add duplicate keys.");
        var reverse = Read(Sync(synced, false));
        foreach (var panel in original.Windows)
            Check(Panel(reverse, panel.Section).Bounds == panel.Bounds, $"Round trip moved {panel.Section}.");
        var fromMax = Sync(fixture, false);
        At(Read(Sync(fromMax), false), "HotButtonWnd6", 1045, 827, 661, 63);
        Check(Sync(fromMax, false) == fromMax, "The opposite sync direction must be stable as well.");

        const string untouched = "\uFEFF[Main]\r\nUISkin=custom\r\n; Comments survive exactly\n[BagInv1]\r\nXPosWindowed=3000\r\n";
        const string mixed = untouched + "[PlayerWindow]\r\n XPosWindowed=42\r\nYPosWindowed=2\nWidthWindowed=100\nHeightWindowed=44\r\n" +
            " xPos03440X01369 =  90 \r\nUnrelated=Café\nRestoreXPos3440x1369=450";
        string copy = Sync(mixed);
        Check(copy.StartsWith(untouched, StringComparison.Ordinal) &&
            copy.Contains(" xPos03440X01369 =  42 \r\nUnrelated=Café\nRestoreXPos3440x1369=450", StringComparison.Ordinal) &&
            !copy.EndsWith('\n'), "Patching a copy must preserve unrelated text, BOM, formatting, restore fields and final line termination.");
        Reject(() => Sync(fixture.Replace("0.027106014017008784", "NaN", StringComparison.Ordinal)));
        Reject(() => Sync(fixture.Replace("YPosWindowed=3970", "YPosWindowed=8000", StringComparison.Ordinal)));
        Reject(() => Sync(fixture + "\n[Chat 3]\nXPosWindowed=3"));
        Reject(() => Sync(fixture.Replace("XPos3440x1369=1045", "XPos3440x1369=3\nXPos3440x1369=2", StringComparison.Ordinal)));
        Reject(() => Sync("[InventoryWindow]\nXPosWindowed=32"));
        Reject(() => EqUiGameplayGeometry.Synchronize(fixture, "Windowed", 3440, 1360, 3440, 1369, 3438, 1360));
    }
}
