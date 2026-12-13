using System.Buffers;
using System.Security.Cryptography;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Copies a source into staging while computing SHA-256 and MD5 in the same read (spec §5 step 1).</summary>
public sealed class StagingCopier(IFileStore files) : IStagingCopier
{
    /// <summary>Called after each chunk with (attempt, chunk index within that attempt), both zero-based.</summary>
    internal Action<int, int>? AfterChunkForTests { get; init; }

    public async Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var before = files.Stat(sourcePath) ?? throw new FileNotFoundException("Source file not found.", sourcePath);
            var result = await CopyOnceAsync(sourcePath, tempPath, attempt, before, ct);
            var after = files.Stat(sourcePath);
            if (result is not null && after is { } a && a.Size == before.Size && a.LastWriteMs == before.LastWriteMs && result.Size == before.Size)
            {
                return result;
            }

            if (result is not null) files.Delete(tempPath);
            if (attempt == 1) throw new SourceChangedException(sourcePath);
        }
    }

    /// <summary>Null when the source grew past the size of <paramref name="before"/> (already cleaned up): it is being written, so the copy would never end.</summary>
    private async Task<StagedCopy?> CopyOnceAsync(string sourcePath, string tempPath, int attempt, FileStat before, CancellationToken ct)
    {
        var expectedSize = before.Size;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        var head = new byte[4096];
        var headLen = 0;
        long size = 0;
        var chunk = 0;

        // The source belongs to the user and other programs may keep it open (even for writing): never deny them.
        await using var src = new FileStream(sourcePath, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.ReadWrite | FileShare.Delete,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            BufferSize = 1 << 16,
        });

        // CreateNew throws if the temp file exists; that file is not ours to delete, so it sits outside the try.
        var dst = files.CreateNew(tempPath);
        var grew = false;
        try
        {
            await using (dst)
            {
                int n;
                while ((n = await src.ReadAsync(buffer.AsMemory(0, 1 << 20), ct)) > 0)
                {
                    if (size + n > expectedSize)
                    {
                        grew = true;
                        break;
                    }

                    if (headLen < head.Length)
                    {
                        var take = Math.Min(head.Length - headLen, n);
                        buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLen));
                        headLen += take;
                    }

                    sha.AppendData(buffer, 0, n);
                    md5.AppendData(buffer, 0, n);
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    size += n;
                    AfterChunkForTests?.Invoke(attempt, chunk++);
                }

                if (!grew) files.Flush(dst);
            }
        }
        catch
        {
            // dst is disposed by now, so the delete also works on Windows. Never let cleanup hide the original failure.
            TryDelete(tempPath);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (grew)
        {
            files.Delete(tempPath);
            return null;
        }

        return new StagedCopy(tempPath, Hash256.FromBytes(sha.GetHashAndReset()), Md5Hash.FromBytes(md5.GetHashAndReset()), size, head[..headLen],
            before.LastWriteMs);
    }

    private void TryDelete(string path)
    {
        try { files.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
