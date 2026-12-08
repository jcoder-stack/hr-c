using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Serializable]
public class DepartmentDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string? Code { get; set; }
    public string Name { get; set; } = null!;
    public Guid? ParentId { get; set; }
}
