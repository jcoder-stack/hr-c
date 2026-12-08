using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComMemberPresenceRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IWeComMemberPresenceRepository _repository;

    public WeComMemberPresenceRepository_Tests() => _repository = GetRequiredService<IWeComMemberPresenceRepository>();

    private static readonly DateTime T0 = new(2026, 10, 10, 1, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Presence_round_trips_and_accounts_query_is_exact()
    {
        var missing = new WeComMemberPresence(Guid.NewGuid(), null, "u001", T0);
        missing.Missing(T0.AddDays(1));
        var present = new WeComMemberPresence(Guid.NewGuid(), null, "u002", T0);
        present.Seen(T0.AddDays(2));

        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(missing);
            await _repository.InsertAsync(present);
        });

        var all = await WithUnitOfWorkAsync(() => _repository.GetAllAsync());
        all.Count.ShouldBe(2);
        var read = all.Single(p => p.Account == "u001");
        read.FirstSeenAtUtc.ShouldBe(T0);
        read.MissingSinceUtc.ShouldBe(T0.AddDays(1));
        all.Single(p => p.Account == "u002").LastSeenAtUtc.ShouldBe(T0.AddDays(2));

        var found = await WithUnitOfWorkAsync(() => _repository.GetByAccountsAsync(new[] { "u002", "U001" }));
        found.Select(p => p.Account).ShouldBe(new[] { "u002" });
        (await WithUnitOfWorkAsync(() => _repository.GetByAccountsAsync(Array.Empty<string>()))).ShouldBeEmpty();
    }
}
