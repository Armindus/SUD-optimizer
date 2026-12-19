using System.Net;
using System.Net.Http;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Network.Services;

namespace optimizerDuck.Test.SudModules.Network;

public sealed class SpeedBufferbloatServiceTests
{
    [Theory]
    [InlineData(15.0, 17.0, 18.0, BufferbloatGrade.APlus)]
    [InlineData(15.0, 25.0, 30.0, BufferbloatGrade.A)]
    [InlineData(15.0, 40.0, 60.0, BufferbloatGrade.B)]
    [InlineData(15.0, 80.0, 125.0, BufferbloatGrade.C)]
    [InlineData(15.0, 120.0, 235.0, BufferbloatGrade.D)]
    [InlineData(15.0, 200.0, 415.0, BufferbloatGrade.F)]
    [InlineData(null, 50.0, 80.0, BufferbloatGrade.Unknown)]
    [InlineData(15.0, null, null, BufferbloatGrade.Unknown)]
    public void EvaluateGrade_MapsLatencyDeltasToExpectedGrades(
        double? idleMs,
        double? downloadLoadedMs,
        double? uploadLoadedMs,
        BufferbloatGrade expected
    )
    {
        var grade = SpeedBufferbloatService.EvaluateGrade(
            idleMs,
            downloadLoadedMs,
            uploadLoadedMs
        );

        Assert.Equal(expected, grade);
    }

    [Fact]
    public void ComputeJitterMs_CalculatesMeanConsecutiveDifference()
    {
        var jitter = SpeedBufferbloatService.ComputeJitterMs([10.0, 14.0, 12.0, 18.0]);

        Assert.NotNull(jitter);
        Assert.Equal(4.0, jitter.Value, precision: 2);
        Assert.Null(SpeedBufferbloatService.ComputeJitterMs([10.0]));
        Assert.Null(SpeedBufferbloatService.ComputeJitterMs([]));
    }

    [Theory]
    [InlineData(14.3, 15.0, 40.0, true)]
    [InlineData(100.0, 15.0, 95.0, true)]
    [InlineData(100.0, 15.0, 25.0, false)]
    [InlineData(null, 15.0, null, false)]
    public void HasUploadSaturationRisk_FlagsSlowUploadOrHighLoadedDelta(
        double? uploadMbps,
        double? idleMs,
        double? uploadLoadedMs,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            SpeedBufferbloatService.HasUploadSaturationRisk(uploadMbps, idleMs, uploadLoadedMs)
        );
    }

    [Fact]
    public async Task RunTestAsync_WithMockHttpAndProbe_MeasuresDownloadUploadAndBufferbloatGrade()
    {
        var phase = 0; // 0 = idle, 1 = download, 2 = upload
        using var handler = new StubSpeedHttpHandler(
            onGet: async ct =>
            {
                Volatile.Write(ref phase, 1);
                await Task.Delay(320, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[512 * 1024]),
                };
            },
            onPost: async (_, ct) =>
            {
                Volatile.Write(ref phase, 2);
                await Task.Delay(320, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );

        using var httpClient = new HttpClient(handler);
        using var service = new SpeedBufferbloatService(
            httpClient,
            pingProbe: _ =>
            {
                var current = Volatile.Read(ref phase);
                double latency = current switch
                {
                    0 => 15.0,
                    1 => 30.0,
                    _ => 95.0,
                };
                return Task.FromResult<double?>(latency);
            },
            downloadBytes: 512 * 1024,
            uploadBytes: 256 * 1024,
            idleSampleCount: 4,
            loadedProbeIntervalMs: 80
        );

        var result = await service.RunTestAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(15.0, result.IdleLatencyMs);
        Assert.NotNull(result.DownloadMbps);
        Assert.True(result.DownloadMbps > 0);
        Assert.NotNull(result.UploadMbps);
        Assert.True(result.UploadMbps > 0);
        Assert.Equal(BufferbloatGrade.C, result.Grade);
        Assert.True(result.UploadSaturationWarning);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task RunTestAsync_WhenNetworkFails_ReturnsGracefulFailure()
    {
        using var handler = new StubSpeedHttpHandler(
            onGet: _ => throw new HttpRequestException("Offline"),
            onPost: (_, _) => throw new HttpRequestException("Offline")
        );
        using var httpClient = new HttpClient(handler);
        using var service = new SpeedBufferbloatService(
            httpClient,
            pingProbe: _ => Task.FromResult<double?>(null),
            downloadBytes: 64 * 1024,
            uploadBytes: 64 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 80
        );

        var result = await service.RunTestAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(BufferbloatGrade.Unknown, result.Grade);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task RunTestAsync_WhenCanceled_ThrowsOperationCanceledException()
    {
        using var handler = new StubSpeedHttpHandler(
            onGet: async ct =>
            {
                await Task.Delay(5000, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            onPost: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))
        );
        using var httpClient = new HttpClient(handler);
        using var service = new SpeedBufferbloatService(
            httpClient,
            pingProbe: _ => Task.FromResult<double?>(15.0),
            downloadBytes: 64 * 1024,
            uploadBytes: 64 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 80
        );

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunTestAsync(cancellationToken: cts.Token)
        );
    }

    [Fact]
    public async Task RunTestAsync_FastTransferUnder250Ms_StillCapturesLoadedLatencyAndGrade()
    {
        var phase = 0;
        using var handler = new StubSpeedHttpHandler(
            onGet: async ct =>
            {
                Volatile.Write(ref phase, 1);
                await Task.Delay(100, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[512 * 1024]),
                };
            },
            onPost: async (_, ct) =>
            {
                Volatile.Write(ref phase, 2);
                await Task.Delay(100, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );

        using var httpClient = new HttpClient(handler);
        using var service = new SpeedBufferbloatService(
            httpClient,
            pingProbe: _ => Task.FromResult<double?>(Volatile.Read(ref phase) == 0 ? 10.0 : 20.0),
            downloadBytes: 512 * 1024,
            uploadBytes: 512 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 250
        );

        var result = await service.RunTestAsync(
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded);
        Assert.NotNull(result.DownloadLoadedLatencyMs);
        Assert.NotNull(result.UploadLoadedLatencyMs);
        Assert.Equal(BufferbloatGrade.A, result.Grade);
    }

    [Fact]
    public async Task RunTestAsync_SevereBufferbloatWithUploadWarning_KeepsSevereNoteAndWarning()
    {
        var phase = 0;
        using var handler = new StubSpeedHttpHandler(
            onGet: async ct =>
            {
                Volatile.Write(ref phase, 1);
                await Task.Delay(120, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[128 * 1024]),
                };
            },
            onPost: async (_, ct) =>
            {
                Volatile.Write(ref phase, 2);
                await Task.Delay(120, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        );

        using var httpClient = new HttpClient(handler);
        using var service = new SpeedBufferbloatService(
            httpClient,
            pingProbe: _ => Task.FromResult<double?>(Volatile.Read(ref phase) == 0 ? 15.0 : 380.0),
            downloadBytes: 128 * 1024,
            uploadBytes: 128 * 1024,
            idleSampleCount: 2,
            loadedProbeIntervalMs: 250
        );

        var result = await service.RunTestAsync(
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(result.Succeeded);
        Assert.Equal(BufferbloatGrade.F, result.Grade);
        Assert.True(result.UploadSaturationWarning);
        Assert.Contains("severo", result.SummaryNote, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Upload", result.SummaryNote, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubSpeedHttpHandler(
        Func<CancellationToken, Task<HttpResponseMessage>> onGet,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> onPost
    ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) =>
            request.Method == HttpMethod.Post
                ? onPost(request, cancellationToken)
                : onGet(cancellationToken);
    }
}
