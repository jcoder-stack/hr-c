using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;

namespace JcStack.AttendanceHost.HealthChecks;

public class AttendanceHostDatabaseCheck : IHealthCheck, ITransientDependency
{
    protected readonly IIdentityRoleRepository IdentityRoleRepository;
    protected readonly ILogger<AttendanceHostDatabaseCheck> Logger;

    public AttendanceHostDatabaseCheck(IIdentityRoleRepository identityRoleRepository, ILogger<AttendanceHostDatabaseCheck> logger)
    {
        IdentityRoleRepository = identityRoleRepository;
        Logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await IdentityRoleRepository.GetListAsync(sorting: nameof(IdentityRole.Id), maxResultCount: 1, cancellationToken: cancellationToken);

            return HealthCheckResult.Healthy($"Could connect to database and get record.");
        }
        catch (Exception e)
        {
            Logger.LogError(e, "Error when trying to get database record.");
            return HealthCheckResult.Unhealthy("Error when trying to get database record.");
        }
    }
}
