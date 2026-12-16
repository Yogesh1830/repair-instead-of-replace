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
    string? AiDiagnosisSummary,
    string? TechnicianId = null,
    string? TechnicianName = null,
    bool TechAutoAssigned = false,
    string? CustomerId = null,
    string? CustomerPhone = null,
    string? CustomerAddress = null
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
    // "auto" (or empty) = pick the best available technician; otherwise a technician id
    public string? TechnicianId { get; set; }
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

public record TechnicianPublic(
    string Id,
    string Name,
    string Area,
    string[] Services,
    string Phone,
    string? Address,
    string? Details
);

public record TechnicianAuthRow(
    TechnicianPublic Profile,
    string? Email,
    string Salt,
    string Hash
);

public record TechnicianJob(
    RepairRequestRecord Ticket,
    bool IsNew
);

public class RegisterTechnicianDto
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Service { get; set; } = string.Empty;
    public string Area { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? Details { get; set; }
    public string Password { get; set; } = string.Empty;
}

public class TechnicianLoginDto
{
    public string Phone { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

// ---------------- Customers ----------------

// Phone is the plain 10-digit Indian mobile number (the UI adds +91 when displaying it)
public record CustomerPublic(
    string Id,
    string Name,
    string Phone,
    string Email,
    string Address,
    string City,
    string Pincode,
    string CreatedAt
);

public record CustomerAuthRow(
    CustomerPublic Profile,
    string Salt,
    string Hash
);

public class RegisterCustomerDto
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Pincode { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class CustomerLoginDto
{
    // Phone number or email address
    public string Identifier { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public class UpdateCustomerDto
{
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Pincode { get; set; } = string.Empty;
}

public class GoogleLoginDto
{
    // The ID token ("credential") returned by Google Identity Services
    public string Credential { get; set; } = string.Empty;
}

public class GoogleCompleteDto
{
    public string Credential { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string Pincode { get; set; } = string.Empty;
}
