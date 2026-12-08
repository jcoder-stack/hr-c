using System;
using System.Collections.Generic;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Punch;

/// <summary>企微导出单元格的原文。Group 是两行表头的上一行（上班1、外出打卡…），同名列靠它区分；Tone、Link 是文件给它的颜色与外部链接。</summary>
public sealed record WeComRawCell(string? Group, string Name, string? Value, WeComCellTone? Tone = null, string? Link = null);

/// <summary>企微打卡导出的一行原文，只供 HR 与系统结果对照，不参与核算。
/// 按账号而不是员工存：账号绑定晚于导入时不必补录，没打卡的槽位也要留。</summary>
public class WeComRawPunchRow : BasicAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid ImportBatchId { get; private set; }
    public virtual WeComRawSheet Sheet { get; private set; }
    public virtual string WeComAccount { get; private set; } = null!;
    public virtual DateOnly Date { get; private set; }
    public virtual int RowNo { get; private set; }
    public virtual IReadOnlyList<WeComRawCell> Cells { get; private set; } = Array.Empty<WeComRawCell>();

    protected WeComRawPunchRow() { }

    public WeComRawPunchRow(Guid id, Guid? tenantId, Guid importBatchId, WeComRawSheet sheet, string weComAccount, DateOnly date, int rowNo, IReadOnlyList<WeComRawCell> cells) : base(id)
    {
        TenantId = tenantId;
        ImportBatchId = importBatchId;
        Sheet = sheet;
        WeComAccount = Check.NotNullOrWhiteSpace(weComAccount, nameof(weComAccount), AttendanceConsts.MaxCodeLength);
        Date = date;
        RowNo = rowNo;
        Cells = Check.NotNull(cells, nameof(cells));
    }
}
