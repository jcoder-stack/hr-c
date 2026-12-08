namespace JcStack.Attendance;

public static class AttendanceConsts
{
    public const int MaxCodeLength = 64;
    public const int MaxNameLength = 128;
    public const int MaxRemarkLength = 512;
    /// <summary>班次分类色的色板大小：前端按 1..N 取主题色，暗色主题跟着换。显示属性，不是业务口径。</summary>
    public const int ShiftColorCount = 8;
    public const int MinSegments = 1;
    public const int MaxSegments = 4;
    public const int MinCycleLength = 2;
    public const int MaxCycleLength = 60;
    public const int MaxRotationWeeks = 26;
    public static readonly System.DateOnly MinEffectiveDate = new(2000, 1, 1);
    public const int MaxExternalRecordIdLength = 128;
    /// <summary>周期全量同步的假勤范围最多前后各几个月：范围越宽要逐张查的审批单越多，企微接口又限频，再宽一次同步就跑不完。技术上限，不是业务口径。</summary>
    public const int MaxWeComApprovalMonthsAround = 12;
    /// <summary>自动同步时间点的个数上限：每次同步都重算整个周期，一小时一次已经远超需要。</summary>
    public const int MaxWeComAutoSyncTimes = 24;
    /// <summary>暂存行去重键的字符上限：打卡按「账号+分钟」、审批按外部编号拼出，够容纳两者。技术上限，不是判罚口径。</summary>
    public const int MaxDedupeKeyLength = 200;
    public const int MaxFileNameLength = 256;
    /// <summary>对账上传的文件名合在一起的长度上限（一次最多 20 份）。</summary>
    public const int MaxReconcileFileNamesLength = 4096;
    public const int MaxImportMessageLength = 512;
    public const int MaxFailureMessageLength = 1024;
    public const int MaxShortTextLength = 32;
    public const int MaxExternalGroupNameLength = 128;
    public const int MaxExternalShiftTextLength = 256;
    public const long MaxImportFileBytes = 20L * 1024 * 1024;
    /// <summary>企微月度打卡导出约 2 万行；上限只防压缩炸弹（xlsx 解压比高，20MB 文件可能撑出上 GB 的行数据），不是业务口径。</summary>
    public const int MaxImportRows = 100_000;
    /// <summary>企微导出通常 1～2 个 sheet；上限同样只防压缩炸弹，不是业务口径。</summary>
    public const int MaxImportSheets = 20;
    /// <summary>一次勾选核对的加班行数上限；更多的用按筛选条件全部核对。</summary>
    public const int MaxOvertimeReviewBatch = 500;
    /// <summary>单次请求可覆盖的最大天数，取两个自然月。重算、排班表一屏、异常查询三处共用。
    /// 约束的是区间长度而非「人数 × 天数」的工作量，是技术上限，不是判罚口径。</summary>
    public const int MaxRecalculationDays = 62;
    /// <summary>未排班打卡一次可查的日期个数：导出每个日期占一张 sheet，取两个自然月的天数约束查询量与工作簿体量，是技术上限，不是业务口径。</summary>
    public const int MaxUnscheduledPunchDates = 62;
    /// <summary>重并规则段时观测查询在窗口两侧各多取的天数：企微导出按月且相邻批次在月末月初互相重叠，多取两个月让边界上的天按最新观测重并。是查询范围上限，不是判罚口径。</summary>
    public const int RuleSpanRebuildBufferDays = 62;
    public const int MaxScheduleRangeDays = 400;
    /// <summary>排班表导入单行的最大跨度天数：与组级批量覆盖端点同一口径，长期归属应走员工分配或分配规则。技术上限，不是判罚口径。</summary>
    public const int MaxScheduleImportRowDays = 92;
    /// <summary>排班表导入整批可生成的排班覆盖行数上限：与批量覆盖端点的「人数 × 天数」同一口径，约束单个事务的写入量。技术上限，不是判罚口径。</summary>
    public const int MaxScheduleImportOverrideDays = 6200;
    /// <summary>重排作业单个事务处理的员工数上限：约束变更跟踪器与单个事务的行数，不是业务规则，可随硬件/DB 调整。</summary>
    public const int ScheduleRegenerationBatchSize = 50;
    /// <summary>重算作业的入队粒度：每个后台作业携带的员工数上限，批内仍逐员工各开一个事务。是作业调度的技术参数，不是业务规则，可随作业执行器/硬件调整。</summary>
    public const int RecalculationBatchSize = 25;
    /// <summary>纠正理由的最短字数：留痕能不能事后看懂的下限，不是判罚口径。</summary>
    public const int MinCorrectionReasonLength = 5;
    /// <summary>单条纠正可附的证明文件数上限。技术上限，约束单行与单次上传的体量。</summary>
    public const int MaxCorrectionAttachments = 5;
    /// <summary>单个证明文件的字节上限。技术上限，与导入文件上限同一性质。</summary>
    public const long MaxCorrectionAttachmentBytes = 10L * 1024 * 1024;
    /// <summary>证明文件允许的内容类型：图片、PDF 与常见办公文档。白名单是技术约束，防止存进可执行内容。</summary>
    public static readonly string[] CorrectionAttachmentContentTypes =
    {
        "image/jpeg", "image/png", "application/pdf",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };
    /// <summary>人工补的打卡与假勤单的外部编号前缀：企微编号不会长这样，导入按外部编号匹配时天然碰不到手工记录。</summary>
    public const string ManualExternalRecordPrefix = "MAN-";
    public const int MaxWarningCodeLength = 64;
    public const int PeriodCodeLength = 7;
    /// <summary>员工多部门拼接展示文本的字符上限：防止部门树畸形（如深链或单人挂几十个部门）把汇总行或导出撑爆。技术上限，不是判罚口径。</summary>
    public const int MaxDepartmentPathsLength = 1024;
    /// <summary>批量导入单次请求的总字节上限：低于网关 64 MB 的请求体上限，超了在后端给出可读的错误，而不是网关的 413 页面。技术上限，不是业务口径。</summary>
    public const long MaxBulkImportBytes = 60L * 1024 * 1024;
    /// <summary>批量导入单次的文件数上限，技术上限。</summary>
    public const int MaxBulkImportFiles = 20;
    /// <summary>批量导入单次勾选重算的周期数上限，技术上限，不是业务口径。</summary>
    public const int MaxBulkImportRecalculatePeriods = 24;
    /// <summary>预览里每个导入项最多留存的解析失败行数：只供显示，完整列表在正式导入的报告里。</summary>
    public const int MaxBulkPreviewIssues = 50;
}
