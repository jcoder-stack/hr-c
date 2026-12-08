using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Sync;

/// <summary>通讯录成员；只取账号与姓名。</summary>
public sealed record WeComMember(string UserId, string Name);

/// <summary>一条打卡记录；<paramref name="SchCheckinTimeUtc"/> 为排班要求的打卡时刻，接口不给或为 0 时为 null。</summary>
public sealed record WeComPunch(
    string UserId, long GroupId, string GroupName, string CheckinType, string ExceptionType,
    DateTime CheckinTimeUtc, DateTime? SchCheckinTimeUtc);

/// <summary>日报里规则快照的一个班次段，秒数为当天零点起算。</summary>
public sealed record WeComShiftSegment(int WorkSec, int OffWorkSec);

public sealed record WeComDayRule(string UserId, DateTime DateUtc, string GroupName, IReadOnlyList<WeComShiftSegment> Segments, long? GroupId = null);

/// <param name="Type">day / halfday / hour。</param>
public sealed record WeComDateRange(string Type, DateTime BeginUtc, DateTime EndUtc, long DurationSec);

public sealed record WeComVacation(string TypeName, WeComDateRange Range);

/// <param name="Type">1 请假、2 补卡、3 出差、4 外出、5 加班。</param>
public sealed record WeComAttendanceControl(int Type, WeComDateRange Range);

/// <param name="State">补卡类型（如「下班-未打卡」），企微允许为空。</param>
/// <param name="DayUtc">补卡所属考勤日的零点（控件的 daymonthyear）；跨夜班凌晨补的卡归前一天，旧版控件没有时为 null。</param>
public sealed record WeComPunchCorrection(string? State, DateTime TimeUtc, DateTime? DayUtc = null);

/// <param name="Type">企微的控件名：Text / Textarea / Selector。</param>
/// <param name="Text">按展示文字取出的值（单选取所选项的中文名，多项以「、」连接）；空则为 null。</param>
public sealed record WeComApprovalControl(string Id, string Type, string? Title, string? Text);

/// <summary>审批流中一个有处理时间的动作；<paramref name="Status"/> 为企微 sp_status（如 4 为转审）。</summary>
public sealed record WeComApprovalAction(string UserId, int Status, string? Speech, DateTime TimeUtc);

public sealed record WeComApprovalComment(string UserId, DateTime TimeUtc, string? Content, int AttachmentCount);

/// <summary>审批单上除三类考勤控件外的内容：文本 / 单选控件、审批流水、抄送人与评论。</summary>
public sealed record WeComApprovalExtras(
    IReadOnlyList<WeComApprovalControl> Controls, IReadOnlyList<WeComApprovalAction> Actions,
    IReadOnlyList<string> Notifyees, IReadOnlyList<WeComApprovalComment> Comments)
{
    public static readonly WeComApprovalExtras Empty = new([], [], [], []);
}

/// <summary>审批单摘要；<paramref name="Extras"/> 带文本 / 单选控件、审批流水、抄送与评论，旧调用方可不传。</summary>
/// <param name="CompletedAtUtc">审批流中最后一个有处理时间的节点；没有则为 null。</param>
public sealed record WeComApproval(
    string SpNo, int Status, string ApplicantUserId, DateTime ApplyTimeUtc, DateTime? CompletedAtUtc,
    WeComVacation? Vacation, WeComAttendanceControl? Attendance, WeComPunchCorrection? PunchCorrection,
    WeComApprovalExtras? Extras = null);

public sealed record WeComApprovalLookup(WeComApproval? Approval, int ErrCode, string? ErrMsg);

/// <summary>发给一个成员的应用消息；卡片标题、描述、链接三项齐全发文字卡片，否则发纯文本 <paramref name="Text"/>。</summary>
public sealed record WeComOutgoingMessage(string ToUser, int AgentId, string? CardTitle, string? CardDescription, string? CardUrl, string? Text)
{
    public bool IsTextCard => !string.IsNullOrEmpty(CardTitle) && !string.IsNullOrEmpty(CardDescription) && !string.IsNullOrEmpty(CardUrl);
}

/// <param name="InvalidUser">收件人账号无效（不在应用可见范围或已删除），重试也发不到。</param>
public sealed record WeComSendResult(int ErrCode, string? ErrMsg, bool InvalidUser);
