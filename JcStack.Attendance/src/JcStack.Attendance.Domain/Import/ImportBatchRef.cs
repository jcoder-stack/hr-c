using System;

namespace JcStack.Attendance.Import;

/// <summary>批次的最小引用：让 HR 认出是哪份文件，不加载行与跳过记录。</summary>
public sealed record ImportBatchRef(Guid Id, string FileName, ImportKind Kind);
