using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Values;

namespace JcStack.Attendance.Calculation;

public class CalculationWarning : ValueObject
{
    public virtual string Code { get; private set; } = null!;
    public virtual string Message { get; private set; } = null!;

    protected CalculationWarning() { }
    public CalculationWarning(WarningOutcome o)
    {
        Code = Check.NotNullOrWhiteSpace(o.Code, nameof(o.Code), AttendanceConsts.MaxWarningCodeLength);
        Message = o.Message.Length > AttendanceConsts.MaxRemarkLength ? o.Message[..AttendanceConsts.MaxRemarkLength] : o.Message;
    }
    public virtual WarningOutcome ToOutcome() => new(Code, Message);
    protected override IEnumerable<object> GetAtomicValues() { yield return Code; yield return Message; }

    // ABP 的 ValueObject 只提供 ValueEquals，不覆写 Equals/GetHashCode，需自行接入才能让 SequenceEqual 等按值比较
    public override bool Equals(object? obj) => obj != null && ValueEquals(obj);
    public override int GetHashCode() => GetAtomicValues().Aggregate(17, (hash, v) => hash * 31 + (v?.GetHashCode() ?? 0));
}
