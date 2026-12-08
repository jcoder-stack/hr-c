using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachinePersonManager : DomainService
{
    private readonly IOvertimeMachinePersonRepository _people;
    private readonly IEmployeeRepository _employees;

    public OvertimeMachinePersonManager(IOvertimeMachinePersonRepository people, IEmployeeRepository employees)
    {
        _people = people; _employees = employees;
    }

    /// <summary>员工档案变了之后，把还没对应的加班机人员按姓名对应上。</summary>
    public virtual async Task AutoAssignAsync()
    {
        var unassigned = await _people.GetListAsync(assigned: false);
        if (unassigned.Count == 0) return;
        var employees = (await _employees.GetListByNamesAsync(unassigned.Select(p => p.MachineName).Distinct().ToList())).ToLookup(e => e.Name);
        foreach (var person in unassigned)
        {
            if (person.FindAutoAssignee(employees[person.MachineName]) is not { } employeeId) continue;
            person.AssignEmployee(employeeId);
            await _people.UpdateAsync(person);
        }
    }
}
