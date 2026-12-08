using System;
using System.IO;
using System.Threading.Tasks;
using Volo.Abp.Content;

namespace JcStack.Attendance.Import;

public static class ImportUploadReader
{
    /// <summary>手动分块读取而非 CopyToAsync：累计长度一超限立即停下返回 null，不把超限文件先整个吃进内存。</summary>
    public static async Task<byte[]?> ReadAsync(IRemoteStreamContent file, long maxBytes)
    {
        if (file.ContentLength is { } declared && declared > maxBytes) return null;
        using var buffer = new MemoryStream();
        await using var source = file.GetStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(chunk)) > 0)
        {
            total += read;
            if (total > maxBytes) return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read));
        }
        return buffer.ToArray();
    }
}
