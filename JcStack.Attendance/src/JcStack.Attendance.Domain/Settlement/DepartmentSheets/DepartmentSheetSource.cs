using System;
using System.IO;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>某周期起，一张文员表（文件 + 表）并进哪张部门考勤表、作为其中第几块。之后的周期没有另行指定时沿用。</summary>
public class DepartmentSheetSource : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string PeriodCode { get; private set; } = default!;
    /// <summary>文件名整理后的键，见 <see cref="KeyOf"/>。</summary>
    public virtual string FileKey { get; private set; } = default!;
    public virtual string SheetName { get; private set; } = default!;
    /// <summary>为空表示这个周期起明确不归并（单独成表），不再沿用更早的指定。</summary>
    public virtual Guid? DepartmentSheetId { get; private set; }
    /// <summary>块标题；为空取文员表自己的标题。</summary>
    public virtual string? BlockTitle { get; private set; }
    public virtual int SortOrder { get; private set; }

    protected DepartmentSheetSource() { }

    public DepartmentSheetSource(Guid id, Guid? tenantId, string periodCode, string fileKey, string sheetName) : base(id)
    {
        TenantId = tenantId;
        PeriodCode = Check.NotNullOrWhiteSpace(periodCode, nameof(periodCode), AttendanceConsts.PeriodCodeLength);
        FileKey = Check.NotNullOrWhiteSpace(fileKey, nameof(fileKey), AttendanceConsts.MaxRemarkLength);
        SheetName = Check.NotNull(sheetName, nameof(sheetName), AttendanceConsts.MaxNameLength);
    }

    public virtual DepartmentSheetSource Assign(Guid? departmentSheetId, string? blockTitle, int sortOrder)
    {
        DepartmentSheetId = departmentSheetId;
        BlockTitle = string.IsNullOrWhiteSpace(blockTitle) ? null : Check.Length(blockTitle.Trim(), nameof(blockTitle), AttendanceConsts.MaxNameLength);
        SortOrder = sortOrder;
        return this;
    }

    /// <summary>文员每月交的同一份表文件名常只差月份：去掉扩展名、数字与空白，不分大小写，剩下的相同就认作同一份。</summary>
    public static string KeyOf(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName.Trim());
        var key = new string(name.Where(ch => !char.IsDigit(ch) && !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();
        return key.Length > 0 ? key : name.ToLowerInvariant();
    }
}
