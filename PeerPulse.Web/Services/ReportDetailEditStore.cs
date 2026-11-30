using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PeerPulse.Web.Data;
using PeerPulse.Web.Models.Reports;

namespace PeerPulse.Web.Services;

// Scoped: shares the existing context. Calls are awaited sequentially.
public sealed class ReportDetailEditStore
{
    private readonly PeerPulseDbContext _db;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public ReportDetailEditStore(PeerPulseDbContext db) => _db=db;

    public async Task<ReportDetailEditModel> SourceAsync(int userId,Guid draftId,int peerId,CancellationToken ct)
    {
        var model=new ReportDetailEditModel { DraftId=draftId,PeerId=peerId };
        await RunAsync("dbo.ReportDetailEdit_Source",async command =>
        {
            command.Parameters.Add(new SqlParameter("@UserId",SqlDbType.Int){Value=userId});
            command.Parameters.Add(new SqlParameter("@DraftId",SqlDbType.UniqueIdentifier){Value=draftId});
            command.Parameters.Add(new SqlParameter("@PeerId",SqlDbType.Int){Value=peerId});
            using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct)) throw new InvalidDataException("Company source is unavailable.");
            string? Text(string name) { var i=reader.GetOrdinal(name); return reader.IsDBNull(i)?null:reader.GetValue(i).ToString(); }
            model.CompanyName=Text("CompanyName")??"Selected company";
            model.Identifier=Text("Identifier")??"";
            model.Values=new ReportEditValues {
                IndustryCode=Text("IndustryCode"),DivisionDescription=Text("DivisionDescription"),
                GroupDescription=Text("GroupDescription"),Website=Text("Website"),Title=Text("Title"),
                Description=Text("Description"),LinkedIn=Text("LinkedIn"),Facebook=Text("Facebook"),
                Twitter=Text("Twitter"),Instagram=Text("Instagram"),YouTube=Text("YouTube") };
            if(!await reader.NextResultAsync(ct)) throw new InvalidDataException("Missing company GST registration set.");
            while(await reader.ReadAsync(ct)) if(!reader.IsDBNull(0)) model.AllowedGstins.Add(reader.GetString(0));
        },ct);
        return model;
    }

    public async Task<List<StoredReportEdit>> ReadAsync(int userId,Guid draftId,
        IReadOnlyCollection<int> peerIds,CancellationToken ct)
    {
        if(peerIds.Count==0) return new();
        if(peerIds.Count>10) throw new InvalidDataException("At most ten companies per report page.");
        var rows=new List<StoredReportEdit>();
        await RunAsync("dbo.ReportDetailEdit_Read",async command =>
        {
            command.Parameters.Add(new SqlParameter("@UserId",SqlDbType.Int){Value=userId});
            command.Parameters.Add(new SqlParameter("@DraftId",SqlDbType.UniqueIdentifier){Value=draftId});
            command.Parameters.Add(new SqlParameter("@PeerIdsJson",SqlDbType.NVarChar,-1){Value=JsonSerializer.Serialize(peerIds)});
            using var reader=await command.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))
            {
                var raw=reader.IsDBNull(2)?null:reader.GetString(2);
                if(raw?.Length>50000) throw new InvalidDataException("Stored report edit is too large.");
                rows.Add(new(reader.GetInt32(0),reader.GetString(1),raw is null?null:
                    JsonSerializer.Deserialize<ReportEditValues>(raw,Json) ?? throw new InvalidDataException("Invalid report edit."),
                    Convert.ToBase64String(reader.GetFieldValue<byte[]>(3)),reader.GetDateTime(4)));
            }
        },ct);
        return rows;
    }
    public Task SaveAsync(int userId,ReportDetailEditModel model,ReportEditValues values,bool reset,
        string traceId,CancellationToken ct) => RunAsync("dbo.ReportDetailEdit_Save",async command =>
    {
        byte[]? token=null;
        if(!string.IsNullOrWhiteSpace(model.Version))
        {
            try { token=Convert.FromBase64String(model.Version); }
            catch(FormatException) { throw new InvalidDataException("Invalid edit version. Reload the form."); }
            if(token.Length!=8) throw new InvalidDataException("Invalid edit version. Reload the form.");
        }
        command.Parameters.Add(new SqlParameter("@UserId",SqlDbType.Int){Value=userId});
        command.Parameters.Add(new SqlParameter("@DraftId",SqlDbType.UniqueIdentifier){Value=model.DraftId});
        command.Parameters.Add(new SqlParameter("@PeerId",SqlDbType.Int){Value=model.PeerId});
        command.Parameters.Add(new SqlParameter("@Section",SqlDbType.VarChar,12){Value=model.Section});
        var json=reset?null:JsonSerializer.Serialize(values,Json);
        if(json?.Length>50000) throw new InvalidDataException("Report edit is too large.");
        command.Parameters.Add(new SqlParameter("@PayloadJson",SqlDbType.NVarChar,-1){Value=(object?)json??DBNull.Value});
        command.Parameters.Add(new SqlParameter("@ExpectedVersion",SqlDbType.VarBinary,8){Value=(object?)token??DBNull.Value});
        command.Parameters.Add(new SqlParameter("@Reset",SqlDbType.Bit){Value=reset});
        command.Parameters.Add(new SqlParameter("@TraceId",SqlDbType.VarChar,100){Value=traceId[..Math.Min(100,traceId.Length)]});
        await command.ExecuteNonQueryAsync(ct);
    },ct);

    private async Task RunAsync(string procedure,Func<SqlCommand,Task> action,CancellationToken ct)
    {
        var connection=_db.Database.GetDbConnection() as SqlConnection
            ?? throw new InvalidOperationException("SQL Server connection required.");
        var opened=connection.State!=ConnectionState.Open;
        try
        {
            if(opened) await connection.OpenAsync(ct);
            using var command=new SqlCommand(procedure,connection){CommandType=CommandType.StoredProcedure,CommandTimeout=15};
            await action(command);
        }
        finally { if(opened && connection.State!=ConnectionState.Closed) await connection.CloseAsync(); }
    }
}
