using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Settlement;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Schedule;

/// <summary>入离职日期变更后的收尾：重排、重算、刷这批人的周期汇总。
/// 三步必须在同一个作业里按序跑完——ABP 后台作业不保证两个作业的先后，重算若排在重排之前就白跑一次：
/// 排班行删掉了，孤儿日结果只有重算才会消失，异常页与月报上那几十天旷工原样还在，HR 点完按钮看不到任何变化。
/// 花名册导入会一次改几百人的入离职日期，按 <see cref="AttendanceConsts.ScheduleRegenerationBatchSize"/> 分批、
/// 每批各自开一个事务性 UOW，避免一个变更跟踪器常驻整批实体、一个事务扛下所有行。</summary>
public class ApplyEmploymentChangeJob : AsyncBackgroundJob<ApplyEmploymentChangeArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly ScheduleManager _scheduleManager;
    private readonly AttendanceDayManager _days;
    private readonly PeriodManager _periods;
    private readonly IAttendancePeriodRepository _periodRepository;

    public ApplyEmploymentChangeJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, ScheduleManager scheduleManager,
        AttendanceDayManager days, PeriodManager periods, IAttendancePeriodRepository periodRepository)
    {
        _uow = uow; _currentTenant = currentTenant; _scheduleManager = scheduleManager;
        _days = days; _periods = periods; _periodRepository = periodRepository;
    }

    public override async Task ExecuteAsync(ApplyEmploymentChangeArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            foreach (var batch in args.EmployeeIds.Distinct().Chunk(AttendanceConsts.ScheduleRegenerationBatchSize))
            {
                using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
                await _scheduleManager.GenerateAsync(batch, args.From, args.To);
                // 三步共用一个事务，但后一步要看见前一步的删除：删掉的排班行不落库，重算查出来的还是删除之前那一份，
                // 孤儿日结果就清不掉；同理日结果不落库，汇总会照着旧的旷工天再算一遍
                await uow.SaveChangesAsync();

                foreach (var employeeId in batch)
                    await _days.CalculateEmployeeAsync(employeeId, args.From, args.To, null);
                await uow.SaveChangesAsync();

                var periods = await _periodRepository.GetListAsync(args.From, args.To);
                foreach (var employeeId in batch)
                    foreach (var period in periods)
                        await _periods.SummarizeEmployeeAsync(period, employeeId);
                await uow.CompleteAsync();
            }
        }
    }
}
