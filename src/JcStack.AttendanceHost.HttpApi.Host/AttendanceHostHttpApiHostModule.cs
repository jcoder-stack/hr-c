using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Rewrite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Extensions.DependencyInjection;
using OpenIddict.Validation.AspNetCore;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using Microsoft.AspNetCore;
using JcStack.AttendanceHost.OpenIddict;
using OpenIddict.Abstractions;
using JcStack.AttendanceHost.EntityFrameworkCore;
using JcStack.AttendanceHost.MultiTenancy;
using JcStack.AttendanceHost.HealthChecks;
using JcStack.Attendance;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using Microsoft.OpenApi;
using Volo.Abp;
using Volo.Abp.Studio;
using Volo.Abp.Account;
using Volo.Abp.Account.Web;
using Volo.Abp.AspNetCore.MultiTenancy;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.Autofac;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.Localization;
using Volo.Abp.Modularity;
using Volo.Abp.UI.Navigation.Urls;
using Volo.Abp.VirtualFileSystem;
using Volo.Abp.AspNetCore.Mvc.UI.Bundling;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.LeptonXLite.Bundling;
using Microsoft.AspNetCore.Hosting;
using Volo.Abp.AspNetCore.Serilog;
using Volo.Abp.Identity;
using Volo.Abp.OpenIddict;
using Volo.Abp.OpenIddict.ExtensionGrantTypes;
using Volo.Abp.Swashbuckle;
using Volo.Abp.Studio.Client.AspNetCore;
using Volo.Abp.Security.Claims;

namespace JcStack.AttendanceHost;

[DependsOn(
    typeof(AttendanceHostHttpApiModule),
    typeof(AbpStudioClientAspNetCoreModule),
    typeof(AbpAspNetCoreMvcUiLeptonXLiteThemeModule),
    typeof(AbpAutofacModule),
    typeof(AbpAspNetCoreMultiTenancyModule),
    typeof(AttendanceHostApplicationModule),
    typeof(AttendanceHostEntityFrameworkCoreModule),
    typeof(AbpAccountWebOpenIddictModule),
    typeof(AbpSwashbuckleModule),
    typeof(AbpAspNetCoreSerilogModule),
    typeof(AbpBackgroundWorkersModule)
    )]
public class AttendanceHostHttpApiHostModule : AbpModule
{
    public override void PreConfigureServices(ServiceConfigurationContext context)
    {
        var hostingEnvironment = context.Services.GetHostingEnvironment();
        var configuration = context.Services.GetConfiguration();

        PreConfigure<OpenIddictBuilder>(builder =>
        {
            builder.AddValidation(options =>
            {
                options.AddAudiences("AttendanceHost");
                options.UseLocalServer();
                options.UseAspNetCore();
            });
        });

        if (!hostingEnvironment.IsDevelopment())
        {
            PreConfigure<AbpOpenIddictAspNetCoreOptions>(options =>
            {
                options.AddDevelopmentEncryptionAndSigningCertificate = false;
            });

            PreConfigure<OpenIddictServerBuilder>(serverBuilder =>
            {
                serverBuilder.AddProductionEncryptionAndSigningCertificate("openiddict.pfx", configuration["AuthServer:CertificatePassPhrase"]!);
                serverBuilder.SetIssuer(new Uri(configuration["AuthServer:Authority"]!));
            });
        }

        PreConfigure<OpenIddictServerBuilder>(serverBuilder =>
        {
            // ABP 只放行内置授权类型；自定义的要在服务端登记，否则 token 端点直接回 unsupported_grant_type
            serverBuilder.AllowCustomFlow(McpKeyGrantConsts.GrantType);

            var mcpResource = configuration["AuthServer:McpResource"];
            if (!mcpResource.IsNullOrWhiteSpace())
            {
                // MCP 客户端按规范带 resource 参数指明令牌给谁用；不登记会被当成未知资源拒掉
                serverBuilder.RegisterResources(mcpResource!);
            }

            serverBuilder.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(builder => builder.UseInlineHandler(context =>
            {
                // 自助接入靠这两项：客户端从 discovery 找到动态注册地址，并确认公共客户端（无 secret）被接受
                // 与本次响应的 issuer 同源：生产用配置里固定的 issuer，开发环境由请求算出（含路径基）；配置里的 Authority 未必写了前缀
                var issuer = context.Options.Issuer ?? context.BaseUri;
                context.Metadata["registration_endpoint"] = issuer!.AbsoluteUri.EnsureEndsWith('/') + "connect/register";
                context.TokenEndpointAuthenticationMethods.Add("none");
                return default;
            }));

            // 有的 MCP 客户端不看资源元数据里的 authorization_servers，把 MCP 地址本身当授权服务器：按它去找元数据、
            // 要求 issuer 与之相等、并把 scopes_supported 全部申请一遍。网关把这类路径转过来时带上标记头，
            // 这一份响应只改 issuer 与 scope 列表（限定为动态注册客户端实际获准的），端点仍是真实地址。
            // 改在响应阶段、排在写出 JSON 之前：请求阶段改 scope 列表会被后面的处理器补回去
            serverBuilder.AddEventHandler<OpenIddictServerEvents.ApplyConfigurationResponseContext>(builder => builder.SetOrder(1).UseInlineHandler(context =>
            {
                var request = context.Transaction.GetHttpRequest();
                if (request?.Headers["X-HRC-AS-Alias"].ToString() == "mcp" && !mcpResource.IsNullOrWhiteSpace())
                {
                    context.Response[OpenIddictConstants.Metadata.Issuer] = mcpResource;
                    // 不给 openid：这类客户端拿到 id_token 会再拿 iss 去比对 MCP 地址
                    context.Response[OpenIddictConstants.Metadata.ScopesSupported] = System.Collections.Immutable.ImmutableArray.CreateRange(
                        DynamicClientRegistrar.GrantedScopes.Where(x => x != OpenIddictConstants.Scopes.OpenId));
                    // 授权端点带上标记：这类客户端还会拿授权响应里的 iss 比对 MCP 地址，下面的处理器只对带标记的请求改写它
                    var authorize = context.Response[OpenIddictConstants.Metadata.AuthorizationEndpoint]?.ToString();
                    if (!authorize.IsNullOrWhiteSpace())
                    {
                        context.Response[OpenIddictConstants.Metadata.AuthorizationEndpoint] = authorize + (authorize!.Contains('?') ? "&" : "?") + AliasMarker + "=mcp";
                    }
                }
                return default;
            }));

            // MCP 客户端的授权一律带上 offline_access，保证签发 refresh token：不少客户端只按资源元数据申请 scope、不会自己补它，
            // 拿不到 refresh token 就得每个小时回连接器里重新授权一次。放在授权码生成之前，令牌端点换出的令牌照此判断
            serverBuilder.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(builder => builder
                .SetOrder(OpenIddictServerHandlers.ValidateSignInDemand.Descriptor.Order + 500)
                .UseInlineHandler(context =>
                {
                    if (context.EndpointType == OpenIddictServerEndpointType.Authorization
                        && context.Request?.ClientId?.StartsWith(DynamicClientRegistrar.ClientIdPrefix, StringComparison.Ordinal) == true
                        && context.Principal is { } principal
                        && !principal.HasScope(OpenIddictConstants.Scopes.OfflineAccess))
                    {
                        principal.SetScopes(principal.GetScopes().Add(OpenIddictConstants.Scopes.OfflineAccess));
                    }
                    return default;
                }));

            serverBuilder.AddEventHandler<OpenIddictServerEvents.ApplyAuthorizationResponseContext>(builder => builder.SetOrder(1).UseInlineHandler(context =>
            {
                if (context.Request?.GetParameter(AliasMarker)?.ToString() == "mcp" && !mcpResource.IsNullOrWhiteSpace() && !context.Response.Iss.IsNullOrWhiteSpace())
                {
                    context.Response.Iss = mcpResource;
                }
                return default;
            }));
        });
    }

    /// <summary>把 MCP 地址当授权服务器的客户端，其授权请求带的标记参数；见 Codex 元数据别名。</summary>
    private const string AliasMarker = "hrc_as";

    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        var configuration = context.Services.GetConfiguration();
        var hostingEnvironment = context.Services.GetHostingEnvironment();
        Configure<AttendanceOptions>(configuration.GetSection("Attendance"));
        Configure<StatutoryHolidayAutoFetchOptions>(configuration.GetSection("StatutoryHolidays:AutoFetch"));

        if (!hostingEnvironment.IsDevelopment() &&
            (configuration["AuthServer:CertificatePassPhrase"].IsNullOrWhiteSpace() ||
             configuration["StringEncryption:DefaultPassPhrase"].IsNullOrWhiteSpace()))
        {
            throw new AbpInitializationException(
                "非开发环境下，证书口令与字符串加密口令必须通过环境变量 AuthServer__CertificatePassPhrase / StringEncryption__DefaultPassPhrase 提供");
        }

        if (hostingEnvironment.IsDevelopment() && !configuration.GetValue<bool>("App:DisablePII"))
        {
            Microsoft.IdentityModel.Logging.IdentityModelEventSource.ShowPII = true;
            Microsoft.IdentityModel.Logging.IdentityModelEventSource.LogCompleteSecurityArtifact = true;
        }

        if (!configuration.GetValue<bool>("AuthServer:RequireHttpsMetadata"))
        {
            Configure<OpenIddictServerAspNetCoreOptions>(options =>
            {
                options.DisableTransportSecurityRequirement = true;
            });
            
            Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
            });
        }

        if (hostingEnvironment.IsDevelopment())
        {
            context.Services.AddRazorPages()
                .AddRazorRuntimeCompilation();
        }

        ConfigureStudio(hostingEnvironment);
        ConfigureAuthentication(context);

        Configure<AbpOpenIddictExtensionGrantsOptions>(options =>
            options.Grants.Add(McpKeyGrantConsts.GrantType, new McpKeyTokenExtensionGrant()));

        ConfigureUrls(configuration);
        ConfigureBundles(hostingEnvironment);
        ConfigureConventionalControllers();
        ConfigureHealthChecks(context);
        ConfigureSwagger(context, configuration);
        ConfigureVirtualFileSystem(context);
        ConfigureCors(context, configuration);
    }

    private void ConfigureStudio(IHostEnvironment hostingEnvironment)
    {
        if (hostingEnvironment.IsProduction())
        {
            Configure<AbpStudioClientOptions>(options =>
            {
                options.IsLinkEnabled = false;
            });
        }
    }

    private void ConfigureAuthentication(ServiceConfigurationContext context)
    {
        context.Services.ForwardIdentityAuthenticationForBearer(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        context.Services.Configure<AbpClaimsPrincipalFactoryOptions>(options =>
        {
            options.IsDynamicClaimsEnabled = true;
        });
    }

    private void ConfigureUrls(IConfiguration configuration)
    {
        Configure<AppUrlOptions>(options =>
        {
            options.Applications["MVC"].RootUrl = configuration["App:SelfUrl"];
            options.RedirectAllowedUrls.AddRange(configuration["App:RedirectAllowedUrls"]?.Split(',') ?? Array.Empty<string>());
        });
    }

    private void ConfigureBundles(IHostEnvironment hostingEnvironment)
    {
        Configure<AbpBundlingOptions>(options =>
        {
            options.StyleBundles.Configure(
                LeptonXLiteThemeBundles.Styles.Global,
                bundle =>
                {
                    bundle.AddFiles("/global-styles.css");
                }
            );

            options.ScriptBundles.Configure(
                LeptonXLiteThemeBundles.Scripts.Global,
                bundle =>
                {
                    bundle.AddFiles("/global-scripts.js");
                    if (hostingEnvironment.IsDevelopment())
                    {
                        bundle.AddFiles("/dev-login-helper.js");
                    }
                }
            );
        });
    }


    private void ConfigureVirtualFileSystem(ServiceConfigurationContext context)
    {
        var hostingEnvironment = context.Services.GetHostingEnvironment();

        if (hostingEnvironment.IsDevelopment())
        {
            Configure<AbpVirtualFileSystemOptions>(options =>
            {
                options.FileSets.ReplaceEmbeddedByPhysical<AttendanceHostDomainSharedModule>(Path.Combine(hostingEnvironment.ContentRootPath, $"..{Path.DirectorySeparatorChar}JcStack.AttendanceHost.Domain.Shared"));
                options.FileSets.ReplaceEmbeddedByPhysical<AttendanceHostDomainModule>(Path.Combine(hostingEnvironment.ContentRootPath, $"..{Path.DirectorySeparatorChar}JcStack.AttendanceHost.Domain"));
                options.FileSets.ReplaceEmbeddedByPhysical<AttendanceHostApplicationContractsModule>(Path.Combine(hostingEnvironment.ContentRootPath, $"..{Path.DirectorySeparatorChar}JcStack.AttendanceHost.Application.Contracts"));
                options.FileSets.ReplaceEmbeddedByPhysical<AttendanceHostApplicationModule>(Path.Combine(hostingEnvironment.ContentRootPath, $"..{Path.DirectorySeparatorChar}JcStack.AttendanceHost.Application"));
            });
        }
    }

    private void ConfigureConventionalControllers()
    {
        Configure<AbpAspNetCoreMvcOptions>(options =>
        {
            options.ConventionalControllers.Create(typeof(AttendanceHostApplicationModule).Assembly);
        });
    }

    private static void ConfigureSwagger(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddAbpSwaggerGenWithOidc(
            configuration["AuthServer:Authority"]!,
            ["AttendanceHost"],
            [AbpSwaggerOidcFlows.AuthorizationCode],
            null,
            options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo { Title = "AttendanceHost API", Version = "v1" });
                options.DocInclusionPredicate((docName, description) => true);
                options.CustomSchemaIds(type => type.FullName);
            });
    }

    private void ConfigureCors(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(builder =>
            {
                builder
                    .WithOrigins(
                        configuration["App:CorsOrigins"]?
                            .Split(",", StringSplitOptions.RemoveEmptyEntries)
                            .Select(o => o.Trim().RemovePostFix("/"))
                            .ToArray() ?? Array.Empty<string>()
                    )
                    .WithAbpExposedHeaders()
                    .SetIsOriginAllowedToAllowWildcardSubdomains()
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });
    }

    private void ConfigureHealthChecks(ServiceConfigurationContext context)
    {
        context.Services.AddAttendanceHostHealthChecks();
    }


    public override async Task OnApplicationInitializationAsync(ApplicationInitializationContext context)
    {
        OnApplicationInitialization(context);
        await context.AddBackgroundWorkerAsync<ScheduleHorizonWorker>();
        await context.AddBackgroundWorkerAsync<AssignmentRuleDateWorker>();
        await context.AddBackgroundWorkerAsync<StatutoryHolidayAutoFillWorker>();
        await context.AddBackgroundWorkerAsync<WeComAutoSyncWorker>();
    }

    public override void OnApplicationInitialization(ApplicationInitializationContext context)
    {
        var app = context.GetApplicationBuilder();
        var env = context.GetEnvironment();

        var pathBase = context.GetConfiguration()["App:PathBase"];
        if (!pathBase.IsNullOrWhiteSpace())
        {
            // 认证端点经网关以 /auth 前缀对外，登录页与 OpenIddict 生成的链接靠路径基自洽；不带前缀的容器内请求不受影响
            app.UsePathBase(pathBase);
        }

        app.UseForwardedHeaders();

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        app.UseAbpRequestLocalization();

        if (!env.IsDevelopment())
        {
            app.UseErrorPage();
        }

        // Swagger UI 中间件先于端点路由拦截 /swagger/*，放在 wwwroot/swagger 下的同名文件轮不到；只能在路由前改写到自己的图标
        app.UseRewriter(new RewriteOptions()
            .AddRewrite(@"^swagger/(favicon-(?:16x16|32x32)\.png)$", "images/swagger/$1", skipRemainingRules: true));

        app.UseRouting();
        app.MapAbpStaticAssets();
        app.UseAbpStudioLink();
        app.UseAbpSecurityHeaders();
        app.UseCors();
        app.UseAuthentication();
        app.UseAbpOpenIddictValidation();

        if (MultiTenancyConsts.IsEnabled)
        {
            app.UseMultiTenancy();
        }

        app.UseUnitOfWork();
        app.UseDynamicClaims();
        app.UseAuthorization();

        var configuration = context.ServiceProvider.GetRequiredService<IConfiguration>();
        if (env.IsDevelopment() || configuration.GetValue<bool>("App:EnableSwagger"))
        {
            app.UseSwagger();
            app.UseAbpSwaggerUI(options =>
            {
                options.SwaggerEndpoint("/swagger/v1/swagger.json", "AttendanceHost API");
                options.OAuthClientId(configuration["AuthServer:SwaggerClientId"]);
            });
        }

        app.UseAuditing();
        app.UseAbpSerilogEnrichers();
        app.UseConfiguredEndpoints();
    }
}
