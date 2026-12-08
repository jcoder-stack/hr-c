using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using Shouldly;
using Microsoft.Extensions.Logging.Abstractions;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleRegenerationQueue_Tests
{
    private static readonly DateOnly PeriodFrom = new(2025, 12, 1);
    private static readonly DateOnly PeriodTo = new(2025, 12, 31);

    [Fact]
    public async Task Reads_Waiting_Jobs_By_The_Regeneration_Job_Name()
    {
        var reader = Substitute.For<IPendingJobReader>();
        reader.GetWaitingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<PendingJob>());

        await BuildQueue(reader).HasPendingOverlappingAsync(PeriodFrom, PeriodTo);

        await reader.Received(1).GetWaitingAsync(BackgroundJobNameAttribute.GetName<RegenerateScheduleArgs>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Only_A_Regeneration_Job_Whose_Range_Overlaps_Counts()
    {
        var overlapping = BuildQueue(
            RegenerationJob(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)),
            RegenerationJob(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 31)));
        (await overlapping.HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeTrue();

        var disjoint = BuildQueue(
            RegenerationJob(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)),
            RegenerationJob(new DateOnly(2025, 10, 1), new DateOnly(2025, 11, 30)));
        (await disjoint.HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeFalse();
    }

    [Fact]
    public async Task Jobs_Of_Another_Tenant_Never_Count()
    {
        var otherTenant = BuildQueue(RegenerationJob(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 31), Guid.NewGuid()));
        (await otherTenant.HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeFalse();
        (await BuildQueue(RegenerationJob(PeriodFrom, PeriodTo, Guid.NewGuid()))
            .HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, null, PeriodFrom, PeriodTo))).ShouldBeFalse();

        var reader = Substitute.For<IPendingJobReader>();
        reader.GetWaitingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<PendingJob>());
        reader.GetWaitingAsync(BackgroundJobNameAttribute.GetName<ReconcileAssignmentRulesArgs>(), Arg.Any<CancellationToken>())
            .Returns(new List<PendingJob> { new(Guid.NewGuid(), JsonSerializer.Serialize(new ReconcileAssignmentRulesArgs(Guid.NewGuid(), new List<Guid>()))) });
        (await BuildQueue(reader).HasPendingAssignmentFollowUpAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task A_Malformed_Job_Is_Skipped_Without_Throwing()
    {
        var mixed = BuildQueue(
            MalformedRegenerationJob(),
            RegenerationJob(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 31)));
        (await mixed.HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeTrue();

        (await BuildQueue(MalformedRegenerationJob()).HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeFalse();
    }

    [Fact]
    public async Task An_Equivalent_Job_Has_The_Same_Range_And_Employee_Set_In_Any_Order()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        (await BuildQueue(RegenerationJob(PeriodFrom, PeriodTo, employeeIds: new List<Guid> { b, a }))
            .HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, new List<Guid> { a, b }, PeriodFrom, PeriodTo))).ShouldBeTrue();

        var different = BuildQueue(
            RegenerationJob(PeriodFrom, PeriodTo, employeeIds: new List<Guid> { a }),
            RegenerationJob(PeriodFrom, PeriodTo.AddDays(1), employeeIds: new List<Guid> { a, b }));
        (await different.HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, new List<Guid> { a, b }, PeriodFrom, PeriodTo))).ShouldBeFalse();

        // 全员作业只与全员作业等价
        (await different.HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, null, PeriodFrom, PeriodTo))).ShouldBeFalse();
        var all = BuildQueue(RegenerationJob(PeriodFrom, PeriodTo));
        (await all.HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, new List<Guid> { a }, PeriodFrom, PeriodTo))).ShouldBeFalse();
        (await all.HasPendingEquivalentAsync(new RegenerateScheduleArgs(null, null, PeriodFrom, PeriodTo))).ShouldBeTrue();
    }

    [Fact]
    public async Task A_Queued_Employment_Change_Job_Blocks_The_Period_It_Overlaps()
    {
        // 登记离职日期入队的是另一个作业名，但它照样会重排；封账只看重排作业名就会放行，那个月停在登记之前的排班上
        var reader = Substitute.For<IPendingJobReader>();
        reader.GetWaitingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<PendingJob>());
        reader.GetWaitingAsync(BackgroundJobNameAttribute.GetName<ApplyEmploymentChangeArgs>(), Arg.Any<CancellationToken>())
            .Returns(new List<PendingJob> { EmploymentChangeJob(new DateOnly(2025, 12, 20), new DateOnly(2026, 1, 31)) });

        (await BuildQueue(reader).HasPendingOverlappingAsync(PeriodFrom, PeriodTo)).ShouldBeTrue();
    }

    [Theory]
    [InlineData(nameof(ReconcileAssignmentRulesArgs))]
    [InlineData(nameof(RegenerateScheduleArgs))]
    [InlineData(nameof(ApplyEmploymentChangeArgs))]
    public async Task Any_Waiting_Follow_Up_Job_Of_This_Tenant_Counts(string kind)
    {
        var name = kind switch
        {
            nameof(ReconcileAssignmentRulesArgs) => BackgroundJobNameAttribute.GetName<ReconcileAssignmentRulesArgs>(),
            nameof(RegenerateScheduleArgs) => BackgroundJobNameAttribute.GetName<RegenerateScheduleArgs>(),
            _ => BackgroundJobNameAttribute.GetName<ApplyEmploymentChangeArgs>()
        };
        var json = kind switch
        {
            nameof(ReconcileAssignmentRulesArgs) => JsonSerializer.Serialize(new ReconcileAssignmentRulesArgs(null, new List<Guid> { Guid.NewGuid() })),
            nameof(RegenerateScheduleArgs) => JsonSerializer.Serialize(new RegenerateScheduleArgs(null, null, PeriodFrom, PeriodTo)),
            _ => JsonSerializer.Serialize(new ApplyEmploymentChangeArgs(null, new List<Guid> { Guid.NewGuid() }, PeriodFrom, PeriodTo))
        };
        var reader = Substitute.For<IPendingJobReader>();
        reader.GetWaitingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<PendingJob>());
        reader.GetWaitingAsync(name, Arg.Any<CancellationToken>()).Returns(new List<PendingJob> { new(Guid.NewGuid(), json) });

        (await BuildQueue(reader).HasPendingAssignmentFollowUpAsync()).ShouldBeTrue();
    }

    private static PendingJob EmploymentChangeJob(DateOnly from, DateOnly to)
        => new(Guid.NewGuid(), JsonSerializer.Serialize(new ApplyEmploymentChangeArgs(null, new List<Guid> { Guid.NewGuid() }, from, to)));

    private static PendingJob MalformedRegenerationJob()
        => new(Guid.NewGuid(), "not-json");

    private static PendingJob RegenerationJob(DateOnly from, DateOnly to, Guid? tenantId = null, List<Guid>? employeeIds = null)
        => new(Guid.NewGuid(), JsonSerializer.Serialize(new RegenerateScheduleArgs(tenantId, employeeIds, from, to)));

    private static ScheduleRegenerationQueue BuildQueue(params PendingJob[] waiting)
    {
        var reader = Substitute.For<IPendingJobReader>();
        reader.GetWaitingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new List<PendingJob>(waiting));
        return BuildQueue(reader);
    }

    private static ScheduleRegenerationQueue BuildQueue(IPendingJobReader reader)
    {
        var serializer = Substitute.For<IBackgroundJobSerializer>();
        serializer.Deserialize(Arg.Any<string>(), Arg.Any<Type>())
            .Returns(ci => JsonSerializer.Deserialize((string)ci[0], (Type)ci[1])!);

        return new ScheduleRegenerationQueue(reader, serializer, Substitute.For<ICurrentTenant>(),
            NullLogger<ScheduleRegenerationQueue>.Instance);
    }
}
