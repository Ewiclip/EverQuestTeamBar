namespace TeamBar;

internal sealed record GroupInvitation(string? Inviter)
{
    internal static readonly GroupInvitation None = new(Inviter: null);
    internal bool From(string leader) => string.Equals(Inviter, leader, StringComparison.OrdinalIgnoreCase);

    // Only used under GroupTargetReader's supported Live hash and identity checks.
    // The receive path (string 12280) sets both flags before copying the name.
    // Accept (12283) and decline (12289) use that same buffer and clear the flags.
    internal const ulong PlayerRoot = 0xecc0c8, PlayerPending = 0x13d1, Pending = 0xf48db2, Name = 0xf48dec;
    internal static GroupInvitation? Read(ObservedSurfaceReader reader, ulong player)
    {
        try
        {
            bool Matches(byte state) => reader.U64(reader.Image + PlayerRoot) == player &&
                reader.Read(player + PlayerPending, 1)[0] == state && reader.Read(reader.Image + Pending, 1)[0] == state;
            byte flag = reader.Read(reader.Image + Pending, 1)[0];
            if (flag > 1 || !Matches(flag)) return null;
            // Never treat an old name in the buffer as a pending invitation.
            if (flag == 0) return Matches(0) ? None : null;
            ulong address = reader.Image + Name;
            byte[] bytes = reader.Read(address, 64);
            string name = ObservedSurfaceReader.Text(bytes, 0, bytes.Length);
            if (!name.All(char.IsAsciiLetter)) return null;
            reader.Unchanged(address, bytes);
            return Matches(1) ? new(name) : null;
        }
        catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return null; }
    }

    // The name in EQ is local to the server. Keep the saved persona check even
    // though eligibility to accept now comes exclusively from the recipient.
    internal static string? ServerProblem(DetectedClient sender, DetectedClient recipient)
    {
        static string? Server(DetectedClient client)
        {
            if (client.Character.ClassId is < 1 or > 16 ||
                Path.GetDirectoryName(client.ExecutablePath) is not { Length: > 0 } folder)
                throw new InvalidDataException();
            var files = EqKeyMap.PersonaFiles(folder, client.Character).Take(2).ToArray();
            if (files.Length > 1) throw new InvalidDataException();
            return files.Length == 1 ? Path.GetFileName(files[0]).Split('_')[1] : null;
        }
        try
        {
            string? from = Server(sender), to = Server(recipient);
            return from != null && to != null && !from.Equals(to, StringComparison.OrdinalIgnoreCase)
                ? "Saved EQ servers don’t match." : null;
        }
        catch (InvalidDataException) { return "Could not identify one EQ server for this character or the sender."; }
        catch (Exception error) when (GroupCommandRunner.ReadFailure(error)) { return "Couldn’t check EQ’s saved server names."; }
    }
}
