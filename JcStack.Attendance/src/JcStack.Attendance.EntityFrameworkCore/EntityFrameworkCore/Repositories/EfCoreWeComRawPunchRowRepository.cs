using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Punch;

public class EfCoreWeComRawPunchRowRepository : EfCoreRepository<IAttendanceDbContext, WeComRawPunchRow, Guid>, IWeComRawPunchRowRepository
{
    private const int InsertChunkSize = 500;

    private static readonly string[] ColumnNames =
    {
        nameof(WeComRawPunchRow.Id), nameof(WeComRawPunchRow.TenantId), nameof(WeComRawPunchRow.ImportBatchId), nameof(WeComRawPunchRow.Sheet),
        nameof(WeComRawPunchRow.WeComAccount), nameof(WeComRawPunchRow.Date), nameof(WeComRawPunchRow.RowNo), nameof(WeComRawPunchRow.Cells)
    };

    public EfCoreWeComRawPunchRowRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<WeComRawPunchRow>> GetListAsync(string weComAccount, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.AsNoTracking()
            .Where(r => r.WeComAccount == weComAccount && r.Date >= from && r.Date <= to)
            .OrderBy(r => r.Date).ThenBy(r => r.RowNo)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task InsertBulkAsync(IReadOnlyCollection<WeComRawPunchRow> rows, CancellationToken cancellationToken = default)
    {
        var dbContext = await GetDbContextAsync();
        var token = GetCancellationToken(cancellationToken);
        var entity = dbContext.WeComRawPunchRows.EntityType;
        var table = entity.GetSchema() is { } schema ? $"\"{schema}\".\"{entity.GetTableName()}\"" : $"\"{entity.GetTableName()}\"";
        var columns = string.Join(", ", ColumnNames.Select(c => $"\"{c}\""));
        using var factory = dbContext.Database.GetDbConnection().CreateCommand();
        foreach (var chunk in rows.Chunk(InsertChunkSize))
        {
            var parameters = new List<DbParameter>(chunk.Length * ColumnNames.Length);
            var values = new List<string>(chunk.Length);
            foreach (var row in chunk)
            {
                var first = parameters.Count;
                parameters.Add(Parameter(factory, first, DbType.Guid, row.Id));
                parameters.Add(Parameter(factory, first + 1, DbType.Guid, row.TenantId));
                parameters.Add(Parameter(factory, first + 2, DbType.Guid, row.ImportBatchId));
                parameters.Add(Parameter(factory, first + 3, DbType.Int32, (int)row.Sheet));
                parameters.Add(Parameter(factory, first + 4, DbType.String, row.WeComAccount));
                parameters.Add(Parameter(factory, first + 5, DbType.Date, row.Date));
                parameters.Add(Parameter(factory, first + 6, DbType.Int32, row.RowNo));
                parameters.Add(Parameter(factory, first + 7, DbType.String, WeComRawCellsJson.Serialize(row.Cells)));
                values.Add("(" + string.Join(", ", Enumerable.Range(first, ColumnNames.Length).Select(i => "@p" + i)) + ")");
            }
            await dbContext.Database.ExecuteSqlRawAsync($"INSERT INTO {table} ({columns}) VALUES {string.Join(", ", values)}", parameters, token);
        }
    }

    private static DbParameter Parameter(DbCommand factory, int index, DbType type, object? value)
    {
        var parameter = factory.CreateParameter();
        parameter.ParameterName = "@p" + index;
        parameter.DbType = type;
        parameter.Value = value ?? DBNull.Value;
        return parameter;
    }

    public virtual async Task DeleteRangeAsync(WeComRawSheet sheet, IReadOnlyCollection<string> weComAccounts, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var accounts = weComAccounts.ToList();
        var query = await GetQueryableAsync();
        await query.Where(r => r.Sheet == sheet && accounts.Contains(r.WeComAccount) && r.Date >= from && r.Date <= to)
            .ExecuteDeleteAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        await query.Where(r => r.ImportBatchId == importBatchId).ExecuteDeleteAsync(GetCancellationToken(cancellationToken));
    }
}
