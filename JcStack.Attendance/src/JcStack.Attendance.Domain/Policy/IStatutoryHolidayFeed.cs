using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Policy;

/// <summary>向外部数据源取某一年的放假安排。
///
/// 端口在模块、实现在宿主：模块的依赖白名单里没有 HTTP 客户端，而出网集成属于可部署单元。
/// 内网不通的部署可以不注册任何实现——届时预填会给出可操作的报错，手工点选不受影响。</summary>
public interface IStatutoryHolidayFeed
{
    /// <summary>这个数据源覆盖的法域，如 <c>zh-CN</c>。取值形如文化名，但**它不是界面语言**：
    /// 由租户设置 <c>Attendance.Holidays.Region</c> 决定，HR 把界面切成英文不会换掉节假日。</summary>
    string Region { get; }

    /// <summary>数据源名称，落进缓存供追溯。</summary>
    string Name { get; }

    /// <summary>取某一年的放假与补班日。**返回空集表示公告尚未发布**，不是失败；
    /// 取不到数据应当抛出，由调用方记进 <see cref="StatutoryHolidayYear.Fail"/>。</summary>
    Task<IReadOnlyList<HolidayEntry>> GetAsync(int year, CancellationToken cancellationToken = default);
}
