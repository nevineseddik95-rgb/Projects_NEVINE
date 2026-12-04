using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MimeKit;

namespace ProductStore.Api.Services;

// Google delivers from its own servers, so a Gmail sender stays aligned with Gmail's own SPF and DKIM.
public sealed class GmailEmailSender(
    IConfiguration config,
    HttpClient httpClient,
    ILogger<GmailEmailSender> logger) : IEmailSender
{
    private static readonly SemaphoreSlim TokenLock = new(1, 1);
    private static string accessToken = "";
    private static DateTime accessTokenExpiresAt;

    public static bool IsConfigured(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(config["Gmail:ClientId"]?.Trim())
        && !string.IsNullOrWhiteSpace(config["Gmail:ClientSecret"]?.Trim())
        && !string.IsNullOrWhiteSpace(config["Gmail:RefreshToken"]?.Trim())
        && EmailAddress.TryNormalize(config["Gmail:From"], out var address)
        && address.Length > 0;

    public async Task<bool> SendAsync(string toEmail, string toName, string subject, string htmlBody,
        CancellationToken cancellationToken = default, EmailAttachment? attachment = null)
    {
        if (!IsConfigured(config))
        {
            logger.LogError("Gmail is not configured. Set Gmail__ClientId, Gmail__ClientSecret, Gmail__RefreshToken and Gmail__From.");
            return false;
        }
        if (!EmailAddress.TryNormalize(toEmail, out var recipient) || recipient.Length == 0)
        {
            logger.LogError("The customer email address is missing or invalid.");
            return false;
        }
        EmailAddress.TryNormalize(config["Gmail:From"], out var senderAddress);

        try
        {
            var token = await TokenAsync(cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, "gmail/v1/users/me/messages/send")
            {
                Content = JsonContent.Create(new
                {
                    raw = await RawAsync(senderAddress, toName, recipient, subject, htmlBody, attachment, cancellationToken)
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode) return true;

            logger.LogError(
                "Gmail rejected the email. Status {StatusCode}: {Response}",
                (int)response.StatusCode,
                payload.Length > 2000 ? payload[..2000] : payload);
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Gmail email delivery timed out.");
            return false;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError("Gmail email delivery failed: {Message}", ex.Message);
            return false;
        }
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        if (accessToken.Length > 0 && DateTime.UtcNow < accessTokenExpiresAt) return accessToken;
        await TokenLock.WaitAsync(cancellationToken);
        try
        {
            if (accessToken.Length > 0 && DateTime.UtcNow < accessTokenExpiresAt) return accessToken;
            using var response = await httpClient.PostAsJsonAsync("https://oauth2.googleapis.com/token", new
            {
                client_id = config["Gmail:ClientId"]!.Trim(),
                client_secret = config["Gmail:ClientSecret"]!.Trim(),
                refresh_token = config["Gmail:RefreshToken"]!.Trim(),
                grant_type = "refresh_token"
            }, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Google refused the OAuth token: {(int)response.StatusCode} {payload}");
            using var json = JsonDocument.Parse(payload);
            accessToken = json.RootElement.GetProperty("access_token").GetString() ?? "";
            var seconds = json.RootElement.TryGetProperty("expires_in", out var expiresIn) ? expiresIn.GetInt32() : 3600;
            accessTokenExpiresAt = DateTime.UtcNow.AddSeconds(Math.Max(60, seconds - 120));
            return accessToken;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    private async Task<string> RawAsync(string senderAddress, string toName, string recipient, string subject,
        string htmlBody, EmailAttachment? attachment, CancellationToken cancellationToken)
    {
        var textBody = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(htmlBody, "<[^>]+>", " "));
        textBody = System.Text.RegularExpressions.Regex.Replace(textBody, "\\s+", " ").Trim();

        var email = new MimeMessage();
        email.From.Add(new MailboxAddress(
            string.IsNullOrWhiteSpace(config["Gmail:FromName"]) ? "Beauty and Shine By Moucris" : config["Gmail:FromName"]!.Trim(),
            senderAddress));
        email.To.Add(new MailboxAddress(toName, recipient));
        email.Subject = subject;
        var body = new BodyBuilder { TextBody = textBody.Length > 0 ? textBody : subject, HtmlBody = htmlBody };
        SmtpEmailSender.AddAttachment(body, attachment);
        email.Body = body.ToMessageBody();

        using var stream = new MemoryStream();
        await email.WriteToAsync(stream, cancellationToken);
        return Convert.ToBase64String(stream.ToArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
