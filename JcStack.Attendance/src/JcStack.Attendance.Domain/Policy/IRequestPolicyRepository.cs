using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Request;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IRequestPolicyRepository : IBasicRepository<RequestPolicy, Guid>
{
    Task<RequestPolicy?> FindAsync(RequestKind kind, LeaveType? leaveType, CancellationToken cancellationToken = default);
}
