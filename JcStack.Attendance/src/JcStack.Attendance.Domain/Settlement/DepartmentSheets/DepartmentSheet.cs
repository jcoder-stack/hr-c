using System;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>一张部门考勤表的框架：工作表名、标题、顺序。不含人——人与分块每月取自文员表（<see cref="DepartmentSheetSource"/> 指定哪些文员表并进来）。</summary>
public class DepartmentSheet : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    /// <summary>Excel 工作表名的长度上限与不允许的字符（技术限制）。</summary>
    public const int MaxNameLength = 31;
    private static readonly char[] InvalidNameChars = { '[', ']', ':', '*', '?', '/', '\\' };

    public virtual Guid? TenantId { get; protected set; }
    /// <summary>导出时的工作表名，租户内唯一。</summary>
    public virtual string Name { get; private set; } = default!;
    /// <summary>标题行里年月之后的文字，如「产品B生产人员考勤统计表」。</summary>
    public virtual string Title { get; private set; } = default!;
    public virtual int SortOrder { get; private set; }

    protected DepartmentSheet() { }

    public DepartmentSheet(Guid id, Guid? tenantId, string name, string title, int sortOrder) : base(id)
    {
        TenantId = tenantId;
        Update(name, title, sortOrder);
    }

    public virtual DepartmentSheet Update(string name, string title, int sortOrder)
    {
        name = Check.NotNullOrWhiteSpace(name, nameof(name), MaxNameLength).Trim();
        if (name.IndexOfAny(InvalidNameChars) >= 0)
            throw new BusinessException(AttendanceErrorCodes.DepartmentSheetNameInvalid).WithData("Name", name);
        Name = name;
        Title = Check.NotNullOrWhiteSpace(title, nameof(title), AttendanceConsts.MaxNameLength).Trim();
        SortOrder = sortOrder;
        return this;
    }

    /// <summary>把任意文字整理成可用的工作表名：去掉不允许的字符，超长截断。</summary>
    public static string SafeName(string text)
    {
        var name = new string(text.Where(ch => !InvalidNameChars.Contains(ch)).ToArray()).Trim().Trim('\'');
        if (name.Length == 0) name = "Sheet";
        return name.Length <= MaxNameLength ? name : name[..MaxNameLength];
    }
}
