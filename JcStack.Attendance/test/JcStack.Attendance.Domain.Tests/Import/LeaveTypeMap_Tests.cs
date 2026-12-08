using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import;

public class LeaveTypeMap_Tests
{
    [Fact]
    public void Should_Reject_Undefined_Numeric_And_Unknown_Names()
    {
        Should.Throw<BusinessException>(() => LeaveTypeMap.Parse("{\"事假\":\"50\"}")).Code.ShouldBe(AttendanceErrorCodes.LeaveTypeMapInvalid);
        Should.Throw<BusinessException>(() => LeaveTypeMap.Parse("{\"事假\":\"Vacation\"}")).Code.ShouldBe(AttendanceErrorCodes.LeaveTypeMapInvalid);
        LeaveTypeMap.Parse("{\"事假\":\"personal\"}")["事假"].ShouldBe(JcStack.Attendance.Request.LeaveType.Personal);   // 名称不区分大小写
    }
}
