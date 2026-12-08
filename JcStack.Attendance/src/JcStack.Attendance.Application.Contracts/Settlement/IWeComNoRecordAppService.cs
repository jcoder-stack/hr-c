using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Settlement;

/// <summary>企微没有日报的旷工日，供 HR 核对。</summary>
public interface IWeComNoRecordAppService : IApplicationService
{
    Task<WeComNoRecordSummaryDto> GetSummaryAsync(string code);
    Task<ListResultDto<WeComNoRecordGroupDto>> GetListAsync(string code, WeComNoRecordState state = WeComNoRecordState.Pending);
}
