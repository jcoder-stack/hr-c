using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.OpenIddict.Applications;

namespace JcStack.AttendanceHost.OpenIddict;

public sealed record ClientRegistrationRequest(
    string? ClientName,
    string? ClientUri,
    IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string>? GrantTypes,
    string? TokenEndpointAuthMethod);

public abstract record ClientRegistrationResult
{
    public sealed record Registered(string ClientId, long IssuedAt) : ClientRegistrationResult;
    public sealed record Rejected(string Error, string Description) : ClientRegistrationResult;
}

/// <summary>RFC 7591 的最小实现：只发带 PKCE 的公共客户端，scope 与资源固定，回调地址只认 https 或回环 http。
/// 注册记录只增不改，没有管理接口；清理走数据库。</summary>
public class DynamicClientRegistrar : ITransientDependency
{
    public const string AttendanceScope = "AttendanceHost";

    /// <summary>动态注册出的 client_id 统一带这个前缀，宿主据此认出 MCP 客户端。</summary>
    public const string ClientIdPrefix = "mcp_";

    /// <summary>动态注册的客户端获准申请的 scope；openid 与 offline_access 不需要单独授权。</summary>
    public static readonly string[] GrantedScopes =
    [
        OpenIddictConstants.Scopes.OpenId,
        OpenIddictConstants.Scopes.Profile,
        OpenIddictConstants.Scopes.OfflineAccess,
        AttendanceScope,
    ];

    private static readonly string[] AllowedGrantTypes = { OpenIddictConstants.GrantTypes.AuthorizationCode, OpenIddictConstants.GrantTypes.RefreshToken };

    private readonly IAbpApplicationManager _applications;
    private readonly IConfiguration _configuration;

    public DynamicClientRegistrar(IAbpApplicationManager applications, IConfiguration configuration)
    {
        _applications = applications;
        _configuration = configuration;
    }

    public virtual async Task<ClientRegistrationResult> RegisterAsync(ClientRegistrationRequest request)
    {
        if (request.RedirectUris.Count == 0)
            return new ClientRegistrationResult.Rejected("invalid_redirect_uri", "redirect_uris 不能为空");

        var uris = new List<Uri>();
        foreach (var raw in request.RedirectUris)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !IsAllowed(uri))
                return new ClientRegistrationResult.Rejected("invalid_redirect_uri", $"回调地址只接受 https，或回环地址上的 http：{raw}");
            uris.Add(uri);
        }

        if (request.TokenEndpointAuthMethod is not null and not "none")
            return new ClientRegistrationResult.Rejected("invalid_client_metadata", "只发公共客户端，token_endpoint_auth_method 必须是 none");
        if (request.GrantTypes is { Count: > 0 } && request.GrantTypes.Any(g => !AllowedGrantTypes.Contains(g)))
            return new ClientRegistrationResult.Rejected("invalid_client_metadata", "grant_types 只支持 authorization_code 与 refresh_token");

        var descriptor = new AbpApplicationDescriptor
        {
            ClientId = ClientIdPrefix + Guid.NewGuid().ToString("N"),
            ClientType = OpenIddictConstants.ClientTypes.Public,
            // 回环回调是本机客户端的标志；OpenIddict 对 Native 应用比对回环地址时忽略端口，客户端每次随机选端口也能过
            ApplicationType = uris.Any(u => u.IsLoopback) ? OpenIddictConstants.ApplicationTypes.Native : OpenIddictConstants.ApplicationTypes.Web,
            ConsentType = OpenIddictConstants.ConsentTypes.Implicit,
            DisplayName = request.ClientName.IsNullOrWhiteSpace() ? "MCP 客户端" : request.ClientName!.Truncate(100),
            ClientUri = request.ClientUri,
        };
        foreach (var uri in uris) descriptor.RedirectUris.Add(uri);
        descriptor.Permissions.UnionWith(new[]
        {
            OpenIddictConstants.Permissions.Endpoints.Authorization,
            OpenIddictConstants.Permissions.Endpoints.Token,
            OpenIddictConstants.Permissions.Endpoints.Revocation,
            OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode,
            OpenIddictConstants.Permissions.GrantTypes.RefreshToken,
            OpenIddictConstants.Permissions.ResponseTypes.Code,
            OpenIddictConstants.Permissions.Scopes.Profile,
            OpenIddictConstants.Permissions.Prefixes.Scope + AttendanceScope,
        });
        descriptor.Requirements.Add(OpenIddictConstants.Requirements.Features.ProofKeyForCodeExchange);
        var mcpResource = _configuration["AuthServer:McpResource"];
        if (!mcpResource.IsNullOrWhiteSpace()) descriptor.AddResourcePermissions(mcpResource!);

        await _applications.CreateAsync(descriptor);
        return new ClientRegistrationResult.Registered(descriptor.ClientId!, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    private static bool IsAllowed(Uri uri)
        => uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
}
