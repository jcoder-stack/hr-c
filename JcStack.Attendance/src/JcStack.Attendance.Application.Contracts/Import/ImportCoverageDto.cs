using System;

namespace JcStack.Attendance.Import;

/// <summary>一个导入种类在当前周期的数据齐备度。</summary>
[Serializable]
public class ImportCoverageDto
{
    public ImportKind Kind { get; set; }
    /// <summary>周期内已导入数据的最早一天；花名册这类没有覆盖语义的种类恒为空。</summary>
    public DateOnly? CoveredFrom { get; set; }
    /// <summary>周期内已导入数据覆盖到的最后一天。批次之间可能有缺口，这个值只说明最远导到哪天。</summary>
    public DateOnly? CoveredThrough { get; set; }
    /// <summary>最近一个批次；为空表示这个种类一次都没导过。</summary>
    public Guid? LastBatchId { get; set; }
    public DateTime? LastBatchAtUtc { get; set; }
    /// <summary>最近一个与本期相交的批次在导入时记下的、因账号没有对应员工（不在花名册或未绑定）而跳过的行数；HR 忽略的账号不计。
    /// 绑定后的补入写回行原来所在的批次，所以更晚的这个批次可能仍保留导入时的数字，重导它才会刷新。</summary>
    public int SkippedNotInRoster { get; set; }
}
