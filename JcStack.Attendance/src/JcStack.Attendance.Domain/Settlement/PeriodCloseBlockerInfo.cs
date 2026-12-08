using System;

namespace JcStack.Attendance.Settlement;

/// <summary>一项封账阻断；<paramref name="RunId"/> 只在重算进行中时有值，指向挡住封账的那次 Run。</summary>
public sealed record PeriodCloseBlockerInfo(PeriodCloseBlocker Kind, Guid? RunId);
