using Microsoft.Extensions.Logging;
using PeerPulse.Web.Models.Reports;
using PeerPulse.Web.Models.Subscriptions;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace PeerPulse.Web.Services;

public sealed class ReportPolicyService
{
    private readonly ReportAccessStore _store;
    private readonly ILogger<ReportPolicyService> _logger;
    private int _user; private ReportPlanPolicy? _cached;
    private readonly HashSet<(int User, Guid Draft)> _validatedSelections = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public ReportPolicyService(ReportAccessStore store, ILogger<ReportPolicyService> logger)
    { _store = store; _logger = logger; }
    public async Task<ReportPlanPolicy> GetAsync(int user, CancellationToken ct)
    {
        if (_cached is not null && _user == user) return _cached;
        var sets = await _store.ReadAsync("dbo.ReportPlanPolicy_Read", ct, ReportAccessStore.P("@UserId", SqlDbType.Int, user));
        if (sets.Count != 1 || sets[0].Count != 1) throw new InvalidDataException("Invalid report policy response.");
        var r = sets[0][0];
        foreach (var name in new[]{"CanViewCompanyIdentifiers","CanViewCompanyContacts","CanViewDirectorPersonal","CanViewDirectorContacts",
   "CanViewEpfDetails","CanViewFilingDocuments","CanViewWebSocial","CanViewDirectors","CanViewCharges","CanViewEmployment","CanViewFinancials","CanViewFilingStatus","CanViewDirectorBasics","CanViewHsnDetails"})
            if (!r.TryGetValue(name, out var value) || value is null || value is DBNull)
                throw new InvalidDataException($"dbo.ReportPlanPolicy_Read did not return a value for {name}. Run the entire 10_RebuildReportPermissions.sql file in the application's database.");
        var policy = new ReportPlanPolicy()
        {
            UserSubscriptionId = ReportAccessStore.Number(r, "UserSubscriptionId"),
            PlanId = (int)ReportAccessStore.Number(r, "PlanId"),
            PlanCode = ReportAccessStore.Text(r, "PlanCode"),
            DocumentDownloadLimit = (int)ReportAccessStore.Number(r, "DocumentDownloadLimit"),
            PeerLimit = (int)ReportAccessStore.Number(r, "PeerLimit"),
            DailySearchLimit = (int)ReportAccessStore.Number(r, "DailySearchLimit"),
            CanViewCompanyIdentifiers = ReportAccessStore.Flag(r, "CanViewCompanyIdentifiers"),
            CanViewCompanyContacts = ReportAccessStore.Flag(r, "CanViewCompanyContacts"),
            CanViewDirectorPersonal = ReportAccessStore.Flag(r, "CanViewDirectorPersonal"),
            CanViewDirectorContacts = ReportAccessStore.Flag(r, "CanViewDirectorContacts"),
            CanViewEpfDetails = ReportAccessStore.Flag(r, "CanViewEpfDetails"),
            CanViewFilingDocuments = ReportAccessStore.Flag(r, "CanViewFilingDocuments"),
            CanViewWebSocial = ReportAccessStore.Flag(r, "CanViewWebSocial"),
            CanViewDirectors = ReportAccessStore.Flag(r, "CanViewDirectors"),
            CanViewCharges = ReportAccessStore.Flag(r, "CanViewCharges"),
            CanViewEmployment = ReportAccessStore.Flag(r, "CanViewEmployment"),
            CanViewFinancials = ReportAccessStore.Flag(r, "CanViewFinancials"),
            CanViewFilingStatus = ReportAccessStore.Flag(r, "CanViewFilingStatus"),
            CanViewDirectorBasics = ReportAccessStore.Flag(r, "CanViewDirectorBasics"),
            CanViewHsnDetails = ReportAccessStore.Flag(r, "CanViewHsnDetails")
        };
        if (policy.UserSubscriptionId <= 0 || policy.PlanId <= 0 || string.IsNullOrWhiteSpace(policy.PlanCode) || policy.DocumentDownloadLimit < 0)
            throw new InvalidDataException("The report policy is missing a valid subscription, plan or download limit.");
        _logger.LogInformation("Effective report policy: plan {PlanCode}, filing dates {FilingStatus}, web {WebSocial}, employment {Employment}, EPF {EpfDetails}, PDFs {FilingDocuments}, per-PDF limit {DownloadLimit}",
         policy.PlanCode, policy.CanViewFilingStatus, policy.CanViewWebSocial, policy.CanViewEmployment, policy.CanViewEpfDetails, policy.CanViewFilingDocuments, policy.DocumentDownloadLimit);
        if (policy.PeerLimit <= 0 || policy.DailySearchLimit < 0) throw new InvalidDataException("Report peer/search limits are not configured. Run 10_RebuildReportPermissions.sql.");
        _user = user; _cached = policy; return policy;
    }
    public async Task AssertSelectionAsync(int user, Guid draft, CancellationToken ct)
    {
        if (_validatedSelections.Contains((user, draft))) return;
        await _store.ReadAsync("dbo.ReportSelectionLimit_Assert", ct,
         ReportAccessStore.P("@UserId", SqlDbType.Int, user), ReportAccessStore.P("@DraftId", SqlDbType.UniqueIdentifier, draft));
        _validatedSelections.Add((user, draft));
    }
    private static readonly HashSet<string> SafeMaster = new(("CompanyID,CompanyCIN,CompanyCin,CompanyName,LLPIN,LLPName,CompanyDateOfInc,CompanyRocCity,CompanyRegNumber,CompanyCategoryID,CompanyCategory,CompanySubCategoryID,CompanySubCategory,CompanyClassName,CompanyClass,StatusName,CompanyMcaStatus,ListingType,CompanyAuthCapital,CompanyPaidUpCapital,CompanyFullAddress,CompanyRegisteredAddress,CompanyAddressLine1,CompanyAddressLine2,CompanyRegState,CompanyRegCity,CompanyRegPinCode,CompanyCountry,Country,CompanyDistrict,CompanyAddressType,CompanyOfficeType,CompanyAddressActiveStatus,CompanyLastAgmDate,CompanyLastBsDate,CompanyListing,NumberOfMembers,IndustryShortName,IndustryCode,CompanyNicCode,CompanyNicClass,CompanyNicSubClass,CompanyMcaIndustryGroup,CompanyMcaIndustryDivision,CompanyMcaIndustrySection,CompanyMcaIndustry,CompanyMcaIndustryDescription,CompanyMcaIndustryDetailedDescription,ActiveCompliance,SmallCompanyFlag,SmallLLPFlag,CompanyType,CompanyOrigin,StatusUnderCIRP,PresentFilingStatusForLast2Years,GSTIN,GSTRegistrationsJson,GSTIndustryJson,BalanceSheetFilingsJson,AnnualReturnFilingsJson,TradeName,GSTLegalName,GSTStatus,GSTRegistrationDate,GSTCancellationDate,GSTLastUpdatedDateTime,CompanyWebSite,LastUpdatedDateTime,DirectorUpdated,ChargesUpdated,FinancialUpdated,DocumentsUpdated,ITCCode,ITCDescription").Split(','), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Contacts = new(["CompanyEmail", "CompanyPhone", "CompanyBookAddress", "email", "mobileNo", "Phone", "ContactNo", "DirectorEmail", "DirectorContactNo", "EMailID", "ResdAddress", "DirectorPresentAddress", "DirectorPresentCity", "DirectorPresentState", "DirectorPermanentAddress", "DirectorPermanentCity", "DirectorPermanentState"], StringComparer.OrdinalIgnoreCase);
    private static bool Tax(string k) => k.Equals("PAN", StringComparison.OrdinalIgnoreCase) || k.EndsWith("PAN", StringComparison.OrdinalIgnoreCase) || k.EndsWith("TAN", StringComparison.OrdinalIgnoreCase) || k.EndsWith("PANNumber", StringComparison.OrdinalIgnoreCase) || k.Equals("PanDetails", StringComparison.OrdinalIgnoreCase);
    private static JsonNode? Property(JsonObject? value, string name)
    {
        if (value is null) return null;
        foreach (var entry in value)
            if (entry.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return entry.Value;
        return null;
    }
    public JsonElement Filter(JsonElement summary, ReportPlanPolicy policy)
    {
        var root = JsonNode.Parse(summary.GetRawText()) as JsonObject ?? throw new InvalidDataException("Report summary must be an object.");
        // Basic director access is a separate, server-projected allowlist.
        if (policy.CanViewDirectorBasics && !policy.CanViewDirectors)
        {
            var directors = Property(root, "DirectorSignatoryMasterSummary") as JsonObject;
            JsonArray Basics(string section)
            {
                var rows = Property(Property(directors, section) as JsonObject, "Director") as JsonArray;
                var basic = new JsonArray();
                if (rows is not null) foreach (var row in rows.OfType<JsonObject>())
                    basic.Add(new JsonObject
                    {
                        ["DirectorName"] = Property(row, "DirectorName")?.DeepClone(),
                        ["DirectorDesignation"] = Property(row, "DirectorDesignation")?.DeepClone(),
                        ["DirectorDateOfAppnt"] = Property(row, "DirectorDateOfAppnt")?.DeepClone()
                    });
                return basic;
            }
            root["DirectorBasicSummary"] = new JsonObject
            {
                ["Current"] = Basics("DirectorCurrentMasterSummary"),
                ["Past"] = Basics("DirectorPastMasterSummary")
            };
        }
        // Only declared, entitled report sections are allowed into the returned payload.
        var allowedRoots = new HashSet<string>(new[] { "CompanyMasterSummary", "LLPMasterSummary" }, StringComparer.OrdinalIgnoreCase);
        if (policy.CanViewWebSocial) allowedRoots.UnionWith(new[] { "WebSocialMedia", "WebSocialMediaSummary", "WebSocialLinks" });
        if (policy.CanViewDirectorBasics) allowedRoots.Add("DirectorBasicSummary");
        if (policy.CanViewDirectors) allowedRoots.UnionWith(new[] { "DirectorSignatoryMasterSummary", "DirectorsSummary" });
        if (policy.CanViewCharges) allowedRoots.UnionWith(new[] { "ChargesMasterSummary", "ChargesSummary" });
        if (policy.CanViewFinancials) allowedRoots.UnionWith(new[] { "FinancialsSummary", "FinancialSummary" });
        if (policy.CanViewEmployment) allowedRoots.Add("EmployeeAndEstablishmentSummary");
        foreach (var key in root.Select(x => x.Key).ToArray()) if (!allowedRoots.Contains(key)) root.Remove(key);
        var epfKey = root.Select(x => x.Key).FirstOrDefault(x => x.Equals("EmployeeAndEstablishmentSummary", StringComparison.OrdinalIgnoreCase));
        if (policy.CanViewEmployment && !policy.CanViewEpfDetails && epfKey is not null && root[epfKey] is JsonObject epf)
        {
            var establishments = epf["EstablishmentMaster"]?["Establishment"] as JsonArray;
            var monthly = epf["EmployeeTrend"]?["EmployeeMonthWise"] as JsonArray;
            var latest = monthly?.FirstOrDefault() as JsonObject;
            root[epfKey] = new JsonObject
            {
                ["DetailsLocked"] = true,
                ["PublicAggregate"] = new JsonObject
                {
                    ["EstablishmentCount"] = establishments is null ? null : JsonValue.Create(establishments.Count),
                    ["LatestReportedEmployeeCount"] = latest?["EpfEmployeeCountTotal"]?.DeepClone(),
                    ["LatestReportedMonth"] = latest?["WagesMonth"]?.DeepClone()
                }
            };
        }
        void Walk(JsonNode? node, string path)
        {
            if (node is JsonArray a) { foreach (var n in a) Walk(n, path); return; }
            if (node is not JsonObject o) return;
            foreach (var pair in o.ToArray())
            {
                string k = pair.Key; bool director = path.StartsWith("DirectorSignatoryMasterSummary", StringComparison.OrdinalIgnoreCase);
                bool master = path.Equals("CompanyMasterSummary", StringComparison.OrdinalIgnoreCase) || path.Equals("LLPMasterSummary", StringComparison.OrdinalIgnoreCase);
                if (master && (!policy.CanViewCompanyIdentifiers || !policy.CanViewCompanyContacts) && !SafeMaster.Contains(k) && !Tax(k) && !Contacts.Contains(k)) { o.Remove(k); continue; }
                if (master && !policy.CanViewHsnDetails && k.Equals("GSTIndustryJson", StringComparison.OrdinalIgnoreCase))
                {
                    var original = o[k];
                    var industry = original as JsonObject;
                    if (original is JsonValue raw && raw.TryGetValue<string>(out var jsonText) && !string.IsNullOrWhiteSpace(jsonText))
                        industry = JsonNode.Parse(jsonText) as JsonObject;
                    if (industry is not null)
                    {
                        var codes = new JsonArray();
                        if (Property(industry, "sacHsnCodes") is JsonArray rows) foreach (var code in rows.OfType<JsonObject>())
                            codes.Add(new JsonObject
                            {
                                ["code"] = Property(code, "code")?.DeepClone(),
                                ["type"] = Property(code, "type")?.DeepClone(),
                                ["sourceType"] = Property(code, "sourceType")?.DeepClone()
                            });
                        var safeIndustry = new JsonObject
                        {
                            ["natureOfCoreBusinessActivity"] = Property(industry, "natureOfCoreBusinessActivity")?.DeepClone(),
                            ["natureOfBusinessActivities"] = Property(industry, "natureOfBusinessActivities")?.DeepClone(),
                            ["sacHsnCodes"] = codes
                        };
                        o[k] = original is JsonValue ? JsonValue.Create(safeIndustry.ToJsonString(Json)) : safeIndustry;
                    }
                    else o[k] = null;
                    continue;
                }
                if (master && !policy.CanViewWebSocial && (k.Equals("CompanyWebSite", StringComparison.OrdinalIgnoreCase) || k.Equals("CompanySite", StringComparison.OrdinalIgnoreCase) || k.Equals("Website", StringComparison.OrdinalIgnoreCase))) { o.Remove(k); continue; }
                if (master && !policy.CanViewFilingStatus && (k.Equals("BalanceSheetFilingsJson", StringComparison.OrdinalIgnoreCase) || k.Equals("AnnualReturnFilingsJson", StringComparison.OrdinalIgnoreCase))) { o.Remove(k); continue; }
                if (Tax(k) && (director ? !policy.CanViewDirectorPersonal : !policy.CanViewCompanyIdentifiers)) { o[k] = null; continue; }
                if (director && !policy.CanViewDirectorPersonal && (k.Equals("DirectorDateOfBirth", StringComparison.OrdinalIgnoreCase) || k.Equals("DateOfBirth", StringComparison.OrdinalIgnoreCase))) { o[k] = null; continue; }
                if (Contacts.Contains(k) && (director ? !policy.CanViewDirectorContacts : !policy.CanViewCompanyContacts)) { o[k] = null; continue; }
                if (!policy.CanViewCompanyIdentifiers && k.Equals("gstin", StringComparison.OrdinalIgnoreCase)) { var raw = o[k]?.ToString() ?? ""; o[k] = raw.Length == 15 ? raw[..2] + "**********" + raw[^3..] : "Locked"; continue; }
                if (!policy.CanViewFilingDocuments && k.Equals("fileName", StringComparison.OrdinalIgnoreCase)) { o[k] = null; continue; }
                if (k.EndsWith("Json", StringComparison.OrdinalIgnoreCase) && o[k] is JsonValue j && j.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                { var embedded = JsonNode.Parse(text); Walk(embedded, path + "/" + k); o[k] = embedded?.ToJsonString(Json); continue; }
                Walk(o[k], path.Length == 0 ? k : path + "/" + k);
            }
        }
        Walk(root, ""); root["ReportAccess"] = JsonSerializer.SerializeToNode(policy, Json);
        return JsonSerializer.SerializeToElement(root, Json);
    }
    public JsonElement FilterSelection(JsonElement data, ReportPlanPolicy policy)
    {
        var node = JsonNode.Parse(data.GetRawText());
        void Visit(JsonNode? n)
        {
            if (n is JsonArray a) { foreach (var x in a) Visit(x); }
            else if (n is JsonObject o) foreach (var kv in o.ToArray())
            {
                if (!policy.CanViewCompanyIdentifiers && Tax(kv.Key)) o[kv.Key] = null; else Visit(kv.Value);
            }
        }
        Visit(node); return JsonSerializer.SerializeToElement(node, Json);
    }
}
