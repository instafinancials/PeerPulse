using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using PeerPulse.Web.Models.Reports;

namespace PeerPulse.Web.Services
{
    public sealed class ReportDetailEditService : IReportDetailEditService
    {
        private readonly ReportDetailEditStore _store;
        private readonly ILogger<ReportDetailEditService> _logger;
        public ReportDetailEditService(ReportDetailEditStore store, ILogger<ReportDetailEditService> logger)
        { _store = store; _logger = logger; }

        public async Task<ReportDetailEditModel> LoadAsync(int userId, Guid draftId, int peerId,
            string section, string? returnUrl, CancellationToken ct)
        {
            CheckIdentity(userId, draftId, peerId, section);
            var timer = Stopwatch.StartNew();
            var model = await _store.SourceAsync(userId, draftId, peerId, ct);
            var edits = await _store.ReadAsync(userId, draftId, new[] { peerId }, ct);
            var stored = edits.SingleOrDefault(x => x.Section == section);
            model.Section = section; model.Version = stored?.Version; model.ReturnUrl = returnUrl;
            if (stored?.Values is not null) model.Values = stored.Values;
            // Non-web forms do not carry unrelated website defaults or validation errors.
            if (section == "hsn" && stored?.Values is null) model.Values = new();
            if (section == "industry") model.Values = SectionValues(model.Values, "industry");
            if (section == "web") model.Values = SectionValues(model.Values, "web");
            if (section == "hsn" && model.Values.Codes.Count == 0) model.Values.Codes.Add(new());
            _logger.LogInformation("Report edit form loaded. UserId={UserId}; PeerId={PeerId}; Section={Section}; DurationMs={DurationMs}",
                userId, peerId, section, timer.ElapsedMilliseconds);
            return model;
        }

        public async Task SaveAsync(int userId, ReportDetailEditModel model, bool reset, string traceId, CancellationToken ct)
        {
            CheckIdentity(userId, model.DraftId, model.PeerId, model.Section);
            var timer = Stopwatch.StartNew();
            // Recheck ownership, subscription eligibility and available GSTINs at save time.
            var source = await _store.SourceAsync(userId, model.DraftId, model.PeerId, ct);
            var values = SectionValues(model.Values ?? new(), model.Section);
            if (!reset)
            {
                Validate(values);
                if (model.Section == "web")
                    foreach (var url in new[] { values.Website, values.LinkedIn, values.Facebook, values.Twitter, values.Instagram, values.YouTube })
                        if (!string.IsNullOrWhiteSpace(url) && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                           || parsed.Scheme is not ("https" or "http") || string.IsNullOrWhiteSpace(parsed.Host)
                           || !string.IsNullOrEmpty(parsed.UserInfo)))
                            throw new ValidationException("Enter complete http:// or https:// URLs without embedded credentials.");
                if (model.Section == "hsn")
                {
                    if (values.Codes.Count > 25) throw new ValidationException("Enter at most 25 HSN/SAC rows.");
                    foreach (var row in values.Codes)
                    {
                        Validate(row);
                        if (string.IsNullOrWhiteSpace(row.Code) || string.IsNullOrWhiteSpace(row.Type))
                            throw new ValidationException("Every completed row needs a code and its HSN/SAC type.");
                        if (string.IsNullOrWhiteSpace(row.GstIn) || !source.AllowedGstins.Contains(row.GstIn, StringComparer.OrdinalIgnoreCase))
                            throw new ValidationException("Select a GSTIN belonging to this company for each code.");
                    }
                    if (values.Codes.GroupBy(x => $"{x.GstIn}|{x.Type}|{x.Code}", StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
                        throw new ValidationException("Remove duplicate GSTIN/type/code rows.");
                    if ((values.BusinessActivities ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > 100)
                        throw new ValidationException("Enter at most 100 business activities, one per line.");
                }
            }
            await _store.SaveAsync(userId, model, values, reset, traceId, ct);
            _logger.LogInformation("Report edit committed. TraceId={TraceId}; UserId={UserId}; PeerId={PeerId}; Section={Section}; Reset={Reset}; CodeCount={CodeCount}; DurationMs={DurationMs}",
                traceId, userId, model.PeerId, model.Section, reset, values.Codes.Count, timer.ElapsedMilliseconds);
        }

        public async Task ApplyAsync(int userId, Guid draftId, StaticComparisonViewModel model, CancellationToken ct)
        {
            var peers = model.Source.Items.Where(x => x.Report?.EntityType == "company").Select(x => x.Report!.PeerId).Distinct().ToArray();
            var rows = await _store.ReadAsync(userId, draftId, peers, ct);
            model.ApplyReportEdits(rows);
            _logger.LogInformation("User report edits applied. UserId={UserId}; DraftId={DraftId}; OverrideCount={OverrideCount}",
                userId, draftId, rows.Count(x => x.Values is not null));
        }
        private static void CheckIdentity(int userId, Guid draftId, int peerId, string section)
        {
            if (userId <= 0 || draftId == Guid.Empty || peerId <= 0 || section is not ("web" or "industry" or "hsn"))
                throw new ValidationException("Choose an available company and report section.");
        }
        private static void Validate(object value)
        {
            var errors = new List<ValidationResult>();
            if (!Validator.TryValidateObject(value, new ValidationContext(value), errors, true))
                throw new ValidationException(errors.First().ErrorMessage ?? "Invalid report edit.");
        }
        // Store only the edited section. Empty fields explicitly clear that section's values.
        private static ReportEditValues SectionValues(ReportEditValues v, string section)
        {
            static string? T(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (section == "web") return new()
            {
                Website = T(v.Website),
                Title = T(v.Title),
                Description = T(v.Description),
                LinkedIn = T(v.LinkedIn),
                Facebook = T(v.Facebook),
                Twitter = T(v.Twitter),
                Instagram = T(v.Instagram),
                YouTube = T(v.YouTube)
            };
            if (section == "industry") return new()
            {
                IndustryCode = T(v.IndustryCode),
                DivisionDescription = T(v.DivisionDescription),
                GroupDescription = T(v.GroupDescription),
                IndustryGroupDescription = T(v.IndustryGroupDescription),
                IndustryDescription = T(v.IndustryDescription),
                DetailedDescription = T(v.DetailedDescription)
            };
            return new()
            {
                CoreBusinessActivity = T(v.CoreBusinessActivity),
                BusinessActivities = T(v.BusinessActivities),
                Codes = (v.Codes ?? new()).Where(x => x is not null && (!string.IsNullOrWhiteSpace(x.Code) || !string.IsNullOrWhiteSpace(x.Description)))
                .Select(x => new ReportEditHsnRow { GstIn = T(x.GstIn)?.ToUpperInvariant(), Type = T(x.Type)?.ToUpperInvariant(), Code = T(x.Code), Description = T(x.Description) }).ToList()
            };
        }
    }
}
