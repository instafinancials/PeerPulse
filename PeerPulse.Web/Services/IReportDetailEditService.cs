using PeerPulse.Web.Models.Reports;
namespace PeerPulse.Web.Services;

public interface IReportDetailEditService
{
    Task<ReportDetailEditModel> LoadAsync(int userId,Guid draftId,int peerId,string section,
        string? returnUrl,CancellationToken ct);
    Task SaveAsync(int userId,ReportDetailEditModel model,bool reset,string traceId,CancellationToken ct);
    Task ApplyAsync(int userId,Guid draftId,StaticComparisonViewModel model,CancellationToken ct);
}
