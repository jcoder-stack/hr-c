using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IStatutoryHolidayYearRepository : IBasicRepository<StatutoryHolidayYear, System.Guid>
{
    Task<StatutoryHolidayYear?> FindAsync(int year, string region, CancellationToken cancellationToken = default);
}
