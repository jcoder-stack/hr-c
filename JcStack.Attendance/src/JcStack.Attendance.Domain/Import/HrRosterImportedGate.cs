using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>HR 花名册是员工与考勤组的来源：租户从未正式导入过 HR 花名册时，打卡、审批、排班表一律不收。
/// 只看有没有导入过，不检查文件覆盖哪些月份——月份靠导入顺序保证，不靠日期校验。</summary>
public class HrRosterImportedGate : DomainService
{
    private readonly IImportBatchRepository _batches;

    public HrRosterImportedGate(IImportBatchRepository batches) => _batches = batches;

    public virtual async Task EnsureRosterImportedAsync()
    {
        if (await _batches.FindLatestHrRosterMonthAsync() == null)
            throw new BusinessException(AttendanceErrorCodes.ImportHrRosterMissing);
    }
}
