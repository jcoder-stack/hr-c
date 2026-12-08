using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using Xunit;

namespace JcStack.Attendance.McpKeys;

public class McpKeyAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IMcpKeyAppService _service;
    private readonly McpKeyManager _manager;
    private readonly IMcpKeyRepository _repository;

    public McpKeyAppService_Tests()
    {
        _service = GetRequiredService<IMcpKeyAppService>();
        _manager = GetRequiredService<McpKeyManager>();
        _repository = GetRequiredService<IMcpKeyRepository>();
    }

    private Guid Me => GetRequiredService<ICurrentUser>().GetId();

    private Task<McpKey> SeedForAsync(Guid userId, string name)
        => WithUnitOfWorkAsync(async () =>
        {
            var (key, _) = await _manager.CreateAsync(userId, name, null);
            return await _repository.InsertAsync(key, autoSave: true);
        });

    [Fact]
    public async Task My_List_Shows_Only_My_Keys_With_Status_And_Limit_And_Revoking_Records_Me()
    {
        var created = await _service.CreateAsync(new CreateMcpKeyDto { Name = "我的" });
        await SeedForAsync(Guid.NewGuid(), "别人的");

        var mine = await _service.GetMyListAsync();

        mine.Items.Select(k => k.Name).ShouldBe(new[] { "我的" });
        mine.Items[0].Status.ShouldBe(McpKeyStatus.Usable);
        mine.MaxPerUser.ShouldBe(5);
        created.PlainKey.ShouldStartWith(McpKeyConsts.KeyPrefix);
        created.Key.Prefix.ShouldBe(created.PlainKey[..McpKeyConsts.PrefixLength]);

        await _service.RevokeAsync(created.Key.Id);

        (await WithUnitOfWorkAsync(() => _repository.GetAsync(created.Key.Id))).RevokedBy.ShouldBe(Me);
        (await _service.GetMyListAsync()).Items.Single().Status.ShouldBe(McpKeyStatus.Revoked);
    }

    [Fact]
    public async Task Only_A_Key_That_Is_No_Longer_Usable_Can_Be_Deleted_And_The_Row_Stays_For_Audit()
    {
        var usable = await _service.CreateAsync(new CreateMcpKeyDto { Name = "还在用" });
        var ex = await Should.ThrowAsync<BusinessException>(() => _service.DeleteAsync(usable.Key.Id));
        ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyUsableCannotBeDeleted);

        // 过期而未撤销的密钥仍占着名字；删掉后名字要能再用，行本身留给审计按密钥 Id 回查
        var expired = await WithUnitOfWorkAsync(() => _repository.InsertAsync(
            new McpKey(Guid.NewGuid(), null, Me, "旧的", McpKeyManager.HashOf(Guid.NewGuid().ToString()), "hrc_old0",
                GetRequiredService<IClock>().Now.AddMinutes(-1)),
            autoSave: true));

        await _service.DeleteAsync(expired.Id);
        await _service.CreateAsync(new CreateMcpKeyDto { Name = "旧的" });

        var list = (await _service.GetMyListAsync()).Items;
        list.ShouldContain(k => k.Id == usable.Key.Id);
        list.ShouldAllBe(k => k.Id != expired.Id);
        using (GetRequiredService<IDataFilter>().Disable<ISoftDelete>())
        {
            var row = await WithUnitOfWorkAsync(() => _repository.GetAsync(expired.Id));
            row.IsDeleted.ShouldBeTrue();
            row.DeleterId.ShouldBe(Me);
        }
    }

}

public class McpKeyAppService_WithoutManageAll_Tests : AttendanceEntityFrameworkCoreTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.McpKeys.ManageAll);
        services.Replace(ServiceDescriptor.Singleton(checker));
    }

    [Fact]
    public async Task Revoke_Or_Delete_Of_Someone_Elses_Key_Needs_ManageAll()
    {
        var manager = GetRequiredService<McpKeyManager>();
        var repository = GetRequiredService<IMcpKeyRepository>();
        var (live, revoked) = await WithUnitOfWorkAsync(async () =>
        {
            var (a, _) = await manager.CreateAsync(Guid.NewGuid(), "别人的", null);
            var (b, _) = await manager.CreateAsync(Guid.NewGuid(), "别人撤掉的", null);
            b.Revoke(null, DateTime.Now);
            await repository.InsertManyAsync(new[] { a, b }, autoSave: true);
            return (a, b);
        });
        var service = GetRequiredService<IMcpKeyAppService>();

        await Should.ThrowAsync<AbpAuthorizationException>(() => service.RevokeAsync(live.Id));
        await Should.ThrowAsync<AbpAuthorizationException>(() => service.DeleteAsync(revoked.Id));

        (await WithUnitOfWorkAsync(() => repository.GetAsync(live.Id))).RevokedAt.ShouldBeNull();
        (await WithUnitOfWorkAsync(() => repository.FindAsync(revoked.Id))).ShouldNotBeNull();
    }

}

public class McpKeyAppService_ManageAll_Tests : AttendanceEntityFrameworkCoreTestBase
{
    [Fact]
    public async Task Admin_Lists_Every_Key_By_User_With_The_Owner_And_Can_Revoke_Someone_Elses()
    {
        var manager = GetRequiredService<McpKeyManager>();
        var repository = GetRequiredService<IMcpKeyRepository>();
        McpKey? other = null;
        foreach (var (user, name) in new[] { (AttendanceTestData.CurrentUserId, "小王的"), (Guid.NewGuid(), "别人的") })
        {
            var inserted = await WithUnitOfWorkAsync(async () =>
            {
                var (key, _) = await manager.CreateAsync(user, name, null);
                return await repository.InsertAsync(key, autoSave: true);
            });
            if (name == "别人的") other = inserted;
        }
        var service = GetRequiredService<IMcpKeyAppService>();

        var all = await service.GetListAsync(new GetMcpKeyListInput { MaxResultCount = 10 });
        var wang = await service.GetListAsync(new GetMcpKeyListInput { UserId = AttendanceTestData.CurrentUserId, MaxResultCount = 10 });

        all.TotalCount.ShouldBe(2);
        wang.Items.Single().OwnerName.ShouldBe(AttendanceTestData.CurrentUserName);

        await service.RevokeAsync(other!.Id);
        (await WithUnitOfWorkAsync(() => repository.GetAsync(other.Id))).RevokedAt.ShouldNotBeNull();
    }
}
