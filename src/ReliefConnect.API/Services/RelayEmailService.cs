using System.Net.Http.Json;
using System.Text.RegularExpressions;
using ReliefConnect.Core.Interfaces;

namespace ReliefConnect.API.Services;

// The relay accepts a single address and OTP, never arbitrary HTML or SMTP headers.
public sealed class RelayEmailService(HttpClient client, IConfiguration configuration) : IEmailService
{
    public Task SendVerificationCodeAsync(string toEmail, string code) =>
        SendAsync(toEmail, "verify", code);

    public Task SendEmailAsync(string toEmail, string subject, string htmlBody)
    {
        var match = Regex.Match(htmlBody, @"<strong>([0-9]{6})</strong>", RegexOptions.CultureInvariant);
        if (subject != "Đặt lại mật khẩu - ReliefConnect" || !match.Success)
            throw new InvalidOperationException("Unsupported email template.");
        return SendAsync(toEmail, "reset", match.Groups[1].Value);
    }

    private async Task SendAsync(string to, string kind, string code)
    {
        var url = new Uri(configuration["MailRelay:Url"]!, UriKind.Absolute);
        var key = configuration["MailRelay:Token"];
        if (url.Scheme != "https" || string.IsNullOrWhiteSpace(key) || key.Length < 40)
            throw new InvalidOperationException("Email relay is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("X-Relay-Key", key);
        request.Content = JsonContent.Create(new { to, kind, code });
        using var response = await client.SendAsync(request);
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new HttpRequestException("Email relay failed.");
    }
}
