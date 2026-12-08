using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IOvertimeMachinePersonRepository _people = null!;
    private readonly IOvertimeMachinePunchRepository _punches = null!;

    public OvertimeMachineRepository_Tests()
    {
        _people = GetRequiredService<IOvertimeMachinePersonRepository>();
        _punches = GetRequiredService<IOvertimeMachinePunchRepository>();
    }

    [Fact]
    public async Task Reads_punches_in_range_and_deletes_only_the_batch()
    {
        var person = new OvertimeMachinePerson(Guid.NewGuid(), null, "1001", "张三");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _people.InsertAsync(person);
            await _punches.InsertManyAsync(new[]
            {
                new OvertimeMachinePunch(Guid.NewGuid(), null, person.Id, new DateOnly(2026, 11, 3), 1260, first),
                new OvertimeMachinePunch(Guid.NewGuid(), null, person.Id, new DateOnly(2026, 11, 4), 1265, second),
                new OvertimeMachinePunch(Guid.NewGuid(), null, person.Id, new DateOnly(2026, 12, 4), 1270, second),
            });
        });

        var inRange = await WithUnitOfWorkAsync(() => _punches.GetListAsync(new[] { person.Id }, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        inRange.Count.ShouldBe(2);

        await WithUnitOfWorkAsync(() => _punches.DeleteByBatchAsync(first));

        var left = await WithUnitOfWorkAsync(() => _punches.GetListAsync(new[] { person.Id }, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)));
        left.ShouldHaveSingleItem().MinuteOfDay.ShouldBe(1265);
    }

    [Fact]
    public async Task Filters_people_by_whether_they_are_assigned_to_an_employee()
    {
        var assigned = new OvertimeMachinePerson(Guid.NewGuid(), null, "1001", "张三");
        assigned.AssignEmployee(AttendanceTestData.EmployeeAId);
        var pending = new OvertimeMachinePerson(Guid.NewGuid(), null, "1002", "李四");
        await WithUnitOfWorkAsync(() => _people.InsertManyAsync(new[] { assigned, pending }));

        (await WithUnitOfWorkAsync(() => _people.GetListAsync(null))).Count.ShouldBe(2);
        (await WithUnitOfWorkAsync(() => _people.GetListAsync(true))).ShouldHaveSingleItem().MachineNo.ShouldBe("1001");
        (await WithUnitOfWorkAsync(() => _people.GetListAsync(false))).ShouldHaveSingleItem().MachineNo.ShouldBe("1002");
    }
}
