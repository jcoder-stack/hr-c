using JcStack.AttendanceHost.Samples;
using Xunit;

namespace JcStack.AttendanceHost.EntityFrameworkCore.Domains;

[Collection(AttendanceHostTestConsts.CollectionDefinitionName)]
public class EfCoreSampleDomainTests : SampleDomainTests<AttendanceHostEntityFrameworkCoreTestModule>
{

}
