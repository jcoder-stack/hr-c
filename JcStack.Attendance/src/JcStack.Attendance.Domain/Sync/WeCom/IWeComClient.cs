using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Sync;

/// <summary>读取企微的通讯录、打卡与审批，发送应用消息；access_token 按企业与密钥在内存缓存。</summary>
public interface IWeComClient
{
    Task<IReadOnlyList<WeComMember>> GetMembersAsync(WeComConnection connection, CancellationToken cancellationToken = default);

    /// <summary>userIds ≤ 100，区间 ≤ 30 天，超出抛 ArgumentException；调用方负责切分。单人查询遇成员已删除返回空列表，整批报账号无效时逐人重查。</summary>
    Task<IReadOnlyList<WeComPunch>> GetPunchesAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>逐个单查打卡，返回企微报账号无效（301023）的账号；其他错误抛异常。混批时企微会悄悄略过这些账号，只有单查才报。区间 ≤ 30 天，人数不限。</summary>
    Task<IReadOnlyList<string>> FindGoneAccountsAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>userIds ≤ 100，区间 ≤ 30 天，超出抛 ArgumentException；起止应为当地零点（接口按整天取）。单人查询遇成员已删除返回空列表，整批报账号无效时逐人重查。</summary>
    Task<IReadOnlyList<WeComDayRule>> GetDayRulesAsync(
        WeComConnection connection, IReadOnlyList<string> userIds, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>单个成员的日报（含规则快照、汇总、异常与假勤项），区间 ≤ 30 天，起止应为当地零点。成员已删除或账号不在通讯录（60111）返回空列表。</summary>
    Task<IReadOnlyList<WeComDayReport>> GetDayReportsAsync(
        WeComConnection connection, string userId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>单个成员的打卡明细（含地点、WiFi、设备、备注），区间 ≤ 30 天。成员已删除或账号不在通讯录（60111）返回空列表。</summary>
    Task<IReadOnlyList<WeComPunchDetail>> GetPunchDetailsAsync(
        WeComConnection connection, string userId, DateTime fromUtc, DateTime toUtc,
        CancellationToken cancellationToken = default);

    /// <summary>按提交时间列单号，区间 ≤ 31 天；recordType 1 请假 / 2 补卡 / 3 出差 / 4 外出；creatorUserId 非空时只列该申请人的。</summary>
    Task<IReadOnlyList<string>> ListApprovalNumbersAsync(
        WeComConnection connection, DateTime fromUtc, DateTime toUtc, int recordType, string? creatorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>errcode ≠ 0 时不抛异常，返回 Approval = null 与错误码，由调用方记录。</summary>
    Task<WeComApprovalLookup> GetApprovalAsync(WeComConnection connection, string spNo, CancellationToken cancellationToken = default);

    /// <summary>测试连接：取 token、拉通讯录、再拉通讯录第一人当天的打卡（验证打卡权限），返回通讯录人数。</summary>
    Task<int> ProbeAsync(WeComConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// 给一个成员发应用消息。errcode ≠ 0 不抛异常，原样返回由调用方记结果；
    /// 返回的 invaliduser 含收件人或 errcode 为 81013（接收人全部无效）时 InvalidUser 为 true。
    /// </summary>
    Task<WeComSendResult> SendMessageAsync(WeComConnection connection, WeComOutgoingMessage message, CancellationToken cancellationToken = default);
}
