using System;

namespace JcStack.Attendance.Sync;

/// <summary>规划阶段产出的运行记录项草稿，由 <c>SyncRun.AddItem</c> 落成记录。</summary>
public sealed record SyncRunItemDraft(SyncRunItemType Type, string? OaPersonId, string? JobNum, string? WeComAccount, string Message, Guid? EmployeeId = null,
    string? ExternalKey = null);
