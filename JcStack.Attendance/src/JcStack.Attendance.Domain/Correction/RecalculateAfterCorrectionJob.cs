using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Correction;

/// <summary>新建或作废纠正之后跟着跑的重算：复核是逐人操作，HR 不该再去点一次整期汇总。</summary>
public class RecalculateAfterCorrectionJob : AsyncBackgroundJob<RecalculateAfterCorrectionArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly AttendanceDayManager _days;
    private readonly PeriodManager _periods;
    private readonly IAttendancePeriodRepository _periodRepository;
    private readonly ScheduleManager _schedules;

    public RecalculateAfterCorrectionJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, AttendanceDayManager days, PeriodManager periods, IAttendancePeriodRepository periodRepository,
        ScheduleManager schedules)
    {
        _uow = uow; _currentTenant = currentTenant; _days = days; _periods = periods; _periodRepository = periodRepository; _schedules = schedules;
    }

    public override async Task ExecuteAsync(RecalculateAfterCorrectionArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
            // 按打卡匹配班次的组，补卡、作废卡、补单都可能换掉当天的班次，排班要先跟上；
            // 不匹配的组只有排班已过期（如分配被缩短）时才会改行，与整期重算同一结果
            await _schedules.GenerateAsync(new[] { args.EmployeeId }, args.From, args.To);
            // 核算要看见重排的增删：不落库的话新增的行查不到，删掉的行还会被查出来，孤儿日结果清不掉
            await uow.SaveChangesAsync();
            await _days.CalculateEmployeeAsync(args.EmployeeId, args.From, args.To, null);
            foreach (var period in await _periodRepository.GetListAsync(args.From, args.To))
                await _periods.SummarizeEmployeeAsync(period, args.EmployeeId);
            await uow.CompleteAsync();
        }
    }
}
