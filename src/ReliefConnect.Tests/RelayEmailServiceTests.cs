using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using ReliefConnect.API.Services;

namespace ReliefConnect.Tests;

public class RelayEmailServiceTests
{
    private static readonly string Key = new('a', 64);

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public JsonElement Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(Key, request.Headers.GetValues("X-Relay-Key").Single());
            Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(status);
        }
    }

    private static RelayEmailService Create(Handler handler, string url = "https://example.org/api/otp") =>
        new(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["MailRelay:Url"] = url, ["MailRelay:Token"] = Key }).Build());

    [Theory]
    [InlineData("reset")]
    [InlineData("verify")]
    public async Task Sends_only_address_purpose_and_code(string kind)
    {
        var handler = new Handler(HttpStatusCode.NoContent);
        var relay = Create(handler);
        if (kind == "verify")
            await relay.SendVerificationCodeAsync("test@example.org", "123456");
        else
            await relay.SendEmailAsync("test@example.org", "Đặt lại mật khẩu - ReliefConnect",
                "<p>Mã đặt lại mật khẩu của bạn là: <strong>123456</strong></p>");
        Assert.Equal(1, handler.Calls);
        Assert.Equal(3, handler.Body.EnumerateObject().Count());
        Assert.Equal(kind, handler.Body.GetProperty("kind").GetString());
        Assert.Equal("123456", handler.Body.GetProperty("code").GetString());
        Assert.Equal("test@example.org", handler.Body.GetProperty("to").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Never_treats_redirect_html_or_gateway_error_as_delivery(HttpStatusCode status)
    {
        var handler = new Handler(status);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Create(handler).SendVerificationCodeAsync("test@example.org", "123456"));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Rejects_http_and_custom_html_before_network_access()
    {
        var handler = new Handler(HttpStatusCode.NoContent);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create(handler, "http://example.org/api/otp").SendVerificationCodeAsync("test@example.org", "123456"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Create(handler).SendEmailAsync("test@example.org", "Hello", "<strong>123456</strong>"));
        Assert.Equal(0, handler.Calls);
    }
}
