using System.IO.Compression;
using static Happy.Tests.Tests;

namespace Happy.Tests;

internal static class ZapretPackageTests
{
    internal static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("Happy package ");
        try
        {
            Check(folder.FullName);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static void Check(string root)
    {
        static void Reject(Action action, string reason)
        {
            try
            {
                action();
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new InvalidOperationException("Accepted " + reason);
        }

        var cancelled = ZapretPackage.Download(new CancellationToken(canceled: true));
        Expect(cancelled.IsCanceled, "a cancelled Zapret download sends no requests");
        var bad = new ZapretPackage.Payload(
            new byte[ZapretPackage.ArchiveSize],
            new byte[ZapretPackage.AutoSize]
        );
        Reject(() => ZapretPackage.Extract(bad, root), "an unverified ZIP with the expected size");
        Expect(
            !Directory.EnumerateFileSystemEntries(root).Any(),
            "untrusted payload writes no files"
        );
        Expect(!ZapretPackage.Verify(root), "an empty folder is not an installed package");

        // Test selection and integrity without downloading or running a helper.
        static byte[] Archive(params string[] names)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var name in names)
                {
                    var entry = zip.CreateEntry(
                        $"zapret-discord-youtube-{ZapretPackage.Version}/{name}"
                    );
                    using var stream = entry.Open();
                    stream.Write("example"u8);
                }
            }
            return buffer.ToArray();
        }
        const string file = "bin/sample.bin";
        var payload = new ZapretPackage.Payload(
            Archive(
                file,
                "lists/domains.txt",
                "lua/test.lua",
                "service.bat",
                "bin/untrusted.dll",
                "bin/../escape.bin"
            ),
            "auto"u8.ToArray()
        );
        var hash = Convert.ToHexString(SHA256.HashData("example"u8));
        var pins = new Dictionary<string, string>
        {
            ["sample.bin"] = hash,
            ["domains.txt"] = hash,
            ["test.lua"] = hash,
            ["zapret-auto.lua"] = Convert.ToHexString(SHA256.HashData(payload.Auto)),
        };
        var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        void Stage(ZapretPackage.Payload input) => ZapretPackage.ExtractFiles(input, stage, pins);
        bool Verified() => ZapretPackage.VerifyFiles(stage, pins);
        Reject(
            () => Stage(payload with { Archive = Archive(file, file) }),
            "duplicate selected archive member"
        );
        Reject(
            () => Stage(payload with { Archive = Archive("other/sample.bin") }),
            "an unexpected archive path"
        );
        Reject(() => Stage(payload with { Archive = Archive("bin/../sample.bin") }), "traversal");
        Expect(
            !Directory.EnumerateFileSystemEntries(stage).Any(),
            "invalid first member writes nothing"
        );
        Stage(payload);
        Expect(
            Verified() && Directory.GetFiles(stage).Length == pins.Count,
            "flat verified runtime files only"
        );
        Reject(() => Stage(payload), "overwrite of a nonempty directory");
        var extra = Path.Combine(stage, "extra.dll");
        File.WriteAllText(extra, "extra");
        Expect(!Verified(), "unexpected side-loaded helper library");
        File.Delete(extra);
        var auto = Path.Combine(stage, "zapret-auto.lua");
        File.WriteAllText(auto, "edit");
        Expect(!Verified(), "changed managed script");
        File.Delete(auto);
        Expect(!Verified(), "missing managed script");
        Directory.CreateDirectory(auto);
        Expect(!Verified(), "directory replacing a managed file");

        var invalid = Directory.CreateDirectory(Path.Combine(root, "tampered")).FullName;
        Reject(
            () =>
                ZapretPackage.ExtractFiles(
                    payload with
                    {
                        Auto = "edit"u8.ToArray(),
                    },
                    invalid,
                    pins
                ),
            "a changed automatic selection library"
        );
        Expect(
            !File.Exists(Path.Combine(invalid, "zapret-auto.lua")),
            "unverified script is never written"
        );
    }
}
