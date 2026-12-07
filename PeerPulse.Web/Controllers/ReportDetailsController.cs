using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using PeerPulse.Web.Models.Reports;
using PeerPulse.Web.Services;

namespace PeerPulse.Web.Controllers;

[Authorize]
[Route("ReportDetails")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReportDetailsController : Controller
{
    private readonly IReportDetailEditService _edits;
    private readonly ReportPolicyService _policy;
    private readonly ILogger<ReportDetailsController> _logger;
    public ReportDetailsController(IReportDetailEditService edits, ReportPolicyService policy, ILogger<ReportDetailsController> logger)
    { _edits = edits; _policy = policy; _logger = logger; }

    [HttpGet("Edit")]
    public async Task<IActionResult> Edit(Guid draftId, int peerId, string section = "web", string? returnUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryUser(out var userId)) return Challenge();
        section = (section ?? "").Trim().ToLowerInvariant();
        if (section != "web") return StatusCode(403, "Only website and media editing is enabled.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var policy = await _policy.GetAsync(userId, deadline.Token);
            if (section == "web" && !policy.CanViewWebSocial) return StatusCode(403, "Web and social details are locked on your plan. Upgrade to Growth in account settings.");
            var model = await _edits.LoadAsync(userId, draftId, peerId, section, LocalReturn(returnUrl, draftId, section), deadline.Token);
            return View(model);
        }
        catch (SqlException ex) when (ex.Number == 52401) { return NotFound(); }
        catch (ValidationException) { return BadRequest("Choose a valid company and section."); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Report edit form failed. TraceId={TraceId}; UserId={UserId}; PeerId={PeerId}; Section={Section}",
                HttpContext.TraceIdentifier, userId, peerId, section);
            Response.StatusCode = 503;
            return View("EditFailure", HttpContext.TraceIdentifier);
        }
    }

    [HttpPost("Edit")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(100000)]
    [RequestFormLimits(ValueCountLimit = 256, ValueLengthLimit = 10000)]
    public async Task<IActionResult> Edit(ReportDetailEditModel model, string command = "save",
        CancellationToken cancellationToken = default)
    {
        if (!TryUser(out var userId)) return Challenge();
        model.Section = (model.Section ?? "").Trim().ToLowerInvariant();
        if (model.Section != "web") return StatusCode(403, "Only website and media editing is enabled.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        model.ReturnUrl = LocalReturn(model.ReturnUrl, model.DraftId, model.Section);
        ModelState.Remove(nameof(model.ReturnUrl));
        try
        {
            var policy = await _policy.GetAsync(userId, deadline.Token);
            if (model.Section == "web" && !policy.CanViewWebSocial) return StatusCode(403, "Web and social details are locked on your plan.");
            // Never trust company labels or GSTIN options posted by the browser.
            var source = await _edits.LoadAsync(userId, model.DraftId, model.PeerId, model.Section, model.ReturnUrl, deadline.Token);
            model.CompanyName = source.CompanyName; model.Identifier = source.Identifier;
            model.AllowedGstins = source.AllowedGstins;
            model.Values ??= new(); model.Values.Codes ??= new();
            if (command == "add-code" && model.Section == "hsn")
            {
                if (model.Values.Codes.Count < 25) model.Values.Codes.Add(new());
                else model.Error = "At most 25 rows are allowed.";
                ModelState.Clear(); return View(model);
            }
            if (command.StartsWith("remove-code:", StringComparison.Ordinal) && model.Section == "hsn")
            {
                if (int.TryParse(command[12..], out var index) && index >= 0 && index < model.Values.Codes.Count)
                    model.Values.Codes.RemoveAt(index);
                ModelState.Clear(); return View(model);
            }
            if (command is not ("save" or "reset")) return BadRequest("Invalid edit action.");
            if (command == "save" && !ModelState.IsValid) return View(model);
            await _edits.SaveAsync(userId, model, command == "reset", HttpContext.TraceIdentifier, deadline.Token);
            return LocalRedirect(model.ReturnUrl!);
        }
        catch (SqlException ex) when (ex.Number == 52401) { return NotFound(); }
        catch (SqlException ex) when (ex.Number == 52409)
        {
            _logger.LogWarning("Report edit conflict. TraceId={TraceId}; UserId={UserId}; PeerId={PeerId}; Section={Section}",
                HttpContext.TraceIdentifier, userId, model.PeerId, model.Section);
            Response.StatusCode = 409;
            model.Error = "Another edit was saved. Use Reload to load the latest values before saving again.";
        }
        catch (ValidationException ex) { ModelState.AddModelError("", ex.Message); }
        catch (InvalidDataException ex) { ModelState.AddModelError("", ex.Message); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Report edit failed. TraceId={TraceId}; UserId={UserId}; PeerId={PeerId}; Section={Section}",
                HttpContext.TraceIdentifier, userId, model.PeerId, model.Section);
            Response.StatusCode = 503;
            model.Error = "The save could not be confirmed. Reload to check the latest values before retrying. Reference: " + HttpContext.TraceIdentifier;
        }
        return View(model);
    }
    private bool TryUser(out int id) => int.TryParse(User.FindFirstValue("InstaUserId"), out id) && id > 0;
    private string LocalReturn(string? value, Guid draftId, string section)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Length <= 2000 && Url.IsLocalUrl(value)) return value;
        var fragment = section == "web" ? "section-websocial" : "section-industry";
        return (Url.Action("Index", "PeerCompare", new { draftId }) ?? "/") + "#" + fragment;
    }
}
