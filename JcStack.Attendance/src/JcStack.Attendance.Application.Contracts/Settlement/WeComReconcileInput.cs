using Volo.Abp.Content;

namespace JcStack.Attendance.Settlement;

public class WeComReconcileInput
{
    public IRemoteStreamContent File { get; set; } = null!;
}
