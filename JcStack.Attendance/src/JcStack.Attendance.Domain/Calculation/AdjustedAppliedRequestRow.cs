using System;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

/// <summary>已核算日里采用时长与原始时长不同、或请假时刻零碎的一条申请。</summary>
public sealed record AdjustedAppliedRequestRow(Guid EmployeeId, DateOnly Date, AppliedRequestKind Kind, Guid RequestId, LeaveType? LeaveType, int RawMinutes, int EffectiveMinutes, int? ChainMinutes, bool FragmentedTime, bool StatedPreferred = false, int OutsideShiftMinutes = 0);
