using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Policy;

public interface IRequestPolicyAppService : IApplicationService
{
    Task<RequestPolicyDto> GetAsync(Guid id);
    Task<ListResultDto<RequestPolicyDto>> GetListAsync();
    Task<RequestPolicyDto> CreateAsync(CreateUpdateRequestPolicyDto input);
    Task<RequestPolicyDto> UpdateAsync(Guid id, CreateUpdateRequestPolicyDto input);
    Task DeleteAsync(Guid id);
}
