using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Volo.Abp.BlobStoring;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Blobs;

/// <summary>模块测试不装任何存储提供者，附件写在进程内即可。</summary>
public class MemoryBlobProvider : BlobProviderBase, ISingletonDependency
{
    private readonly ConcurrentDictionary<string, byte[]> _blobs = new();

    public override async Task SaveAsync(BlobProviderSaveArgs args)
    {
        using var buffer = new MemoryStream();
        await args.BlobStream.CopyToAsync(buffer, args.CancellationToken);
        _blobs[Key(args)] = buffer.ToArray();
    }

    public override Task<bool> DeleteAsync(BlobProviderDeleteArgs args) => Task.FromResult(_blobs.TryRemove(Key(args), out _));

    public override Task<bool> ExistsAsync(BlobProviderExistsArgs args) => Task.FromResult(_blobs.ContainsKey(Key(args)));

    public override Task<Stream?> GetOrNullAsync(BlobProviderGetArgs args)
        => Task.FromResult(_blobs.TryGetValue(Key(args), out var bytes) ? (Stream?)new MemoryStream(bytes) : null);

    private static string Key(BlobProviderArgs args) => args.ContainerName + "/" + args.BlobName;
}
