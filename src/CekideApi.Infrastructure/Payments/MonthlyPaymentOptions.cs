namespace CekideApi.Infrastructure.Payments;

public sealed class MonthlyPaymentOptions
{
    public const string SectionName = "MonthlyPayments";

    public bool Enabled { get; set; }
    public string Currency { get; set; } = "ARS";
    public string? ServiceToken { get; set; }
    public int TimeoutSeconds { get; set; } = 15;
    public string? CursorSigningKey { get; set; }
}
