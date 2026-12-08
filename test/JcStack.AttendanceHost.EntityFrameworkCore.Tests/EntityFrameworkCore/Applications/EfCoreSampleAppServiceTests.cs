using JcStack.AttendanceHost.Samples;
using Xunit;

namespace JcStack.AttendanceHost.EntityFrameworkCore.Applications;

[Collection(AttendanceHostTestConsts.CollectionDefinitionName)]
public class EfCoreSampleAppServiceTests : SampleAppServiceTests<AttendanceHostEntityFrameworkCoreTestModule>
{

}
