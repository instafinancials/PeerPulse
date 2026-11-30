using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PeerPulse.Web.Data;
using PeerPulse.Web.Models.Subscriptions;
namespace PeerPulse.Web.Models.Reports;

public sealed class ReportAccessStore
{
    private readonly PeerPulseDbContext _db;
    public ReportAccessStore(PeerPulseDbContext db) => _db = db;
    public static object? Cell(Dictionary<string, object?> r, string k) => r.GetValueOrDefault(k);
    public static string Text(Dictionary<string, object?> r, string k) => Convert.ToString(Cell(r, k), CultureInfo.InvariantCulture) ?? "";
    public static long Number(Dictionary<string, object?> r, string k) => Cell(r, k) is null ? 0 : Convert.ToInt64(Cell(r, k), CultureInfo.InvariantCulture);
    public static bool Flag(Dictionary<string, object?> r, string k) => Cell(r, k) is not null && Convert.ToBoolean(Cell(r, k), CultureInfo.InvariantCulture);
    public async Task<List<List<Dictionary<string, object?>>>> ReadAsync(string procedure, CancellationToken ct, params SqlParameter[] parameters)
    {
        var connection = (SqlConnection)_db.Database.GetDbConnection(); var open = connection.State != ConnectionState.Open;
        try
        {
            if (open) await connection.OpenAsync(ct);
            using var cmd = new SqlCommand(procedure, connection) { CommandType = CommandType.StoredProcedure, CommandTimeout = 20 }; cmd.Parameters.AddRange(parameters);
            using var reader = await cmd.ExecuteReaderAsync(ct); var sets = new List<List<Dictionary<string, object?>>>(); int count = 0; long bytes = 0;
            do
            {
                var rows = new List<Dictionary<string, object?>>(); while (await reader.ReadAsync(ct))
                {
                    if (++count > 3000) throw new InvalidDataException("Document response is too large.");
                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        object? value = reader.IsDBNull(i) ? null : reader.GetValue(i);
                        if (value is string s) { bytes += s.Length * 2L; if (bytes > 4 * 1024 * 1024) throw new InvalidDataException("Document response is too large."); }
                        row.Add(reader.GetName(i), value);
                    }
                    rows.Add(row);
                }
                sets.Add(rows);
            } while (await reader.NextResultAsync(ct)); return sets;
        }
        finally { if (open && connection.State != ConnectionState.Closed) await connection.CloseAsync(); }
    }
    public static SqlParameter P(string name, SqlDbType type, object? value, int size = 0) => size == 0 ? new(name, type) { Value = value ?? DBNull.Value } : new(name, type, size) { Value = value ?? DBNull.Value };
    public static SqlParameter[] Identity(int user, Guid draft, int peer, long? doc = null) => doc.HasValue ?
    [P("@UserId", SqlDbType.Int, user), P("@DraftId", SqlDbType.UniqueIdentifier, draft), P("@PeerId", SqlDbType.Int, peer), P("@DocumentId", SqlDbType.BigInt, doc)] :
    [P("@UserId", SqlDbType.Int, user), P("@DraftId", SqlDbType.UniqueIdentifier, draft), P("@PeerId", SqlDbType.Int, peer)];
    public static ReportDocumentRow Document(Dictionary<string, object?> r) => new()
    {
        DocumentId = Number(r, "DocumentId"),
        Category = Text(r, "Category"),
        FilingDate = Cell(r, "FilingDate") is DateTime date ? date : null,
        FormType = Text(r, "FormType"),
        FileName = Text(r, "FileName"),
        FinancialYear = Cell(r, "FinancialYear") is null ? null : (int)Number(r, "FinancialYear"),
        IsAvailable = Flag(r, "IsAvailable"),
        CanView = Flag(r, "CanView"),
        CanDownload = Flag(r, "CanDownload"),
        DownloadActionLabel = Text(r, "DownloadActionLabel"),
        RemainingDownloads = Number(r, "RemainingDownloads"),
        DownloadsUsed = (int)Number(r, "DownloadsUsed"),
        PlanDownloadLimit = (int)Number(r, "PlanDownloadLimit")
    };
}
