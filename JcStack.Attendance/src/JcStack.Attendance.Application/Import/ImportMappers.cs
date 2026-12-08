using Riok.Mapperly.Abstractions;
using Volo.Abp.Mapperly;

namespace JcStack.Attendance.Import;

[Mapper]
public partial class ImportBatchToImportBatchDtoMapper : MapperBase<ImportBatch, ImportBatchDto>
{
    [MapperIgnoreSource(nameof(ImportBatch.Rows))]
    [MapperIgnoreSource(nameof(ImportBatch.Skips))]
    [MapperIgnoreSource(nameof(ImportBatch.CanRollback))]
    [MapperIgnoreSource(nameof(ImportBatch.EmployeeId))]
    [MapperIgnoreSource(nameof(ImportBatch.TenantId))]
    [MapperIgnoreSource(nameof(ImportBatch.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Rows))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Skips))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.SupersededByBatchId))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Periods))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.RecalculatingEmployees))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.RecalculationNotPermitted))]
    public override partial ImportBatchDto Map(ImportBatch source);
    [MapperIgnoreSource(nameof(ImportBatch.Rows))]
    [MapperIgnoreSource(nameof(ImportBatch.Skips))]
    [MapperIgnoreSource(nameof(ImportBatch.CanRollback))]
    [MapperIgnoreSource(nameof(ImportBatch.EmployeeId))]
    [MapperIgnoreSource(nameof(ImportBatch.TenantId))]
    [MapperIgnoreSource(nameof(ImportBatch.ConcurrencyStamp))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Rows))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Skips))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.SupersededByBatchId))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.Periods))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.RecalculatingEmployees))]
    [MapperIgnoreTarget(nameof(ImportBatchDto.RecalculationNotPermitted))]
    public override partial void Map(ImportBatch source, ImportBatchDto destination);
}

[Mapper]
public partial class ImportBatchRowToImportBatchRowDtoMapper : MapperBase<ImportBatchRow, ImportBatchRowDto>
{
    [MapperIgnoreSource(nameof(ImportBatchRow.ImportBatchId))]
    [MapperIgnoreSource(nameof(ImportBatchRow.TenantId))]
    public override partial ImportBatchRowDto Map(ImportBatchRow source);

    [MapperIgnoreSource(nameof(ImportBatchRow.ImportBatchId))]
    [MapperIgnoreSource(nameof(ImportBatchRow.TenantId))]
    public override partial void Map(ImportBatchRow source, ImportBatchRowDto destination);
}

[Mapper]
public partial class ImportBatchSkipToImportBatchSkipDtoMapper : MapperBase<ImportBatchSkip, ImportBatchSkipDto>
{
    [MapperIgnoreSource(nameof(ImportBatchSkip.ImportBatchId))]
    [MapperIgnoreSource(nameof(ImportBatchSkip.TenantId))]
    [MapperIgnoreSource(nameof(ImportBatchSkip.Id))]
    public override partial ImportBatchSkipDto Map(ImportBatchSkip source);

    [MapperIgnoreSource(nameof(ImportBatchSkip.ImportBatchId))]
    [MapperIgnoreSource(nameof(ImportBatchSkip.TenantId))]
    [MapperIgnoreSource(nameof(ImportBatchSkip.Id))]
    public override partial void Map(ImportBatchSkip source, ImportBatchSkipDto destination);
}
