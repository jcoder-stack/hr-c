using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Features;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Features;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.McpKeys;

public class McpKeyManager_Tests
{
    private static readonly DateTime Now = new(2026, 9, 29, 8, 0, 0, DateTimeKind.Utc);
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly IMcpKeyRepository _keys = Substitute.For<IMcpKeyRepository>();
    private readonly IFeatureChecker _features = Substitute.For<IFeatureChecker>();
    private readonly McpKeyManager _manager;

    public McpKeyManager_Tests()
    {
        _features.GetOrNullAsync(AttendanceFeatures.McpKeys.MaxPerUser).Returns("3");
        _manager = new McpKeyManager(_keys, _features, Substitute.For<IDataFilter>());

        // 手工 new 出来的领域服务没有走容器的属性注入，Clock、CurrentTenant 要补上
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(Now);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(clock);
        services.AddSingleton(Substitute.For<ICurrentTenant>());
        _manager.LazyServiceProvider = new AbpLazyServiceProvider(services.BuildServiceProvider());
    }

    [Fact]
    public async Task Plain_Key_Has_The_Prefix_And_Only_Its_Hash_And_Prefix_Are_Kept()
    {
        var (key, plain) = await _manager.CreateAsync(UserId, " 我的 WorkBuddy ", null);

        plain.ShouldStartWith(McpKeyConsts.KeyPrefix);
        plain.Length.ShouldBe(McpKeyConsts.KeyPrefix.Length + 43);
        key.KeyHash.ShouldBe(McpKeyManager.HashOf(plain));
        key.KeyHash.ShouldNotContain(plain);
        key.Prefix.ShouldBe(plain[..McpKeyConsts.PrefixLength]);
        key.Name.ShouldBe("我的 WorkBuddy");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Expiry_Must_Be_In_The_Future(int minutesFromNow)
    {
        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.CreateAsync(UserId, "k", Now.AddMinutes(minutesFromNow)));

        ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyExpiryInPast);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task The_Limit_Comes_From_The_Feature_Value_And_Counts_Usable_Keys(int usable, bool refused)
    {
        _keys.CountUsableAsync(UserId, Now, Arg.Any<CancellationToken>()).Returns(usable);

        var create = () => _manager.CreateAsync(UserId, "k", null);

        if (refused)
        {
            var ex = await Should.ThrowAsync<BusinessException>(create);
            ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyLimitReached);
            ex.Data["Max"].ShouldBe(3);
        }
        else
        {
            (await create()).Key.UserId.ShouldBe(UserId);
        }
    }

    [Fact]
    public async Task A_Name_In_Use_Is_Refused_After_Trimming()
    {
        _keys.NameInUseAsync(UserId, "笔记本", Arg.Any<CancellationToken>()).Returns(true);

        var ex = await Should.ThrowAsync<BusinessException>(() => _manager.CreateAsync(UserId, " 笔记本 ", null));

        ex.Code.ShouldBe(AttendanceErrorCodes.McpKeyNameAlreadyExists);
    }

    [Fact]
    public async Task FindUsable_Returns_Only_A_Usable_Key_Behind_A_Well_Formed_Plain_Key()
    {
        var (live, livePlain) = await _manager.CreateAsync(UserId, "可用", null);
        var (revoked, revokedPlain) = await _manager.CreateAsync(UserId, "撤销", null);
        revoked.Revoke(UserId, Now);
        var (expired, expiredPlain) = await _manager.CreateAsync(UserId, "过期", Now.AddDays(1));
        _keys.FindByHashAsync(McpKeyManager.HashOf(livePlain), Arg.Any<CancellationToken>()).Returns(live);
        _keys.FindByHashAsync(McpKeyManager.HashOf(revokedPlain), Arg.Any<CancellationToken>()).Returns(revoked);
        _keys.FindByHashAsync(McpKeyManager.HashOf(expiredPlain), Arg.Any<CancellationToken>()).Returns(new McpKey(Guid.NewGuid(), null, UserId, "过期",
            expired.KeyHash, expired.Prefix, Now));

        (await _manager.FindUsableAsync(livePlain)).ShouldBeSameAs(live);
        (await _manager.FindUsableAsync(revokedPlain)).ShouldBeNull();
        (await _manager.FindUsableAsync(expiredPlain)).ShouldBeNull();
        (await _manager.FindUsableAsync(McpKeyConsts.KeyPrefix + new string('x', 43))).ShouldBeNull();
        (await _manager.FindUsableAsync("eyJhbGciOi.not.a.key")).ShouldBeNull();
        await _keys.DidNotReceive().FindByHashAsync(McpKeyManager.HashOf("eyJhbGciOi.not.a.key"), Arg.Any<CancellationToken>());
    }
}
