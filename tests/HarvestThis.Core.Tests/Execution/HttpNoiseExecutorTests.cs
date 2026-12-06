using System.Net;
using HarvestThis.Core.Execution;

namespace HarvestThis.Core.Tests.Execution;

public class HttpNoiseExecutorTests
{
    private static readonly BrowserIdentity Identity = new(143, "en-US,en;q=0.9");

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    private sealed class ThrowingHandler(Exception ex) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(ex);
    }

    private static NoiseAction Search(string url = "https://www.google.com/search?q=x", Uri? referrer = null) =>
        new(NoiseKind.Search, new Uri(url), "test", "x", referrer);

    private static async Task<ExecutionResult> Run(HttpMessageHandler handler, NoiseAction? action = null)
    {
        using var http = new HttpClient(handler);
        return await new HttpNoiseExecutor(http, Identity).ExecuteAsync(action ?? Search(), CancellationToken.None);
    }

    private static HttpResponseMessage Html(HttpStatusCode code, string body = "<html>results</html>") =>
        new(code) { Content = new StringContent(body) };

    [Fact]
    public async Task Normal_results_page_is_success()
    {
        var result = await Run(new StubHandler(_ => Html(HttpStatusCode.OK)));
        Assert.Equal(ExecutionOutcome.Success, result.Outcome);
    }

    [Theory]
    [InlineData(429, ExecutionOutcome.Throttled)]
    [InlineData(503, ExecutionOutcome.Throttled)]
    [InlineData(403, ExecutionOutcome.Blocked)]
    [InlineData(999, ExecutionOutcome.Blocked)]
    [InlineData(202, ExecutionOutcome.Blocked)]
    [InlineData(404, ExecutionOutcome.Failed)]
    public async Task Status_codes_are_classified(int status, ExecutionOutcome expected)
    {
        var result = await Run(new StubHandler(_ => Html((HttpStatusCode)status)));
        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task Challenge_page_served_with_200_is_blocked()
    {
        var result = await Run(new StubHandler(_ =>
            Html(HttpStatusCode.OK, "<p>Our systems have detected unusual traffic from your computer network.</p>")));
        Assert.Equal(ExecutionOutcome.Blocked, result.Outcome);
    }

    [Fact]
    public async Task Redirect_to_google_sorry_is_blocked_and_reports_responding_host()
    {
        var result = await Run(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("x"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://ipv4.google.com/sorry/index?continue=x"),
        }));
        Assert.Equal(ExecutionOutcome.Blocked, result.Outcome);
        Assert.Equal("ipv4.google.com", result.RespondingHost);
    }

    [Fact]
    public async Task Consent_wall_is_failed_not_success()
    {
        var result = await Run(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("consent"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://consent.google.com/ml?continue=x"),
        }));
        Assert.Equal(ExecutionOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task Retry_after_is_reported()
    {
        var result = await Run(new StubHandler(_ =>
        {
            var r = Html(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return r;
        }));
        Assert.Equal(TimeSpan.FromMinutes(10), result.RetryAfter);
    }

    [Fact]
    public async Task Timeout_is_throttled_not_thrown() =>
        Assert.Equal(
            ExecutionOutcome.Throttled,
            (await Run(new ThrowingHandler(new TaskCanceledException("timeout", new TimeoutException())))).Outcome);

    [Fact]
    public async Task Connection_reset_is_throttled_not_thrown() =>
        Assert.Equal(ExecutionOutcome.Throttled, (await Run(new ThrowingHandler(new IOException("reset")))).Outcome);

    [Fact]
    public async Task Corrupt_compressed_body_is_failed_not_thrown() =>
        Assert.Equal(ExecutionOutcome.Failed, (await Run(new ThrowingHandler(new InvalidDataException("bad gzip")))).Outcome);

    [Fact]
    public async Task Stalled_body_times_out_as_throttled()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var stall = new StallingStream();
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(stall),
        }));
        var executor = new HttpNoiseExecutor(http, Identity, time);

        var task = executor.ExecuteAsync(Search(), CancellationToken.None);
        await stall.Reading.Task;
        time.Advance(HttpNoiseExecutor.RequestTimeout);

        Assert.Equal(ExecutionOutcome.Throttled, (await task).Outcome);
    }

    [Fact]
    public async Task Does_not_advertise_encodings_it_cannot_decode()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.OK));
        await Run(handler);
        Assert.DoesNotContain("zstd", string.Join(",", handler.LastRequest!.Headers.GetValues("Accept-Encoding")), StringComparison.Ordinal);
    }

    /// <summary>A body that never yields data until cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Dns_failure_is_failed() =>
        Assert.Equal(
            ExecutionOutcome.Failed,
            (await Run(new ThrowingHandler(new HttpRequestException(HttpRequestError.NameResolutionError)))).Outcome);

    [Fact]
    public async Task Sends_browser_headers_and_referrer()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.OK));
        var referrer = new Uri("https://www.google.com/search?q=prev");
        await Run(handler, Search(referrer: referrer));

        var h = handler.LastRequest!.Headers;
        Assert.Contains("Edg/143", h.UserAgent.ToString(), StringComparison.Ordinal);
        Assert.Equal("en-US,en;q=0.9", string.Join(",", h.GetValues("Accept-Language")).Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal("\"Windows\"", h.GetValues("Sec-CH-UA-Platform").Single());
        Assert.Equal(referrer, h.Referrer);
        Assert.Equal("same-origin", h.GetValues("Sec-Fetch-Site").Single());
    }

    [Fact]
    public async Task First_query_looks_typed_into_the_address_bar()
    {
        var handler = new StubHandler(_ => Html(HttpStatusCode.OK));
        await Run(handler);
        Assert.Equal("none", handler.LastRequest!.Headers.GetValues("Sec-Fetch-Site").Single());
        Assert.Null(handler.LastRequest.Headers.Referrer);
    }

    [Theory]
    [InlineData(2024, 11, 12, 131)]
    [InlineData(2024, 12, 10, 132)]
    [InlineData(2026, 12, 6, 157)]
    public void Chromium_version_tracks_the_release_cadence(int y, int m, int d, int expected) =>
        Assert.Equal(expected, BrowserIdentity.EstimateChromiumMajor(new DateOnly(y, m, d)));

    [Theory]
    [InlineData("en-US", "en-US,en;q=0.9")]
    [InlineData("de-DE", "de-DE,de;q=0.9")]
    [InlineData("fr", "fr")]
    [InlineData("", "en-US,en;q=0.9")]
    public void Accept_language_follows_the_user_culture(string culture, string expected) =>
        Assert.Equal(expected, BrowserIdentity.AcceptLanguageFor(culture));
}
