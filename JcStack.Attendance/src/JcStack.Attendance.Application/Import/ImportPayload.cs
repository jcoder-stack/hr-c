using System;
using System.Collections.Generic;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import;

/// <summary>一次导入的全部输入：已经解析成强类型行的数据，加上它从哪儿来。<paramref name="SourceName"/> 会成为批次名，文件导入填文件名，接企微 API 时填接口与区间。
/// <paramref name="Month"/> 只对按月导入的 HR 花名册有意义，取所属月份任一天。
/// <paramref name="BatchId"/> 是批量导入预先生成的批次 Id。<paramref name="SyncRunId"/> 只在接口同步时填。
/// <paramref name="EmployeeId"/> 只在按人同步时填。<paramref name="CoveredRange"/> 非空时就是批次的数据区间，没有行也照记。
/// <paramref name="RangeFollowsChanges"/> 让数据区间再放宽到本批影响核算的审批单：周期全量同步改到相邻月份的结果时，那个周期才会显示需重算。</summary>
public sealed record ImportPayload(ImportKind Kind, string SourceName, bool DryRun, ImportParseResultBase Parsed, DateOnly? Month = null, Guid? BatchId = null,
    ImportBatchOrigin Origin = ImportBatchOrigin.Upload, Guid? SyncRunId = null, Guid? EmployeeId = null, (DateOnly From, DateOnly To)? CoveredRange = null, bool RangeFollowsChanges = false);

/// <summary>批次与逐行结果：接口同步要按新建 / 更新 / 撤销行的账号挑出需要重算的人，批次计数给不出这些。
/// <paramref name="AffectedRanges"/> 是本批真正影响核算的审批单的日期区间。</summary>
public sealed record ImportRunResult(ImportBatch Batch, IReadOnlyList<ImportOutcome> Outcomes, IReadOnlyList<(DateOnly From, DateOnly To)> AffectedRanges);
