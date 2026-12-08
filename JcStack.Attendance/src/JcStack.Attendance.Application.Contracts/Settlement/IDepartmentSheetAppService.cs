using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;
using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

/// <summary>部门考勤表：按文员表的结构（哪张表、哪一块、谁排第几）导出系统数据，供打印签字。</summary>
public interface IDepartmentSheetAppService : IApplicationService
{
    /// <summary>部门考勤表、本周期在用的文员表各自的归并去向，以及按此会导出的表。</summary>
    Task<DepartmentSheetSetupDto> GetSetupAsync(string code);
    Task<DepartmentSheetDto> CreateAsync(CreateUpdateDepartmentSheetDto input);
    Task<DepartmentSheetDto> UpdateAsync(Guid id, CreateUpdateDepartmentSheetDto input);
    /// <summary>删掉后原先并进它的文员表变回未归并。</summary>
    Task DeleteAsync(Guid id);
    /// <summary>指定本周期的文员表并进哪张部门考勤表；之后的周期没有另行指定时沿用。</summary>
    Task<DepartmentSheetSetupDto> AssignAsync(string code, AssignDepartmentSheetSourcesInput input);
    Task<IRemoteStreamContent> ExportAsync(string code, ExportDepartmentSheetsInput input);
}
