using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace JcStack.Attendance.Request;

public interface IImportedRequestAppService<TDto> : IApplicationService where TDto : ImportedRequestDtoBase
{
    Task<TDto> GetAsync(Guid id);
    Task<PagedResultDto<TDto>> GetListAsync(GetRequestListInput input);
}

public interface ILeaveRequestAppService : IImportedRequestAppService<LeaveRequestDto> { }
public interface IOutingRequestAppService : IImportedRequestAppService<OutingRequestDto> { }
public interface IBusinessTripRequestAppService : IImportedRequestAppService<BusinessTripRequestDto> { }
public interface IMakeupRequestAppService : IImportedRequestAppService<MakeupRequestDto> { }
