using System;

namespace JcStack.Attendance.Sync;

/// <summary>访问企微接口所需的连接参数，来自租户设置。</summary>
/// <param name="SyncFrom">从哪一天开始用接口同步。</param>
public sealed record WeComConnection(string CorpId, string AppSecret, DateOnly SyncFrom);
