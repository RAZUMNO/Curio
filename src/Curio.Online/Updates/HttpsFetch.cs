using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Curio.Online.Updates;

/// <summary>
/// Gets a small answer or a file over HTTPS, with limits on size and time (MU spec §9). Every way it can fail is an
/// <see cref="UpdateException"/>, except the caller's own cancel.
/// </summary>
internal sealed class HttpsFetch(HttpMessageHandler handler, string version, TimeProvider time)
{
    private const int MaxRedirects = 5;

    // For the whole of a small answer, and for each wait for more of a file.
    private static readonly TimeSpan AnswerLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(60);

    // Not an HttpClient: that has a time limit of its own and keeps whole answers in memory.
    private readonly HttpMessageInvoker _http = new(handler, disposeHandler: false);

    public async Task<byte[]> BytesAsync(Uri address, int limit, string? accept, CancellationToken ct)
    {
        using var late = new CancellationTokenSource(AnswerLimit, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token);
        using var response = await SendAsync(address, accept, either.Token, ct);
        var from = await OpenAsync(response, either.Token, ct);

        var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await ReadAsync(from, buffer, either.Token, ct)) > 0)
        {
            // Counted as it comes: a length that the answer says of itself is not believed.
            if (read > limit - body.Length) throw new UpdateException(UpdateProblem.Unreadable);
            body.Write(buffer, 0, read);
        }

        return body.ToArray();
    }

    /// <summary>
    /// Writes what is at <paramref name="address"/> to <paramref name="file"/>, which is kept only when it is exactly
    /// <paramref name="size"/> bytes long with the SHA-256 <paramref name="sha256"/>.
    /// </summary>
    public async Task FileAsync(Uri address, string file, long size, string sha256, IProgress<int>? progress, CancellationToken ct)
    {
        using var stalled = new CancellationTokenSource(StallLimit, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, stalled.Token);
        using var response = await SendAsync(address, null, either.Token, ct);
        var from = await OpenAsync(response, either.Token, ct);

        // Reading the network turns its own failures into UpdateException, so these two are the file's.
        var opened = false;
        var whole = false;
        try
        {
            // No buffer of its own: a write that fails does so at once, not when the file is closed.
            await using (var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 0, useAsync: true))
            {
                opened = true;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[64 * 1024];
                long total = 0;
                var percent = 0;
                while (true)
                {
                    // The limit is for waiting on the network, not on the disk.
                    stalled.CancelAfter(StallLimit);
                    var read = await ReadAsync(from, buffer, either.Token, ct);
                    stalled.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0) break;
                    if (read > size - total) throw new UpdateException(UpdateProblem.Damaged);

                    hash.AppendData(buffer, 0, read);
                    await to.WriteAsync(buffer.AsMemory(0, read), ct);
                    total += read;
                    if ((int)(total * 100 / size) is var now && now != percent) progress?.Report(percent = now);
                }

                if (total != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UpdateException(UpdateProblem.Damaged);
                }
            }

            whole = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(IsFull(e) ? UpdateProblem.DiskFull : UpdateProblem.Disk, e);
        }
        finally
        {
            // Velopack takes a file that is there for a good one.
            if (opened && !whole) Delete(file);
        }
    }

    // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL, and ENOSPC, which .NET on Unix puts in HResult as it is.
    private static bool IsFull(Exception e) =>
        e is IOException && e.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28;

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Held by another program. Why the download failed is what gets told.
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri address, string? accept, CancellationToken either, CancellationToken ct)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (address.Scheme != Uri.UriSchemeHttps) throw new UpdateException(UpdateProblem.Server);

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Curio", version));
            if (accept is not null) request.Headers.Accept.ParseAdd(accept);

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, either);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
            {
                throw Lost(e, ct);
            }

            if (response.StatusCode == HttpStatusCode.OK) return response;

            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) throw new UpdateException(Refusal(response));

                if (redirects == MaxRedirects || response.Headers.Location is not { } to
                    || !Uri.TryCreate(address, to, out var next))
                {
                    throw new UpdateException(UpdateProblem.Server);
                }

                address = next;
            }
        }
    }

    // GitHub says so in one of these two ways when a computer has asked too often.
    private static UpdateProblem Refusal(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
        && (response.Headers.Contains("retry-after")
            || (response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0"))
            ? UpdateProblem.Limit
            : UpdateProblem.Server;

    private static async Task<Stream> OpenAsync(HttpResponseMessage response, CancellationToken either, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(either);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            throw Lost(e, ct);
        }
    }

    private static async ValueTask<int> ReadAsync(Stream from, byte[] into, CancellationToken either, CancellationToken ct)
    {
        try
        {
            return await from.ReadAsync(into, either);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            throw Lost(e, ct);
        }
    }

    // A cancel that is not the caller's is one of the time limits.
    private static Exception Lost(Exception e, CancellationToken ct) =>
        ct.IsCancellationRequested ? new OperationCanceledException(ct) : new UpdateException(UpdateProblem.Offline, e);
}
