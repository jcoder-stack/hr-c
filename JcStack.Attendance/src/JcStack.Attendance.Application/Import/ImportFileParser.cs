using System.IO;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using Volo.Abp;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Import;

/// <summary>按种类挑格式并解析成强类型行；格式不匹配返回 null 并给出可展示给 HR 的原因。单文件导入与批量导入共用。</summary>
public class ImportFileParser : ITransientDependency
{
    private readonly IWeComFileReader _reader;
    private readonly ImportFormatRegistry _formats;

    public ImportFileParser(IWeComFileReader reader, ImportFormatRegistry formats) { _reader = reader; _formats = formats; }

    /// <summary>按工作簿签名挑选能处理该文件的格式，再解析为强类型行。</summary>
    public virtual ImportParseResultBase? TryParse(ImportKind kind, Stream stream, out string? failureReason)
    {
        failureReason = null;
        try
        {
            return kind switch
            {
                ImportKind.Punch => Parse<PunchParseResult>(kind, stream),
                ImportKind.Leave => Parse<ApprovalParseResult<LeaveRow>>(kind, stream),
                ImportKind.Outing => Parse<ApprovalParseResult<OutingRow>>(kind, stream),
                ImportKind.BusinessTrip => Parse<ApprovalParseResult<BusinessTripRow>>(kind, stream),
                ImportKind.Makeup => Parse<ApprovalParseResult<MakeupRow>>(kind, stream),
                ImportKind.Roster => Parse<RosterParseResult>(kind, stream),
                ImportKind.Termination => Parse<TerminationParseResult>(kind, stream),
                ImportKind.Schedule => Parse<ScheduleParseResult>(kind, stream),
                ImportKind.Tag => Parse<TagParseResult>(kind, stream),
                ImportKind.HrRoster => Parse<HrRosterParseResult>(kind, stream),
                ImportKind.Overtime => Parse<OvertimeParseResult>(kind, stream),
                _ => throw new BusinessException(AttendanceErrorCodes.ImportKindUnsupported).WithData("Kind", kind)
            };
        }
        catch (BusinessException ex) when (ex.Code == AttendanceErrorCodes.ImportFileFormatInvalid)
        {
            failureReason = $"文件格式无效：{ex.Data["Reason"]}";
            return null;
        }
    }

    private TResult Parse<TResult>(ImportKind kind, Stream stream) where TResult : ImportParseResultBase
        => _formats.Resolve<TResult>(kind, stream).Parse(_reader, stream);
}
