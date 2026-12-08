using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class SetupIssueListDto : ListResultDto<SetupIssueDto>
{
    /// <summary>探针失败时 ScheduleBlocked 一类信号被省略，调用方要把它与「没有问题」区分开。</summary>
    public bool ProbeFailed { get; set; }
}
