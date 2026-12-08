using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

[Authorize(AttendancePermissions.RequestPolicies.Default)]
public class RequestPolicyAppService : AttendanceAppService, IRequestPolicyAppService
{
    private readonly IRequestPolicyRepository _repository;
    private readonly RequestPolicyManager _manager;

    public RequestPolicyAppService(IRequestPolicyRepository repository, RequestPolicyManager manager)
    {
        _repository = repository; _manager = manager;
    }

    public virtual async Task<RequestPolicyDto> GetAsync(Guid id) => ObjectMapper.Map<RequestPolicy, RequestPolicyDto>(await _repository.GetAsync(id));

    public virtual async Task<ListResultDto<RequestPolicyDto>> GetListAsync()
        => new(ObjectMapper.Map<List<RequestPolicy>, List<RequestPolicyDto>>(await _repository.GetListAsync()));

    [Authorize(AttendancePermissions.RequestPolicies.Create)]
    public virtual async Task<RequestPolicyDto> CreateAsync(CreateUpdateRequestPolicyDto input)
    {
        var policy = new RequestPolicy(GuidGenerator.Create(), CurrentTenant.Id, input.Kind, input.LeaveType, input.DurationBasis, input.MinimumMinutes, input.RoundingMinutes, input.RoundingMode, input.DeductLunch, input.Unit, input.MinimumHalfDays, input.CountOutsideShift);
        await _manager.EnsureUniqueAsync(policy);
        await _repository.InsertAsync(policy);
        return ObjectMapper.Map<RequestPolicy, RequestPolicyDto>(policy);
    }

    [Authorize(AttendancePermissions.RequestPolicies.Update)]
    public virtual async Task<RequestPolicyDto> UpdateAsync(Guid id, CreateUpdateRequestPolicyDto input)
    {
        var policy = await _repository.GetAsync(id);
        policy.SetRules(input.DurationBasis, input.MinimumMinutes, input.RoundingMinutes, input.RoundingMode, input.DeductLunch, input.Unit, input.MinimumHalfDays, input.CountOutsideShift);
        await _repository.UpdateAsync(policy);
        return ObjectMapper.Map<RequestPolicy, RequestPolicyDto>(policy);
    }

    [Authorize(AttendancePermissions.RequestPolicies.Delete)]
    public virtual async Task DeleteAsync(Guid id) => await _repository.DeleteAsync(id);
}
