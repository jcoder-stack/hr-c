using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Request;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class EfCoreRequestPolicyRepository : EfCoreRepository<IAttendanceDbContext, RequestPolicy, Guid>, IRequestPolicyRepository
{
    public EfCoreRequestPolicyRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<RequestPolicy?> FindAsync(RequestKind kind, LeaveType? leaveType, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.Kind == kind && x.LeaveType == leaveType, GetCancellationToken(cancellationToken));
}
