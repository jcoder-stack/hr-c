using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

public class GetUnboundAccountListInput : PagedResultRequestDto
{
    public UnboundAccountStatus? Status { get; set; }
    public string? Filter { get; set; }
}
