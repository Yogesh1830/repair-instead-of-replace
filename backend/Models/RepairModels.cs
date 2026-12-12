namespace RepairApi.Models;

public record CatalogIssueDto(
    string IssueKey,
    string Label,
    int Min,
    int Max,
    string Hours
);

public record CatalogDeviceDto(
    string DeviceType,
    string Label,
    int AvgReplaceCost,
    int Co2SavedKg,
    double EWasteKg,
    Dictionary<string, CatalogIssueDto> Issues
);

public record EstimateResult(
    string DeviceType,
    string DeviceLabel,
    string IssueKey,
    string IssueLabel,
    string Urgency,
    int Min,
    int Max,
    int AvgRepair,
    int ReplaceCost,
    int MoneySaved,
    int SavingsPercent,
    int Co2SavedKg,
    double EWasteKg,
    string Turnaround
);

public record RepairRequestRecord(
    string Id,
    string CustomerName,
    string CustomerEmail,
    string DeviceType,
    string DeviceModel,
    string IssueKey,
    string IssueLabel,
    string Description,
    string Urgency,
    int EstMin,
    int EstMax,
    int ReplaceCost,
    int Co2SavedKg,
    double EWasteKg,
    string Status,
    string SubmittedAt,
    string? AiDiagnosisSummary
);

public record DashboardStats(
    int Total,
    int PendingCount,
    int InProgressCount,
    int CompletedCount,
    long TotalMoneySaved,
    long TotalCo2SavedKg,
    double TotalEwasteKg
);

public record DashboardResponse(
    DashboardStats Stats,
    List<RepairRequestRecord> Requests
);

public class CreateRepairRequestDto
{
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerEmail { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public string DeviceModel { get; set; } = string.Empty;
    public string IssueKey { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Urgency { get; set; } = "Standard";
    public string? AiDiagnosisSummary { get; set; }
}

public class UpdateStatusDto
{
    public string Status { get; set; } = string.Empty;
}

public class AdminLoginDto
{
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class AiDiagnoseRequestDto
{
    public string DeviceType { get; set; } = "Mobile";
    public string DeviceModel { get; set; } = string.Empty;
    public string IssueKey { get; set; } = "screen";
    public string Description { get; set; } = string.Empty;
    public string Urgency { get; set; } = "Standard";
}

public record AiDiagnosisResult(
    string Provider,
    string Model,
    string LikelyCause,
    string RecommendedFix,
    string EstimatedRepairCost,
    int RepairabilityScore,
    string RepairVsReplaceAdvice,
    string SafetyTip
);

public record EmailNotificationStatus(
    bool Sent,
    string Message
);
