using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.ComponentModel.DataAnnotations;
namespace PeerPulse.Web.Models.Reports
{
    public sealed class ReportDetailEditModel
    {
        public Guid DraftId { get; set; }
        public int PeerId { get; set; }
        [Required, RegularExpression("^(web|industry|hsn)$")]
        public string Section { get; set; } = "web";
        [StringLength(16)] public string? Version { get; set; }
        [StringLength(2000)] public string? ReturnUrl { get; set; }
        [BindNever, ValidateNever]
        public string CompanyName { get; set; } = "";
        [BindNever, ValidateNever]
        public string Identifier { get; set; } = "";
        [BindNever, ValidateNever]
        public string Error { get; set; } = "";
        public ReportEditValues Values { get; set; } = new();
        [BindNever, ValidateNever]
        public List<string> AllowedGstins { get; set; } = new();
    }

    public sealed class ReportEditValues
    {
        [StringLength(2048)] public string? Website { get; set; }
        [StringLength(500)] public string? Title { get; set; }
        [StringLength(2000)] public string? Description { get; set; }
        [StringLength(2048)] public string? LinkedIn { get; set; }
        [StringLength(2048)] public string? Facebook { get; set; }
        [StringLength(2048)] public string? Twitter { get; set; }
        [StringLength(2048)] public string? Instagram { get; set; }
        [StringLength(2048)] public string? YouTube { get; set; }
        [RegularExpression("^[0-9]{2,5}$"), StringLength(5)] public string? IndustryCode { get; set; }
        [StringLength(1000)] public string? DivisionDescription { get; set; }
        [StringLength(1000)] public string? GroupDescription { get; set; }
        [StringLength(1000)] public string? IndustryGroupDescription { get; set; }
        [StringLength(2000)] public string? IndustryDescription { get; set; }
        [StringLength(2000)] public string? DetailedDescription { get; set; }
        [StringLength(500)] public string? CoreBusinessActivity { get; set; }
        [StringLength(5000)] public string? BusinessActivities { get; set; }
        [MaxLength(25)] public List<ReportEditHsnRow> Codes { get; set; } = new();
    }

    public sealed class ReportEditHsnRow
    {
        [RegularExpression("^[A-Za-z0-9]{15}$")] public string? GstIn { get; set; }
        [RegularExpression("^(HSN|SAC)$")] public string? Type { get; set; } = "HSN";
        [RegularExpression("^[0-9]{2,8}$")] public string? Code { get; set; }
        [StringLength(1000)] public string? Description { get; set; }
    }

    public sealed record StoredReportEdit(int PeerId, string Section, ReportEditValues? Values,
        string Version, DateTime UpdatedAtUtc);
}