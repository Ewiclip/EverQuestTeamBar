internal static class CharacterResourceReaderTests
{
    internal static void Run(string? executable, string output)
    {
        var checks = new List<string>();
        void Check(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); checks.Add(reason); }
        void Reject(Action action, string reason)
        {
            try { action(); } catch (InvalidDataException) { checks.Add(reason); return; }
            throw new InvalidOperationException(reason);
        }
        if (executable is not null)
        {
            var target = TargetLayoutResolver.FileLayout(executable);
            var mana = CharacterResourceReader.Resolve(target, "Mana");
            var endurance = CharacterResourceReader.Resolve(target, "Endurance");
            var health = CharacterResourceReader.Resolve(target, "Health");
            Check(mana.Current != endurance.Current && mana.Maximum != endurance.Maximum && mana.ProfileCurrent != endurance.ProfileCurrent
                && health.Size == 8 && mana.Size == 4 && endurance.Size == 4,
                "The installed executable independently identifies HP, mana and endurance fields with their correct widths.");
            int Raw(uint rva) { var s = target.Image.Sections.Single(s => rva >= s.Rva && rva - s.Rva < s.RawSize); return s.Raw + (int)(rva - s.Rva); }
            var changed = (byte[])target.Image.Image.Clone();
            changed[Raw(mana.Evidence[0].Rva)] ^= 1;
            var missing = target with { Image = target.Image with { Image = changed } };
            Reject(() => CharacterResourceReader.Resolve(missing, "Mana"), "Missing named mana evidence fails closed.");
            Check(CharacterResourceReader.Resolve(missing, "Endurance").Current == endurance.Current,
                "Missing mana evidence does not disable endurance resolution.");
            changed = (byte[])target.Image.Image.Clone();
            BitConverter.GetBytes(mana.Maximum + 4).CopyTo(changed, Raw(mana.Evidence[1].Rva) + 17);
            Reject(() => CharacterResourceReader.Resolve(target with { Image = target.Image with { Image = changed } }, "Mana"),
                "Disagreement between local maximum and the remote normalization path is rejected.");
            BitConverter.GetBytes(mana.Maximum + 4).CopyTo(changed, Raw(mana.Evidence[1].Rva) + 179);
            var relocated = CharacterResourceReader.Resolve(target with { Image = target.Image with { Image = changed, Hash = "unknown-build-fixture" } }, "Mana");
            Check(relocated.Maximum == mana.Maximum + 4, "Consistently relocated resource fields resolve from code rather than a fixed build hash.");
            changed = (byte[])target.Image.Image.Clone();
            changed[Raw(mana.Evidence.Single(e => e.Id.EndsWith("-profile-label", StringComparison.Ordinal)).Rva)] ^= 1;
            Reject(() => CharacterResourceReader.Resolve(target with { Image = target.Image with { Image = changed } }, "Mana"),
                "Changed diagnostic labels cannot silently swap resource meanings.");
            changed = (byte[])target.Image.Image.Clone();
            int helperCall = Raw(mana.Evidence[1].Rva) + 53;
            BitConverter.GetBytes(BitConverter.ToInt32(changed, helperCall) + 16).CopyTo(changed, helperCall);
            Reject(() => CharacterResourceReader.Resolve(target with { Image = target.Image with { Image = changed } }, "Mana"),
                "Resource updates must use the same verified active-profile helper as character identity.");
            changed = (byte[])target.Image.Image.Clone();
            changed[Raw(mana.Evidence.Single(e => e.Id.EndsWith("-current-getter", StringComparison.Ordinal)).Rva)] ^= 1;
            Reject(() => CharacterResourceReader.Resolve(target with { Image = target.Image with { Image = changed } }, "Mana"),
                "The independently verified active-profile current getter is required.");
        }
        var fixture = new SurfaceDecoderTests.Fixture();
        const ulong image = SurfaceDecoderTests.Fixture.Image, player = SurfaceDecoderTests.Fixture.Player, profile = SurfaceDecoderTests.Fixture.Profile;
        fixture.U64(image + TargetDecoder.TargetRoot, 0);
        var expected = Identity.Decode(fixture.Read, image).Character;
        var layout = new CharacterResourceReader.Layout(0x600, 0x604, 0x1820, 4, [new("fixture-code", 0x100, [0x90])]);
        int current = 93, maximum = 100, profileCurrent = 93;
        bool tornCurrent = false, tornMaximum = false, tornProfile = false, changedCode = false, changedIdentity = false;
        int currentReads = 0, maxReads = 0, profileReads = 0;
        byte[] Read(ulong address, int count)
        {
            if (address == image + 0x100) return [changedCode ? (byte)0xcc : (byte)0x90];
            if (address == player + layout.Current)
            {
                return BitConverter.GetBytes(current + (tornCurrent ? currentReads++ : 0));
            }
            if (address == player + layout.Maximum) return BitConverter.GetBytes(maximum + (tornMaximum ? maxReads++ : 0));
            if (address == profile + layout.ProfileCurrent)
            {
                if (changedIdentity) fixture.U64(image + Identity.LiveLayout.PlayerRoot, player + 8);
                return BitConverter.GetBytes(profileCurrent + (tornProfile ? profileReads++ : 0));
            }
            return fixture.Read(address, count);
        }
        double? Capture(bool allowAbsent = false) => CharacterResourceReader.Read(Read, image, TargetMemoryLayout.Legacy, expected, layout, allowAbsent);
        Check(Capture() == 93 && TargetDecoder.Decode(fixture.Read, image).Target is null,
            "Local resources are read with no selected target and retain their actual percentage.");
        current = profileCurrent = 0; Check(Capture() == 0, "An empty resource is zero, not unavailable.");
        current = profileCurrent = 100; Check(Capture() == 100, "A full resource is 100 percent.");
        current = profileCurrent = -1; Reject(() => Capture(), "Negative resource values fail closed.");
        current = profileCurrent = 101; Reject(() => Capture(), "Current above maximum is rejected.");
        current = profileCurrent = maximum = 0;
        Check(Capture(true) is null, "Zero current and maximum mana mean no mana pool, without a fabricated percentage.");
        Reject(() => Capture(), "A missing HP/endurance maximum is unavailable.");
        current = profileCurrent = 93; maximum = 100;
        tornCurrent = true; Check(Capture() == 93, "An updating spawn cache cannot blank a stable local profile resource."); tornCurrent = false;
        tornMaximum = true; Reject(() => Capture(), "Maximum changing during the read rejects the sample."); tornMaximum = false;
        tornProfile = true; Reject(() => Capture(), "Profile changing during the read rejects the sample."); tornProfile = false;
        profileCurrent = 92; Check(Capture() == 92, "A stable local resource cost is displayed immediately while the spawn cache still has its older value."); profileCurrent = 93;
        changedCode = true; Reject(() => Capture(), "Changed loaded resource instructions are rejected."); changedCode = false;
        Reject(() => CharacterResourceReader.Read(Read, image, TargetMemoryLayout.Legacy, expected with { Name = "Different" }, layout),
            "Resources cannot be assigned to a stale character identity.");
        changedIdentity = true; Reject(() => Capture(), "A replaced local player pointer during reading invalidates the sample."); changedIdentity = false;
        fixture.U64(image + Identity.LiveLayout.PlayerRoot, player);
        var partial = CharacterResourceReader.CaptureIndependent(() => 100, () => throw new InvalidDataException("unavailable"), () => 44);
        Check(partial.Resources == new CharacterResources(100, null, 44) && partial.Error!.Contains("Mana"),
            "One unavailable resource preserves other resources and reports a separate diagnostic.");
        var allMissing = CharacterResourceReader.CaptureIndependent(() => throw new IOException(), () => throw new InvalidDataException(), () => throw new System.ComponentModel.Win32Exception());
        Check(allMissing.Resources is null && allMissing.Error is not null, "All optional resource failures are contained without throwing into target/buff capture.");
        Check(TargetDecoder.Decode(fixture.Read, image).Character == expected, "Resource failures leave the original target decoder functional.");
        var hp = new CharacterResourceReader.Layout(0x620, 0x628, null, 8, []);
        fixture.U64(player + hp.Current, 3_000_000_000); fixture.U64(player + hp.Maximum, 6_000_000_000);
        Check(CharacterResourceReader.Read(fixture.Read, image, TargetMemoryLayout.Legacy, expected, hp) == 50,
            "HP uses 64-bit current and maximum without truncation.");
        int healthReads = 0;
        byte[] TornHealth(ulong address, int count) => address == player + hp.Current
            ? BitConverter.GetBytes(3_000_000_000L + healthReads++) : fixture.Read(address, count);
        Reject(() => CharacterResourceReader.Read(TornHealth, image, TargetMemoryLayout.Legacy, expected, hp),
            "Changing HP is rejected just like a changing active-profile resource.");
        CollectorFormat.WriteNew(output, new { passed = true, checks, executableEvidenceChecked = executable is not null,
            gameInputSent = false, processMemoryRead = false, processMemoryWritten = false });
    }
}
