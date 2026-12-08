using System;
using System.Collections.Generic;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>加班机上的一张刷卡；日期是格子所在的那一天，凌晨的卡不挪到前一天。</summary>
public sealed record OvertimeMachineCard(string MachineNo, string MachineName, DateOnly Date, int MinuteOfDay);

public sealed record OvertimeMachineSheet(DateOnly From, DateOnly To, int PersonCount, IReadOnlyList<OvertimeMachineCard> Cards);
