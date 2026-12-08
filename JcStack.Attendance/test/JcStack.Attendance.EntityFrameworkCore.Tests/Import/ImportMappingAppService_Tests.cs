using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using JcStack.Attendance.Request;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Content;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class ImportMappingAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IImportMappingAppService _service;
    public ImportMappingAppService_Tests() => _service = GetRequiredService<IImportMappingAppService>();

    [Fact]
    public async Task Should_Return_Defaults_And_Accept_New_Mapping_Used_By_Import()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        var defaults = await _service.GetLeaveTypesAsync();
        defaults.Map["事假"].ShouldBe(LeaveType.Personal);
        defaults.Map.ShouldNotContainKey("育儿假");

        var map = new Dictionary<string, LeaveType>(defaults.Map) { ["育儿假"] = LeaveType.Other };
        await _service.UpdateLeaveTypesAsync(new LeaveTypeMapDto { Map = map });
        (await _service.GetLeaveTypesAsync()).Map["育儿假"].ShouldBe(LeaveType.Other);

        var batch = await GetRequiredService<IImportAppService>().ImportAsync(new ImportFileInput { Kind = ImportKind.Leave, File = new RemoteStreamContent(File.OpenRead(FixturePaths.WeCom("leave.xlsx")), "leave.xlsx") });
        batch.Created.ShouldBe(5);   // 005 育儿假 现在可导入；004（u004）未在花名册被跳过
        batch.Skipped.ShouldBe(1);
        batch.Failed.ShouldBe(2);
    }

    [Fact]
    public async Task Should_Reject_An_Empty_Key_Or_An_Undefined_Leave_Type_Without_Touching_The_Setting()
    {
        var empty = await Should.ThrowAsync<BusinessException>(() => _service.UpdateLeaveTypesAsync(new LeaveTypeMapDto { Map = new Dictionary<string, LeaveType> { [" "] = LeaveType.Sick } }));
        var undefined = await Should.ThrowAsync<BusinessException>(() => _service.UpdateLeaveTypesAsync(new LeaveTypeMapDto { Map = new Dictionary<string, LeaveType> { ["事假"] = (LeaveType)42 } }));

        empty.Code.ShouldBe(AttendanceErrorCodes.LeaveTypeMapInvalid);
        undefined.Code.ShouldBe(AttendanceErrorCodes.LeaveTypeMapInvalid);
        (await _service.GetLeaveTypesAsync()).Map["事假"].ShouldBe(LeaveType.Personal);
    }
}
