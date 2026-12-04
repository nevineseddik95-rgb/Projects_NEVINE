using System.IO.Compression;
using System.Net;
using System.Text.Json;
using ProductStore.Api.Services;
using Xunit;

namespace ProductStore.IntegrationTests;

public sealed class BackupTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    [Fact]
    public void Word_document_is_a_zip_holding_the_escaped_table()
    {
        // WebUtility.HtmlEncode also turns accents into numeric entities, so every assertion here is pure ASCII.
        var sections = new WordSection[]
        {
            new("Commandes", "", ["Total", "Client"], [["37 500", "A & B Fils"]])
        };
        var bytes = WordDocument.Build("Beauty and Shine", "Sauvegarde", sections);

        Assert.Equal(new byte[] { 0x50, 0x4B }, bytes[..2]);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var entry = zip.GetEntry("word/document.xml");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("<w:tbl>", xml);
        Assert.Contains("Commandes", xml);
        Assert.Contains("Total", xml);
        Assert.Contains("A &amp; B Fils", xml);
        Assert.DoesNotContain("A & B Fils", xml);
    }

    [Fact]
    public async Task Force_run_emails_a_word_backup_and_records_a_row()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/backup/run");
        request.Headers.Add("X-Test-Role", "Owner");
        request.Headers.Add("X-Test-Id", ApiFixture.OwnerId.ToString());
        using var response = await fixture.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var status = document.RootElement.GetProperty("status").GetString();
        Assert.Contains(status, new[] { "Sent", "Failed" });
        Assert.Equal("Sent", status);
        Assert.Equal("mouayadmohamed8@gmail.com", document.RootElement.GetProperty("recipient").GetString());

        var sent = Assert.Single(fixture.SentEmails.All, item => item.Attachment is not null);
        Assert.StartsWith("sauvegarde-beauty-shine-", sent.Attachment!.FileName);
        Assert.StartsWith("Sauvegarde Beauty and Shine", sent.Subject);
        using var zip = new ZipArchive(new MemoryStream(sent.Attachment.Bytes));
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("BS-VIEWER", xml);
        // Password hashes never travel inside a file that leaves the building by e-mail.
        Assert.DoesNotContain("PasswordHash", xml);

        var reports = await fixture.BackupReportsAsync();
        Assert.Contains(reports, report => report.Status == "Sent");
    }
}
