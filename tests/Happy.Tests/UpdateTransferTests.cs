using System.Net.Http;
using Happy.Desktop;
using static Happy.Tests.Tests;

namespace Happy.Tests;

internal static class UpdateTransferTests
{
    internal static void Run()
    {
        byte[] body = [1, 2, 3, 4];
        var release = new AppRelease(
            new Version(1, 9, 0),
            body.Length,
            Convert.ToHexString(SHA256.HashData(body))
        )
        {
            Commit = new string('a', 40),
            TagObject = new string('b', 40),
            AvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        };
        Proofs(release);
        var folder = Directory.CreateTempSubdirectory("Happy transfer ");
        try
        {
            Transfers(folder.FullName, release, body);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static void Proofs(AppRelease release)
    {
        long now = Stopwatch.GetTimestamp();
        var proof = new AppUpdates.DownloadProof(release, false, now);
        Expect(
            proof.Consume(release, () => false),
            "immediate automatic download shares the check"
        );
        Expect(!proof.Consume(release, () => false), "a proof cannot be reused");
        Expect(
            !new AppUpdates.DownloadProof(release, false, now).Consume(release with { }, () =>
                true
            ),
            "a cached release cannot borrow the current check"
        );
        Expect(
            !new AppUpdates.DownloadProof(release, true, now).Consume(release, () => false),
            "revoked early updates require a new check"
        );
        var expired = new AppUpdates.DownloadProof(release, false, now - 31 * Stopwatch.Frequency);
        Expect(!expired.Consume(release, () => true), "slow cache verification expires the proof");
        var later = release with { AvailableAt = DateTimeOffset.UtcNow.AddHours(1) };
        Expect(
            !new AppUpdates.DownloadProof(later, false, now).Consume(later, () => true),
            "a proof cannot skip the availability deadline"
        );
    }

    static void Transfers(string folder, AppRelease release, byte[] body)
    {
        var cache = Path.Combine(folder, "Happy-Setup.exe");
        byte[] previous = [5, 6];
        File.WriteAllBytes(cache, previous);
        int attempts = 0;
        string? first = null;
        Task Copy(Stream output, CancellationToken token)
        {
            var path = ((FileStream)output).Name;
            if (++attempts == 1)
            {
                first = path;
                output.WriteByte(99);
                throw new HttpIOException(HttpRequestError.ResponseEnded);
            }
            Expect(
                first != path && !File.Exists(first) && output.Length == 0,
                "retry starts in a fresh file after removing partial data"
            );
            Expect(File.ReadAllBytes(cache).SequenceEqual(previous), "old cache survives retry");
            return output.WriteAsync(body, token).AsTask();
        }
        release.Transfer(folder, Copy, default).GetAwaiter().GetResult();
        Expect(
            attempts == 2 && File.ReadAllBytes(cache).SequenceEqual(body),
            "clean retry succeeds"
        );

        void Reject<T>(Action<Stream> write, int expected, CancellationToken token = default)
            where T : Exception
        {
            int calls = 0;
            Task Attempt(Stream output, CancellationToken _)
            {
                calls++;
                write(output);
                return Task.CompletedTask;
            }
            try
            {
                release.Transfer(folder, Attempt, token).GetAwaiter().GetResult();
                throw new InvalidOperationException("An invalid transfer succeeded.");
            }
            catch (T)
            {
                Expect(calls == expected, "bounded attempts for " + typeof(T).Name);
                Expect(
                    Directory.GetFiles(folder).Length == 1
                        && File.ReadAllBytes(cache).SequenceEqual(body),
                    "failed transfer leaves only the prior verified cache"
                );
            }
        }
        Reject<UpdateTransferException>(s => s.WriteByte(1), 2);
        Reject<UpdateTransferException>(
            _ => throw new GitHubDownload.TemporaryFailure(HttpStatusCode.BadGateway),
            2
        );
        Reject<InvalidDataException>(s => s.Write(new byte[body.Length]), 1);
        Reject<IOException>(_ => throw new IOException("disk error"), 1);
        Reject<HttpRequestException>(
            _ => throw new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden),
            1
        );
        using var cancel = new CancellationTokenSource();
        Reject<OperationCanceledException>(
            _ =>
            {
                cancel.Cancel();
                cancel.Token.ThrowIfCancellationRequested();
            },
            1,
            cancel.Token
        );
    }
}
