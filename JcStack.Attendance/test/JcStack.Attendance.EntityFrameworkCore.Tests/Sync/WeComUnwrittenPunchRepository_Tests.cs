using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComUnwrittenPunchRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IWeComUnwrittenPunchRepository _repository;

    public WeComUnwrittenPunchRepository_Tests() => _repository = GetRequiredService<IWeComUnwrittenPunchRepository>();

    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly DateOnly D5 = new(2026, 11, 5);
    private static readonly DateOnly D6 = new(2026, 11, 6);

    private static readonly DateTime Start = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);

    private static WeComUnwrittenPunch Punch(Guid employee, DateOnly date, int hour)
        => new(Guid.NewGuid(), null, employee, date, new DateTime(date.Year, date.Month, date.Day, hour, 0, 0, DateTimeKind.Utc), Run);

    [Fact]
    public async Task Replace_touches_only_the_given_people_and_days()
    {
        await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(
            new[] { A, B }, new[] { D5, D6 }, Start,
            new[] { Punch(A, D5, 1), Punch(A, D5, 2), Punch(A, D6, 1), Punch(B, D5, 1) }));

        var fresh = Punch(A, D5, 3);
        await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(new[] { A }, new[] { D5 }, Start, new[] { fresh }));

        var rows = await WithUnitOfWorkAsync(() => _repository.GetListAsync(new[] { A, B }, D5, D6));
        rows.Where(r => r.EmployeeId == A && r.Date == D5).Select(r => r.PunchTimeUtc).ShouldBe(new[] { fresh.PunchTimeUtc });
        rows.Count(r => r.EmployeeId == A && r.Date == D6).ShouldBe(1);
        rows.Count(r => r.EmployeeId == B && r.Date == D5).ShouldBe(1);

        await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(new[] { A }, new[] { D5 }, Start, Array.Empty<WeComUnwrittenPunch>()));
        (await WithUnitOfWorkAsync(() => _repository.GetListAsync(new[] { A }, D5, D5))).ShouldBeEmpty();

        var same = new DateTime(2026, 11, 5, 8, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 2; i++)
            await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(new[] { A }, new[] { D5 }, Start,
                new[] { new WeComUnwrittenPunch(Guid.NewGuid(), null, A, D5, same, Run) }));
        (await WithUnitOfWorkAsync(() => _repository.GetListAsync(new[] { A }, D5, D5))).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Replace_keeps_rows_of_the_day_before_the_start_time()
    {
        var (earlier, atStart, later) = (Punch(A, D5, 1), Punch(A, D5, 2), Punch(A, D5, 3));
        await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(new[] { A }, new[] { D5 }, Start, new[] { earlier, atStart, later }));

        await WithUnitOfWorkAsync(() => _repository.ReplaceAsync(new[] { A }, new[] { D5 }, atStart.PunchTimeUtc, Array.Empty<WeComUnwrittenPunch>()));

        (await WithUnitOfWorkAsync(() => _repository.GetListAsync(new[] { A }, D5, D5))).ShouldHaveSingleItem().Id.ShouldBe(earlier.Id);
    }
}
