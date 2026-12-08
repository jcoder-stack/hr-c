using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Features;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.McpKeys;

public class McpKeyManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly Guid UserId = Guid.Parse("55555555-0000-0000-0000-000000000001");
    private readonly McpKeyManager _manager;
    private readonly IMcpKeyRepository _repository;
    private readonly IClock _clock;

    public McpKeyManager_Tests()
    {
        _manager = GetRequiredService<McpKeyManager>();
        _repository = GetRequiredService<IMcpKeyRepository>();
        _clock = GetRequiredService<IClock>();
    }

    private Task<McpKey> CreateAsync(string name, DateTime? expiresAt = null, Guid? userId = null)
        => WithUnitOfWorkAsync(async () =>
        {
            var (key, _) = await _manager.CreateAsync(userId ?? UserId, name, expiresAt);
            return await _repository.InsertAsync(key, autoSave: true);
        });

    [Fact]
    public async Task Same_Name_Is_Refused_Until_The_Old_Key_Is_Revoked()
    {
        var first = await CreateAsync("笔记本");

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateAsync(" 笔记本 "));
        ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyNameAlreadyExists);

        await WithUnitOfWorkAsync(async () =>
        {
            var key = await _repository.GetAsync(first.Id);
            key.Revoke(UserId, _clock.Now);
            await _repository.UpdateAsync(key, autoSave: true);
        });
        await CreateAsync("笔记本");
    }

    [Fact]
    public async Task Default_Limit_Counts_Only_Usable_Keys()
    {
        for (var i = 1; i <= 5; i++)
        {
            await CreateAsync($"k{i}");
        }

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateAsync("k6"));
        ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyLimitReached);
        ex.Data["Max"].ShouldBe(5);

        await CreateAsync("别人的", userId: Guid.NewGuid());   // 上限按人算
        var k1 = (await WithUnitOfWorkAsync(() => _repository.GetListByUserAsync(UserId)))[^1];
        await WithUnitOfWorkAsync(async () =>
        {
            var key = await _repository.GetAsync(k1.Id);
            key.Revoke(UserId, _clock.Now);
            await _repository.UpdateAsync(key, autoSave: true);
        });
        await CreateAsync("k6");
    }

    [Fact]
    public async Task Count_Treats_Exact_Expiry_As_Expired()
    {
        var expiry = _clock.Now.AddDays(1);
        await CreateAsync("明天到期", expiry);

        (await WithUnitOfWorkAsync(() => _repository.CountUsableAsync(UserId, expiry.AddTicks(-1)))).ShouldBe(1);
        (await WithUnitOfWorkAsync(() => _repository.CountUsableAsync(UserId, expiry))).ShouldBe(0);
    }

    [Fact]
    public async Task FindUsable_Finds_A_Key_Of_Another_Tenant()
    {
        var tenantId = Guid.NewGuid();
        var plain = await WithUnitOfWorkAsync(async () =>
        {
            using (GetRequiredService<ICurrentTenant>().Change(tenantId))
            {
                var (key, p) = await _manager.CreateAsync(UserId, "租户内", null);
                await _repository.InsertAsync(key, autoSave: true);
                return p;
            }
        });

        // 换令牌的请求是匿名的，当前在宿主侧；必须跨租户找到
        var found = await WithUnitOfWorkAsync(() => _manager.FindUsableAsync(plain));
        found.ShouldNotBeNull();
        found.TenantId.ShouldBe(tenantId);
    }
}
