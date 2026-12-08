using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Threading;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Import;

/// <summary>格式不对的文件也要留一条【导入失败】的批次：自己开事务提交，客户端断开或外层回滚都不会把它撤掉，HR 在列表页看得到。</summary>
public class ImportFailureRecorder : ITransientDependency
{
    private readonly IImportBatchRepository _batches;
    private readonly ImportBatchManager _manager;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly ICancellationTokenProvider _cancellationTokenProvider;

    public ImportFailureRecorder(IImportBatchRepository batches, ImportBatchManager manager, IUnitOfWorkManager unitOfWorkManager, ICancellationTokenProvider cancellationTokenProvider)
    {
        _batches = batches; _manager = manager; _unitOfWorkManager = unitOfWorkManager; _cancellationTokenProvider = cancellationTokenProvider;
    }

    public virtual async Task<ImportBatch> RecordAsync(ImportKind kind, string fileName, bool dryRun, string reason, Guid? batchId = null)
    {
        using var _ = _cancellationTokenProvider.Use(CancellationToken.None);
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var failed = _manager.Create(kind, fileName, dryRun, batchId);
        failed.MarkFailed(reason);
        await _batches.InsertAsync(failed);
        await uow.CompleteAsync(CancellationToken.None);
        return failed;
    }
}
