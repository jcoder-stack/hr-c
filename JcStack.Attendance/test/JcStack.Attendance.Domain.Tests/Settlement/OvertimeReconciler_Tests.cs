using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class OvertimeReconciler_Tests
{
    [Theory]
    // 一致的天不用核对
    [InlineData(120, 120, null, null, true, OvertimeComparison.Agreed, 120)]
    // 没核对：不论有没有申请，先记系统数
    [InlineData(90, 120, null, null, false, OvertimeComparison.Differs, 90)]
    [InlineData(150, 120, null, null, false, OvertimeComparison.Differs, 150)]
    [InlineData(0, 480, null, null, false, OvertimeComparison.Differs, 0)]
    [InlineData(120, null, null, null, false, OvertimeComparison.Unrequested, 120)]
    // 核对后按 HR 选的依据
    [InlineData(90, 120, OvertimeDecisionBasis.System, null, true, OvertimeComparison.Differs, 90)]
    [InlineData(0, 480, OvertimeDecisionBasis.Application, null, true, OvertimeComparison.Differs, 480)]
    [InlineData(90, 120, OvertimeDecisionBasis.Manual, 60, true, OvertimeComparison.Differs, 60)]
    [InlineData(120, null, OvertimeDecisionBasis.System, null, true, OvertimeComparison.Unrequested, 120)]
    [InlineData(120, null, OvertimeDecisionBasis.Manual, 30, true, OvertimeComparison.Unrequested, 30)]
    // 以文员为准：按定下时记的文员分钟，不随系统或申请变
    [InlineData(120, 90, OvertimeDecisionBasis.Clerk, 150, true, OvertimeComparison.Differs, 150)]
    [InlineData(0, null, OvertimeDecisionBasis.Clerk, 120, true, OvertimeComparison.Unrequested, 120)]
    // 以申请为准之后申请单被删：退回未核对
    [InlineData(120, null, OvertimeDecisionBasis.Application, null, false, OvertimeComparison.Unrequested, 120)]
    public void Effective_overtime_follows_the_decision_or_the_system_figure(int system, int? requested, OvertimeDecisionBasis? basis, int? manual,
        bool confirmed, OvertimeComparison comparison, int effective)
    {
        OvertimeReconciler.Resolve(system, requested, basis, manual).ShouldBe(new OvertimeVerdict(confirmed, comparison, effective));
    }

    [Theory]
    // 文员表与打卡算的加班一致（比到 0.1 小时）：不用核对，按系统计
    [InlineData(120, null, null, 120, true, 120)]
    [InlineData(125, 60, null, 126, true, 125)]
    // 不一致、或两边都是 0：照旧等核对，先记系统数
    [InlineData(120, null, null, 90, false, 120)]
    [InlineData(0, 480, null, 0, false, 0)]
    // HR 已核对的按决定，不看文员
    [InlineData(120, null, OvertimeDecisionBasis.Manual, 120, true, 60)]
    public void Clerk_overtime_matching_the_punches_needs_no_review(int system, int? requested, OvertimeDecisionBasis? basis, int clerk, bool confirmed, int effective)
    {
        var verdict = OvertimeReconciler.Resolve(system, requested, basis, basis == OvertimeDecisionBasis.Manual ? 60 : null, clerk);
        (verdict.Confirmed, verdict.EffectiveMinutes).ShouldBe((confirmed, effective));
    }

    // 以文员为准与手填一样要带一个 0–24 小时的数
    [Theory]
    [InlineData(OvertimeDecisionBasis.Clerk, null)]
    [InlineData(OvertimeDecisionBasis.Clerk, 24 * 60 + 1)]
    [InlineData(OvertimeDecisionBasis.Manual, -1)]
    public void Clerk_and_manual_decisions_need_minutes_within_a_day(OvertimeDecisionBasis basis, int? minutes)
    {
        Should.Throw<Volo.Abp.BusinessException>(() => new OvertimeDecision(System.Guid.NewGuid(), null, System.Guid.NewGuid(), new System.DateOnly(2026, 10, 8), basis, minutes))
            .Code.ShouldBe(AttendanceErrorCodes.OvertimeManualMinutesInvalid);
    }

    [Fact]
    public void Switching_to_a_basis_without_minutes_drops_the_stored_figure()
    {
        var decision = new OvertimeDecision(System.Guid.NewGuid(), null, System.Guid.NewGuid(), new System.DateOnly(2026, 10, 8), OvertimeDecisionBasis.Clerk, 150);
        decision.Decide(OvertimeDecisionBasis.System, 150);
        decision.ManualMinutes.ShouldBeNull();
    }
}
