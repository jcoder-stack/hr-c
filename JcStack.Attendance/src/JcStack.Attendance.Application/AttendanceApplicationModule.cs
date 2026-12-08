using System;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Volo.Abp.Mapperly;
using Volo.Abp.Modularity;
using Volo.Abp.Application;
using Volo.Abp.SettingManagement;

namespace JcStack.Attendance;

[DependsOn(
    typeof(AttendanceDomainModule),
    typeof(AttendanceApplicationContractsModule),
    typeof(AbpDddApplicationModule),
    typeof(AbpMapperlyModule),
    typeof(AbpSettingManagementDomainModule)
    )]
public class AttendanceApplicationModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        context.Services.AddMapperlyObjectMapper<AttendanceApplicationModule>();
        // 接口地址是技术配置：只在联调或模拟测试时用 Attendance:WeCom:ApiBaseUrl 指向替身服务，生产不配
        var weComBaseUrl = context.Services.GetConfiguration()["Attendance:WeCom:ApiBaseUrl"] ?? "https://qyapi.weixin.qq.com/cgi-bin/";
        var weComClient = context.Services.AddHttpClient("WeCom", client =>
        {
            client.BaseAddress = new Uri(weComBaseUrl.EndsWith('/') ? weComBaseUrl : weComBaseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(60);
        });

        // 企微按自建应用的可信 IP 放行，服务器公网出口会变：配了就只让企微请求经固定出口的正向代理（HTTP CONNECT，不解开 TLS）。
        // 不用全局 HTTPS_PROXY，免得节假日源、OIDC 等其他出网请求也绕过去
        var weComProxy = context.Services.GetConfiguration()["Attendance:WeCom:Proxy"];
        if (!string.IsNullOrWhiteSpace(weComProxy))
        {
            if (!Uri.TryCreate(weComProxy.Trim(), UriKind.Absolute, out var proxyUri) || proxyUri.Scheme != Uri.UriSchemeHttp)
            {
                throw new InvalidOperationException($"Attendance:WeCom:Proxy 必须是 http://主机:端口 形式的正向代理地址，当前值：{weComProxy}");
            }

            weComClient.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                Proxy = new WebProxy(proxyUri),
                UseProxy = true
            });
        }
    }
}
