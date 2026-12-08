using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using JcStack.AttendanceHost.OpenIddict;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc;

namespace JcStack.AttendanceHost.Controllers;

/// <summary>RFC 7591 动态客户端注册。响应形状按 RFC 用下划线字段名，不走 ABP 的 DTO 约定；错误也按 RFC 返回 400 + error。</summary>
[AllowAnonymous]
[IgnoreAntiforgeryToken]
[Route("connect/register")]
public class ClientRegistrationController : AbpControllerBase
{
    private readonly DynamicClientRegistrar _registrar;

    public ClientRegistrationController(DynamicClientRegistrar registrar) => _registrar = registrar;

    [HttpPost]
    public async Task<IActionResult> RegisterAsync([FromBody] RegistrationRequestBody body)
    {
        var result = await _registrar.RegisterAsync(new ClientRegistrationRequest(
            body.ClientName, body.ClientUri, body.RedirectUris ?? new List<string>(), body.GrantTypes, body.TokenEndpointAuthMethod));

        return result switch
        {
            ClientRegistrationResult.Registered ok => StatusCode(201, new RegistrationResponseBody
            {
                ClientId = ok.ClientId,
                ClientIdIssuedAt = ok.IssuedAt,
                ClientName = body.ClientName,
                RedirectUris = body.RedirectUris ?? new List<string>(),
            }),
            ClientRegistrationResult.Rejected bad => BadRequest(new { error = bad.Error, error_description = bad.Description }),
            _ => StatusCode(500),
        };
    }
}

public class RegistrationRequestBody
{
    [JsonPropertyName("client_name")] public string? ClientName { get; set; }
    [JsonPropertyName("client_uri")] public string? ClientUri { get; set; }
    [JsonPropertyName("redirect_uris")] public List<string>? RedirectUris { get; set; }
    [JsonPropertyName("grant_types")] public List<string>? GrantTypes { get; set; }
    [JsonPropertyName("response_types")] public List<string>? ResponseTypes { get; set; }
    [JsonPropertyName("token_endpoint_auth_method")] public string? TokenEndpointAuthMethod { get; set; }
    [JsonPropertyName("scope")] public string? Scope { get; set; }
}

public class RegistrationResponseBody
{
    [JsonPropertyName("client_id")] public string ClientId { get; set; } = null!;
    [JsonPropertyName("client_id_issued_at")] public long ClientIdIssuedAt { get; set; }
    [JsonPropertyName("client_name")] public string? ClientName { get; set; }
    [JsonPropertyName("redirect_uris")] public List<string> RedirectUris { get; set; } = new();
    [JsonPropertyName("grant_types")] public List<string> GrantTypes { get; set; } = new() { "authorization_code", "refresh_token" };
    [JsonPropertyName("response_types")] public List<string> ResponseTypes { get; set; } = new() { "code" };
    [JsonPropertyName("token_endpoint_auth_method")] public string TokenEndpointAuthMethod { get; set; } = "none";
    [JsonPropertyName("scope")] public string Scope { get; set; } = "openid profile offline_access AttendanceHost";
}
