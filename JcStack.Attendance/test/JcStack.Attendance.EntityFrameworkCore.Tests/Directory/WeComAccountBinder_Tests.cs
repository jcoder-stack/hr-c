using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Directory;

public class WeComAccountBinder_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateOnly From = new(2026, 9, 1);
    private static readonly DateOnly To = new(2026, 9, 30);

    private readonly WeComAccountBinder _binder;
    private readonly IEmployeeRepository _employees;
    private readonly IUnboundAccountRepository _unbound;

    public WeComAccountBinder_Tests()
    {
        _binder = GetRequiredService<WeComAccountBinder>();
        _employees = GetRequiredService<IEmployeeRepository>();
        _unbound = GetRequiredService<IUnboundAccountRepository>();
    }

    private async Task<Employee> SeedEmployeeAsync(string name, DateOnly? hire = null, DateOnly? leave = null, string? account = null)
    {
        var employee = new Employee(Guid.NewGuid(), null, name).CorrectHireDate(hire ?? new DateOnly(2025, 1, 1));
        if (leave is { } l) employee.Terminate(l);
        if (account != null) employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        return await _employees.InsertAsync(employee, autoSave: true);
    }

    private Task<BindingOutcome> BindAsync(bool dryRun, params SeenAccount[] seen)
        => WithUnitOfWorkAsync(() => _binder.BindAsync(seen, dryRun));

    private static SeenAccount Seen(string account, params string[] names) => new(account, names, From, To);

    private Task<string?> WeComOfAsync(Guid employeeId)
        => WithUnitOfWorkAsync(async () => (await _employees.GetAsync(employeeId, includeDetails: true)).FindExternalId(ExternalIdProvider.WeCom));

    private Task<UnboundAccount?> UnboundOfAsync(string account)
        => WithUnitOfWorkAsync(() => _unbound.FindByAccountAsync(account));

    [Fact]
    public async Task Binds_Every_Account_Whose_Names_Point_To_One_Employee_Employed_At_The_Time()
    {
        var jia = await SeedEmployeeAsync("验甲");
        var chen = new Employee(Guid.NewGuid(), null, "验辰");
        chen.CorrectHireDate(new DateOnly(2026, 1, 1)).Terminate(new DateOnly(2026, 3, 31)).Rehire(new DateOnly(2026, 9, 1));
        await WithUnitOfWorkAsync(() => _employees.InsertAsync(chen, autoSave: true));
        await WithUnitOfWorkAsync(() => _unbound.InsertAsync(
            new UnboundAccount(Guid.NewGuid(), null, "yanchou", new[] { "验丑" }, From, From, UnboundAccountReason.NotInRoster), autoSave: true));
        var chou = await SeedEmployeeAsync("验丑");
        var ding = await SeedEmployeeAsync("验丁");

        var outcome = await BindAsync(false,
            Seen("yanjia", "验甲（质量部）"),
            new SeenAccount("yanchen", new[] { "验辰" }, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)),
            Seen("yanchou", "验丑"),
            Seen("yanding", "Kilian 验戊", "验丁（品质）"));

        outcome.Bound.ShouldBe(new[] { "yanjia", "yanchen", "yanchou", "yanding" }, ignoreOrder: true);
        outcome.Unbound.ShouldBeEmpty();
        var externalId = await WithUnitOfWorkAsync(async () =>
            (await _employees.GetAsync(jia.Id, includeDetails: true)).ExternalIds.Single(x => x.Provider == ExternalIdProvider.WeCom));
        externalId.Value.ShouldBe("yanjia");
        externalId.BindingSource.ShouldBe(ExternalIdBindingSource.AutoByName);
        externalId.MatchedName.ShouldBe("验甲（质量部）");
        (await WeComOfAsync(chen.Id)).ShouldBe("yanchen");
        var row = await UnboundOfAsync("yanchou");
        row!.Status.ShouldBe(UnboundAccountStatus.Bound);
        row.BoundEmployeeId.ShouldBe(chou.Id);
        (await WeComOfAsync(chou.Id)).ShouldBe("yanchou");
        // 只有一个姓名对上花名册时按它绑，记下的是对上的那个原始姓名
        (await WithUnitOfWorkAsync(async () => (await _employees.GetAsync(ding.Id, includeDetails: true)).ExternalIds.Single(x => x.Provider == ExternalIdProvider.WeCom)))
            .MatchedName.ShouldBe("验丁（品质）");
    }

    [Fact]
    public async Task Leaves_Every_Ambiguous_Account_Pending_With_Its_Reason()
    {
        var duplicate = await SeedEmployeeAsync("验子");
        await SeedEmployeeAsync("验子（二车间）");
        var ren = await SeedEmployeeAsync("验壬");
        var gui = await SeedEmployeeAsync("验癸");
        var leaver = await SeedEmployeeAsync("验己", leave: From.AddDays(-1));
        var otherAccount = await SeedEmployeeAsync("验庚", account: "yangeng-old");
        var xin = await SeedEmployeeAsync("验辛");
        var unboundByHr = await SeedEmployeeAsync("验癸甲");
        await SeedEmployeeAsync("验卯", account: "yanmao");
        var yin = await SeedEmployeeAsync("验寅", account: "yanyin-new");
        var wu = await SeedEmployeeAsync("验午");
        await WithUnitOfWorkAsync(async () =>
        {
            await _unbound.InsertAsync(new UnboundAccount(Guid.NewGuid(), null, "yanguijia", new[] { "验癸甲" }, From, From, UnboundAccountReason.NotInRoster).Unbind(), autoSave: true);
            await _unbound.InsertAsync(new UnboundAccount(Guid.NewGuid(), null, "yanyin-old", new[] { "验寅" }, From, From, UnboundAccountReason.NotInRoster).MarkBound(yin.Id), autoSave: true);
            await _unbound.InsertAsync(new UnboundAccount(Guid.NewGuid(), null, "yanwu", new[] { "验午" }, From, From, UnboundAccountReason.NotInRoster).Ignore(), autoSave: true);
        });

        var outcome = await BindAsync(false,
            Seen("yanyi", "验乙（已离职）"),
            Seen("yanzi", "验子", "验丑丑"),
            Seen("yanren", "验壬", "验癸"),
            Seen("yanji", "验己"),
            Seen("yangeng-new", "验庚"),
            Seen("yanxin1", "验辛"), Seen("yanxin2", "验辛（销售部）"),
            Seen("yanguijia", "验癸甲"),
            Seen("yanmao", "验卯（改名）", "别名"),
            Seen("yanyin-old", "验寅"),
            new SeenAccount("yanwu", new[] { "验午" }, From, To.AddDays(5)));

        outcome.Bound.ShouldBeEmpty();
        outcome.Unbound.ShouldBe(new[] { "yanyi", "yanzi", "yanren", "yanji", "yangeng-new", "yanxin1", "yanxin2", "yanguijia", "yanyin-old" }, ignoreOrder: true);
        outcome.Ignored.ShouldBe(new[] { "yanwu" });

        var missing = await UnboundOfAsync("yanyi");
        missing!.Status.ShouldBe(UnboundAccountStatus.Pending);
        missing.Reason.ShouldBe(UnboundAccountReason.NotInRoster);
        missing.SeenNames.ShouldBe(new[] { "验乙（已离职）" });
        missing.FirstSeen.ShouldBe(From);
        missing.LastSeen.ShouldBe(To);
        (await UnboundOfAsync("yanzi"))!.Reason.ShouldBe(UnboundAccountReason.DuplicateNameInRoster);
        (await UnboundOfAsync("yanren"))!.Reason.ShouldBe(UnboundAccountReason.MultipleNamesForAccount);
        (await UnboundOfAsync("yanji"))!.Reason.ShouldBe(UnboundAccountReason.NotInRoster);
        (await UnboundOfAsync("yangeng-new"))!.Reason.ShouldBe(UnboundAccountReason.EmployeeBoundToOtherAccount);
        // 同一批两个账号落到同一人：谁也不绑
        (await UnboundOfAsync("yanxin1"))!.Reason.ShouldBe(UnboundAccountReason.DuplicateNameInRoster);
        (await UnboundOfAsync("yanxin2"))!.Reason.ShouldBe(UnboundAccountReason.DuplicateNameInRoster);
        (await UnboundOfAsync("yanguijia"))!.Reason.ShouldBe(UnboundAccountReason.UnboundByHr);
        (await UnboundOfAsync("yanmao")).ShouldBeNull();
        var reopened = await UnboundOfAsync("yanyin-old");
        reopened!.Status.ShouldBe(UnboundAccountStatus.Pending);
        reopened.Reason.ShouldBe(UnboundAccountReason.EmployeeBoundToOtherAccount);
        reopened.BoundEmployeeId.ShouldBeNull();
        var ignored = await UnboundOfAsync("yanwu");
        ignored!.Status.ShouldBe(UnboundAccountStatus.Ignored);
        ignored.LastSeen.ShouldBe(From);

        foreach (var id in new[] { duplicate.Id, ren.Id, gui.Id, leaver.Id, xin.Id, unboundByHr.Id, wu.Id })
            (await WeComOfAsync(id)).ShouldBeNull();
        (await WeComOfAsync(otherAccount.Id)).ShouldBe("yangeng-old");
    }

    [Fact]
    public async Task Dry_Run_Writes_Nothing()
    {
        var employee = await SeedEmployeeAsync("验癸");

        var outcome = await BindAsync(true, Seen("yangui", "验癸"), Seen("yanzi", "验子"));

        outcome.Bound.ShouldBe(new[] { "yangui" });
        outcome.Unbound.ShouldBe(new[] { "yanzi" });
        (await WeComOfAsync(employee.Id)).ShouldBeNull();
        (await UnboundOfAsync("yanzi")).ShouldBeNull();
    }
}
