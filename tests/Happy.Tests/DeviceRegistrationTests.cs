using System.Net.Http;

namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestDeviceRegistration()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        var uri = new Uri("https://example.test/one");
        var device = DeviceRegistration.Derive(seed, uri);
        Expect(
            System.Text.RegularExpressions.Regex.IsMatch(device, "^[0-9A-F]{32}$"),
            "valid header format"
        );
        Expect(
            device
                == DeviceRegistration.Derive(seed, new Uri("https://EXAMPLE.test:443/two?new=1")),
            "stable within provider"
        );
        Expect(
            device != DeviceRegistration.Derive(seed, new Uri("https://other.example.test/one")),
            "different host"
        );
        Expect(
            device != DeviceRegistration.Derive(seed, new Uri("https://example.test:444/one")),
            "different port"
        );
        Expect(
            device != DeviceRegistration.Derive(RandomNumberGenerator.GetBytes(32), uri),
            "different installation"
        );
        Fails<ArgumentException>(
            () => DeviceRegistration.Derive(seed, new Uri("http://example.test")),
            "never send over HTTP"
        );
        using var response = new HttpResponseMessage();
        response.Headers.Add("x-hwid-not-supported", "true");
        response.Headers.Add("x-hwid-limit", "true");
        var challenge = Fails<DeviceRequired>(
            () => DeviceRegistration.Check(response, uri, false),
            "missing registration challenge"
        );
        Expect(
            challenge.Host == "example.test",
            "missing ID takes precedence over legacy limit flag"
        );
        var rejected = Fails<ProviderNotice>(
            () => DeviceRegistration.Check(response, uri, true),
            "rejected ID does not retry"
        );
        Expect(rejected.Message.Contains("did not accept"), "provider rejected the ID");
        response.Headers.Remove("x-hwid-not-supported");
        var limit = Fails<ProviderNotice>(
            () => DeviceRegistration.Check(response, uri, true),
            "legacy device limit"
        );
        Expect(limit.Message.Contains("full device limit"), "legacy limit warning");
        response.Headers.Clear();
        response.Headers.Add("x-hwid-max-devices-reached", "TRUE");
        var explicitLimit = Fails<ProviderNotice>(
            () => DeviceRegistration.Check(response, uri, true),
            "explicit device limit"
        );
        Expect(explicitLimit.Message == limit.Message, "both limit headers give the same warning");
        response.Headers.Clear();
        response.Headers.Add("x-hwid-not-supported", "false");
        response.Headers.Add("x-hwid-limit", "false");
        DeviceRegistration.Check(response, uri, false);
        var stored = new Subscription { Registered = true, Source = uri.ToString() };
        Expect(
            JsonSerializer.Deserialize<Subscription>(JsonSerializer.Serialize(stored))!.Registered,
            "consent round trip"
        );
        Expect(
            !JsonSerializer.Deserialize<Subscription>("{}")!.Registered,
            "existing subscriptions stay private"
        );
    }
}
