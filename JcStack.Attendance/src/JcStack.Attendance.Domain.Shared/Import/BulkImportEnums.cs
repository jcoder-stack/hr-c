namespace JcStack.Attendance.Import;

public enum BulkImportStatus { Previewing = 0, AwaitingConfirmation = 1, Importing = 2, WaitingForJobs = 3, Recalculating = 4, Completed = 5, Stopped = 6, Discarded = 7 }

public enum BulkImportSource { Ui = 0, Directory = 1, Mcp = 2 }

/// <summary>批量导入里一个文件的识别结果。</summary>
public enum FileRecognition { Unreadable = 0, Duplicate = 1, Recognized = 2, RetiredKind = 3, Incomplete = 4, Unrecognized = 5 }

public enum BulkImportItemOutcome { Pending = 0, Imported = 1, Failed = 2, NotRunStopped = 3, Excluded = 4 }

public enum BulkImportPeriodSkip { Closed = 1, NotStarted = 2, FileFailed = 3, NotSelected = 4, StartFailed = 5 }

public enum BulkImportIssueKind { ParseError = 0, UnmappedLeaveType = 1 }

public enum BulkImportBlocker { NothingToImport = 0, MultipleRosters = 1, MonthMissing = 2, RosterPreviewFailed = 3, RosterNeverImported = 4 }
