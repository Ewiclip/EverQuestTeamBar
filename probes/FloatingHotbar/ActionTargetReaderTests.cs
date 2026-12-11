// Synthetic memory and PE mutation checks. No process is opened or game input sent.
internal static class ActionTargetReaderTests
{
    internal static void Run(Action<bool, string> check)
    {
        void Reject(Action action, string name)
        {
            bool rejected = false; try { action(); } catch (InvalidDataException) { rejected = true; }
            check(rejected, name);
        }
        var f = new Fixture();
        check(f.Classify() == false, "An ordinary NPC is not treated as a player pet");
        f = new(); f.Bytes(Fixture.Target + 0x135, [0]);
        check(f.Classify() == false, "A player remains a player rather than a player pet");
        f = new(); f.Bytes(Fixture.Target + 0x135, [2]);
        Reject(() => f.Classify(), "A dead selected target is rejected by ownership observation");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0);
        check(f.Classify() == true, "An NPC owned by a live player counts as a player pet");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 1, 0);
        check(f.Classify() == false, "An NPC-owned pet remains an NPC target");
        f.SetMaster(Fixture.Owner, 11);
        check(f.Classify() == true, "A bounded pet ownership chain can resolve to a player");
        f = new(); f.SetMaster(Fixture.Target, 999);
        check(f.Classify() is null, "An absent owner never authorizes either target category");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 1, 12);
        check(f.Classify() is null, "Cyclic ownership never authorizes a target");
        f = new(); f.SetMaster(Fixture.Target, 13);
        for (int i = 0; i < 7; i++) f.Add(Fixture.Owner + (ulong)i * 0x1000, (uint)(13 + i), 1, (uint)(14 + i));
        check(f.Classify() is null, "Ownership traversal is bounded even for a well-formed long chain");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 2, 0);
        Reject(() => f.Classify(), "A corpse cannot authorize player-pet actions");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0); f.U64(Fixture.Owner, Fixture.Image + 0x8760);
        Reject(() => f.Classify(), "An unrecognized owner object is rejected");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0); f.Bytes(Fixture.Local + 0x135, [1]);
        Reject(() => f.Classify(), "Owner lookup must be tied to a live local player");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0); f.U32(Fixture.Owner + 0x168, 999);
        Reject(() => f.Classify(), "A recycled owner table entry with the wrong spawn ID is rejected");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0); f.U64(Fixture.Buckets + 12 * 8, 0);
        Reject(() => f.Classify(), "Selected target membership must agree with the owner lookup table");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0); f.Add(Fixture.Owner + 0x1000, 13, 0, 0);
        Reject(() => f.Classify(), "Duplicate owner identities fail closed");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0);
        int reads = 0;
        f.AfterRead = (address, _) => { if (address == Fixture.Target + 0x298 && ++reads == 1) f.SetMaster(Fixture.Target, 0); };
        Reject(() => f.Classify(), "An owner change during the observation cancels classification");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0);
        f.AfterRead = (address, _) => { if (address == Fixture.Owner + 0x298) f.U64(Fixture.Buckets + 13 * 8, 0); };
        Reject(() => f.Classify(), "An owner removed from the table during observation is rejected");
        f = new(); f.SetMaster(Fixture.Target, 13); f.U32(Fixture.Table + 8, 0);
        Reject(() => f.Classify(), "A zero-bucket owner lookup is rejected before division");
        f = new(); f.SetMaster(Fixture.Target, 13); f.U32(Fixture.Table + 8, 65537);
        Reject(() => f.Classify(), "An oversized owner table is rejected");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0);
        ulong node = BitConverter.ToUInt64(f.Read(Fixture.Buckets + 13 * 8, 8)); f.U64(node + 0x10, node);
        Reject(() => f.Classify(), "A cyclic owner hash bucket is rejected");
        f = new(); f.SetMaster(Fixture.Target, 13); f.Add(Fixture.Owner, 13, 0, 0);
        Reject(() => ActionTargetReader.IsPlayerPet((address, length) => f.Read(address, length)[..^1], Fixture.Image,
            TargetMemoryLayout.Legacy, f.Layout, Fixture.Local, Fixture.Target), "Partial ownership memory reads fail closed");

        var (image, positions) = ResolverFixture();
        var resolved = ActionTargetReader.Resolve(image, 0x168);
        check(resolved.Layout == new ActionTargetMemoryLayout(0x5000, 0x298), "Owner fields are derived from coherent instructions");
        IdentityResolver.Resolved Copy() => image with { Image = (byte[])image.Image.Clone() };
        void U32(byte[] bytes, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(bytes, offset);
        var changed = Copy(); U32(changed.Image, positions[1] + 9, 0x29c);
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "Disagreeing owner members are rejected");
        changed = Copy(); U32(changed.Image, positions[1] + 3, 0x5008u - (uint)positions[1] - 7);
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "Disagreeing spawn manager roots are rejected");
        changed = Copy(); changed.Image[positions[2] + 21] = 0x30;
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "A changed owner hash-table schema is rejected");
        changed = Copy(); changed.Image[positions[0]] = 0;
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "Missing owner instructions fail closed");
        changed = Copy(); image.Image.AsSpan(positions[0], resolved.Evidence[0].Bytes.Length).CopyTo(changed.Image.AsSpan(0x1c00));
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "Ambiguous owner instructions fail closed");
        Reject(() => ActionTargetReader.Resolve(image, 0x170), "Ownership and target readers must agree on spawn IDs");
        changed = Copy(); U32(changed.Image, positions[0] + 9, 0x10004); U32(changed.Image, positions[1] + 9, 0x10004);
        Reject(() => ActionTargetReader.Resolve(changed, 0x168), "Even coherently moved ownership members must stay bounded");
        changed = Copy(); U32(changed.Image, positions[0] + 9, 0x350); U32(changed.Image, positions[1] + 9, 0x350);
        check(ActionTargetReader.Resolve(changed, 0x168).Layout.MasterId == 0x350,
            "A coherently moved owner member resolves without a fixed build hash");
        resolved.VerifyLoaded((address, count) => image.Image.AsSpan((int)(address - Fixture.Image), count).ToArray(), Fixture.Image);
        check(true, "Loaded ownership instructions must match the inspected executable");
        Reject(() => resolved.VerifyLoaded((address, count) => new byte[count], Fixture.Image), "Stale loaded ownership instructions are rejected");

        TargetLayoutResolver.Resolved TargetLayout(IdentityResolver.Resolved value) => new(value,
            new Dictionary<string, uint> { ["SpawnId"] = 0x168 }, []);
        var cached = ActionTargetReader.For(TargetLayout(image));
        check(ReferenceEquals(cached, ActionTargetReader.For(TargetLayout(image))),
            "Target layouts sharing one immutable image reuse the ownership resolution");
        int signatureReads = 0;
        byte[] Loaded(ulong address, int count)
        { signatureReads++; return image.Image.AsSpan((int)(address - Fixture.Image), count).ToArray(); }
        cached.VerifyLoaded(Loaded, Fixture.Image);
        cached.VerifyLoaded(Loaded, Fixture.Image);
        check(signatureReads == cached.Evidence.Length * 2, "Cached file resolution does not cache live signature verification");
        Reject(() => cached.VerifyLoaded((address, count) => new byte[count], Fixture.Image),
            "A cached ownership layout still rejects changed loaded instructions");
        var live = new Fixture();
        bool? ReadLiveOwner() => ActionTargetReader.IsPlayerPet(live.Read, Fixture.Image, TargetMemoryLayout.Legacy,
            cached.Layout, Fixture.Local, Fixture.Target);
        check(ReadLiveOwner() == false, "A cached layout can classify a currently unowned NPC");
        live.SetMaster(Fixture.Target, 13); live.Add(Fixture.Owner, 13, 0, 0);
        check(ReadLiveOwner() == true, "A cached layout rechecks changing live owner data on the next capture");

        var unsupported = Copy(); unsupported.Image[positions[0]] = 0;
        var unsupportedTarget = TargetLayout(unsupported);
        InvalidDataException CachedFailure()
        {
            try { ActionTargetReader.For(unsupportedTarget); }
            catch (InvalidDataException failure) { return failure; }
            throw new InvalidOperationException("Unsupported ownership layout unexpectedly resolved.");
        }
        var firstFailure = CachedFailure();
        var secondFailure = CachedFailure();
        check(ReferenceEquals(firstFailure, secondFailure),
            "Repeated polls of an unsupported immutable image reuse the cached resolution failure");
        var replacement = Copy();
        var replaced = ActionTargetReader.For(TargetLayout(replacement));
        check(replaced.Layout == resolved.Layout && !ReferenceEquals(replaced, cached),
            "A replacement image resolves independently after a previous image failed");
    }
    internal static void CheckInstalled(string executable, Action<bool, string> check)
    {
        var target = TargetLayoutResolver.FileLayout(executable);
        var ownership = ActionTargetReader.For(target);
        check(ownership.Layout.MasterId > 0 && ownership.Evidence.Length == 3,
            "All ownership instruction patterns resolve uniquely in the installed executable");
        check(ReferenceEquals(ownership, ActionTargetReader.For(target)), "Repeated action captures reuse the resolved ownership reader");
    }
    private static (IdentityResolver.Resolved Image, int[] Positions) ResolverFixture()
    {
        byte[] bytes = new byte[0x6000]; Array.Fill(bytes, (byte)0x90, 0x1000, 0x1000);
        int[] positions = [0x1100, 0x1300, 0x1500];
        for (int i = 0; i < positions.Length; i++)
        {
            byte[] pattern = ActionTargetReader.Definitions[i].Pattern.Split(' ').Select(s => s == "??" ? (byte)0 : Convert.ToByte(s, 16)).ToArray();
            pattern.CopyTo(bytes, positions[i]);
        }
        void Put(int position, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(bytes, position + offset);
        foreach (int position in positions.Take(2))
        { Put(position, 3, 0x5000u - (uint)position - 7); Put(position, 9, 0x298); Put(position, 26, 0x168); }
        Put(positions[0], 32, 0x168); Put(positions[1], 32, 0x400);
        return (new("synthetic-owner-layout", bytes, 0x6000,
            [new(0x1000, 0x1000, 0x1000, 0x1000, true, false, true), new(0x5000, 0x1000, 0x5000, 0x1000, false, true, true)], [], []), positions);
    }
    private sealed class Fixture
    {
        internal const ulong Image = 0x140000000, Local = 0x20000000, Target = 0x20001000, Owner = 0x20002000;
        internal const ulong Table = 0x30001000, Buckets = 0x30002000, Manager = 0x30000000;
        internal readonly ActionTargetMemoryLayout Layout = new(0x5000, 0x298);
        private readonly Dictionary<ulong, byte> memory = [];
        private ulong nextNode = 0x40000000;
        internal Action<ulong, int>? AfterRead;
        internal Fixture()
        {
            Bytes(Manager, new byte[0x40]); Bytes(Table, new byte[0x20]); Bytes(Buckets, new byte[17 * 8]);
            U64(Image + Layout.SpawnManagerRoot, Manager); U64(Manager + 0x28, Table); U64(Table, Buckets); U32(Table + 8, 17);
            Add(Local, 11, 0, 0); Add(Target, 12, 1, 0);
        }
        internal void Add(ulong pointer, uint id, byte type, uint master)
        {
            Bytes(pointer, new byte[0x400]); U64(pointer, Image + TargetMemoryLayout.Legacy.SpawnVtable);
            U32(pointer + 0x168, id); Bytes(pointer + 0x135, [type]); SetMaster(pointer, master);
            ulong bucket = Buckets + id % 17 * 8, previous = BitConverter.ToUInt64(Read(bucket, 8));
            Bytes(nextNode, new byte[0x18]); U32(nextNode, id); U64(nextNode + 8, pointer); U64(nextNode + 0x10, previous);
            U64(bucket, nextNode); nextNode += 0x20;
        }
        internal bool? Classify() => ActionTargetReader.IsPlayerPet(Read, Image, TargetMemoryLayout.Legacy, Layout, Local, Target);
        internal void SetMaster(ulong pointer, uint master) => U32(pointer + Layout.MasterId, master);
        internal void U32(ulong address, uint value) => Bytes(address, BitConverter.GetBytes(value));
        internal void U64(ulong address, ulong value) => Bytes(address, BitConverter.GetBytes(value));
        internal void Bytes(ulong address, byte[] bytes)
        { for (int i = 0; i < bytes.Length; i++) memory[address + (ulong)i] = bytes[i]; }
        internal byte[] Read(ulong address, int count)
        {
            var result = new byte[count];
            for (int i = 0; i < count; i++) if (!memory.TryGetValue(address + (ulong)i, out result[i])) throw new InvalidDataException("Fixture memory unavailable");
            AfterRead?.Invoke(address, count); return result;
        }
    }
}
