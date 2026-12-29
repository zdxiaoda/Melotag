namespace Melotag.Core.Sources;

using System.Net;
using System.Text.Json;
using Melotag.Core.Localization;

public sealed class TagSearchService
{
    private static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(12);
    private const int DefaultAttempts = 2;
    private static readonly string[] DomesticSourceIds = ["netease", "qq", "kugou", "kuwo"];

    private readonly IReadOnlyList<ITagSource> _sources;
    private readonly TimeSpan _sourceTimeout;
    private readonly int _attempts;
    private readonly object _errorGate = new();
    private readonly Dictionary<ITagSource, int> _activeSearches = [];

    public TagSearchService(IEnumerable<ITagSource> sources, TimeSpan? sourceTimeout = null, int attempts = DefaultAttempts)
    {
        _sources = [.. sources];
        _sourceTimeout = sourceTimeout ?? DefaultSourceTimeout;
        _attempts = Math.Clamp(attempts, 1, 3);
    }

    public IReadOnlyList<ITagSource> Sources => _sources;

    public static bool IsDomestic(string id) =>
        DomesticSourceIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>按能力过滤、按配置顺序并发查询；单源失败不影响其它源。</summary>
    public async Task<IReadOnlyList<TagCandidate>> SearchAsync(
        TagQuery query,
        SourceCapability capability,
        IReadOnlyList<string> sourceOrder,
        int perSource,
        int threads,
        CancellationToken ct)
    {
        // sourceOrder 同时表示“启用的源”和顺序：用户取消勾选的源不应再查询。
        // 新增源通过 AppSettings.Migrate 并入旧配置，不能靠“缺省即启用”绕过用户的禁用选择。
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < sourceOrder.Count; i++)
            ranks.TryAdd(sourceOrder[i], i);

        var selected = _sources
            .Where(s => (s.Capabilities & capability) != 0)
            .Where(s => s.IsConfigured)
            .Where(s => ranks.ContainsKey(s.Id))
            .OrderBy(s => ranks[s.Id])
            .ToList();

        var gate = new SemaphoreSlim(Math.Clamp(threads, 1, 8));
        var tasks = selected.Select(async source =>
        {
            await gate.WaitAsync(ct);
            try
            {
                EnterSource(source);
                try
                {
                    return await SearchSourceAsync(source, query, perSource, capability, ct);
                }
                finally
                {
                    ExitSource(source);
                }
            }
            finally
            {
                gate.Release();
            }
        });

        var results = await Task.WhenAll(tasks);
        // 文本源没有服务端打分，统一补相似度启发分；指纹源已填真实 score 的保持不动。
        return [.. results.SelectMany(r => r)
            .Select(c => c.Score is null ? c with { Score = MatchScore.Evaluate(query, c) } : c)];
    }

    private async Task<IReadOnlyList<TagCandidate>> SearchSourceAsync(
        ITagSource source,
        TagQuery query,
        int perSource,
        SourceCapability capability,
        CancellationToken ct)
    {
        var timeout = source.SourceTimeout ?? _sourceTimeout;
        for (var attempt = 1; attempt <= _attempts; attempt++)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
                timeoutCts.CancelAfter(timeout);

            try
            {
                // 等待源自身响应取消令牌，确保上一轮任务真正结束后才释放 CTS / 发起重试。
                return await source.SearchAsync(query, perSource, capability, timeoutCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var timedOut = timeoutCts.IsCancellationRequested
                    || ex is OperationCanceledException or TimeoutException;
                var transient = timedOut || IsTransient(ex);
                if (transient && attempt < _attempts)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }

                    continue;
                }

                SetError(source, ex, timedOut);
                return [];
            }
        }

        return [];
    }

    private void EnterSource(ITagSource source)
    {
        lock (_errorGate)
        {
            _activeSearches.TryGetValue(source, out var active);
            if (active == 0 && source is TagSourceBase tagSource)
                tagSource.ResetError();
            _activeSearches[source] = active + 1;
        }
    }

    private void ExitSource(ITagSource source)
    {
        lock (_errorGate)
        {
            if (!_activeSearches.TryGetValue(source, out var active)) return;
            if (active <= 1) _activeSearches.Remove(source);
            else _activeSearches[source] = active - 1;
        }
    }

    private static bool IsTransient(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => true,
        HttpRequestException { StatusCode: >= HttpStatusCode.InternalServerError } => true,
        TimeoutException => true,
        IOException => true,
        _ => false,
    };

    /// <summary>失败仍然返回空结果，但要让用户看到「这个源有问题」，而不是像「没有匹配」。</summary>
    private static void SetError(ITagSource source, Exception ex, bool timedOut)
    {
        if (source is TagSourceBase tagSource && !string.IsNullOrWhiteSpace(tagSource.LastError))
            return;

        var message = timedOut
            ? CoreLocalizer.T("TagSearch.SourceTimeout")
            : ex switch
            {
                HttpRequestException { StatusCode: { } status } =>
                    CoreLocalizer.F("TagSearch.HttpFailed", (int)status),
                HttpRequestException => CoreLocalizer.T("TagSearch.Unreachable"),
                JsonException => CoreLocalizer.T("TagSearch.InvalidResponse"),
                _ => CoreLocalizer.T("TagSearch.QueryFailed"),
            };

        if (source is TagSourceBase target) target.SetError(message);
    }

    public ITagSource? Find(string id) => _sources.FirstOrDefault(s => s.Id == id);
}
