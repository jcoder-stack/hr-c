using System;
using Volo.Abp;

namespace JcStack.Attendance.Request;

public class MakeupRequest : ImportedRequestBase
{
    public virtual DateOnly Date { get; private set; }
    public virtual PunchType? PunchType { get; private set; }
    /// <summary>企微「补卡班次」原文，如「下班-未打卡」；企微当天没有班次时为空。只作复核参考，核算不读。</summary>
    public virtual string? SlotText { get; private set; }
    public virtual DateTime PunchTimeUtc { get; private set; }
    /// <summary>由本申请生成的 Source=Makeup 打卡；企微已合并成正常(补卡)时为 null。</summary>
    public virtual Guid? CreatedPunchRecordId { get; private set; }

    protected MakeupRequest() { }
    public MakeupRequest(Guid id, Guid? tenantId, Guid employeeId, string externalRecordId, Guid? importBatchId) : base(id, tenantId, employeeId, externalRecordId, importBatchId) { }

    public virtual MakeupRequest SetDetails(DateOnly date, PunchType? punchType, string? slotText, DateTime punchTimeUtc)
    {
        Date = date;
        PunchType = punchType;
        SlotText = Check.Length(slotText, nameof(slotText), AttendanceConsts.MaxShortTextLength);
        PunchTimeUtc = punchTimeUtc;
        return this;
    }

    public virtual MakeupRequest LinkPunch(Guid? punchRecordId) { CreatedPunchRecordId = punchRecordId; return this; }
}
