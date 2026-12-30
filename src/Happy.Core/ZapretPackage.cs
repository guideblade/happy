using System.IO.Compression;

namespace Happy.Core;

// Only a reviewed Happy update can change the downloader's trust anchors.
// Flowseal's ZIP also contains service installers, batch presets and tools.
// None of them belongs in the protected runtime directory.
internal static class ZapretPackage
{
    internal const string Version = "2.0.0";
    internal const int ArchiveSize = 1_795_254;
    internal const string ArchiveHash =
        "D684DD566FF286A4C4FC5615E06455058859F01E98142E2853468A9509AC3D70";
    internal static readonly Uri Url = new(
        $"https://github.com/Flowseal/zapret-discord-youtube/releases/download/{Version}/zapret-discord-youtube-{Version}.zip"
    );

    // The Flowseal bundle omits automatic selection. Its engine, zapret-lib
    // and zapret-antidpi correspond to upstream zapret2 v1.0.7.
    internal const int AutoSize = 21_123;
    internal static readonly Uri AutoUrl = new(
        "https://raw.githubusercontent.com/bol-van/zapret2/038c97e5819df10f8e8c22a2f1fffe57f2f7379b/lua/zapret-auto.lua"
    );
    const string AutoName = "zapret-auto.lua";

    internal sealed record Payload(byte[] Archive, byte[] Auto);

    // blobs.lua requires the complete set of binary data files.
    static readonly Dictionary<string, string> Pins = new(StringComparer.Ordinal)
    {
        ["ACTIVE_DISCORD_UDP.bin"] =
            "2FE18B3BD20807D36704D0B072092EE49AE84EDCA907A4420AB9A0F0F28FDDCF",
        ["ACTIVE_GAME_UDP.bin"] =
            "E065870CB0D13152E6132807BBF42218A9E7CD8D96F5602B61674CC540F3A56E",
        ["cygwin1.dll"] = "103104A52E5293CE418944725DF19E2BF81AD9269B9A120D71D39028E821499B",
        ["quic_initial_4pda_to.bin"] =
            "E065870CB0D13152E6132807BBF42218A9E7CD8D96F5602B61674CC540F3A56E",
        ["quic_initial_5ka_ru.bin"] =
            "247DCD97F53BFAE5482E4B2B66ACDB01E48EE6C29C5CA526C9B241FA38C233B5",
        ["quic_initial_lemana_pro.bin"] =
            "C2FF932A40D69A61321C1FA091A6182E16A2FB85F36881B6864F864F07508848",
        ["quic_initial_rutube_ru.bin"] =
            "74B1DFBDEC125263C9407436658B0A848B8F0A934B8063D11571A6A2146A4A7B",
        ["quic_initial_steam_chat_com.bin"] =
            "1DA1407166F5D2ADE80F1D3C86D828178E13F08050C40FDA2B0A4D276318642A",
        ["quic_initial_steamcommunity_com.bin"] =
            "2FE18B3BD20807D36704D0B072092EE49AE84EDCA907A4420AB9A0F0F28FDDCF",
        ["quic_initial_steamstatic_com.bin"] =
            "4F1468ADCC30AC7FFD9E04627C7289968F8C4AE476626D05F282DA8064FE64B4",
        ["quic_initial_tencent_com.bin"] =
            "D250051D6200946A7BA0629C59C5641432957FA3513081A6C3C5AAA91A62AC03",
        ["quic_initial_www_google_com_2.bin"] =
            "0A396C1CC4114927E543A708CB674CFFCF8D88147DF5F4871FD7D83D4A3FC1CD",
        ["quic_initial_www_google_com_3.bin"] =
            "790EBC8B60F2CF0C84BA6ED3C8AB2573353E4771FB44CB43185B7EF9BA372CE8",
        ["quic_initial_www_google_com.bin"] =
            "F4589C57749F956BB30538197A521D7005F8B0A8723B4707E72405E51DDAC50A",
        ["stun.bin"] = "9CD5469309780CA56C0BD97266524A48C7EE529D02C3179CFECB20B260A59641",
        ["stun2.bin"] = "B7C2497496039C541F7337AC8536813F0A1CF52363AB2FAA5213B7816D458813",
        ["tls_clienthello_4pda_to.bin"] =
            "EEFEAF09DDE8D69B1F176212541F63C68B314A33A335ECED99A8A29F17254DA8",
        ["tls_clienthello_5ka_ru.bin"] =
            "1E8871E272591C5A277D38A6166AF597C1FECB1CF58E85162E8F1968EC08D018",
        ["tls_clienthello_awswaf_com.bin"] =
            "6405E264EFF9F33632E727F6D696FF39503D3652F0F0BE00921F06F97720A5B0",
        ["tls_clienthello_max_ru.bin"] =
            "4EE0870ABE0A0128600B0095189987BA1D210DAE8BF963BC725AFF49CF922624",
        ["tls_clienthello_sochi_park.bin"] =
            "AD552922ACFE029521DA884EA29F4BB28BB6BDCEE9B1A70B46ADBFD266C11D4D",
        ["tls_clienthello_steam_chat_com.bin"] =
            "388E9A09BB2758EBBCE34A0E27D8EFA41BBD59954C9C32D8FB74B4BCE2D99C67",
        ["tls_clienthello_steamstatic_com.bin"] =
            "3F8BA0B0DE17A3FEDA593EF2CD82A1B44CA566F96ACAA42F6FCCD69F2484ECEA",
        ["tls_clienthello_teamspeak_com.bin"] =
            "1336B7529C050A9C5A4728368430686311C448D4B3BA61BFC8D1E10A15DE438A",
        ["tls_clienthello_www_google_com_2.bin"] =
            "B307219D4729CA5B2A7DE8B905FB896356B29D86163DD6EEF06A4C0EA269CF55",
        ["tls_clienthello_www_google_com_3.bin"] =
            "05E92AA4D8648B0A9ED29CBAB02CB9AC495CB84C07B321715207C13C80489CBC",
        ["tls_clienthello_www_google_com.bin"] =
            "936C2BEE4CFB80AA3C426B2DCBCC834B3FBCD1ADB17172959DC569C73A14275C",
        ["tls_clienthello_www_sferum_ru.bin"] =
            "E6DD8D724EECC6A7340BF64E2EBEC81C60BC4E078C6F702B4B6BA9BF184180AD",
        ["WinDivert.dll"] = "16ABD6A029E65557C6A309BEA7B13BF81FFF4E193567582E1CDDBF6719F323E0",
        ["WinDivert64.sys"] = "8DA085332782708D8767BCACE5327A6EC7283C17CFB85E40B03CD2323A90DDC2",
        ["winws2.exe"] = "9F25492575FF7C3F9E0D6211DAAC85704C309A0CA695423F0276D9EBDE3156AA",
        ["ipset-all.txt"] = "19123A22BF1108815C07BDA3CDA8DF282B30BD63E4939949928969C0FD195873",
        ["ipset-exclude.txt"] = "1D2C30E0C5F6683B050CF3ADA6BAC5E637A20C875081D9EFF718A3C04A570A63",
        ["list-exclude.txt"] = "F08CA11B61E1B2ACB379242AFF955C5EC56DE7BB64940E17DD877253157BCF39",
        ["list-general.txt"] = "1FFE3DA68A9F4269F1201112775A7334DD756EDA9BFBFDDA8BB24DE6B4FFFD4E",
        ["list-google.txt"] = "4104B8F5119F76A3642E3176987BBCF817D98DAA4899A7ECF9EE2C254958E33B",
        ["blobs.lua"] = "7442F8F32D4D72EF6B24B754F02C9DBBA2E40B0C609865350178A21AC984B18E",
        ["zapret-antidpi.lua"] = "E4E07321921E8F28D2E93844D51674EDDFF19901D04F8F659AE06D589EDD7CE7",
        ["zapret-lib.lua"] = "030C92F6B42D98348C4F7D2FFA1A27AF6743BAA0BB38FA45CC0A08D6B02EA150",
        ["zapret-auto.lua"] = "23A9B99A776D868D92F4CC0EE5110F5C1F12FE746620D9C0337022DBC2F52DF0",
    };

    internal static async Task<Payload> Download(CancellationToken token)
    {
        var archive = await GitHubDownload
            .Get(Url, token, limit: ArchiveSize)
            .ConfigureAwait(false);
        var auto = await GitHubDownload
            .Get(AutoUrl, token, redirects: false, limit: AutoSize)
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var package = new Payload(archive, auto);
        Validate(package);
        return package;
    }

    static void Validate(Payload package)
    {
        if (
            package.Archive.Length != ArchiveSize
            || package.Auto.Length != AutoSize
            || Convert.ToHexString(SHA256.HashData(package.Archive)) != ArchiveHash
            || Convert.ToHexString(SHA256.HashData(package.Auto)) != Pins[AutoName]
        )
            throw new InvalidDataException("Unexpected Zapret package.");
    }

    // The elevated caller owns a new empty staging directory under a protected
    // parent. Recheck the exact bytes it received, independent of the download.
    internal static void Extract(Payload package, string folder)
    {
        Validate(package);
        ExtractFiles(package, folder, Pins);
    }

    internal static bool Verify(string folder) => VerifyFiles(folder, Pins);

    static bool RegularFolder(string folder) =>
        (File.GetAttributes(folder) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
        == FileAttributes.Directory;

    const int MaxFileSize = 4 * 1024 * 1024;

    internal static void ExtractFiles(
        Payload package,
        string folder,
        IReadOnlyDictionary<string, string> pins
    )
    {
        if (!RegularFolder(folder) || Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidDataException("Expected an empty staging directory.");

        using var zip = new ZipArchive(new MemoryStream(package.Archive, writable: false));
        // Resolve only the exact paths below. Never use names from the ZIP as
        // destination paths, and never materialize symlinks or file metadata.
        foreach (var (name, hash) in pins)
        {
            if (
                name != Path.GetFileName(name)
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            )
                throw new InvalidDataException("Invalid Zapret filename.");
            byte[] data = name == AutoName ? package.Auto : ReadFile(name);
            if (Convert.ToHexString(SHA256.HashData(data)) != hash)
                throw new InvalidDataException("Unexpected Zapret file.");
            using var output = new FileStream(
                Path.Combine(folder, name),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None
            );
            output.Write(data);
        }
        if (!VerifyFiles(folder, pins))
            throw new InvalidDataException("Incomplete Zapret installation.");

        byte[] ReadFile(string name)
        {
            string section = Path.GetExtension(name) switch
            {
                ".lua" => "lua",
                ".txt" => "lists",
                _ => "bin",
            };
            string path = $"zapret-discord-youtube-{Version}/{section}/{name}";
            var entries = zip.Entries.Where(e => e.FullName == path).ToArray();
            if (entries.Length != 1 || entries[0].Length is <= 0 or > MaxFileSize)
                throw new InvalidDataException("Missing or invalid Zapret file.");
            using var input = entries[0].Open();
            var data = new byte[entries[0].Length];
            input.ReadExactly(data);
            if (input.ReadByte() != -1)
                throw new InvalidDataException("Unexpected Zapret file.");
            return data;
        }
    }

    internal static bool VerifyFiles(string folder, IReadOnlyDictionary<string, string> pins)
    {
        try
        {
            if (!RegularFolder(folder))
                return false;
            int count = 0;
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                if (
                    !pins.TryGetValue(Path.GetFileName(path), out var expected)
                    || (
                        File.GetAttributes(path)
                        & (FileAttributes.Directory | FileAttributes.ReparsePoint)
                    ) != 0
                )
                    return false;
                using var file = File.OpenRead(path);
                if (
                    file.Length is <= 0 or > MaxFileSize
                    || Convert.ToHexString(SHA256.HashData(file)) != expected
                )
                    return false;
                count++;
            }
            return count == pins.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
