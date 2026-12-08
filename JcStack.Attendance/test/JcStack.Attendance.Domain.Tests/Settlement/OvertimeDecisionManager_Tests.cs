using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对决定的两条限制：已封账的周期不能动；「以申请为准」只能用于有加班申请的天。</summary>
public class OvertimeDecisionManager_Tests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 10, 12);

    private readonly IOvertimeDecisionRepository _decisions = Substitute.For<IOvertimeDecisionRepository>();
    private readonly IOvertimeRequestRepository _requests = Substitute.For<IOvertimeRequestRepository>();
    private readonly IClosedPeriodGuard _guard = Substitute.For<IClosedPeriodGuard>();
    private readonly OvertimeDecisionManager _manager;

    public OvertimeDecisionManager_Tests()
    {
        _manager = new OvertimeDecisionManager(_decisions, _requests, _guard);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        services.AddSingleton<IGuidGenerator>(SimpleGuidGenerator.Instance);
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
        _guard.GetClosedRangesAsync(default, default).ReturnsForAnyArgs(new List<ClosedRange>());
        _decisions.GetListAsync(default, default, default).ReturnsForAnyArgs(new List<OvertimeDecision>());
        _requests.GetListAsync(default, default, default).ReturnsForAnyArgs(new List<OvertimeRequest>());
    }

    private Task DecideAsync(OvertimeDecisionBasis basis, int? manual = null)
        => _manager.DecideAsync(new[] { new OvertimeDecisionInput(Emp, Day, basis, manual) });

    [Fact]
    public async Task A_closed_period_refuses_both_deciding_and_revoking()
    {
        _guard.GetClosedRangesAsync(default, default).ReturnsForAnyArgs(new List<ClosedRange> { new(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "2026-10") });

        (await Should.ThrowAsync<BusinessException>(() => DecideAsync(OvertimeDecisionBasis.System))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        (await Should.ThrowAsync<BusinessException>(() => _manager.RevokeAsync(new[] { (Emp, Day) }))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
        await _decisions.DidNotReceiveWithAnyArgs().InsertAsync(default!, default, default);
    }

    [Fact]
    public async Task Taking_the_request_needs_a_request_on_that_day()
    {
        (await Should.ThrowAsync<BusinessException>(() => DecideAsync(OvertimeDecisionBasis.Application))).Code.ShouldBe(AttendanceErrorCodes.OvertimeDecisionWithoutRequest);

        // 没申请的天仍可以以系统为准或手填
        await DecideAsync(OvertimeDecisionBasis.Manual, 90);
        await _decisions.Received(1).InsertAsync(Arg.Is<OvertimeDecision>(d => d.Basis == OvertimeDecisionBasis.Manual && d.ManualMinutes == 90), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(1441)]
    public async Task Manual_overtime_must_be_within_a_day(int? minutes)
        => (await Should.ThrowAsync<BusinessException>(() => DecideAsync(OvertimeDecisionBasis.Manual, minutes))).Code.ShouldBe(AttendanceErrorCodes.OvertimeManualMinutesInvalid);
}
