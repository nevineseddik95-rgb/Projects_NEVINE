namespace productStore.Api.Models;

/// One row per calendar day: the daily Word backup mailed to the shop owner and how it went.
public class BackupReport
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateOnly OnDate { get; set; }
    public string Status { get; set; } = "Pending";
    public string Recipient { get; set; } = "";
    public string FileName { get; set; } = "";
    public int Rows { get; set; }
    public int Bytes { get; set; }
    public int Attempts { get; set; }
    public string LastError { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}
