using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using PeerPulse.Web.Models.Reports;
using PeerPulse.Web.Models.Subscriptions;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
namespace PeerPulse.Web.Services;

public sealed class ReportDocumentService
{
    private readonly ReportAccessStore _store; private readonly IDataProtector _intent, _download;
    private readonly CompanyDocumentOptions _options; private readonly ILogger<ReportDocumentService> _logger;
    public ReportDocumentService(ReportAccessStore store, IDataProtectionProvider protection, IOptions<CompanyDocumentOptions> options, ILogger<ReportDocumentService> logger)
    { _store = store; _intent = protection.CreateProtector("PeerPulse.DocumentIntent.v1"); _download = protection.CreateProtector("PeerPulse.DocumentDownload.v1"); _options = options.Value; _logger = logger; }
    public string NewIntent(int user, Guid draft, int peer, long document) => _intent.Protect(JsonSerializer.Serialize(new ProtectedDocumentIntent(user, draft, peer, document, Guid.NewGuid(), DateTime.UtcNow.AddMinutes(10))));
    private ProtectedDocumentIntent Decode(string token, int user, bool download)
    {
        try
        {
            if (token.Length > 8000) throw new CryptographicException(); var value = JsonSerializer.Deserialize<ProtectedDocumentIntent>((download ? _download : _intent).Unprotect(token));
            if (value is null || value.UserId != user || value.ExpiresAtUtc <= DateTime.UtcNow || value.PeerId <= 0 || value.DocumentId <= 0 || value.DraftId == Guid.Empty) throw new CryptographicException(); return value;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw new DocumentActionException("expired", "This document link expired. Reload the report and try again."); }
    }
    public async Task<CompanyDocumentPage> ListAsync(int user, Guid draft, int peer, string? category, int page, CancellationToken ct)
    {
        if (category?.Length > 100 || page < 1 || page > 100000) throw new DocumentActionException("invalid", "Invalid document page.");
        var args = ReportAccessStore.Identity(user, draft, peer).Concat(new[] { ReportAccessStore.P("@Category", SqlDbType.NVarChar, category, 100), ReportAccessStore.P("@Page", SqlDbType.Int, page) }).ToArray();
        var sets = await _store.ReadAsync("dbo.ReportCompanyDocuments_List", ct, args);
        if (sets.Count != 3 || sets[0].Count != 1) throw new InvalidDataException("Invalid company document response.");
        var r = sets[0][0]; var result = new CompanyDocumentPage
        {
            DraftId = draft,
            PeerId = peer,
            Category = category,
            Page = page,
            CompanyId = (int)ReportAccessStore.Number(r, "CompanyID"),
            PlanCode = ReportAccessStore.Text(r, "PlanCode"),
            CompanyName = ReportAccessStore.Text(r, "CompanyName"),
            CompanyCin = ReportAccessStore.Text(r, "CompanyCIN"),
            TotalDocuments = ReportAccessStore.Number(r, "TotalDocuments"),
            Documents = sets[1].Select(ReportAccessStore.Document).ToList(),
            Categories = sets[2].Select(x => ReportAccessStore.Text(x, "Category")).ToList()
        };
        foreach (var doc in result.Documents) doc.IntentToken = NewIntent(user, draft, peer, doc.DocumentId); return result;
    }
    public async Task PopulateAsync(int user, Guid draft, StaticComparisonViewModel model, CancellationToken ct)
    {
        var ids = model.selectedPeers.SelectMany(p => p.balanceSheetFilings.Cast<StaticPeerFilingItem>().Concat(p.annualReturnFilings.Cast<StaticPeerFilingItem>()))
         .Where(x => x.documentId.HasValue).Select(x => x.documentId!.Value).Distinct().ToArray();
        if (ids.Length == 0) return;
        foreach (var batch in ids.Chunk(500))
        {
            var sets = await _store.ReadAsync("dbo.ReportDocumentStatus_Batch", ct, ReportAccessStore.P("@UserId", SqlDbType.Int, user),
             ReportAccessStore.P("@DraftId", SqlDbType.UniqueIdentifier, draft), ReportAccessStore.P("@DocumentIdsJson", SqlDbType.NVarChar, JsonSerializer.Serialize(batch), -1));
            if (sets.Count != 1) throw new InvalidDataException("Invalid filing status response.");
            foreach (var row in sets[0])
            {
                var doc = ReportAccessStore.Document(row); var peer = model.selectedPeers.FirstOrDefault(p => p.balanceSheetFilings.Cast<StaticPeerFilingItem>().Concat(p.annualReturnFilings.Cast<StaticPeerFilingItem>()).Any(x => x.documentId == doc.DocumentId));
                if (peer is null) continue; int peerId = model.GetEditablePeerId(peer); if (peerId <= 0) continue;
                doc.IntentToken = NewIntent(user, draft, peerId, doc.DocumentId); model.DocumentStatuses[doc.DocumentId] = doc;
            }
        }
    }
    private async Task<Dictionary<string, object?>> AuthorizeAsync(int user, Guid draft, int peer, long doc, string action, CancellationToken ct)
    {
        var args = ReportAccessStore.Identity(user, draft, peer, doc).Append(ReportAccessStore.P("@Action", SqlDbType.VarChar, action, 10)).ToArray();
        var sets = await _store.ReadAsync("dbo.ReportDocument_Authorize", ct, args);
        if (sets.Count != 1 || sets[0].Count != 1) throw new InvalidDataException("Invalid document authorization response."); return sets[0][0];
    }
    private async Task<Dictionary<string, object?>> ReserveAsync(ProtectedDocumentIntent intent, string trace, CancellationToken ct)
    {
        var args = ReportAccessStore.Identity(intent.UserId, intent.DraftId, intent.PeerId, intent.DocumentId).Concat(new[] { ReportAccessStore.P("@RequestId", SqlDbType.UniqueIdentifier, intent.RequestId), ReportAccessStore.P("@TraceId", SqlDbType.VarChar, trace, 100) }).ToArray();
        var sets = await _store.ReadAsync("dbo.ReportDocumentDownload_Reserve", ct, args);
        if (sets.Count != 1 || sets[0].Count != 1) throw new InvalidDataException("Invalid quota reservation response.");
        var row = sets[0][0]; if (!ReportAccessStore.Flag(row, "Allowed")) throw new DocumentActionException(ReportAccessStore.Text(row, "Reason"), ReportAccessStore.Text(row, "DownloadActionLabel")); return row;
    }
    public async Task<(string Ticket, string NextIntent, long Remaining)> BeginDownloadAsync(int user, string token, string trace, CancellationToken ct)
    {
        EnsureDeliveryEnabled();
        var value = Decode(token, user, false);
        // A retry of the SAME signed intent may already have spent its last allowance.
        // Reserve is idempotent; use view access to check the real file first where permitted.
        var status = await AuthorizeAsync(user, value.DraftId, value.PeerId, value.DocumentId, "status", ct);
        if (!ReportAccessStore.Flag(status, "IsAvailable")) throw new DocumentActionException("file_unavailable", "This file is unavailable.");
        // Download preparation returns a path without serving bytes; final quota is atomic below.
        // When this is a retry at zero remaining, reserve first and validate the issued path.
        Dictionary<string, object?> row;
        if (ReportAccessStore.Flag(status, "CanDownload"))
        {
            var prepare = await AuthorizeAsync(user, value.DraftId, value.PeerId, value.DocumentId, "prepare", ct);
            await using var checkedFile = await OpenPdfAsync((int)ReportAccessStore.Number(prepare, "CompanyID"), ReportAccessStore.Text(prepare, "RelativePath"), ct);
            row = await ReserveAsync(value, trace, ct);
        }
        else row = await ReserveAsync(value, trace, ct);
        var expiry = DateTime.SpecifyKind((DateTime)ReportAccessStore.Cell(row, "RequestExpiresAtUtc")!, DateTimeKind.Utc);
        var ticket = _download.Protect(JsonSerializer.Serialize(value with { ExpiresAtUtc = expiry }));
        _logger.LogInformation("PDF download authorized. UserId={UserId}; DocumentId={DocumentId}; RequestId={RequestId}; Remaining={Remaining}", user, value.DocumentId, value.RequestId, ReportAccessStore.Number(row, "RemainingDownloads"));
        return (ticket, NewIntent(user, value.DraftId, value.PeerId, value.DocumentId), ReportAccessStore.Number(row, "RemainingDownloads"));
    }
    public async Task<(FileStream Stream, string Name)> DownloadAsync(int user, string ticket, string trace, CancellationToken ct)
    {
        EnsureDeliveryEnabled();
        var value = Decode(ticket, user, true); var row = await ReserveAsync(value, trace, ct);
        var stream = await OpenPdfAsync((int)ReportAccessStore.Number(row, "CompanyID"), ReportAccessStore.Text(row, "RelativePath"), ct);
        return (stream, Path.GetFileName(ReportAccessStore.Text(row, "FileName")));
    }
    public async Task<FileStream> ViewAsync(int user, Guid draft, int peer, long doc, CancellationToken ct)
    {
        EnsureDeliveryEnabled();
        var row = await AuthorizeAsync(user, draft, peer, doc, "view", ct);
        return await OpenPdfAsync((int)ReportAccessStore.Number(row, "CompanyID"), ReportAccessStore.Text(row, "RelativePath"), ct);
    }
    private void EnsureDeliveryEnabled()
    {
        if (!_options.DeliveryEnabled)
            throw new DocumentActionException("service_not_ready", "PDF delivery is not connected yet. No download allowance was used by this request.");
    }
    private async Task<FileStream> OpenPdfAsync(int company, string relative, CancellationToken ct)
    {
        string path = DocumentStoragePath.Resolve(_options.RootPath, company, relative);
        FileStream? stream = null; try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length < 5 || stream.Length > _options.MaximumFileBytes) throw new DocumentActionException("file_unavailable", "The PDF is unavailable or exceeds the configured download size.");
            byte[] signature = new byte[5]; await stream.ReadExactlyAsync(signature, ct); stream.Position = 0;
            if (!signature.AsSpan().SequenceEqual("%PDF-"u8)) throw new DocumentActionException("file_unavailable", "The indexed file is not a valid PDF."); return stream;
        }
        catch { if (stream is not null) await stream.DisposeAsync(); throw; }
    }
}
public static class DocumentStoragePath
{
    public static string Resolve(string root, int company, string relative)
    {
        if (company <= 0 || string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')) throw new DocumentActionException("file_unavailable", "Document storage is not configured.");
        var companyRoot = Path.GetFullPath(Path.Combine(root, company.ToString(CultureInfo.InvariantCulture)));
        var full = Path.GetFullPath(Path.Combine(companyRoot, relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(companyRoot + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || !full.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) throw new DocumentActionException("file_unavailable", "Invalid document location.");
        // Reject child junctions/symlinks so a catalog path cannot escape its company root.
        for (string? current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new DocumentActionException("file_unavailable", "Linked document locations are not permitted.");
            if (string.Equals(current, companyRoot, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
        }
        return full;
    }
}
