using System.Buffers.Text;

namespace Happy.Desktop;

// Git smart HTTP v0 advertises current refs in one response. This checks that a
// previously verified publication is still anchored to the same main and tag.
internal static class ReleaseRefs
{
    internal static bool Matches(byte[] advertisement, AppRelease release, string main)
    {
        int offset = 0;
        string? Packet()
        {
            // Lengths count bytes including the four hex digits. Only 0000 is a flush.
            var bytes = advertisement.AsSpan(offset);
            if (
                bytes.Length < 4
                || !Utf8Parser.TryParse(bytes[..4], out int size, out int used, 'x')
                || used != 4
            )
                return null;
            if (size == 0)
            {
                offset += 4;
                return "";
            }
            if (size is < 5 or > 65520 || size > bytes.Length)
                return null;
            offset += size;
            // Preserve byte order for ref names. The protocol fields we match are ASCII.
            var line = bytes[4..size];
            if (line[^1] == '\n')
                line = line[..^1];
            return line.IsEmpty || line.ContainsAny((byte)'\r', (byte)'\n')
                ? null
                : Encoding.Latin1.GetString(line);
        }

        if (
            Packet() != "# service=git-upload-pack"
            || Packet() != ""
            || Packet() is not { } head
            || !ValidId(head)
            || head[..40] != main
            || !head.AsSpan(40).StartsWith(" HEAD\0", StringComparison.Ordinal)
            || head.Length <= 46
            || head[46..].Any(c => c is < ' ' or > '~')
        )
            return false;

        foreach (string capability in head[46..].Split(' '))
            if (
                capability == ""
                || capability.StartsWith("symref=HEAD:", StringComparison.Ordinal)
                    && capability != "symref=HEAD:refs/heads/main"
                || capability.StartsWith("object-format=", StringComparison.Ordinal)
                    && capability != "object-format=sha1"
            )
                return false;

        string tag = "refs/tags/v" + release.Version;
        bool annotated = release.TagObject != release.Commit;
        bool branch = false,
            found = false,
            peeled = false;
        string previous = "";
        bool canPeel = false;
        while (Packet() is { } line)
        {
            if (line == "")
                return offset == advertisement.Length && branch && found && peeled == annotated;
            if (!ValidId(line) || line.Length <= 41 || line[40] != ' ')
                return false;
            string id = line[..40];
            string name = line[41..];
            if (name.EndsWith("^{}", StringComparison.Ordinal))
            {
                if (!canPeel || name[..^3] != previous)
                    return false;
                if (previous == tag)
                {
                    if (!annotated || id != release.Commit)
                        return false;
                    peeled = true;
                }
                canPeel = false;
                continue;
            }
            if (!ValidName(name) || string.CompareOrdinal(previous, name) >= 0)
                return false;
            previous = name;
            canPeel = name.StartsWith("refs/tags/", StringComparison.Ordinal);
            if (name == "refs/heads/main")
                branch = id == main;
            if (name == tag)
                found = id == release.TagObject;
        }
        return false;
    }

    static bool ValidId(string line) =>
        line.Length >= 40
        && line[..40].All(char.IsAsciiHexDigitLower)
        && line.AsSpan(0, 40).ContainsAnyExcept('0');

    static bool ValidName(string name) =>
        name.StartsWith("refs/", StringComparison.Ordinal)
        && !name.Any(c => c <= ' ' || c == '\x7f' || "~^:?*[\\".Contains(c))
        && !name.EndsWith('.')
        && !name.Contains("..")
        && !name.Contains("@{")
        && name.Split('/')
            .All(part =>
                part != ""
                && !part.StartsWith('.')
                && !part.EndsWith(".lock", StringComparison.Ordinal)
            );
}
