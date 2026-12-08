using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Directory;

public interface IDepartmentAppService : IApplicationService
{
    Task<DepartmentDto> GetAsync(Guid id);
    Task<ListResultDto<DepartmentDto>> GetListAsync(GetDepartmentListInput input);
    Task<DepartmentDto> UpdateAsync(Guid id, UpdateDepartmentDto input);
    Task DeleteAsync(Guid id);
}
