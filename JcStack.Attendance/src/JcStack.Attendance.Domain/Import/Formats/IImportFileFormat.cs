using System.Collections.Generic;
using System.IO;
using JcStack.Attendance.Import.Parsing;

namespace JcStack.Attendance.Import.Formats;

/// <summary>一种导出文件的版式：列名与解析规则封在实现类里，按工作簿签名自匹配。</summary>
public interface IImportFileFormat
{
    ImportKind Kind { get; }
    /// <summary>如 "WeCom.Leave.2026-08"，进报告与日志。</summary>
    string Name { get; }
    /// <summary>人可读的期望，如「sheet「假勤管理-请假」含列：审批编号、…」，匹配失败时拼进错误消息。</summary>
    string Expectation { get; }
    bool Matches(WorkbookSignature signature);

    /// <summary>匹配上时实际读取的 sheet：第一项是主 sheet，其余是辅助 sheet。</summary>
    IReadOnlyList<string> SheetsUsed(WorkbookSignature signature);

    /// <summary>没匹配上时的近似诊断：sheet 名对上却缺列，或列齐全却 sheet 名不符；都不是返回 null。只认这两种确定情况，不做模糊匹配。</summary>
    string? DiagnoseNearMiss(WorkbookSignature signature) => null;

    /// <summary>匹配上了但值得提醒的情况，如有多个 sheet 都符合、只用了第一个。</summary>
    string? MatchWarning(WorkbookSignature signature) => null;
}

public interface IImportFileFormat<out TResult> : IImportFileFormat where TResult : ImportParseResultBase
{
    TResult Parse(IWeComFileReader reader, Stream stream);
}
