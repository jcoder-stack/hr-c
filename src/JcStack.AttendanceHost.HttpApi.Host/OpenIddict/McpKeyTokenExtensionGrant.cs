using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading.Tasks;
using JcStack.Attendance.McpKeys;
using JcStack.Attendance.Permissions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.OpenIddict;
using Volo.Abp.OpenIddict.ExtensionGrantTypes;
using Volo.Abp.Timing;
using IdentityUser = Volo.Abp.Identity.IdentityUser;
using SignInResult = Microsoft.AspNetCore.Mvc.SignInResult;

namespace JcStack.AttendanceHost.OpenIddict;

/// <summary>
/// MCP 拿个人 MCP 密钥换普通 access token。只有带 gt:urn:hrc:mcp-key 权限的客户端（HrcMcp）能走到这里。
/// 任何一步不过都回 invalid_grant、不说是哪一步，免得被拿来探测密钥状态；具体原因只进宿主日志。
/// </summary>
public class McpKeyTokenExtensionGrant : ITokenExtensionGrant
{
    public string Name => McpKeyGrantConsts.GrantType;

    public async Task<IActionResult> HandleAsync(ExtensionGrantContext context)
    {
        var services = context.HttpContext.RequestServices;
        var logger = services.GetRequiredService<ILogger<McpKeyTokenExtensionGrant>>();
        var plainKey = context.Request.GetParameter(McpKeyGrantConsts.KeyParameter)?.ToString();

        var key = string.IsNullOrEmpty(plainKey) ? null : await services.GetRequiredService<McpKeyManager>().FindUsableAsync(plainKey);
        if (key == null)
        {
            return Reject(logger, plainKey, "密钥不存在、已撤销或已过期");
        }

        // 找密钥时关掉了租户过滤；查人、查权限、记使用时间都要回到密钥所属的租户
        using (services.GetRequiredService<ICurrentTenant>().Change(key.TenantId))
        {
            var userManager = services.GetRequiredService<IdentityUserManager>();
            var signInManager = services.GetRequiredService<SignInManager<IdentityUser>>();
            var user = await userManager.FindByIdAsync(key.UserId.ToString());
            if (user == null || !user.IsActive || !await signInManager.CanSignInAsync(user) || await userManager.IsLockedOutAsync(user))
            {
                return Reject(logger, plainKey, "账号不存在、已停用或已锁定");
            }

            var principal = await signInManager.CreateUserPrincipalAsync(user);
            if (!await services.GetRequiredService<IPermissionChecker>().IsGrantedAsync(principal, AttendancePermissions.McpKeys.Default))
            {
                return Reject(logger, plainKey, "账号已没有 MCP 密钥权限");
            }

            key.MarkUsed(services.GetRequiredService<IClock>().Now);
            await services.GetRequiredService<IMcpKeyRepository>().UpdateAsync(key);

            principal.SetClaim(McpKeyGrantConsts.KeyIdClaim, key.Id.ToString());
            var scopes = ImmutableArray.Create(OpenIddictConstants.Scopes.Profile, "AttendanceHost");
            principal.SetScopes(scopes);
            principal.SetResources(await ListResourcesAsync(services, scopes));
            await services.GetRequiredService<AbpOpenIddictClaimsPrincipalManager>().HandleAsync(context.Request, principal);
            return new SignInResult(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, principal);
        }
    }

    private static async Task<List<string>> ListResourcesAsync(IServiceProvider services, ImmutableArray<string> scopes)
    {
        var resources = new List<string>();
        await foreach (var resource in services.GetRequiredService<IOpenIddictScopeManager>().ListResourcesAsync(scopes))
        {
            resources.Add(resource);
        }
        return resources;
    }

    private static IActionResult Reject(ILogger logger, string? plainKey, string reason)
    {
        var prefix = string.IsNullOrEmpty(plainKey) ? "(空)" : plainKey[..Math.Min(plainKey.Length, McpKeyConsts.PrefixLength)];
        logger.LogWarning("MCP 密钥换令牌被拒：{Reason}（密钥前缀 {Prefix}）", reason, prefix);
        return new ForbidResult(
            new[] { OpenIddictServerAspNetCoreDefaults.AuthenticationScheme },
            new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = OpenIddictConstants.Errors.InvalidGrant,
            }));
    }
}
