using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Policy;

public class RequestPolicyManager : DomainService
{
    private readonly IRequestPolicyRepository _repository;
    public RequestPolicyManager(IRequestPolicyRepository repository) => _repository = repository;

    public virtual async Task EnsureUniqueAsync(RequestPolicy policy)
    {
        var other = await _repository.FindAsync(policy.Kind, policy.LeaveType);
        if (other == null || other.Id == policy.Id) return;

        var exception = new BusinessException(AttendanceErrorCodes.RequestPolicyAlreadyExists).WithData("Kind", policy.Kind);
        if (policy.LeaveType is { } leaveType) exception.WithData("LeaveType", leaveType);
        throw exception;
    }
}
