using System.Threading.Tasks;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Volo.Abp;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

public class RequestPolicyAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IRequestPolicyAppService _service;
    public RequestPolicyAppService_Tests() => _service = GetRequiredService<IRequestPolicyAppService>();

    [Fact]
    public async Task Should_Create_Without_Business_Defaults_And_Reject_Duplicate_Type()
    {
        // 没有配置就等于没有这条规则：不显式给取整、扣午休，落库就是「不取整、不扣」，不能替业务方选 30 分钟/扣午休。
        var created = await _service.CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal });
        created.MinimumMinutes.ShouldBe(0); created.RoundingMinutes.ShouldBe(0); created.DeductLunch.ShouldBeFalse();
        created.DurationBasis.ShouldBe(LeaveDurationBasis.ScheduledWorkdays);

        (await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal })))
            .Code.ShouldBe(AttendanceErrorCodes.RequestPolicyAlreadyExists);

        var updated = await _service.UpdateAsync(created.Id, new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal, MinimumMinutes = 120, RoundingMinutes = 60, RoundingMode = RoundingMode.Nearest, DeductLunch = true, DurationBasis = LeaveDurationBasis.CalendarDays });
        updated.MinimumMinutes.ShouldBe(120); updated.DurationBasis.ShouldBe(LeaveDurationBasis.CalendarDays); updated.DeductLunch.ShouldBeTrue();

        // 0 = 不取整是合法业务口径（如天数制假期不需要按分钟取整），显式传 0 不能被当作非法值拒绝
        await _service.UpdateAsync(created.Id, new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal, RoundingMinutes = 0 });
        (await _service.GetAsync(created.Id)).RoundingMinutes.ShouldBe(0);

        // 外出没有假别可分，全租户只能有一行
        var outing = await _service.CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Outing });
        outing.LeaveType.ShouldBeNull();
        (await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Outing, MinimumMinutes = 30 })))
            .Code.ShouldBe(AttendanceErrorCodes.RequestPolicyAlreadyExists);
    }
}
