using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Import;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.EntityFrameworkCore;

/// <summary>导入管线的大多数用例与花名册无关，默认放行；要验证门槛本身的用例用 <see cref="Enforce"/> 打开真实检查。</summary>
[Dependency(ReplaceServices = true)]
[ExposeServices(typeof(HrRosterImportedGate))]
public class TestHrRosterImportedGate : HrRosterImportedGate
{
    private static readonly AsyncLocal<bool> Enforced = new();

    public TestHrRosterImportedGate(IImportBatchRepository batches) : base(batches) { }

    public static void Enforce() => Enforced.Value = true;

    public override Task EnsureRosterImportedAsync() => Enforced.Value ? base.EnsureRosterImportedAsync() : Task.CompletedTask;
}
