namespace Melotag.Core.Sources;

using System.Buffers;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Melotag.Core.Abstractions;
using Melotag.Core.Localization;
using Melotag.Core.Models;

public sealed record TagQuery
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? FileName { get; init; }
    public TimeSpan? Duration { get; init; }

    /// <summary>指纹源（AcoustID）用；纯文本搜索时不提供。</summary>
    public IFileHandle? File { get; init; }

    public static TagQuery From(TrackItem item) => new()
    {
        Title = item.Tags.Title,
        Artist = item.Tags.Artist,
        Album = item.Tags.Album,
        FileName = Path.GetFileNameWithoutExtension(item.Path),
        Duration = item.Info?.Duration,
        File = item.Source,
    };

    /// <summary>
    /// 组合搜索词。标题为空时回落到文件名，让未打标签的文件也能查；搜索词完全为空时返回空串，
    /// 调用方据此跳过该源。
    /// </summary>
    public string SearchText(bool useFileName, bool useArtist, bool useAlbum)
    {
        var primary = useFileName
            ? (string.IsNullOrWhiteSpace(FileName) ? Title : FileName)
            : (string.IsNullOrWhiteSpace(Title) ? FileName : Title);

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(primary)) parts.Add(primary.Trim());
        if (useArtist && !string.IsNullOrWhiteSpace(Artist)) parts.Add(Artist.Trim());
        if (useAlbum && !string.IsNullOrWhiteSpace(Album)) parts.Add(Album.Trim());
        return string.Join(' ', parts);
    }
}

[Flags]
public enum SourceCapability
{
    None = 0,
    Tags = 1,
    Cover = 2,
    Lyrics = 4,
}

public sealed record TagCandidate(
    string SourceId,
    string Title,
    string? Artist = null,
    string? Album = null,
    string? AlbumArtist = null,
    uint? Year = null,
    uint? Track = null,
    uint? Disc = null,
    string? Genre = null,
    string? CoverUrl = null,
    string? ReleaseId = null,
    string? LyricsText = null,
    string? Detail = null,
    double? Score = null)
{
    /// <summary>0..1 匹配置信度：指纹源填服务端返回的真实值，文本源由
    /// <see cref="MatchScore"/> 的相似度启发式补全，供批量匹配做阈值决策。</summary>
    public double EffectiveScore => Score is { } s && double.IsFinite(s) ? Math.Clamp(s, 0, 1) : 0;

    public string Summary =>
        string.Join(" · ", new[] { Artist, Album, Year?.ToString() }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public TrackTags ToTags() => new()
    {
        Title = TrackTags.Normalize(Title),
        Artist = TrackTags.Normalize(Artist),
        Album = TrackTags.Normalize(Album),
        AlbumArtist = TrackTags.Normalize(AlbumArtist),
        Year = Year,
        Track = Track,
        Disc = Disc,
        Genre = TrackTags.Normalize(Genre),
        Lyrics = TrackTags.Normalize(LyricsText),
    };
}

public interface ITagSource
{
    string Id { get; }
    string DisplayName { get; }
    SourceCapability Capabilities { get; }

    /// <summary>当前配置下是否可以实际查询；未配置必需凭据的源不参与搜索。</summary>
    bool IsConfigured { get; }

    /// <summary>单源超时覆盖；需要本地解码等慢操作时设置更长（null 使用全局默认）。</summary>
    TimeSpan? SourceTimeout { get; }

    /// <summary>最近一次搜索的用户可见错误（如缺少解码器）；无错误为 null。</summary>
    string? LastError { get; }

    /// <summary>非致命提示（如部分解码插件缺失）；无提示为 null。</summary>
    string? Warning { get; }

    Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct);
    Task<byte[]?> DownloadCoverAsync(string coverUrl, CancellationToken ct);
}

public abstract class TagSourceBase : ITagSource
{
    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    public abstract SourceCapability Capabilities { get; }

    public virtual bool IsConfigured => true;

    public virtual TimeSpan? SourceTimeout => null;

    /// <summary>子类在搜索失败时写入用户可处理的提示。</summary>
    public string? LastError { get; protected set; }

    /// <summary>子类写入的非致命提示，不影响搜索结果。</summary>
    public string? Warning { get; protected set; }

    /// <summary>每次搜索前清掉上一次的错误，避免“上次失败、这次成功”仍显示旧提示。</summary>
    internal void ResetError()
    {
        LastError = null;
        Warning = null;
    }

    /// <summary>供搜索调度器在源抛出异常时写入简短提示，避免失败被吞成「无结果」。</summary>
    internal void SetError(string message) =>
        LastError = string.IsNullOrWhiteSpace(message) ? null : message;

    public virtual Task<IReadOnlyList<TagCandidate>> SearchAsync(TagQuery query, int limit, SourceCapability capability, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TagCandidate>>([]);

    public virtual Task<byte[]?> DownloadCoverAsync(string coverUrl, CancellationToken ct) =>
        Http.TryGetBytesAsync(coverUrl, ct);
}

public static class Http
{
    private static readonly Lock ClientLock = new();
    private static volatile HttpClient Client = Create(null);
    private static Uri? _proxy;

    private static HttpClient Create(Uri? proxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            // 手动处理重定向并逐跳校验协议/私网地址，避免远程封面 URL 变成 SSRF。
            AllowAutoRedirect = false,
            // 小于单源搜索超时，避免连接黑洞总是被判成超时而不是「无法连接」。
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        if (proxy is not null)
        {
            var webProxy = new System.Net.WebProxy(proxy);
            if (!string.IsNullOrEmpty(proxy.UserInfo))
            {
                var parts = proxy.UserInfo.Split(':', 2);
                webProxy.Credentials = new System.Net.NetworkCredential(
                    Uri.UnescapeDataString(parts[0]),
                    parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            }
            handler.Proxy = webProxy;
            handler.UseProxy = true;
        }
        else
        {
            // 明确直连，不隐式读取 HTTP_PROXY/HTTPS_PROXY 等环境变量。
            handler.UseProxy = false;
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        return client;
    }

    /// <summary>
    /// 配置全局在线请求代理；空字符串恢复直连。地址无效时返回 false 并保持原配置。
    /// 允许省略协议（按 http:// 处理）。
    /// </summary>
    public static bool TryConfigureProxy(string? proxyUrl)
    {
        if (!TryNormalizeProxy(proxyUrl, out var normalized)) return false;

        lock (ClientLock)
        {
            // Uri.Equals 忽略 UserInfo：仅修改代理账号密码时也必须重建客户端。
            if (string.Equals(_proxy?.AbsoluteUri, normalized?.AbsoluteUri, StringComparison.Ordinal))
                return true;
            // 不立即 Dispose 旧客户端：并发批量请求可能仍在途，交给 GC 收回，避免 ObjectDisposedException。
            Client = Create(normalized);
            _proxy = normalized;
        }

        return true;
    }

    private static bool TryNormalizeProxy(string? proxyUrl, out Uri? normalized)
    {
        normalized = null;
        var text = proxyUrl?.Trim();
        if (string.IsNullOrEmpty(text)) return true;

        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;
        if (uri.Scheme is not ("http" or "https" or "socks4" or "socks4a" or "socks5")) return false;

        normalized = uri;
        return true;
    }

    public static string UserAgent { get; set; } = ProductInfo.UserAgent;

    private const int MaxTextBytes = 8 * 1024 * 1024;
    private const int MaxRedirects = 3;

    public static async Task<string> GetStringAsync(string url, CancellationToken ct, string? referer = null, string? accept = null)
    {
        if (!TryValidateRemoteUri(url, out var startedUri) ||
            !await IsAllowedRemoteHostAsync(startedUri, ct).ConfigureAwait(false))
            throw new HttpRequestException(CoreLocalizer.T("Http.UrlNotAllowed"));

        for (var attempt = 0; ; attempt++)
        {
            using var response = await SendGetFollowingRedirectsAsync(url, referer, accept, ct);
            if ((int)response.StatusCode is 429 or 503 && attempt < 2)
            {
                await Task.Delay(RetryDelay(response, attempt), ct);
                continue;
            }

            response.EnsureSuccessStatusCode();
            return await ReadStringLimitedAsync(response, MaxTextBytes, ct);
        }
    }

    /// <summary>
    /// POST 表单查询。指纹等参数可能长达数千字符，走 GET 容易被网关以 414 拒绝；
    /// AcoustID 官方推荐压缩 POST，因此请求体用 gzip（<c>Content-Encoding: gzip</c>）。
    /// 4xx/5xx 也返回响应体：AcoustID 对无效指纹等业务错误返回 HTTP 400 + JSON
    /// <c>status:"error"</c>，调用方需要读取 body 才能给出具体原因。
    /// 重试/退避策略与 <see cref="GetStringAsync"/> 保持一致。
    /// </summary>
    public static async Task<(int Status, string Body)> PostFormWithStatusAsync(
        string url, IEnumerable<KeyValuePair<string, string>> form, CancellationToken ct)
    {
        if (!TryValidateRemoteUri(url, out var startedUri) ||
            !await IsAllowedRemoteHostAsync(startedUri, ct).ConfigureAwait(false))
            return (0, "");

        byte[] body;
        using (var formContent = new FormUrlEncodedContent(form))
            body = await formContent.ReadAsByteArrayAsync(ct);

        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            await gzip.WriteAsync(body, ct);
        var payload = compressed.ToArray();

        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new ByteArrayContent(payload),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
            request.Content.Headers.ContentEncoding.Add("gzip");
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            var client = Client;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if ((int)response.StatusCode is 429 or 503 && attempt < 2)
            {
                await Task.Delay(RetryDelay(response, attempt), ct);
                continue;
            }

            return ((int)response.StatusCode, await ReadStringLimitedAsync(response, MaxTextBytes, ct));
        }
    }

    internal static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        var retryAfter = response.Headers.RetryAfter;
        var delay = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date
                ? date - DateTimeOffset.UtcNow
                : TimeSpan.FromSeconds(1.5 * (attempt + 1)));
        if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
        return delay > TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay;
    }

    private static async Task<HttpResponseMessage> SendGetFollowingRedirectsAsync(
        string url, string? referer, string? accept, CancellationToken ct)
    {
        var current = url;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (referer is not null) request.Headers.TryAddWithoutValidation("Referer", referer);
            if (accept is not null) request.Headers.TryAddWithoutValidation("Accept", accept);

            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) throw new HttpRequestException(CoreLocalizer.T("Http.RedirectInvalid"));
            var next = location.IsAbsoluteUri ? location : new Uri(new Uri(current), location);
            if (hop == MaxRedirects || !IsAllowedRemoteUri(next) ||
                !await IsAllowedRemoteHostAsync(next, ct).ConfigureAwait(false))
                throw new HttpRequestException(CoreLocalizer.T("Http.UrlNotAllowed"));
            current = next.AbsoluteUri;
        }

        throw new HttpRequestException(CoreLocalizer.T("Http.TooManyRedirects"));
    }

    private static async Task<string> ReadStringLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxTextBytes)
            throw new IOException(CoreLocalizer.T("Http.ResponseTooLarge"));

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                if (output.Length + read > maxBytes)
                    throw new IOException(CoreLocalizer.T("Http.ResponseTooLarge"));
                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        var bytes = output.ToArray();
        if (bytes.Length == 0) return "";

        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        Encoding encoding = Encoding.UTF8;
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try { encoding = Encoding.GetEncoding(charset); }
            catch (ArgumentException) { }
        }

        return encoding.GetString(bytes).TrimStart('\uFEFF');
    }

    private static bool TryValidateRemoteUri(string url, out Uri uri)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || !IsAllowedRemoteUri(parsed))
        {
            uri = null!;
            return false;
        }

        uri = parsed;
        return true;
    }

    private static async Task<bool> IsAllowedRemoteHostAsync(Uri uri, CancellationToken ct)
    {
        var host = uri.Host.Trim('[', ']').TrimEnd('.');
        if (IPAddress.TryParse(host, out _)) return IsAllowedRemoteUri(uri);
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            if (addresses.Length == 0) return false;
            foreach (var address in addresses)
            {
                if (!IsPublicAddress(address)) return false;
            }
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool IsAllowedRemoteUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrWhiteSpace(uri.Host)) return false;

        var host = uri.Host.Trim('[', ']').TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!IPAddress.TryParse(host, out var address)) return true;
        return IsPublicAddress(address);
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address)) return false;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 ||
                (b[0] == 169 && b[1] == 254) ||
                (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                (b[0] == 192 && b[1] == 168) ||
                (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2) ||
                (b[0] == 198 && b[1] is 18 or 19) ||
                (b[0] == 198 && b[1] == 51 && b[2] == 100) ||
                (b[0] == 203 && b[1] == 0 && b[2] == 113) ||
                (b[0] == 100 && b[1] is >= 64 and <= 127) ||
                b[0] >= 224)
                return false;
        }
        else if (address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal ||
                 address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal ||
                 address.IsIPv6Multicast || address.IsIPv6Teredo)
        {
            return false;
        }

        return true;
    }

    private const int MaxImageBytes = 32 * 1024 * 1024;

    public static async Task<byte[]?> TryGetBytesAsync(string url, CancellationToken ct, string? referer = null)
    {
        // 部分源仍返回 http 图片地址：升级到 HTTPS 后再走统一校验（Android 默认也禁止明文）。
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url[7..];
        if (!TryValidateRemoteUri(url, out var initialUri) ||
            !await IsAllowedRemoteHostAsync(initialUri, ct).ConfigureAwait(false)) return null;

        try
        {
            var current = url;
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                if (referer is not null) request.Headers.TryAddWithoutValidation("Referer", referer);
                var client = Client;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var location = response.Headers.Location;
                    if (location is null || hop == MaxRedirects) return null;
                    var next = location.IsAbsoluteUri ? location : new Uri(new Uri(current), location);
                    if (!IsAllowedRemoteUri(next) || !await IsAllowedRemoteHostAsync(next, ct).ConfigureAwait(false)) return null;
                    current = next.AbsoluteUri;
                    continue;
                }

                if (!response.IsSuccessStatusCode) return null;
                if (response.Content.Headers.ContentLength > MaxImageBytes) return null;

                await using var input = await response.Content.ReadAsStreamAsync(ct);
                using var output = new MemoryStream();
                var buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    var total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                    {
                        total += read;
                        if (total > MaxImageBytes) return null;
                        output.Write(buffer, 0, read);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                return output.Length == 0 ? null : output.ToArray();
            }

            return null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
