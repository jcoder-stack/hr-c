using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JcStack.AttendanceHost.OpenIddict;
using OpenIddict.Abstractions;
using Shouldly;
using Volo.Abp.OpenIddict.Applications;
using Xunit;

namespace JcStack.AttendanceHost.EntityFrameworkCore.OpenIddict;

/// <summary>MCP 客户端各有各的回调地址，靠动态注册自助接入；注册出来的只能是带 PKCE 的公共客户端。</summary>
[Collection(AttendanceHostTestConsts.CollectionDefinitionName)]
public class DynamicClientRegistrar_Tests : AttendanceHostEntityFrameworkCoreTestBase
{
    private readonly DynamicClientRegistrar _registrar;
    private readonly IAbpApplicationManager _applications;

    public DynamicClientRegistrar_Tests()
    {
        _registrar = GetRequiredService<DynamicClientRegistrar>();
        _applications = GetRequiredService<IAbpApplicationManager>();
    }

    [Fact]
    public async Task Loopback_Redirect_On_Any_Port_Should_Register_A_Public_Pkce_Client()
    {
        var result = await WithUnitOfWorkAsync(() => _registrar.RegisterAsync(new ClientRegistrationRequest(
            "Claude Code", null, new[] { "http://localhost:53421/callback", "http://127.0.0.1:8765/cb" }, null, "none")));

        var registered = result.ShouldBeOfType<ClientRegistrationResult.Registered>();
        var app = await _applications.FindByClientIdAsync(registered.ClientId);
        app.ShouldNotBeNull();
        (await _applications.GetClientTypeAsync(app)).ShouldBe(OpenIddictConstants.ClientTypes.Public);
        (await _applications.GetRedirectUrisAsync(app)).ShouldContain("http://127.0.0.1:8765/cb");
        (await _applications.GetRequirementsAsync(app)).ShouldContain(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);
        var permissions = await _applications.GetPermissionsAsync(app);
        permissions.ShouldContain(OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode);
        permissions.ShouldContain(OpenIddictConstants.Permissions.GrantTypes.RefreshToken);
        permissions.ShouldContain(OpenIddictConstants.Permissions.Prefixes.Scope + "AttendanceHost");
        permissions.ShouldNotContain(OpenIddictConstants.Permissions.GrantTypes.Password);
    }

    [Fact]
    public async Task Plain_Http_Redirect_Off_Loopback_Should_Be_Rejected()
    {
        var result = await WithUnitOfWorkAsync(() => _registrar.RegisterAsync(new ClientRegistrationRequest(
            "x", null, new[] { "http://evil.example/cb" }, null, null)));

        result.ShouldBeOfType<ClientRegistrationResult.Rejected>().Error.ShouldBe("invalid_redirect_uri");
    }

    [Fact]
    public async Task Missing_Redirect_Uris_And_Secret_Based_Auth_Should_Be_Rejected()
    {
        (await WithUnitOfWorkAsync(() => _registrar.RegisterAsync(new ClientRegistrationRequest("x", null, Array.Empty<string>(), null, null))))
            .ShouldBeOfType<ClientRegistrationResult.Rejected>().Error.ShouldBe("invalid_redirect_uri");
        (await WithUnitOfWorkAsync(() => _registrar.RegisterAsync(new ClientRegistrationRequest("x", null, new[] { "https://a.example/cb" }, null, "client_secret_basic"))))
            .ShouldBeOfType<ClientRegistrationResult.Rejected>().Error.ShouldBe("invalid_client_metadata");
    }
}
