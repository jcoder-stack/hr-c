using Xunit;

namespace JcStack.AttendanceHost.EntityFrameworkCore;

[CollectionDefinition(AttendanceHostTestConsts.CollectionDefinitionName)]
public class AttendanceHostEntityFrameworkCoreCollection : ICollectionFixture<AttendanceHostEntityFrameworkCoreFixture>
{

}
