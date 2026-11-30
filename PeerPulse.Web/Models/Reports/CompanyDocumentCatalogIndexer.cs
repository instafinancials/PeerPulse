using System.Data;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using PeerPulse.Web.Models.Reports;
using PeerPulse.Web.Models.Subscriptions;

namespace PeerPulse.Web.Services
{
    // Trusted maintenance worker only. NEVER call on a report GET or expose to ordinary users.
    public sealed class CompanyDocumentCatalogIndexer
    {
        private readonly string _connection; private readonly CompanyDocumentOptions _options; private readonly ILogger<CompanyDocumentCatalogIndexer> _logger;
        public CompanyDocumentCatalogIndexer(IConfiguration config, IOptions<CompanyDocumentOptions> options, ILogger<CompanyDocumentCatalogIndexer> logger)
        {
            _connection = config.GetConnectionString("DocumentIndexerConnection") ?? throw new InvalidOperationException("Configure a worker-only DocumentIndexerConnection."); _options = options.Value; _logger = logger;
        }
        public async Task IndexCompanyAsync(int companyId, CancellationToken ct)
        {
            if (companyId <= 0 || !Path.IsPathFullyQualified(_options.RootPath)) throw new ArgumentException("Configure the company document root and CompanyID.");
            string root = Path.Combine(_options.RootPath, companyId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Company storage folder is unavailable; index not changed.");
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked company roots are not permitted.");
            var folders = Directory.EnumerateDirectories(root).ToDictionary(x => Path.GetFileName(x), x => x, StringComparer.OrdinalIgnoreCase);
            await using var connection = new SqlConnection(_connection); await connection.OpenAsync(ct);
            // A session-owned application lock serializes concurrent worker instances.
            using (var acquire = new SqlCommand("sys.sp_getapplock", connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 10 })
            {
                acquire.Parameters.AddWithValue("@Resource", "PeerPulse.Documents." + companyId); acquire.Parameters.AddWithValue("@LockMode", "Exclusive"); acquire.Parameters.AddWithValue("@LockOwner", "Session"); acquire.Parameters.AddWithValue("@LockTimeout", 0);
                var code = acquire.Parameters.Add("@RETURN_VALUE", SqlDbType.Int); code.Direction = ParameterDirection.ReturnValue;
                await acquire.ExecuteNonQueryAsync(ct); if ((int)code.Value < 0) throw new InvalidOperationException("This company is already being indexed.");
            }
            var started = DateTime.UtcNow; int count = 0;
            try
            {
                foreach (string category in _options.Categories)
                {
                    if (Path.GetFileName(category) != category || category.Contains("..")) throw new InvalidOperationException("Invalid configured category.");
                    if (!folders.TryGetValue(category, out string? folder)) continue;
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked category folders are not permitted.");
                    var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
                    foreach (string file in Directory.EnumerateFiles(folder, "*.pdf", enumeration))
                    {
                        ct.ThrowIfCancellationRequested(); string relative = Path.GetRelativePath(root, file);
                        if (relative.Length > 1024 || Path.GetFileName(file).Length > 260) throw new IOException("Document path exceeds catalog limits.");
                        var safe = DocumentStoragePath.Resolve(_options.RootPath, companyId, relative);
                        await using var source = new FileStream(safe, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        if (source.Length <= 0) continue; byte[] hash = await SHA256.HashDataAsync(source, ct); string name = Path.GetFileName(safe);
                        // User-confirmed convention: filing date follows the LAST percent delimiter. Never infer FY from it.
                        DateTime? filenameDate = null; string stem = Path.GetFileNameWithoutExtension(name); int delimiter = stem.LastIndexOf('%');
                        if (delimiter >= 0 && DateTime.TryParseExact(stem[(delimiter + 1)..].Trim(), "dd-MM-yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDate)) filenameDate = parsedDate;
                        var match = Regex.Match(name, @"\b(AOC[- ]?4(?:\s*\(?XBRL\)?)?|MGT[- ]?7A?|CHG[- ]?\d+|DIR[- ]?\d+|INC[- ]?\d+)(?=[^A-Z0-9]|$)", RegexOptions.IgnoreCase);
                        string form = match.Success ? match.Value.ToUpperInvariant().Replace("AOC4", "AOC-4").Replace("MGT7", "MGT-7").Replace("(", "").Replace(")", "") : "OTHER";
                        form = Regex.Replace(form, @"^(AOC|MGT|CHG|DIR|INC)[ -]?(\d)", "$1-$2");
                        if (form.StartsWith("AOC-4", StringComparison.Ordinal) && form.Contains("XBRL", StringComparison.Ordinal)) form = "AOC-4 XBRL";
                        if (form.Length > 20) form = "OTHER";
                        using var cmd = new SqlCommand("dbo.ReportCompanyDocument_SaveIndex", connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 20 };
                        cmd.Parameters.AddRange([
                         ReportAccessStore.P("@CompanyID",SqlDbType.Int,companyId),ReportAccessStore.P("@FormType",SqlDbType.VarChar,form,20),
                     ReportAccessStore.P("@FinancialYearStart",SqlDbType.Date,null),ReportAccessStore.P("@FinancialYearEnd",SqlDbType.Date,null),
                     ReportAccessStore.P("@FilenameDate",SqlDbType.Date,filenameDate),ReportAccessStore.P("@VerifiedFilingDate",SqlDbType.Date,null),
                     ReportAccessStore.P("@FileName",SqlDbType.NVarChar,name,260),ReportAccessStore.P("@RelativePath",SqlDbType.NVarChar,relative,1024),
                     ReportAccessStore.P("@FileHash",SqlDbType.VarBinary,hash,32),ReportAccessStore.P("@FileLength",SqlDbType.BigInt,source.Length),
                     ReportAccessStore.P("@IsAvailable",SqlDbType.Bit,true),ReportAccessStore.P("@LastCheckedAtUtc",SqlDbType.DateTime2,DateTime.UtcNow),
                     ReportAccessStore.P("@Category",SqlDbType.NVarChar,category,100)]);
                        await cmd.ExecuteNonQueryAsync(ct); count++;
                    }
                }
                using var finish = new SqlCommand("dbo.ReportCompanyDocument_MarkMissing", connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 20 };
                finish.Parameters.AddRange([ReportAccessStore.P("@CompanyID", SqlDbType.Int, companyId), ReportAccessStore.P("@ScanStartedAtUtc", SqlDbType.DateTime2, started)]); await finish.ExecuteNonQueryAsync(ct);
                _logger.LogInformation("Company PDF catalog refreshed. CompanyID={CompanyID}; Files={FileCount}", companyId, count);
            }
            finally
            {
                try
                {
                    using var release = new SqlCommand("sys.sp_releaseapplock", connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 5 };
                    release.Parameters.AddWithValue("@Resource", "PeerPulse.Documents." + companyId); release.Parameters.AddWithValue("@LockOwner", "Session");
                    await release.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch (Exception e) when (e is SqlException or InvalidOperationException) { SqlConnection.ClearPool(connection); _logger.LogWarning(e, "Document scan lock cleanup failed. CompanyID={CompanyID}", companyId); }
                await connection.CloseAsync();
            }
        }
    }
}
