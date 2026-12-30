namespace Melotag.Core.Tests;

using System.Net;
using System.Net.Http.Headers;
using Melotag.Core.Localization;
using Melotag.Core.Sources;

public class TagSearchServiceTests
{
    [Fact]
    public void LastFm_WithoutApiKey_IsNotConfigured()
    {
        Assert.False(new LastFmSource(() => "").IsConfigured);
        Assert.False(new LastFmSource(() => "   ").IsConfigured);
        Assert.True(new LastFmSource(() => "key").IsConfigured);
    }

    [Fact]
    public async Task Search_SkipsSourcesThatAreNotConfigured()
    {
        var unconfigured = new FakeSource("off", isConfigured: false);
        var configured = new FakeSource("on", isConfigured: true);
        var service = new TagSearchService([unconfigured, configured]);

        var results = await service.SearchAsync(
            new TagQuery { Title = "hello" },
            SourceCapability.Tags,
            ["off", "on"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        Assert.Equal(["on"], results.Select(c => c.SourceId));
        Assert.Equal(0, unconfigured.Calls);
        Assert.Equal(1, configured.Calls);
    }

    [Fact]
    public async Task Search_RetriesTransientFailureThenSucceeds()
    {
        var source = new FakeSource("flaky", isConfigured: true) { FailuresBeforeSuccess = 1 };
        var service = new TagSearchService([source], TimeSpan.FromSeconds(2), attempts: 2);

        var results = await service.SearchAsync(
            new TagQuery { Title = "hello" },
            SourceCapability.Tags,
            ["flaky"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        Assert.Equal(["flaky"], results.Select(c => c.SourceId));
        Assert.Equal(2, source.Calls);
        Assert.Null(source.LastError);
    }

    [Fact]
    public async Task Search_RecordsTimeoutAndReportsIt()
    {
        var source = new FakeSource("slow", isConfigured: true) { Delay = TimeSpan.FromSeconds(5) };
        var service = new TagSearchService([source], TimeSpan.FromMilliseconds(30), attempts: 1);

        var results = await service.SearchAsync(
            new TagQuery { Title = "hello" },
            SourceCapability.Tags,
            ["slow"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        Assert.Empty(results);
        Assert.Equal(CoreLocalizer.T("TagSearch.SourceTimeout"), source.LastError);
    }

    [Fact]
    public async Task Search_ReportsHttpStatusAndDoesNotRetryClientError()
    {
        var source = new FakeSource("bad", isConfigured: true)
        {
            Failure = new HttpRequestException("bad request", null, HttpStatusCode.BadRequest),
        };
        var service = new TagSearchService([source], TimeSpan.FromSeconds(2), attempts: 2);

        var results = await service.SearchAsync(
            new TagQuery { Title = "hello" },
            SourceCapability.Tags,
            ["bad"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        Assert.Empty(results);
        Assert.Equal(1, source.Calls);
        Assert.Equal(CoreLocalizer.F("TagSearch.HttpFailed", 400), source.LastError);
    }

    [Fact]
    public async Task Search_TimeoutRetriesOnlyAfterPreviousAttemptStopped()
    {
        var source = new FakeSource("slow-once", isConfigured: true)
        {
            Delay = TimeSpan.FromSeconds(5),
            DelayFirstCallOnly = true,
        };
        var service = new TagSearchService([source], TimeSpan.FromMilliseconds(40), attempts: 2);

        var results = await service.SearchAsync(
            new TagQuery { Title = "hello" },
            SourceCapability.Tags,
            ["slow-once"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        Assert.Equal(["slow-once"], results.Select(c => c.SourceId));
        Assert.Equal(2, source.Calls);
        Assert.Equal(1, source.MaxActive);
        Assert.Null(source.LastError);
    }

    [Fact]
    public async Task Search_TextSourceWithoutServerScore_GetsHeuristicConfidence()
    {
        var source = new FakeSource("netease", isConfigured: true);
        var service = new TagSearchService([source], TimeSpan.FromSeconds(2), attempts: 1);

        var results = await service.SearchAsync(
            new TagQuery { Title = "netease title" },
            SourceCapability.Tags,
            ["netease"],
            perSource: 10,
            threads: 1,
            CancellationToken.None);

        var candidate = Assert.Single(results);
        Assert.NotNull(candidate.Score);
        Assert.Equal(1, candidate.EffectiveScore, 6);
    }

    [Fact]
    public async Task Search_ConcurrentSearchDoesNotClearAnotherSearchesError()
    {
        var source = new OverlappingSource();
        var service = new TagSearchService([source], TimeSpan.FromSeconds(2), attempts: 1);

        var first = service.SearchAsync(
            new TagQuery { Title = "first" }, SourceCapability.Tags, ["overlap"], 10, threads: 2, CancellationToken.None);
        await source.FirstErrorSet.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        var second = service.SearchAsync(
            new TagQuery { Title = "second" }, SourceCapability.Tags, ["overlap"], 10, threads: 2, CancellationToken.None);
        await source.SecondReturned.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        source.ReleaseFirst.TrySetResult();
        await Task.WhenAll(first, second);

        Assert.Equal("first failure", source.LastError);
    }

    [Fact]
    public void RetryDelay_UsesRetryAfterHttpDate()
    {
        var retryAt = DateTimeOffset.UtcNow.AddSeconds(3);
        using var response = new HttpResponseMessage
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(retryAt) },
        };

        var delay = Http.RetryDelay(response, attempt: 0);

        Assert.InRange(delay, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3.1));
    }

    [Fact]
    public void Proxy_RejectsUnsupportedSchemesAndAcceptsSupportedSchemes()
    {
        try
        {
            Assert.False(Http.TryConfigureProxy("ftp://127.0.0.1:21"));
            Assert.False(Http.TryConfigureProxy("socks5h://127.0.0.1:1080"));
            Assert.True(Http.TryConfigureProxy("127.0.0.1:7890"));
            Assert.True(Http.TryConfigureProxy("http://127.0.0.1:7890"));
            Assert.True(Http.TryConfigureProxy("https://proxy.example:8443"));
            Assert.True(Http.TryConfigureProxy("socks4://127.0.0.1:1080"));
            Assert.True(Http.TryConfigureProxy("socks4a://127.0.0.1:1080"));
            Assert.True(Http.TryConfigureProxy("socks5://127.0.0.1:1080"));
            Assert.True(Http.TryConfigureProxy(""));
        }
        finally
        {
            Http.TryConfigureProxy("");
        }
    }

    [Fact]
    public void RemoteUri_RequiresHttps()
    {
        Assert.True(Http.IsAllowedRemoteUri(new Uri("https://example.com/path")));
        Assert.False(Http.IsAllowedRemoteUri(new Uri("http://example.com/path")));
        Assert.False(Http.IsAllowedRemoteUri(new Uri("ftp://example.com/path")));
    }

    private sealed class OverlappingSource : TagSourceBase
    {
        private int _calls;

        public TaskCompletionSource FirstErrorSet { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondReturned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override string Id => "overlap";
        public override string DisplayName => "overlap";
        public override SourceCapability Capabilities => SourceCapability.Tags;

        public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(
            TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                LastError = "first failure";
                FirstErrorSet.TrySetResult();
                await ReleaseFirst.Task.WaitAsync(ct);
                return [];
            }

            SecondReturned.TrySetResult();
            return [new TagCandidate(Id, "second")];
        }
    }

    private sealed class FakeSource(string id, bool isConfigured) : TagSourceBase
    {
        private int _active;

        public int Calls { get; private set; }
        public int MaxActive { get; private set; }
        public int FailuresBeforeSuccess { get; init; }
        public Exception? Failure { get; init; }
        public TimeSpan Delay { get; init; }
        public bool DelayFirstCallOnly { get; init; }

        public override string Id => id;
        public override string DisplayName => id;
        public override SourceCapability Capabilities => SourceCapability.Tags;
        public override bool IsConfigured => isConfigured;

        public override async Task<IReadOnlyList<TagCandidate>> SearchAsync(
            TagQuery query, int limit, SourceCapability capability, CancellationToken ct)
        {
            Calls++;
            _active++;
            MaxActive = Math.Max(MaxActive, _active);
            try
            {
                if (Delay > TimeSpan.Zero && (!DelayFirstCallOnly || Calls == 1))
                    await Task.Delay(Delay, ct);
                if (Failure is not null)
                    throw Failure;
                if (Calls <= FailuresBeforeSuccess)
                    throw new HttpRequestException("temporary");

                return [new TagCandidate(Id, $"{Id} title")];
            }
            finally
            {
                _active--;
            }
        }
    }
}
