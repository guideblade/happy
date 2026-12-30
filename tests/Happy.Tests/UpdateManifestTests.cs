using System.Net.Http;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestUpdateManifest(
        Version current,
        Func<string, JsonObject> metadata,
        byte[] installer
    )
    {
        const string web = "https://github.com/guideblade/happy/releases/";
        const string installed = web + "tag/v1.2.3";
        const string newer = web + "tag/v1.3.3";
        const string manifest = web + "download/v1.3.3/Happy-update.json";
        const string refs =
            "https://github.com/guideblade/happy.git/info/refs?service=git-upload-pack";
        const string api = "https://api.github.com/repos/guideblade/happy/";
        string commit = new('a', 40);
        string other = new('b', 40);
        var due = new DateTimeOffset(2025, 1, 10, 10, 30, 0, TimeSpan.Zero);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        static string Packet(string text) => (text.Length + 5).ToString("x4") + text + "\n";
        byte[] Advertisement(bool annotated, string candidate) =>
            Encoding.ASCII.GetBytes(
                Packet("# service=git-upload-pack")
                    + "0000"
                    + Packet(commit + " HEAD\0symref=HEAD:refs/heads/main")
                    + Packet(commit + " refs/heads/main")
                    + Packet((annotated ? other : commit) + " refs/tags/v" + candidate)
                    + (annotated ? Packet(commit + " refs/tags/v" + candidate + "^{}") : "")
                    + "0000"
            );
        var published = metadata("1.3.3");
        byte[] Signed(Action<JsonObject>? edit = null, bool tamper = false)
        {
            var doc = new JsonObject
            {
                ["schema"] = "guideblade/happy/v1",
                ["urgent"] = false,
                ["commit"] = commit,
                ["tagObject"] = commit,
                ["main"] = commit,
                ["release"] = published.DeepClone(),
            };
            edit?.Invoke(doc);
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(doc);
            var signature = key.SignData(
                payload,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence
            );
            if (tamper)
                payload = Encoding.UTF8.GetBytes(
                    Encoding.UTF8.GetString(payload).Replace("false", "true")
                );
            return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature });
        }

        var calls = new List<string>();
        var limited = new GitHubRateLimitException(HttpStatusCode.Forbidden, due);
        (AppRelease? Release, DateTimeOffset? RetryAt) Check(
            string? location = newer,
            byte[]? file = null,
            bool changed = false,
            bool rest = false,
            bool early = false,
            bool cancel = false,
            bool moved = false,
            bool annotated = false,
            bool missing = false,
            DateTimeOffset? now = null,
            string? signer = null,
            string candidate = "1.3.3",
            Version? from = null
        )
        {
            calls.Clear();
            using var source = new CancellationTokenSource();
            Task<Uri> Redirect(Uri uri, CancellationToken token)
            {
                Expect(
                    uri.AbsoluteUri == web + "latest" && token == source.Token,
                    "public latest first"
                );
                calls.Add("redirect");
                if (cancel)
                    source.Cancel();
                if (location == null)
                    throw new HttpRequestException();
                return Task.FromResult(new Uri(location, UriKind.RelativeOrAbsolute));
            }
            Task<byte[]> Download(Uri uri, CancellationToken token)
            {
                calls.Add(uri.AbsoluteUri);
                Expect(token == source.Token, "web cancellation");
                return Task.FromResult(
                    uri.AbsoluteUri switch
                    {
                        manifest when missing => throw new HttpRequestException(
                            "Missing",
                            null,
                            HttpStatusCode.NotFound
                        ),
                        var url when url == web + "download/v" + candidate + "/Happy-update.json" =>
                            file ?? Signed(),
                        refs => changed ? [] : Advertisement(annotated, candidate),
                        _ => throw new NotSupportedException(),
                    }
                );
            }
            Task<byte[]> Api(Uri uri, CancellationToken token)
            {
                calls.Add(uri.AbsoluteUri);
                Expect(token == source.Token, "REST cancellation");
                if (!rest)
                    throw limited;
                var id = moved ? other : commit;
                return Task.FromResult(
                    uri.AbsoluteUri switch
                    {
                        api + "releases/latest" => JsonSerializer.SerializeToUtf8Bytes(published),
                        api + "git/ref/heads/main" => JsonSerializer.SerializeToUtf8Bytes(
                            new
                            {
                                @ref = "refs/heads/main",
                                @object = new { type = "commit", sha = id },
                            }
                        ),
                        api + "git/ref/tags/v1.3.3" => JsonSerializer.SerializeToUtf8Bytes(
                            new
                            {
                                @ref = "refs/tags/v1.3.3",
                                @object = new { type = "commit", sha = id },
                            }
                        ),
                        _ => throw new NotSupportedException(),
                    }
                );
            }
            return AppUpdates
                .Discover(
                    from ?? current,
                    Redirect,
                    Download,
                    Api,
                    source.Token,
                    () => early,
                    signer ?? publicKey,
                    now ?? due
                )
                .GetAwaiter()
                .GetResult();
        }

        foreach (var tag in new[] { installed, web + "tag/v1.1.99" })
            Expect(
                Check(tag) == (null, null) && calls.SequenceEqual(["redirect"]),
                "skip API for current editor"
            );
        foreach (
            var bad in new string?[]
            {
                null,
                "http://github.com/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com.example/guideblade/happy/releases/tag/v1.2.3",
                "https://user@github.com/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com:8443/guideblade/happy/releases/tag/v1.2.3",
                "https://github.com/other/happy/releases/tag/v1.2.3",
                "https://github.com/guideblade/other/releases/tag/v1.2.3",
                "/guideblade/happy/releases/tag/v1.2.3",
                web + "latest",
                web + "tag/1.2.3",
                web + "tag/v1.2",
                web + "tag/v1.02.3",
                web + "tag/v1.2.2.0",
                web + "tag/v1.2.2-rc.1",
                installed + "/",
                installed + "?query",
                installed + "#fragment",
            }
        )
        {
            Expect(
                ReferenceEquals(
                    Fails<GitHubRateLimitException>(() => Check(bad), "strict redirect"),
                    limited
                ) && calls.SequenceEqual(["redirect", api + "releases/latest"]),
                "keep API retry when web cannot confirm current"
            );
        }
        var offer = Check().Release!;
        Expect(
            offer.Commit == commit
                && offer.AvailableAt == due
                && calls.SequenceEqual(["redirect", manifest, refs]),
            "signed update without any REST requests"
        );
        var urgent = Signed(j =>
        {
            j["tagObject"] = other;
            j["urgent"] = true;
        });
        Expect(
            Check(annotated: true, file: urgent, now: due.AddHours(-1)).Release?.AvailableAt
                == due.AddHours(-1)
                && calls.Count == 3,
            "signed urgent annotation and peeled tag skip only the wait"
        );
        Fails<HttpRequestException>(() => Check(missing: true, rest: true), "no signature yet");
        Expect(
            calls.SequenceEqual(["redirect", manifest]),
            "missing signature cannot fall back to unsigned data"
        );
        Expect(
            Check(now: due.AddSeconds(-1)) == (null, due),
            "signed release hidden until eligible"
        );
        Expect(
            Check(early: true, now: due.AddSeconds(-1)).Release?.AvailableAt == due.AddHours(-1),
            "early setting on signed release"
        );
        Expect(
            Check(changed: true, rest: true).Release == offer && calls.Count == 6,
            "live API fallback after ref change"
        );
        Expect(
            Check(null, rest: true).Release == offer && calls.Last() == manifest,
            "missing redirect still requires signature"
        );
        Fails<GitHubRateLimitException>(
            () => Check(changed: true),
            "no offer on stale proof and limited REST"
        );
        Fails<InvalidDataException>(
            () => Check(changed: true, rest: true, moved: true),
            "API cannot override signed tag"
        );
        Fails<OperationCanceledException>(() => Check(cancel: true), "cancelled public lookup");
        Expect(calls.Count == 1, "no fallback after cancellation");
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Fails<InvalidDataException>(
            () => Check(signer: Convert.ToBase64String(otherKey.ExportSubjectPublicKeyInfo())),
            "different signing key"
        );
        foreach (
            var invalid in new byte[][]
            {
                [],
                "{}"u8.ToArray(),
                new byte[16385],
                Signed(tamper: true),
                Signed(j => j["schema"] = "other/v1"),
                Signed(j => j["commit"] = "bad"),
                Signed(j => j["release"] = metadata("1.3.4")),
                Signed(j => j["release"]!["draft"] = true),
                Signed(j => j["release"]!["assets"]![0]!["digest"] = null),
            }
        )
        {
            Fails<InvalidDataException>(
                () => Check(file: invalid, rest: true),
                "bad manifest must fail closed"
            );
            Expect(calls.SequenceEqual(["redirect", manifest]), "no unsigned downgrade");
        }
        TestMachineUpdate(
            current,
            installer,
            () => Check().Release!,
            () =>
                Check(
                    web + "tag/v1.3.4",
                    file: Signed(j => j["release"] = metadata("1.3.4")),
                    candidate: "1.3.4",
                    from: offer.Version
                ).Release!
        );
    }
}
