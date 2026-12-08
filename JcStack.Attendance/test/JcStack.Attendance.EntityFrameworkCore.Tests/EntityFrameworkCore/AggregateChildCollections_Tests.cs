using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace JcStack.Attendance.EntityFrameworkCore;

public class AggregateChildCollections_Tests : AttendanceEntityFrameworkCoreTestBase
{
    // 对账只在脱离跟踪的更新时才跑，线上很少走到；形状不合要求要在这里暴露，而不是等线上第一次更新
    [Fact]
    public async Task Every_Aggregate_Repository_Maps_An_Aggregate_That_Can_Be_Reconciled()
    {
        var aggregates = typeof(EfCoreAggregateRepository<>).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.BaseType is { IsGenericType: true } b && b.GetGenericTypeDefinition() == typeof(EfCoreAggregateRepository<>))
            .Select(t => t.BaseType!.GetGenericArguments()[0])
            .ToList();
        aggregates.ShouldNotBeEmpty();

        await WithUnitOfWorkAsync(async () =>
        {
            var model = ((DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync()).Model;
            foreach (var aggregate in aggregates)
                AggregateChildCollections.Describe(model.FindEntityType(aggregate)!).ShouldNotBeEmpty();
        });
    }

    [Fact]
    public async Task An_Aggregate_Whose_Collection_Is_Initialized_When_Not_Loaded_Is_Rejected()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            var model = ((DbContext)await GetRequiredService<IDbContextProvider<IAttendanceDbContext>>().GetDbContextAsync()).Model;
            Should.Throw<NotSupportedException>(() => AggregateChildCollections.Describe(model.FindEntityType(typeof(RecalculationRun))!))
                .Message.ShouldContain(nameof(RecalculationRun.FailedItems));
        });
    }
}
