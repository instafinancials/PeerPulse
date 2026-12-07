using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using PeerPulse.Web.Models.Reports;
namespace PeerPulse.Web.Models.Subscriptions;

public sealed record ReportPlanPolicy
{
    public long UserSubscriptionId { get; init; }
    public int PlanId { get; init; }
    public string PlanCode { get; init; } = "";
    public int DocumentDownloadLimit { get; init; }
    public int PeerLimit { get; init; }
    public int DailySearchLimit { get; init; }
    public bool CanViewCompanyIdentifiers { get; init; }
    public bool CanViewCompanyContacts { get; init; }
    public bool CanViewDirectorPersonal { get; init; }
    public bool CanViewDirectorContacts { get; init; }
    public bool CanViewEpfDetails { get; init; }
    public bool CanViewFilingDocuments { get; init; }
    public bool CanViewWebSocial { get; init; }
    public bool CanViewDirectors { get; init; }
    public bool CanViewDirectorBasics { get; init; }
    public bool CanViewHsnDetails { get; init; }
    public bool CanViewFilingStatus { get; init; }
    public bool CanViewCharges { get; init; }
    public bool CanViewEmployment { get; init; }
    public bool CanViewFinancials { get; init; }
}

public sealed class CompanyDocumentOptions
{
    public bool DeliveryEnabled { get; set; } = false;
    public string RootPath { get; set; } = "";
    public long MaximumFileBytes { get; set; } = 512L * 1024 * 1024;
    public string PurchaseUrl { get; set; } = "/Account/Settings";
    public string[] Categories { get; set; } = new[]
    {
        "Annual Returns and Balance Sheet eForms", "Certificates",
        "Change in Directors", "Charge Documents",
        "Incorporation Documents", "Other eform Documents"
    };
}

public sealed class ReportDocumentRow
{
    public long DocumentId { get; set; }
    public string Category { get; set; } = "";
    public string FormType { get; set; } = "";
    public DateTime? FilingDate { get; set; }
    public int? FinancialYear { get; set; }
    public string FileName { get; set; } = "";
    public bool IsAvailable { get; set; }
    public bool CanViewFilingStatus { get; set; }
    public bool CanView { get; set; }
    public bool CanDownload { get; set; }
    public string DownloadActionLabel { get; set; } = "Buy";
    public long RemainingDownloads { get; set; }
    public int DownloadsUsed { get; set; }
    public int PlanDownloadLimit { get; set; }
    public string IntentToken { get; set; } = "";
}

public sealed class CompanyDocumentPage
{
    public Guid DraftId { get; set; }
    public int PeerId { get; set; }
    public int CompanyId { get; set; }
    public string PlanCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string CompanyCin { get; set; } = "";
    public string? Category { get; set; }
    public int Page { get; set; } = 1;
    public long TotalDocuments { get; set; }
    public int PageSize { get; set; } = 50;
    public List<string> Categories { get; set; } = new();
    public List<ReportDocumentRow> Documents { get; set; } = new();
}

public sealed record DirectorCardModel(StaticComparisonViewModel Report, StaticPeerDirectorsItem Director);
public sealed record DocumentActionsModel(Guid DraftId, int PeerId, ReportDocumentRow Document);
public sealed record FilingActionsModel(StaticComparisonViewModel Report, StaticPeer Peer, long DocumentId);
public sealed record ReportLockModel(string Label);
public sealed record ReportSectionLockModel(string Id, string Title, string Summary, string[] Features, string[]? Anchors = null);
public sealed record ProtectedDocumentIntent(int UserId, Guid DraftId, int PeerId, long DocumentId, Guid RequestId, DateTime ExpiresAtUtc);
public sealed record DownloadIntentResult(string DownloadUrl, string NextIntentToken, long RemainingDownloads, string ActionLabel);

public sealed class DownloadIntentInput
{
    [Required, StringLength(8000)]
    public string IntentToken { get; set; } = "";
}

public sealed class DocumentActionException : Exception
{
    public string Reason { get; }
    public DocumentActionException(string reason, string message) : base(message)
    {
        Reason = reason;
    }
}

// Existing deployments work with defaults; configure the section to tune larger pages.
public sealed class ReportUiOptions
{
    [Range(30, 300)]
    public int RequestTimeoutSeconds { get; set; } = 180;
}
