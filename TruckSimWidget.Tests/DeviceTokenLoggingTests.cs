using System.Net;
using System.Net.Http;
using System.Text;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

public sealed class DeviceTokenLoggingTests
{
    private const string SecretToken = "device-token-secret-for-test-only";

    [Fact]
    public async Task ActivationResponseIsParsedButRawDeviceTokenIsNeverWrittenToDiagnostics()
    {
        var (client, logs) = CreateClient(HttpStatusCode.OK,
            $"{{\"success\":true,\"deviceToken\":\"{SecretToken}\",\"license\":{{\"plan\":\"supporter\"}},\"features\":[\"cloud_sync\"]}}");

        var response = await client.ActivateAsync(new LicenseActivationRequest
        {
            LicenseKey = "test-license",
            HardwareHash = "test-hardware",
            AppVersion = "1.6.4",
        });

        Assert.Equal(SecretToken, response?.DeviceToken);
        Assert.Single(logs);
        Assert.Contains("success=true", logs[0]);
        Assert.DoesNotContain(SecretToken, string.Join("\n", logs));
        Assert.DoesNotContain("RAW JSON", string.Join("\n", logs));
    }

    [Fact]
    public async Task FailedActivationResponseDoesNotLeakTokenOrResponseMessage()
    {
        var (client, logs) = CreateClient(HttpStatusCode.Forbidden,
            $"{{\"success\":false,\"message\":\"denied {SecretToken}\",\"deviceToken\":\"{SecretToken}\"}}");

        var response = await client.ActivateAsync(new LicenseActivationRequest
        {
            LicenseKey = "invalid-license",
            HardwareHash = "test-hardware",
            AppVersion = "1.6.4",
        });

        Assert.False(response?.Success);
        Assert.DoesNotContain(SecretToken, string.Join("\n", logs));
        Assert.DoesNotContain("denied", string.Join("\n", logs));
    }

    [Fact]
    public async Task MalformedSerializedResponseAndExceptionDiagnosticsDoNotLeakBody()
    {
        var (client, logs) = CreateClient(HttpStatusCode.OK, $"{{\"deviceToken\":\"{SecretToken}\"");

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => client.ActivateAsync(new LicenseActivationRequest
        {
            LicenseKey = "test-license",
            HardwareHash = "test-hardware",
            AppVersion = "1.6.4",
        }));

        Assert.Single(logs);
        Assert.Contains("response=invalid-json", logs[0]);
        Assert.DoesNotContain(SecretToken, string.Join("\n", logs));
    }

    [Fact]
    public async Task CheckDiagnosticsAlsoWhitelistFieldsAndNeverWriteSerializedToken()
    {
        var (client, logs) = CreateClient(HttpStatusCode.OK,
            $"{{\"success\":true,\"deviceToken\":\"{SecretToken}\",\"license\":{{}},\"features\":[]}}");

        var response = await client.CheckAsync(new LicenseCheckRequest
        {
            DeviceToken = SecretToken,
            HardwareHash = "test-hardware",
            AppVersion = "1.6.4",
        });

        Assert.True(response?.Success);
        Assert.Single(logs);
        Assert.Contains("/license/check", logs[0]);
        Assert.DoesNotContain(SecretToken, string.Join("\n", logs));
    }

    private static (TruckSimCloudClient Client, List<string> Logs) CreateClient(HttpStatusCode statusCode, string responseBody)
    {
        var logs = new List<string>();
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
        });
        return (new TruckSimCloudClient(new HttpClient(handler), logs.Add), logs);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responseFactory(request));
    }
}
