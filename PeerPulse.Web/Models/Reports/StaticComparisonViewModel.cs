using PeerPulse.Web.Models.Subscriptions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PeerPulse.Web.Models.Reports;

public sealed record StaticReportPreferences(string currency, string financialFormat, decimal exchangeRate);
public sealed record StaticWeb(string website, string title, string description, string linkedin,
    string facebook, string twitter, string instagram, string youtube, string lastUpdated);
public sealed record StaticKyc(string cin, string pan, string tan, List<string> gstins,
    List<string> establishmentNos, string esic, string lin, string startupRegNo, string msmeRegNo);
public sealed record StaticChargeStats(int openCount, decimal totalOpenAmount,
    decimal avgOpenAmount, decimal avgAgeYears);
public sealed record StaticEmployeeColumn(StaticPeer peer, string type, string cin);
public sealed record StaticFilingCell(string status, string label);
public sealed record StaticDirectorBasicRow(string Name, string Designation, string AppointmentDate);

public sealed class StaticComparisonViewModel
{
    // GST jurisdiction names, including historical codes. Unknown values stay visible.
    private static string GstStateName(string code) => code.TrimStart('0') switch
    {
        "1" => "Jammu and Kashmir",
        "2" => "Himachal Pradesh",
        "3" => "Punjab",
        "4" => "Chandigarh",
        "5" => "Uttarakhand",
        "6" => "Haryana",
        "7" => "Delhi",
        "8" => "Rajasthan",
        "9" => "Uttar Pradesh",
        "10" => "Bihar",
        "11" => "Sikkim",
        "12" => "Arunachal Pradesh",
        "13" => "Nagaland",
        "14" => "Manipur",
        "15" => "Mizoram",
        "16" => "Tripura",
        "17" => "Meghalaya",
        "18" => "Assam",
        "19" => "West Bengal",
        "20" => "Jharkhand",
        "21" => "Odisha",
        "22" => "Chhattisgarh",
        "23" => "Madhya Pradesh",
        "24" => "Gujarat",
        "25" => "Daman and Diu (historical)",
        "26" => "Dadra and Nagar Haveli and Daman and Diu",
        "27" => "Maharashtra",
        "28" => "Andhra Pradesh (historical)",
        "29" => "Karnataka",
        "30" => "Goa",
        "31" => "Lakshadweep",
        "32" => "Kerala",
        "33" => "Tamil Nadu",
        "34" => "Puducherry",
        "35" => "Andaman and Nicobar Islands",
        "36" => "Telangana",
        "37" => "Andhra Pradesh",
        "38" => "Ladakh",
        "97" => "Other territory",
        "99" => "Centre jurisdiction",
        _ => string.IsNullOrWhiteSpace(code) ? "—" : "Code " + code
    };

    public ReportPlanPolicy Access { get; private set; } = new();
    public Dictionary<long, ReportDocumentRow> DocumentStatuses { get; } = new();
    public ComparisonPageViewModel Source { get; }
    public List<StaticPeer> selectedPeers { get; } = new();
    public StaticReportPreferences preferences { get; }
    public string selectedFinancialYear { get; }
    private readonly Dictionary<string, StaticWeb> _web = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<StaticDirectorBasicRow>> _basicCurrent = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<StaticDirectorBasicRow>> _basicPast = new(StringComparer.Ordinal);
    public IReadOnlyList<StaticDirectorBasicRow> GetBasicDirectors(StaticPeer peer, bool current)
    {
        var source = current ? _basicCurrent : _basicPast;
        if (source.TryGetValue(peer.id, out var rows)) return rows;
        return Array.Empty<StaticDirectorBasicRow>();
    }
    private readonly DateTime _today = DateTime.UtcNow.Date;

    public StaticComparisonViewModel(ComparisonPageViewModel source,
        StaticReportPreferences preferences, string? financialYear = null)
    {
        Source = source;
        if (preferences.exchangeRate <= 0 || preferences.currency is not ("INR" or "USD") ||
            preferences.financialFormat is not ("absolute" or "thousands" or "lakhs" or "crores"))
            throw new InvalidDataException("The saved report preferences are invalid.");
        this.preferences = preferences;
        foreach (var item in source.Items.Where(i => i.Report is not null))
        {
            var report = item.Report!;
            var summary = report.InstaSummary;
            // Missing flags are a deployment/contract error, not a plan restriction.
            var policy = summary.ValueKind == JsonValueKind.Object
                ? summary.EnumerateObject().FirstOrDefault(x => x.Name.Equals("ReportAccess", StringComparison.OrdinalIgnoreCase)).Value
                : default;
            if (policy.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("ReportAccess is missing. Deploy the matching PeerComparisonService and ReportPolicyService; the server must attach the database policy before rendering.");
            var fields = policy.EnumerateObject().ToDictionary(x => x.Name, x => x.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var flag in typeof(ReportPlanPolicy).GetProperties().Where(x => x.PropertyType == typeof(bool)))
                if (!fields.TryGetValue(flag.Name, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException($"ReportAccess.{flag.Name} is missing or invalid. Update ReportPlanPolicy_Read and the matching policy service; do not substitute a locked plan.");
            var effectivePolicy = JsonSerializer.Deserialize<ReportPlanPolicy>(policy.GetRawText(), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("ReportAccess could not be read.");
            if (effectivePolicy.UserSubscriptionId <= 0 || effectivePolicy.PlanId <= 0 || string.IsNullOrWhiteSpace(effectivePolicy.PlanCode) || effectivePolicy.DocumentDownloadLimit < 0)
                throw new InvalidDataException("ReportAccess does not identify an active subscription and plan.");
            if (selectedPeers.Count > 0 && Access != effectivePolicy)
                throw new InvalidDataException("Report items contain different access policies. Reload the report after checking the current subscription.");
            Access = effectivePolicy;
            var profile = P(summary, "CompanyMasterSummary");
            if (profile.ValueKind != JsonValueKind.Object) profile = P(summary, "LLPMasterSummary");
            var p = new StaticPeer
            {
                id = report.Identifier,
                cin = report.Identifier,
                company = S(profile, "CompanyName", item.Label),
                tradeName = S(profile, "TradeName"),
                pan = S(profile, "CompanyPan"),
                tan = S(profile, "CompanyTAN"),
                gstin = S(profile, "GSTIN"),
                companyEmail = S(profile, "CompanyEmail"),
                companyPhone = S(profile, "CompanyPhone"),
                state = S(profile, "CompanyRegState"),
                CompanyStatusID = S(profile, "CompanyMcaStatus", S(profile, "StatusName", "Unavailable")),
                ActiveCompliance = S(profile, "ActiveCompliance", "Unavailable"),
                whetherListedOrNot = S(profile, "ListingType", "Unavailable"),
                smallCompanyFlag = FlagText(S(profile, "SmallCompanyFlag", S(profile, "IsSmallCompanyFlag"))),
                smallLLPFlag = FlagText(S(profile, "SmallLLPFlag", S(profile, "IsSmallLLPFlag"))),
                companyType = S(profile, "CompanyType", report.EntityType == "llp" ? "LLP" : "Company"),
                classOfCompany = S(profile, "CompanyClass", S(profile, "CompanyClassName", "Unavailable")),
                companyCategory = S(profile, "CompanyCategory", "—"),
                companySubcategory = S(profile, "CompanySubCategory", "—"),
                dateOfIncorporation = DateText(S(profile, "CompanyDateOfInc")),
                dateOfLastAGM = DateText(S(profile, "CompanyLastAgmDate")),
                balanceSheetDate = DateText(S(profile, "CompanyLastBsDate")),
                authorisedCapital = N(profile, "CompanyAuthCapital"),
                paidUpCapital = N(profile, "CompanyPaidUpCapital")
            };
            var inc = ParseDate(p.dateOfIncorporation);
            p.age = inc is null ? "—" : $"{Years(inc.Value):0.0} years";
            p.paidUpRatio = p.authorisedCapital is > 0 && p.paidUpCapital is not null
                ? (100 * p.paidUpCapital.Value / p.authorisedCapital.Value).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
            p.nic.code = S(profile, "IndustryCode", "—");
            p.nic.mainDivision = S(profile, "CompanyNicCode").Length >= 2 ? S(profile, "CompanyNicCode")[..2] : report.EntityType == "company" && report.Identifier.Length >= 3 ? report.Identifier.Substring(1, 2) : "—";
            p.nic.mainDivisionDescription = S(profile, "CompanyMcaIndustryDivision", "—");
            p.nic.mainGroupDescription = S(profile, "CompanyMcaIndustryGroup", "—");
            p.nic.industryGroupDescription = S(profile, "CompanyMcaIndustry", "—");
            p.nic.industryDescription = S(profile, "CompanyMcaIndustryDescription", "—");
            p.nic.detailedDescription = S(profile, "CompanyMcaIndustryDetailedDescription", "—");
            p.itc.itcCode = S(profile, "ITCCode", "—");
            p.itc.description = S(profile, "ITCDescription", "—");
            // These require a confirmed GST industry source; absence stays unknown.
            var gstIndustry = ReadObject(profile, "GSTIndustryJson");
            p.gstin_industry.natureOfCoreBusinessActivity = UniqueActivities(S(gstIndustry, "natureOfCoreBusinessActivity"));
            foreach (var activity in A(gstIndustry, "natureOfBusinessActivities"))
                p.gstin_industry.natureOfBusinessActivities.Add(new()
                { activity = activity.ValueKind == JsonValueKind.String ? activity.GetString() ?? "" : S(activity, "activity") });
            foreach (var hsn in A(gstIndustry, "sacHsnCodes"))
                p.gstin_industry.sacHsnCodes.Add(new() { code = S(hsn, "code"), description = S(hsn, "description"), gstin = S(hsn, "gstin"), type = S(hsn, "sourceType", S(hsn, "type")) });
            NormalizeGstIndustry(p);
            p.mcaAddress = new StaticPeerMcaAddress
            {
                cin = p.cin,
                addressType = S(profile, "CompanyAddressType", "Registered office"),
                isActive = AddressStatus(S(profile, "CompanyAddressActiveStatus")),
                streetAddress = S(profile, "CompanyFullAddress", S(profile, "CompanyRegisteredAddress", "—")),
                city = S(profile, "CompanyRegCity", "—"),
                state = S(profile, "CompanyRegState", "—"),
                pinCode = S(profile, "CompanyRegPinCode", "—"),
                country = S(profile, "CompanyCountry", S(profile, "Country", "—"))
            };
            foreach (var gst in ReadRows(profile, "GSTRegistrationsJson"))
            {
                var code = S(gst, "stateCode");
                var parts = new[] { S(gst, "addrBno"), S(gst, "addrBnm"), S(gst, "addrFlno"),
                    S(gst, "addrSt"), S(gst, "addrLoc"), S(gst, "locality"), S(gst, "landMark") };
                var address = new StaticPeerGstAddress
                {
                    gstn = S(gst, "gstin", "—"),
                    addressType = S(gst, "addressType", "GST registration address"),
                    isActive = GstStatus(S(gst, "status")),
                    streetAddress = FirstSource(S(gst, "fullAddress"), S(gst, "principalPlaceOfBusiness"), string.Join(", ", parts.Select(CleanSource).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))),
                    city = S(gst, "city", "—"),
                    state = S(gst, "stateName", S(gst, "state", GstStateName(code))),
                    pinCode = S(gst, "addrPncd"),
                    country = S(gst, "country", "India"),
                    district = FirstSource(S(gst, "addrDst")),
                    locality = FirstSource(S(gst, "addrLoc"), S(gst, "locality")),
                    businessType = FirstSource(S(gst, "NatureOfCoreBusinessActivity"), S(gst, "natureOfCoreBusinessActivity"), S(gst, "busType")),
                    registrationDate = DateText(S(gst, "dtReg")),
                    cancellationDate = DateText(S(gst, "dtDReg"))
                };
                PopulateGstLocation(address);
                p.gstAddresses.Add(address);
            }
            if (p.gstAddresses.Count == 0 && !string.IsNullOrWhiteSpace(p.gstin))
                p.gstAddresses.Add(new StaticPeerGstAddress
                {
                    gstn = p.gstin,
                    addressType = "GST registration address",
                    isActive = GstStatus(S(profile, "GSTStatus")),
                    streetAddress = "—",
                    city = "—",
                    state = "—",
                    pinCode = "—",
                    country = "—",
                    district = "—",
                    locality = "—",
                    businessType = "—",
                    registrationDate = "—",
                    cancellationDate = "—"
                });
            p.gstAddress = p.gstAddresses.FirstOrDefault() ?? new StaticPeerGstAddress();
            foreach (var filing in ReadRows(profile, "BalanceSheetFilingsJson"))
            {
                var year = S(filing, "financialYear").Trim();
                if (string.IsNullOrWhiteSpace(year) && LongValue(filing, "documentId") is null) continue;
                p.balanceSheetFilings.Add(new()
                {
                    financialYear = year,
                    dataOfFilling = DateText(S(filing, "filingDate", S(filing, "dataOfFilling"))),
                    status = S(filing, "status", "unknown"),
                    documentId = LongValue(filing, "documentId"),
                    formType = S(filing, "formType"),
                    fileName = S(filing, "fileName"),
                    documentAvailable = BoolValue(filing, "documentAvailable"),
                    source = S(filing, "source")
                });
            }
            foreach (var filing in ReadRows(profile, "AnnualReturnFilingsJson"))
            {
                var year = S(filing, "financialYear").Trim();
                if (string.IsNullOrWhiteSpace(year) && LongValue(filing, "documentId") is null) continue;
                p.annualReturnFilings.Add(new()
                {
                    financialYear = year,
                    dataOfFilling = DateText(S(filing, "filingDate", S(filing, "dataOfFilling"))),
                    status = S(filing, "status", "unknown"),
                    documentId = LongValue(filing, "documentId"),
                    formType = S(filing, "formType"),
                    fileName = S(filing, "fileName"),
                    documentAvailable = BoolValue(filing, "documentAvailable"),
                    source = S(filing, "source")
                });
            }
            var basics = P(summary, "DirectorBasicSummary");
            foreach (var current in new[] { true, false })
            {
                var basicRows = A(basics, current ? "Current" : "Past")
                    .Select(d => new StaticDirectorBasicRow(S(d, "DirectorName"), S(d, "DirectorDesignation"), DateText(S(d, "DirectorDateOfAppnt"))))
                    .Distinct().ToList();
                (current ? _basicCurrent : _basicPast)[p.id] = basicRows;
            }
            var ds = P(summary, "DirectorSignatoryMasterSummary");
            foreach (var d in A(P(ds, "DirectorCurrentMasterSummary"), "Director")) p.directors.Add(MapDirector(d, p, ds, true));
            foreach (var d in A(P(ds, "DirectorPastMasterSummary"), "Director")) p.pastDirectors.Add(MapDirector(d, p, ds, false));
            p.directors = UniqueDirectors(p.directors); p.pastDirectors = UniqueDirectors(p.pastDirectors);
            foreach (var c in A(P(P(summary, "ChargesMasterSummary"), "OpenChargesMasterSummary"), "Charge"))
            {
                var date = ParseDate(S(c, "ChargeDateOfCreation"));
                p.charges.Add(new StaticPeerChargesItem
                {
                    chargeId = S(c, "ChargeID"),
                    holderName = S(c, "ChargeHolderName"),
                    amount = N(c, "ChargeAmount"),
                    status = "Open",
                    creationDate = DateText(S(c, "ChargeDateOfCreation")),
                    ageYears = date is null ? null : Years(date.Value)
                });
            }
            foreach (var f in A(P(summary, "FinancialsSummary"), "FinancialsYearWise"))
                p.financials.Add(new StaticPeerFinancialsItem
                {
                    financialYear = S(f, "FinancialYear"),
                    paidUpCapital = N(f, "PaidUpCapital"),
                    netWorth = N(f, "NetWorth"),
                    totalIncome = N(f, "TotalIncome"),
                    totalExpense = N(f, "TotalExpense"),
                    profitBeforeTax = N(f, "ProfitBeforeTax"),
                    incomeTax = N(f, "IncomeTax"),
                    profitAfterTax = N(f, "ProfitAfterTax")
                });
            p.financials = p.financials.OrderByDescending(f => f.financialYear, StringComparer.Ordinal).ToList();

            var epf = P(summary, "EmployeeAndEstablishmentSummary");
            var aggregate = P(epf, "PublicAggregate"); p.publicEmployeeCount = N(aggregate, "LatestReportedEmployeeCount");
            p.publicEstablishmentCount = N(aggregate, "EstablishmentCount") is decimal ec ? (int)ec : null;
            p.publicEmployeeMonth = S(aggregate, "LatestReportedMonth");
            var em = P(epf, "EstablishmentMaster");
            foreach (var e in A(em, "Establishment"))
                p.establishments.Add(new StaticPeerEstablishmentsItem
                {
                    code = S(e, "EstablishmentCode"),
                    name = S(e, "EstablishmentName"),
                    address = S(e, "EstablishmentAddress"),
                    city = S(e, "EstablishmentCity"),
                    pin = S(e, "EstablishmentPINCode"),
                    district = S(e, "EstablishmentDistrict"),
                    state = S(e, "EstablishmentState"),
                    country = S(e, "EstablishmentCountry"),
                    status = S(e, "EstablishmentStatus"),
                    regStatus = S(e, "EstablishmentRegStatus"),
                    primaryBusinessActivity = S(e, "EstablishmentPrimaryBusinessActivity"),
                    ownershipType = S(e, "Ownershiptype"),
                    dateOfSetup = DateText(S(e, "DateofSetupofEstablishment"))
                });
            foreach (var e in A(em, "EstablishmentStatus"))
                p.establishmentStatus.Add(new StaticPeerEstablishmentStatusItem
                {
                    pfExemptionStatus = S(e, "PFExemtpionStatus"),
                    pensionExemptionStatus = S(e, "PensionExemtpionStatus"),
                    edliExemptionStatus = S(e, "EDLIExemtpionStatus"),
                    workingStatus = S(e, "WorkingStatus"),
                    coverageSection = S(e, "CoverageSection"),
                    sectionDescription = S(e, "SectionDescription"),
                    actionableStatus = S(e, "ActionableStatus"),
                    dateOfCoverage = DateText(S(e, "DateofCoverage")),
                    panStatus = S(e, "PANStatus")
                });
            foreach (var e in A(em, "AdditioanlInfo"))
                p.additionalInfo.Add(new StaticPeerAdditionalInfoItem
                {
                    establishmentId = S(e, "EstablishmentID"),
                    cin = S(e, "CIN"),
                    esic = S(e, "ESIC"),
                    linCode = S(e, "LINCode"),
                    startupOrderNo = S(e, "StartupOrderNo"),
                    startupOrderDate = DateText(S(e, "StartupOrderDate")),
                    msmeOrderNo = S(e, "MSMEOrderNo")
                });
            foreach (var e in A(P(epf, "EmployeeTrend"), "EmployeeMonthWise"))
                p.employees.Add(new StaticPeerEmployeesItem
                {
                    month = S(e, "WagesMonth").ToUpperInvariant(),
                    employeeCount = N(e, "EpfEmployeeCountTotal"),
                    pfAmount = N(e, "EpfAmountPaidTotal")
                });
            p.employees = p.employees.OrderByDescending(e => MonthKey(e.month)).ToList();

            var w = P(summary, "WebSocialMedia");
            _web[p.cin] = new StaticWeb(SafeUrl(S(w, "Website", S(profile, "CompanyWebSite"))),
                S(w, "WebsiteTitle"), S(w, "WebsiteDescription"), SafeUrl(S(w, "LinkedInURL")),
                SafeUrl(S(w, "FacebookURL")), SafeUrl(S(w, "TwitterURL")), SafeUrl(S(w, "InstagramURL")),
                SafeUrl(S(w, "YouTubeURL")), DateText(S(w, "LastUpdatedDateTime")));
            selectedPeers.Add(p);
        }
        var available = getAvailableFinancialYears();
        selectedFinancialYear = financialYear is not null && available.Contains(financialYear)
            ? financialYear : available.FirstOrDefault() ?? "Unavailable";
    }

    private readonly HashSet<string> _edited = new(StringComparer.Ordinal);
    public bool HasReportEdit(StaticPeer peer, string section) => _edited.Contains(peer.id + ":" + section);
    public int GetEditablePeerId(StaticPeer peer) => Source.Items.FirstOrDefault(x =>
        x.Report?.EntityType == "company" && x.Report.Identifier == peer.id)?.Report?.PeerId ?? 0;
    public void ApplyReportEdits(IEnumerable<StoredReportEdit> edits)
    {
        foreach (var edit in edits.Where(x => x.Values is not null))
        {
            if (edit.Section == "web" && !Access.CanViewWebSocial) continue;
            var report = Source.Items.FirstOrDefault(x => x.Report?.PeerId == edit.PeerId)?.Report;
            var peer = selectedPeers.FirstOrDefault(x => x.id == report?.Identifier);
            if (peer is null) continue;
            var v = edit.Values!;
            if (edit.Section == "web")
                _web[peer.cin] = new StaticWeb(SafeUrl(v.Website ?? ""), v.Title ?? "", v.Description ?? "",
                    SafeUrl(v.LinkedIn ?? ""), SafeUrl(v.Facebook ?? ""), SafeUrl(v.Twitter ?? ""),
                    SafeUrl(v.Instagram ?? ""), SafeUrl(v.YouTube ?? ""), edit.UpdatedAtUtc.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture));
            if (edit.Section == "industry")
            {
                peer.nic.code = Or(v.IndustryCode, "—");
                peer.nic.mainDivision = v.IndustryCode?.Length >= 2 ? v.IndustryCode[..2] : "—";
                peer.nic.mainDivisionDescription = Or(v.DivisionDescription, "—");
                peer.nic.mainGroupDescription = Or(v.GroupDescription, "—");
                peer.nic.industryGroupDescription = Or(v.IndustryGroupDescription, "—");
                peer.nic.industryDescription = Or(v.IndustryDescription, "—");
                peer.nic.detailedDescription = Or(v.DetailedDescription, "—");
            }
            if (edit.Section == "hsn" && Access.CanViewCompanyIdentifiers && Access.CanViewHsnDetails)
            {
                peer.gstin_industry.natureOfCoreBusinessActivity = Or(v.CoreBusinessActivity, "Unavailable");
                peer.gstin_industry.natureOfBusinessActivities = (v.BusinessActivities ?? "")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(x => new StaticPeerGstinIndustryNatureOfBusinessActivitiesItem { activity = x }).ToList();
                peer.gstin_industry.sacHsnCodes = (v.Codes ?? new()).Select(x =>
                    new StaticPeerGstinIndustrySacHsnCodesItem { gstin = x.GstIn ?? "", type = x.Type ?? "", code = x.Code ?? "", description = x.Description ?? "" }).ToList();
            }
            NormalizeGstIndustry(peer);
            _edited.Add(peer.id + ":" + edit.Section);
        }
    }

    private static void NormalizeGstIndustry(StaticPeer peer)
    {
        var info = peer.gstin_industry;
        info.natureOfCoreBusinessActivity = UniqueActivities(info.natureOfCoreBusinessActivity);
        info.natureOfBusinessActivities = info.natureOfBusinessActivities
            .SelectMany(x => (x.activity ?? " ").Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
            .Select(x => new StaticPeerGstinIndustryNatureOfBusinessActivitiesItem { activity = CleanSource(x) })
            .Where(x => x.activity.Length > 0).GroupBy(x => x.activity, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
        info.sacHsnCodes = info.sacHsnCodes
            .Select(x => new StaticPeerGstinIndustrySacHsnCodesItem
            {
                code = Regex.Replace(CleanSource(x.code), @"\s+", ""),
                description = UniqueDescription(x.description),
                gstin = x.gstin,
                type = CleanSource(x.type).ToUpperInvariant() switch { "GOODS" or "HSN" => "HSN", "SERVICES" or "SERVICE" or "SAC" => "SAC", _ => CleanSource(x.type) }
            })
            .Where(x => x.code.Length > 0)
            .GroupBy(x => x.code, StringComparer.OrdinalIgnoreCase)
            .Select(g => new StaticPeerGstinIndustrySacHsnCodesItem
            {
                type = string.Join(" / ", g.Select(x => x.type).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)),
                code = g.First().code,
                description = g.Select(x => x.description).Where(x => x.Length > 0).OrderByDescending(x => x.Length).FirstOrDefault() ?? "",
                gstin = string.Join("; ", g.SelectMany(x => (x.gstin ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                    .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            }).ToList();
    }

    // Only known DINs produce links. The host is fixed, never read from source data.
    public static string? DirectorProfileUrl(StaticPeerDirectorsItem director)
    {
        if (!Regex.IsMatch(director.din ?? "", @"^[0-9]{1,8}$") ||
            !long.TryParse(director.din, out var din) || din <= 0) return null;
        var name = Regex.Replace((director.name ?? "").Normalize(NormalizationForm.FormD), @"\p{Mn}", "");
        var slug = Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0 || slug == "unavailable") return null;
        return $"https://www.instafinancials.com/director/director-profile.aspx/{slug}-{din}/full-profile";
    }

    public List<StaticPeerGstinIndustrySacHsnCodesItem> GetDistinctHsnEntries(StaticPeer peer)
    {
        if (peer is null) throw new ArgumentNullException(nameof(peer));

        string Clean(string? value)
        {
            var text = Regex.Replace(value ?? "", @"\s+", " ").Trim();
            return text.ToUpperInvariant() is "" or "NA" or "N/A" or "NULL" or "NONE" or "-" or "—" or "UNAVAILABLE" ? "" : text;
        }

        var rows = peer.gstin_industry?.sacHsnCodes
            ?? new List<StaticPeerGstinIndustrySacHsnCodesItem>();

        return rows.Select(x => new StaticPeerGstinIndustrySacHsnCodesItem
        {
            code = Regex.Replace(Clean(x.code), @"\s+", ""),
            description = string.Join("; ", (x.description ?? "")
                .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(Clean).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)),
            gstin = Clean(x.gstin),
            type = Clean(x.type).ToUpperInvariant() switch
            {
                "GOODS" or "HSN" => "HSN",
                "SERVICES" or "SERVICE" or "SAC" => "SAC",
                _ => Clean(x.type)
            }
        })
        .Where(x => x.code.Length > 0)
        .GroupBy(x => x.code, StringComparer.OrdinalIgnoreCase)
        .Select(g => new StaticPeerGstinIndustrySacHsnCodesItem
        {
            code = g.First().code,
            description = g.Select(x => x.description).Where(x => x.Length > 0)
                .OrderByDescending(x => x.Length).ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? "",
            type = string.Join(" / ", g.Select(x => x.type).Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)),
            gstin = string.Join("; ", g.SelectMany(x => x.gstin
                .Split(new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                .Select(Clean).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        })
        .OrderBy(x => x.code, StringComparer.Ordinal)
        .ToList();
    }

    public List<StaticPeerGstinIndustrySacHsnCodesItem> GetProductCodeEntries(StaticPeer peer)
    {
        if (peer is null) throw new ArgumentNullException(nameof(peer));
        var code = Regex.Replace(peer.itc?.itcCode ?? "", @"\s+", "");

        if (Regex.IsMatch(code, @"^[0-9]{8}$"))
        {
            return new List<StaticPeerGstinIndustrySacHsnCodesItem>
            {
                new()
                {
                    code = code,
                    description = Regex.Replace(peer.itc?.description ?? "", @"\s+", " ").Trim(),
                    type = "MCA ITC"
                }
            };
        }

        return GetDistinctHsnEntries(peer)
            .Where(x => Regex.IsMatch(x.code, @"^[0-9]{8}$"))
            .Select(x => new StaticPeerGstinIndustrySacHsnCodesItem
            {
                code = x.code,
                description = x.description,
                type = x.type.Contains("HSN", StringComparison.OrdinalIgnoreCase) ? "GST HSN" : "GST code"
            }).ToList();
    }

    private static string CleanSource(string? value)
    {
        var text = Regex.Replace((value ?? ""), @"\s+", " ").Trim();
        return text.ToUpperInvariant() is "" or "NA" or "N/A" or "NULL" or "NONE" or "-" or "—" or "UNAVAILABLE" ? "" : text;
    }
    private static string UniqueDescription(string? value) => string.Join("; ", (value ?? "")
        .Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(CleanSource).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
    private static string FirstSource(params string[] values) => values.Select(CleanSource).FirstOrDefault(x => x.Length > 0) ?? "—";
    private static string UniqueActivities(string text)
    {
        var values = text.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(CleanSource).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        return FirstSource(string.Join("; ", values));
    }
    private static string GstPin(string raw, string address)
    {
        if (Regex.IsMatch(raw.Trim(), @"^[1-9][0-9]{5}$")) return raw.Trim();
        var match = Regex.Match(address.Trim(),
            @"(?<![0-9])([1-9][0-9]{5})(?![0-9])[.,;\s]*(?:India[.,\s]*)?$",
            RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : "—";
    }

    private static void PopulateGstLocation(StaticPeerGstAddress address)
    {
        var inferred = new List<string>();
        var street = CleanSource(address.streetAddress);
        var state = CleanSource(address.state);
        if (state.StartsWith("Code ", StringComparison.OrdinalIgnoreCase)) state = "";
        var addressState = Enumerable.Range(1, 38).Select(n => GstStateName(n.ToString(CultureInfo.InvariantCulture)))
            .Where(n => !n.StartsWith("Code ", StringComparison.Ordinal) && !n.Contains("historical", StringComparison.Ordinal))
            .OrderByDescending(n => n.Length)
            .FirstOrDefault(n => Regex.IsMatch(street, @"(?<![a-z])" + Regex.Escape(n) + @"(?![a-z])", RegexOptions.IgnoreCase));
        if (state.Length == 0 && addressState is not null)
        {
            state = addressState;
            inferred.Add("state");
        }
        address.state = FirstSource(state);
        var pin = GstPin(address.pinCode, street);
        if (CleanSource(address.pinCode).Length == 0 && pin != "—") inferred.Add("PIN");
        address.pinCode = pin;
        if (CleanSource(address.country).Length == 0) address.country = "India";
        // GST registration data is Indian; no external geocoding or fabricated PIN lookup.
        if (CleanSource(address.city).Length == 0 && street.Length > 0)
        {
            var stateToken = state.Length > 0 ? state : addressState ?? "";
            var match = stateToken.Length == 0 ? Match.Empty : Regex.Matches(street,
                @"(?<![a-z])" + Regex.Escape(stateToken) + @"(?![a-z])", RegexOptions.IgnoreCase).Cast<Match>().LastOrDefault() ?? Match.Empty;
            if (match.Success)
            {
                var pieces = street[..match.Index].Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => CleanSource(x).Trim(' ', '.', '-')).Where(x => x.Length > 0).ToList();
                // The component before the state is normally city/district. Known district
                // suffixes prefer the preceding city component. Display explicitly as inferred.
                if (pieces.Count > 0)
                {
                    var candidate = pieces[^1];
                    if (pieces.Count > 1 && (Regex.IsMatch(candidate, @"\b(urban|rural|district)\b", RegexOptions.IgnoreCase) ||
                        (state.Equals("Delhi", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(candidate, @"^(north|south|east|west|central)\b", RegexOptions.IgnoreCase))))
                        candidate = pieces[^2];
                    if (candidate.Length <= 80 && Regex.IsMatch(candidate, @"^[\p{L}][\p{L} .'-]*$") &&
                        !Regex.IsMatch(candidate, @"\b(road|street|floor|plot|building|tower|highway)\b", RegexOptions.IgnoreCase))
                    {
                        address.city = candidate;
                        inferred.Add("city");
                    }
                }
            }
        }
        address.city = FirstSource(address.city);
        address.country = FirstSource(address.country, "India");
        address.locationSource = inferred.Count == 0 ? "GST registration fields" :
            "Parsed from address: " + string.Join(", ", inferred) + ". City is indicative; confirm against the GST record.";
    }

    private static long? LongValue(JsonElement x, string k) => long.TryParse(S(x, k), out var n) ? n : null;
    private static bool BoolValue(JsonElement x, string k) => S(x, k).Equals("true", StringComparison.OrdinalIgnoreCase) || S(x, k) == "1";
    private static string Din(string raw) => string.IsNullOrWhiteSpace(raw) ? "" : raw.PadLeft(8, '0');
    private static List<StaticPeerDirectorsItem> UniqueDirectors(List<StaticPeerDirectorsItem> rows) =>
        rows.Select((director, index) => new { Director = director, Key = Regex.IsMatch(director.din, @"^[0-9]{8}$") && director.din != "00000000" ? director.din : "unknown:" + index })
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Select(x => x.Director).OrderByDescending(x => ParseDate(x.appointmentDate) ?? DateTime.MinValue).First()).ToList();

    private StaticPeerDirectorsItem MapDirector(JsonElement d, StaticPeer p, JsonElement ds, bool current)
    {
        var date = ParseDate(S(d, "DirectorDateOfAppnt")); string din = Din(S(d, "DirectorDin")), status = S(d, "DINStatus"), dq = S(d, "DisqualifiedByRoCUnderSection164_2");
        var result = new StaticPeerDirectorsItem
        {
            din = Or(din, "Unavailable"),
            name = S(d, "DirectorName", "Unavailable"),
            designation = S(d, "DirectorDesignation", "Unavailable"),
            appointmentDate = DateText(S(d, "DirectorDateOfAppnt")),
            cessationDate = DateText(S(d, "DirectorDateOfCessation")),
            durationYears = date is null ? null : Years(date.Value),
            currentDirectorships = N(d, "DirectorCurrentDirectorshipCount"),
            pastDirectorships = N(d, "DirectorPastDirectorshipCount"),
            isDisqualified = dq.Equals("Yes", StringComparison.OrdinalIgnoreCase),
            disqualificationStatus = dq.Equals("Yes", StringComparison.OrdinalIgnoreCase) ? "Disqualified" : dq.Equals("No", StringComparison.OrdinalIgnoreCase) ? "Not disqualified" : "Unavailable",
            isDeactivated = status.Contains("Deactivated", StringComparison.OrdinalIgnoreCase),
            deactivationStatus = Or(status, "Unavailable"),
            birthDate = DateText(S(d, "DirectorDateOfBirth")),
            pan = S(d, "DirectorPANNumber", "Unavailable"),
            email = S(d, "DirectorEmail", "Unavailable"),
            phone = S(d, "DirectorContactNo", "Unavailable"),
            address = S(d, "DirectorPresentAddress", S(d, "DirectorPermanentAddress", "Unavailable"))
        };
        var home = new StaticDirectorCompany
        {
            cin = p.cin,
            name = p.company,
            status = p.CompanyStatusID,
            balanceSheetDate = p.balanceSheetDate,
            incorporated = p.dateOfIncorporation,
            paidUpCapital = p.paidUpCapital,
            state = p.state,
            designation = result.designation,
            appointment = result.appointmentDate,
            cessation = result.cessationDate
        };
        (current ? result.currentCompanies : result.pastCompanies).Add(home);
        if (din.Length > 0)
            foreach (var parent in A(P(ds, "DirectorCurrentDirectorshipMasterSummary"), "Director").Concat(A(P(ds, "DirectorPastDirectorshipMasterSummary"), "Director")))
            {
                if (Din(S(parent, "DirectorDin")) != din) continue;
                foreach (var c in A(parent, "CompanyOtherDirecorship"))
                {
                    string active = S(c, "IsActive"); if (string.IsNullOrWhiteSpace(active)) continue;
                    bool isActive = active.Equals("True", StringComparison.OrdinalIgnoreCase) || active == "1";
                    var company = new StaticDirectorCompany
                    {
                        cin = S(c, "CompanyCin", S(c, "CompanyCIN")),
                        name = S(c, "CompanyName", "Unavailable"),
                        status = S(c, "CompanyMcaStatus", S(c, "StatusName", "Unavailable")),
                        balanceSheetDate = DateText(S(c, "CompanyLastBsDate")),
                        incorporated = DateText(S(c, "CompanyDateOfInc")),
                        paidUpCapital = N(c, "CompanyPaidUpCapital"),
                        state = S(c, "State", "Unavailable"),
                        designation = S(c, "Designation", "Unavailable"),
                        appointment = DateText(S(c, "AppointmentDate")),
                        cessation = DateText(S(c, "EndDate"))
                    };
                    (isActive ? result.currentCompanies : result.pastCompanies).Add(company);
                }
            }
        result.currentCompanies = result.currentCompanies.GroupBy(x => string.IsNullOrWhiteSpace(x.cin) ? x.name + "|" + x.state : x.cin, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
        result.pastCompanies = result.pastCompanies.GroupBy(x => string.IsNullOrWhiteSpace(x.cin) ? x.name + "|" + x.state : x.cin, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList(); return result;
    }

    private static string FlagText(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "1" or "TRUE" or "Y" or "YES" => "True",
        "0" or "FALSE" or "N" or "NO" => "False",
        "" => "Unavailable",
        _ => raw
    };
    private static string AddressStatus(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "1" or "TRUE" or "Y" or "YES" => "Active",
        "0" or "FALSE" or "N" or "NO" => "Inactive",
        "" => "Status unavailable",
        _ => raw
    };
    public static string? GstDisplayGroup(string? raw)
    {
        var status = (raw ?? "").Trim().ToUpperInvariant();
        if (status is "ACTIVE" or "ACT") return "Active";
        if (status is "INACTIVE" or "INACT" || status.Contains("CANCEL") || status.Contains("SUSPEND")) return "Inactive";
        return null; // Not migrated, unknown and unclassified records are excluded here.
    }
    private static string GstStatus(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "ACT" or "ACTIVE" => "Active",
        "" => "Status unavailable",
        _ => raw
    };
    private static JsonElement ReadObject(JsonElement parent, string key)
    {
        var value = P(parent, key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return default;
        if (value.ValueKind == JsonValueKind.Object) return value;
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(key + " must be a JSON object.");
        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text)) return default;
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(key + " must be a JSON object.");
        return document.RootElement.Clone();
    }
    private static IReadOnlyList<JsonElement> ReadRows(JsonElement parent, string key)
    {
        var value = P(parent, key);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return Array.Empty<JsonElement>();
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().Select(x => x.Clone()).ToArray();
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(key + " must be a JSON array.");
        var text = value.GetString();
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<JsonElement>();
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(key + " must be a JSON array.");
        return document.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
    }

    private static JsonElement P(JsonElement n, string k) => ComparisonDisplay.Property(n, k);
    private static IEnumerable<JsonElement> A(JsonElement n, string k)
    {
        var v = P(n, k);
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToArray() : Array.Empty<JsonElement>();
    }
    private static string S(JsonElement n, string k, string fallback = "")
    {
        var v = P(n, k);
        if (v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return fallback;
        var s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
        return string.IsNullOrWhiteSpace(s) || s.Trim().Equals("null", StringComparison.OrdinalIgnoreCase)
            ? fallback : s;
    }
    private static decimal? N(JsonElement n, string k) => decimal.TryParse(S(n, k),
        NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
    private static DateTime? ParseDate(string text)
    {
        string[] formats = ["dd-MM-yyyy", "dd-MMM-yyyy", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
            "MMM d yyyy h:mmtt", "MMM dd yyyy h:mmtt"];
        return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces, out var d) ? d.Date : null;
    }
    private static string DateText(string text) => ParseDate(text)?.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) ?? (string.IsNullOrWhiteSpace(text) ? "—" : text);
    private decimal Years(DateTime start) => Math.Max(0, Math.Round((decimal)(_today - start).TotalDays / 365.2425m, 1));
    public static string SafeUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || new[] { "NA", "N/A", "Unavailable", "—", "-", "null" }.Contains(text.Trim(), StringComparer.OrdinalIgnoreCase)) return "";
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"
            ? u.AbsoluteUri : "";
    }
    public static string DisplayHost(string url) => Regex.Replace(url, "^https?://", "", RegexOptions.IgnoreCase);
    // Preserve small positive percentages; a 2px marker makes them visible without a false percentage floor.
    public static string Width(decimal? percent)
    {
        var value = Math.Clamp(percent ?? 0m, 0m, 100m);
        return "width: " + value.ToString("0.######", CultureInfo.InvariantCulture) + "%;" + (value > 0 ? " min-width: 2px;" : "");
    }
    public static decimal BarPercent(decimal? value, decimal maximum) =>
        value is > 0 && maximum > 0 ? Math.Clamp(value.Value / maximum, 0m, 1m) * 100m : 0m;
    public static string PercentageText(decimal? percent)
    {
        var value = Math.Clamp(percent ?? 0m, 0m, 100m);
        return value > 0m && value < 0.01m ? "<0.01%" : value.ToString("0.##", CultureInfo.InvariantCulture) + "%";
    }

    public static bool Truthy(object? v) => v switch
    {
        null => false,
        bool b => b,
        string s => !string.IsNullOrWhiteSpace(s),
        decimal d => d != 0,
        int i => i != 0,
        _ => true
    };
    public static decimal Number(object? value)
    {
        if (value is null) return 0;
        var s = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        var match = Regex.Match(s, @"^[+-]?\d+(?:\.\d+)?");
        return decimal.TryParse(match.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : 0;
    }
    public static string Or(string? a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;

    public string formatValue(object? amount)
    {
        if (amount is null) return "—";
        if (!decimal.TryParse(Convert.ToString(amount, CultureInfo.InvariantCulture),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var n)) return "—";
        var symbol = preferences.currency == "USD" ? "$" : "₹";
        if (preferences.currency == "USD") n /= preferences.exchangeRate;
        if (preferences.financialFormat == "absolute")
        {
            // JS Math.round rounds half toward +infinity, including negative numbers.
            n = Math.Floor(n + .5m);
            return symbol + " " + n.ToString("N0", CultureInfo.GetCultureInfo(preferences.currency == "INR" ? "en-IN" : "en-US"));
        }
        var divisor = preferences.financialFormat switch { "thousands" => 1000m, "crores" => 10000000m, _ => 100000m };
        var suffix = preferences.financialFormat switch { "thousands" => " K", "crores" => " Cr", _ => " L" };
        n = Math.Round(n / divisor, 2, MidpointRounding.AwayFromZero);
        // Stable grouping rather than a browser-dependent unspecified locale.
        return symbol + " " + n.ToString("#,##0.##", CultureInfo.GetCultureInfo("en-US")) + suffix;
    }
    private static int Percent(decimal? value, decimal max, int minimum, bool zeroIsEmpty = false)
    {
        // Legacy parameters are retained for callers; zero/missing data has no bar.
        _ = minimum; _ = zeroIsEmpty;
        if (!value.HasValue || value.Value <= 0 || max <= 0) return 0;
        return (int)Math.Round(Math.Clamp(value.Value / max, 0m, 1m) * 100m, 0, MidpointRounding.AwayFromZero);
    }
    public int getAgePercent(string age) => Percent(Number(age), selectedPeers.Select(p => Number(p.age)).DefaultIfEmpty(1).Max(), 8);
    public int getAuthorisedCapitalPercent(decimal? n) => Percent(n, selectedPeers.Select(p => p.authorisedCapital ?? 0).DefaultIfEmpty(1).Max(), 6);
    public int getPaidUpCapitalPercent(decimal? n) => Percent(n, selectedPeers.Select(p => p.paidUpCapital ?? 0).DefaultIfEmpty(1).Max(), 6);
    public bool isLatestBSDate(string text)
    {
        var d = ParseDate(text);
        var latest = selectedPeers.Select(p => ParseDate(p.balanceSheetDate)).Where(x => x.HasValue).Max();
        return d.HasValue && latest.HasValue && d.Value == latest.Value;
    }
    public List<string> getAvailableFinancialYears() => selectedPeers.SelectMany(p => p.financials)
        .Select(f => f.financialYear).Distinct().OrderByDescending(y => y, StringComparer.Ordinal).ToList();
    public List<string> getDistinctFinancialYears(string type) => selectedPeers.SelectMany(p =>
        type == "balanceSheetFilings" ? p.balanceSheetFilings.Select(x => x.financialYear)
            : p.annualReturnFilings.Select(x => x.financialYear))
        .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct()
        .OrderByDescending(x => x, StringComparer.Ordinal).ToList();
    public IEnumerable<StaticPeerFilingItem> GetFilings(StaticPeer p, string fy, string type) =>
     (type == "balanceSheetFilings" ? p.balanceSheetFilings.Cast<StaticPeerFilingItem>() : p.annualReturnFilings.Cast<StaticPeerFilingItem>()).Where(x => x.financialYear == fy).OrderByDescending(x => ParseDate(x.dataOfFilling) ?? DateTime.MinValue);
    public StaticFilingCell getFilingCell(StaticPeer p, string fy, string type)
    {
        var rows = GetFilings(p, fy, type).ToList(); var dates = rows.Select(x => x.dataOfFilling).Where(x => ParseDate(x).HasValue).Distinct().ToArray();
        if (dates.Length > 0) return new("filed", string.Join("; ", dates));
        return rows.Any(x => x.documentAvailable) ? new("available", "Document available; filing date unverified") : new("unknown", "Unavailable");
    }
    public string getFilingSummary(StaticPeer p, string type)
    {
        var count = (type == "balanceSheetFilings" ? p.balanceSheetFilings.Select(x => x.financialYear) : p.annualReturnFilings.Select(x => x.financialYear)).Distinct().Count();
        return count == 0 ? "History unavailable" : count + " FY records";
    }
    public List<StaticPeerDirectorsItem> getSortedActiveDirectors(List<StaticPeerDirectorsItem> directors) =>
     directors.OrderBy(d => Weight(d.designation)).ThenByDescending(d => d.durationYears).ToList();
    private static int Weight(string designation)
    {
        var d = designation.ToLowerInvariant();
        if (d.Contains("chairman")) return 1;
        if (d.Contains("ceo") || d.Contains("chief executive")) return 2;
        if (d.Contains("managing director") || d.Contains("md")) return 3;
        if (d.Contains("wholetime") || d.Contains("whole-time") || d.Contains("executive director")) return 4;
        if (d == "director" || d.Contains("independent director") || d.Contains("additional director")) return 5;
        return 6;
    }
    public int getDirectorCountPercent(int n) => Percent(n, selectedPeers.Select(p => p.directors.Count).DefaultIfEmpty(1).Max(), 10);
    public int getDurationPercent(decimal? n) => Percent(n, selectedPeers.SelectMany(p => p.directors).Select(d => d.durationYears ?? 0).DefaultIfEmpty(1).Max(), 8);
    public List<StaticPeerChargesItem> getOpenCharges(StaticPeer p) => p.charges;
    public StaticChargeStats getChargeStats(StaticPeer p)
    {
        var total = p.charges.Sum(c => c.amount ?? 0);
        return new(p.charges.Count, total, p.charges.Count == 0 ? 0 : total / p.charges.Count,
            p.charges.Count == 0 ? 0 : Math.Round(p.charges.Average(c => c.ageYears ?? 0), 1));
    }
    public int getTotalChargePercent(decimal n) => Percent(n, selectedPeers.Select(p => getChargeStats(p).totalOpenAmount).DefaultIfEmpty(1).Max(), 6, true);
    public int getAvgChargePercent(decimal n) => Percent(n, selectedPeers.Select(p => getChargeStats(p).avgOpenAmount).DefaultIfEmpty(1).Max(), 6, true);
    public int getChargeAgePercent(decimal n) => Percent(n, selectedPeers.Select(p => getChargeStats(p).avgAgeYears).DefaultIfEmpty(1).Max(), 8, true);
    private static int MonthKey(string month) => DateTime.TryParseExact(month, "MMM-yy", CultureInfo.InvariantCulture,
        DateTimeStyles.None, out var d) ? d.Year * 100 + d.Month : 0;
    public List<string> getEmployeeMonths() => selectedPeers.SelectMany(p => p.employees).Select(e => e.month)
        .Where(m => MonthKey(m) > 0).Distinct().OrderByDescending(MonthKey).ToList();
    public List<StaticEmployeeColumn> getEmployeeColumns() => selectedPeers.SelectMany(p => new[]
        { new StaticEmployeeColumn(p, "count", p.cin), new StaticEmployeeColumn(p, "pf", p.cin) }).ToList();
    public StaticPeerEmployeesItem? getEmployeeMonthRecord(StaticPeer p, string month) => p.employees.FirstOrDefault(e => e.month.Equals(month, StringComparison.OrdinalIgnoreCase));
    public StaticPeerEmployeesItem? getLatestEmployeeRecord(StaticPeer p) => p.employees.FirstOrDefault();
    public decimal getLatestEmployeeCount(StaticPeer p) => getLatestEmployeeRecord(p)?.employeeCount ?? 0;
    public decimal getRevenuePerEmployee(StaticPeer p)
    {
        var count = getLatestEmployeeCount(p); var revenue = p.financials.FirstOrDefault()?.totalIncome ?? 0;
        return count > 0 && revenue > 0 ? Math.Floor(revenue / count + .5m) : 0;
    }
    public int getEmployeeCountPercent(decimal n) => Percent(n, selectedPeers.Select(getLatestEmployeeCount).DefaultIfEmpty(1).Max(), 6, true);
    public int getRevenuePerEmployeePercent(decimal n) => Percent(n, selectedPeers.Select(getRevenuePerEmployee).DefaultIfEmpty(1).Max(), 6, true);
    public decimal getAvgMonthlyPf(StaticPeer p)
    {
        var r = getLatestEmployeeRecord(p);
        return r?.employeeCount is > 0 && r.pfAmount is > 0 ? Math.Floor(r.pfAmount.Value / r.employeeCount.Value + .5m) : 0;
    }
    public decimal getAvgMonthlySalary(StaticPeer p) => getAvgMonthlyPf(p) > 0 ? Math.Floor(getAvgMonthlyPf(p) / .06m + .5m) : 0;
    public StaticPeerEstablishmentsItem? getPrimaryEstablishment(StaticPeer p) => p.establishments.FirstOrDefault();
    public StaticPeerEstablishmentStatusItem? getEstablishmentStatusRecord(StaticPeer p) => p.establishmentStatus.FirstOrDefault();
    public StaticKyc getKycInfo(StaticPeer p)
    {
        var a = p.additionalInfo.FirstOrDefault();
        return new(p.cin, Or(p.pan, "-"), Or(p.tan, "-"), p.gstAddresses.Select(g => g.gstn).Where(g => !string.IsNullOrWhiteSpace(g) && g != "—")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            p.establishments.Select(e => e.code).Where(c => !string.IsNullOrWhiteSpace(c)).ToList(),
            Or(a?.esic, "NA"), Or(a?.linCode, "-"), Or(a?.startupOrderNo, "-"), Or(a?.msmeOrderNo, "-"));
    }
    public StaticWeb getWebSocialMedia(StaticPeer p) => _web[p.cin];
    public StaticPeerFinancialsItem? getFinancialDataForYear(StaticPeer p) => p.financials.FirstOrDefault(f => f.financialYear == selectedFinancialYear);
    public decimal? getNetProfitMargin(StaticPeer p)
    {
        var f = getFinancialDataForYear(p);
        return f?.totalIncome is not null and not 0 && f.profitAfterTax is not null
            ? Math.Round(100 * f.profitAfterTax.Value / f.totalIncome.Value, 1) : null;
    }
    public decimal? getReturnOnEquity(StaticPeer p)
    {
        var f = getFinancialDataForYear(p);
        return f?.netWorth is > 0 && f.profitAfterTax is not null
            ? Math.Round(100 * f.profitAfterTax.Value / f.netWorth.Value, 1) : null;
    }
    public decimal getAgeBarPercent(string age) => BarPercent(Number(age), selectedPeers.Select(p => Number(p.age)).DefaultIfEmpty(0m).Max());
    public decimal getAuthorisedCapitalBarPercent(decimal? value) => BarPercent(value, selectedPeers.Select(p => p.authorisedCapital ?? 0m).DefaultIfEmpty(0m).Max());
    public decimal getPaidUpCapitalBarPercent(decimal? value) => BarPercent(value, selectedPeers.Select(p => p.paidUpCapital ?? 0m).DefaultIfEmpty(0m).Max());
    public decimal getDirectorCountBarPercent(int value) => BarPercent(value, selectedPeers.Select(p => p.directors.Count).DefaultIfEmpty(0).Max());
    public decimal getDurationBarPercent(decimal? value) => BarPercent(value, selectedPeers.SelectMany(p => p.directors).Select(d => d.durationYears ?? 0m).DefaultIfEmpty(0m).Max());
    public decimal getTotalChargeBarPercent(decimal value) => BarPercent(value, selectedPeers.Select(p => getChargeStats(p).totalOpenAmount).DefaultIfEmpty(0m).Max());
    public decimal getAvgChargeBarPercent(decimal value) => BarPercent(value, selectedPeers.Select(p => getChargeStats(p).avgOpenAmount).DefaultIfEmpty(0m).Max());
    public decimal getChargeAgeBarPercent(decimal value) => BarPercent(value, selectedPeers.Select(p => getChargeStats(p).avgAgeYears).DefaultIfEmpty(0m).Max());
    public decimal getTotalIncomeBarPercent(StaticPeer p) => BarPercent(getFinancialDataForYear(p)?.totalIncome,
        selectedPeers.Select(x => getFinancialDataForYear(x)?.totalIncome ?? 0m).DefaultIfEmpty(0m).Max());
    public decimal getNetProfitBarPercent(StaticPeer p) => BarPercent(Math.Abs(getFinancialDataForYear(p)?.profitAfterTax ?? 0m),
        selectedPeers.Select(x => Math.Abs(getFinancialDataForYear(x)?.profitAfterTax ?? 0m)).DefaultIfEmpty(0m).Max());
    public decimal getEmployeeCountBarPercent(decimal value) => BarPercent(value,
        selectedPeers.Select(getLatestEmployeeCount).DefaultIfEmpty(0m).Max());
    public decimal getRevenuePerEmployeeBarPercent(decimal value) => BarPercent(value,
        selectedPeers.Select(getRevenuePerEmployee).DefaultIfEmpty(0m).Max());
    public int getTotalIncomePercent(StaticPeer p) => Percent(getFinancialDataForYear(p)?.totalIncome,
        selectedPeers.Select(x => getFinancialDataForYear(x)?.totalIncome ?? 0).DefaultIfEmpty(1).Max(), 6, true);
    public int getNetProfitPercent(StaticPeer p) => Percent(Math.Abs(getFinancialDataForYear(p)?.profitAfterTax ?? 0),
        selectedPeers.Select(x => Math.Abs(getFinancialDataForYear(x)?.profitAfterTax ?? 0)).DefaultIfEmpty(1).Max(), 6, true);
}
