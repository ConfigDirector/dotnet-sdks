using ConfigDirector.Transport;
using Microsoft.Extensions.Logging.Abstractions;

namespace ConfigDirector.Tests.Transport;

public class TransportsTests
{
    [Theory]
    [InlineData("https://api.example.com", "https://api.example.com/server/polling/v1")]
    [InlineData("https://api.example.com/", "https://api.example.com/server/polling/v1")]
    // A proxy base URL carries a path, and its last segment is a directory rather than a file.
    [InlineData("https://proxy.example.com/configdirector", "https://proxy.example.com/configdirector/server/polling/v1")]
    [InlineData("https://proxy.example.com/configdirector/", "https://proxy.example.com/configdirector/server/polling/v1")]
    public void ResolvesAPathAgainstTheBaseUrl(string baseUrl, string expected) =>
        Transports.Resolve(new Uri(baseUrl), "server/polling/v1").ShouldBe(new Uri(expected));

    [Fact]
    public void BoundsEveryRequestEvenWhenNothingAsksItTo() =>
        new TransportOptions(
            "sdk-key",
            new Uri("https://server-sdk-api.example.com/"),
            _ => { },
            SdkIdentity.ServerSdk,
            NullLoggerFactory.Instance)
            .RequestTimeout.ShouldBe(TimeSpan.FromSeconds(3));
}
