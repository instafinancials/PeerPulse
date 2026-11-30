using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using PeerPulse.Web.Models.Reports;
using PeerPulse.Web.Models.Subscriptions;
using PeerPulse.Web.Services;
using System.Security.Claims;
namespace PeerPulse.Web.Controllers;

[Authorize, Route("ReportDocuments"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReportDocumentsController : Controller
{
    private readonly ReportDocumentService _service; private readonly CompanyDocumentOptions _options; private readonly ILogger<ReportDocumentsController> _logger;
    public ReportDocumentsController(ReportDocumentService service, IOptions<CompanyDocumentOptions> options, ILogger<ReportDocumentsController> logger) { _service = service; _options = options.Value; _logger = logger; }
    private bool UserId(out int user) => int.TryParse(User.FindFirstValue("InstaUserId"), out user) && user > 0;
    [HttpGet("")]
    public async Task<IActionResult> Index(Guid draftId, int peerId, string? category = null, int page = 1, CancellationToken ct = default)
    {
        if (!UserId(out var user)) return Challenge();
        try { ViewData["PurchaseUrl"] = Url.IsLocalUrl(_options.PurchaseUrl) ? _options.PurchaseUrl : "/Account/Settings"; return View(await _service.ListAsync(user, draftId, peerId, category, page, ct)); }
        catch (SqlException e) when (e.Number is 52610 or 52702) { return NotFound(); }
        catch (DocumentActionException e) { return BadRequest(e.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return StorageFailure(e, user); }
    }
    [HttpPost("Intent"), ValidateAntiForgeryToken, RequestSizeLimit(12000)]
    public async Task<IActionResult> Intent(DownloadIntentInput input, CancellationToken ct)
    {
        if (!UserId(out var user)) return Unauthorized(); if (!ModelState.IsValid) return BadRequest(new { message = "Reload the document page and try again." });
        try
        {
            var result = await _service.BeginDownloadAsync(user, input.IntentToken, HttpContext.TraceIdentifier, ct);
            return Json(new DownloadIntentResult(Url.Action(nameof(Download), new { ticket = result.Ticket })!, result.NextIntent, result.Remaining, result.Remaining > 0 ? "Download" : "Buy more"));
        }
        catch (DocumentActionException e) { return StatusCode(403, new { reason = e.Reason, message = e.Message }); }
        catch (SqlException e) when (e.Number is 52610 or 52611 or 52702 or 52703 or 52704 or 52705) { return StatusCode(403, new { reason = "locked", message = "Document access is locked or your subscription changed. Reload the report." }); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { _logger.LogError(e, "Document intent failed. TraceId={TraceId}; UserId={UserId}", HttpContext.TraceIdentifier, user); return StatusCode(503, new { message = "The download could not be confirmed. Retry the same button or reload to check your allowance.", traceId = HttpContext.TraceIdentifier }); }
    }
    [HttpGet("Download")]
    public async Task<IActionResult> Download(string ticket, CancellationToken ct)
    {
        if (!UserId(out var user)) return Challenge();
        try { var file = await _service.DownloadAsync(user, ticket, HttpContext.TraceIdentifier, ct); Response.Headers["X-Content-Type-Options"] = "nosniff"; return File(file.Stream, "application/pdf", file.Name, enableRangeProcessing: true); }
        catch (DocumentActionException e) { return StatusCode(403, e.Message); }
        catch (SqlException e) when (e.Number is 52610 or 52611 or 52702 or 52704) { return StatusCode(403, "Document access is unavailable. Reload the report."); }
        catch (FileNotFoundException) { return NotFound("The file is unavailable. Its catalog entry needs refreshing."); }
        catch (DirectoryNotFoundException) { return NotFound("The company document folder is unavailable."); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return StorageFailure(e, user); }
    }
    [HttpGet("View")]
    public async Task<IActionResult> ViewPdf(Guid draftId, int peerId, long documentId, CancellationToken ct)
    {
        if (!UserId(out var user)) return Challenge();
        try { var stream = await _service.ViewAsync(user, draftId, peerId, documentId, ct); Response.Headers["X-Content-Type-Options"] = "nosniff"; return new FileStreamResult(stream, "application/pdf") { EnableRangeProcessing = true }; }
        catch (DocumentActionException e) { return StatusCode(403, e.Message); }
        catch (SqlException e) when (e.Number is 52610 or 52611 or 52702) { return StatusCode(403, "This document is locked or unavailable."); }
        catch (FileNotFoundException) { return NotFound("The file is unavailable."); }
        catch (DirectoryNotFoundException) { return NotFound("The company document folder is unavailable."); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return StorageFailure(e, user); }
    }
    private IActionResult StorageFailure(Exception error, int user) { _logger.LogError(error, "Company document request failed. UserId={UserId}; TraceId={TraceId}", user, HttpContext.TraceIdentifier); return StatusCode(503, "Documents are temporarily unavailable. Reference: " + HttpContext.TraceIdentifier); }

}
