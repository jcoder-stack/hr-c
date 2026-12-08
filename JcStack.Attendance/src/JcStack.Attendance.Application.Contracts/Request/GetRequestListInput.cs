using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Serializable]
public class GetRequestListInput : PagedResultRequestDto
{
    /// <summary>关键字，匹配员工姓名或工号。</summary>
    public string? Filter { get; set; }
    public Guid? EmployeeId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public ImportedRequestStatus? Status { get; set; }
}
