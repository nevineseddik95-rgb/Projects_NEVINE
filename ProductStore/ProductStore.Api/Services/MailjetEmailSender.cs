using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ProductStore.Api.Services;

// Mailjet talks over HTTPS, which Railway allows; SMTP ports 25, 465 and 587 are blocked there.
public sealed class MailjetEmailSender(
    IConfiguration config,
    HttpClient httpClient,
    ILogger<MailjetEmailSender> logger) : IEmailSender
{
    public static bool IsConfigured(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(config["Mailjet:ApiKey"]?.Trim())
        && !string.IsNullOrWhiteSpace(config["Mailjet:SecretKey"]?.Trim())
        && EmailAddress.TryNormalize(config["Mailjet:From"], out var address)
        && address.Length > 0;

    public async Task<bool> SendAsync(string toEmail, string toName, string subject, string htmlBody,
        CancellationToken cancellationToken = default, EmailAttachment? attachment = null)
    {
        if (!IsConfigured(config))
        {
            logger.LogError("Mailjet is not configured. Set Mailjet__ApiKey, Mailjet__SecretKey and Mailjet__From.");
            return false;
        }
        if (!EmailAddress.TryNormalize(toEmail, out var recipient) || recipient.Length == 0)
        {
            logger.LogError("The customer email address is missing or invalid.");
            return false;
        }
        EmailAddress.TryNormalize(config["Mailjet:From"], out var senderAddress);

        var textBody = WebUtility.HtmlDecode(Regex.Replace(htmlBody, "<[^>]+>", " "));
        textBody = Regex.Replace(textBody, "\\s+", " ").Trim();

        // Keys stay in declaration order so the payload without an attachment is byte-for-byte the old one.
        var message = new Dictionary<string, object>
        {
            ["From"] = new
            {
                Email = senderAddress,
                Name = string.IsNullOrWhiteSpace(config["Mailjet:FromName"])
                    ? "Beauty and Shine By Moucris"
                    : config["Mailjet:FromName"]!.Trim()
            },
            ["To"] = new[] { new { Email = recipient, Name = toName } },
            ["Subject"] = subject,
            ["TextPart"] = textBody.Length > 0 ? textBody : subject,
            ["HTMLPart"] = htmlBody,
            // A tracking pixel makes Gmail file a one-to-one message in Spam far more often.
            // Mailjet v3.1 wants the literal word: a JSON boolean is rejected with mj-0004.
            ["TrackOpens"] = "disabled",
            ["TrackClicks"] = "disabled"
        };
        if (attachment is not null)
            message["Attachments"] = new[]
            {
                new
                {
                    Filename = attachment.FileName,
                    ContentType = attachment.ContentType,
                    Base64Content = Convert.ToBase64String(attachment.Bytes)
                }
            };

        using var request = new HttpRequestMessage(HttpMethod.Post, "send")
        {
            Content = JsonContent.Create(new { Messages = new[] { message } })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(
                $"{config["Mailjet:ApiKey"]!.Trim()}:{config["Mailjet:SecretKey"]!.Trim()}")));
        request.Headers.Accept.ParseAdd("application/json");

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode && !Rejected(payload)) return true;

            logger.LogError(
                "Mailjet rejected the email. Status {StatusCode}: {Response}",
                (int)response.StatusCode,
                payload.Length > 2000 ? payload[..2000] : payload);
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Mailjet email delivery timed out.");
            return false;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError("Mailjet email delivery failed: {Message}", ex.Message);
            return false;
        }
    }

    // Mailjet answers 200 even when the sender is not validated, so the message status is the real verdict.
    private static bool Rejected(string payload) =>
        !payload.Contains("\"success\"", StringComparison.OrdinalIgnoreCase);
}
