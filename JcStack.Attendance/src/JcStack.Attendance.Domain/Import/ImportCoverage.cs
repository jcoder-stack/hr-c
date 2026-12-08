using System;

namespace JcStack.Attendance.Import;

/// <summary>某个导入种类在一段区间内的覆盖事实：数据覆盖到哪一天，以及最近一个批次。</summary>
/// <param name="CoveredFrom">已导入数据在区间内的最早一天；<see cref="ImportKindExtensions.HasDateCoverage"/> 为 false 的种类恒为空。</param>
/// <param name="CoveredThrough">已导入数据在区间内的最后一天。批次之间可能有缺口，这个值只说明最远导到哪天。</param>
public sealed record ImportCoverage(ImportKind Kind, DateOnly? CoveredFrom, DateOnly? CoveredThrough, Guid LastBatchId, DateTime LastBatchAtUtc);
