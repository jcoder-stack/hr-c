using System;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

public class AssignmentManager : DomainService
{
    private readonly IEmployeeAssignmentRepository _repository;
    public AssignmentManager(IEmployeeAssignmentRepository repository) => _repository = repository;

    public virtual async Task<EmployeeAssignment> CreateAsync(Guid? tenantId, Guid employeeId, Guid groupId, DateOnly effectiveDate, DateOnly? expiryDate, AssignmentSource source, Guid? ruleId, DateOnly? anchorDate = null)
    {
        var assignment = new EmployeeAssignment(GuidGenerator.Create(), tenantId, employeeId, groupId, effectiveDate, expiryDate, source, ruleId, anchorDate);
        await EnsureNoOverlapAsync(assignment);
        return assignment;
    }

    /// <summary>同一员工、同一来源的区间不得重叠；不同来源允许并存（解析时 Manual 优先）。</summary>
    public virtual async Task EnsureNoOverlapAsync(EmployeeAssignment assignment)
    {
        var existing = await _repository.GetListByEmployeeAsync(assignment.EmployeeId);
        if (existing.Any(e => e.Id != assignment.Id && e.Source == assignment.Source && e.Overlaps(assignment.EffectiveDate, assignment.ExpiryDate)))
            throw new BusinessException(AttendanceErrorCodes.AssignmentOverlap).WithData("EmployeeId", assignment.EmployeeId);
    }
}
