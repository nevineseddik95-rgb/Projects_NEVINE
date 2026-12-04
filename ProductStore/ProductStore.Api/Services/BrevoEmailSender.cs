using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace ProductStore.Api.Services;

// Brevo talks over HTTPS, which Railway allows; SMTP ports 25, 465 and 587 are blocked there.
public sealed class BrevoEmailSender(
    IConfiguration config,
    HttpClient httpClient,
    ILogger<BrevoEmailSender> logger) : IEmailSender
{
    public static bool IsConfigured(IConfiguration config)
    {
        var apiKey = config["Brevo:ApiKey"]?.Trim();
        return !string.IsNullOrWhiteSpace(apiKey)
            && EmailAddress.TryNormalize(config["Brevo:From"], out var address)
            && address.Length > 0;
    }

    public async Task<bool> SendAsync(string toEmail, string toName, string subject, string htmlBody,
        CancellationToken cancellationToken = default, EmailAttachment? attachment = null)
    {
        if (!IsConfigured(config))
        {
            logger.LogError("Brevo is not configured. Set Brevo__ApiKey and Brevo__From.");
            return false;
        }
        if (!EmailAddress.TryNormalize(toEmail, out var recipient) || recipient.Length == 0)
        {
            logger.LogError("The customer email address is missing or invalid.");
            return false;
        }
        EmailAddress.TryNormalize(config["Brevo:From"], out var senderAddress);

        var textBody = WebUtility.HtmlDecode(Regex.Replace(htmlBody, "<[^>]+>", " "));
        textBody = Regex.Replace(textBody, "\\s+", " ").Trim();

        // Keys stay in declaration order so the payload without an attachment is byte-for-byte the old one.
        var payload = new Dictionary<string, object>
        {
            ["sender"] = new
            {
                name = string.IsNullOrWhiteSpace(config["Brevo:FromName"])
                    ? "Beauty and Shine By Moucris"
                    : config["Brevo:FromName"]!.Trim(),
                email = senderAddress
            },
            ["to"] = new[] { new { email = recipient, name = toName } },
            ["subject"] = subject,
            ["htmlContent"] = htmlBody,
            ["textContent"] = textBody.Length > 0 ? textBody : subject
        };
        if (attachment is not null)
            payload["attachment"] = new[]
            {
                new { content = Convert.ToBase64String(attachment.Bytes), filename = attachment.FileName }
            };

        using var request = new HttpRequestMessage(HttpMethod.Post, "smtp/email")
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.TryAddWithoutValidation("api-key", config["Brevo:ApiKey"]!.Trim());
        request.Headers.Accept.ParseAdd("application/json");

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode) return true;

            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogError(
                "Brevo rejected the email. Status {StatusCode}: {Response}",
                (int)response.StatusCode,
                error.Length > 2000 ? error[..2000] : error);
            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Brevo email delivery timed out.");
            return false;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError("Brevo email delivery failed: {Message}", ex.Message);
            return false;
        }
    }
}
