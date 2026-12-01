namespace ProductStore.Api.Models;

public class PaymentSetting
{
    public int Id { get; set; } = 1;
    public string MVolaNumber { get; set; } = "";
    public string Instructions { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
