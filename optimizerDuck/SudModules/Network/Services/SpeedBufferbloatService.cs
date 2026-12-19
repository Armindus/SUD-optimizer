using System.Diagnostics;
using System.Net.Http;
using System.Net.NetworkInformation;
using optimizerDuck.SudModules.Network.Models;

namespace optimizerDuck.SudModules.Network.Services;

public sealed class SpeedBufferbloatService : IDisposable
{
    private const int DefaultDownloadBytes = 10_000_000;
    private const int DefaultUploadBytes = 4_000_000;
    private const int DefaultIdleSamples = 8;
    private const int DefaultLoadedProbeIntervalMs = 250;
    private const double UploadSaturationMbpsThreshold = 20.0;
    private const double UploadSaturationDeltaMsThreshold = 60.0;
    private static readonly TimeSpan StageTimeout = TimeSpan.FromSeconds(12);

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Func<CancellationToken, Task<double?>> _pingProbe;
    private readonly int _downloadBytes;
    private readonly int _uploadBytes;
    private readonly int _idleSampleCount;
    private readonly int _loadedProbeIntervalMs;

    public SpeedBufferbloatService()
        : this(
            CreateDefaultHttpClient(),
            ownsHttpClient: true,
            pingProbe: DefaultPingProbeAsync,
            downloadBytes: DefaultDownloadBytes,
            uploadBytes: DefaultUploadBytes,
            idleSampleCount: DefaultIdleSamples,
            loadedProbeIntervalMs: DefaultLoadedProbeIntervalMs
        ) { }

    internal SpeedBufferbloatService(
        HttpClient httpClient,
        Func<CancellationToken, Task<double?>> pingProbe,
        int downloadBytes = DefaultDownloadBytes,
        int uploadBytes = DefaultUploadBytes,
        int idleSampleCount = DefaultIdleSamples,
        int loadedProbeIntervalMs = DefaultLoadedProbeIntervalMs
    )
        : this(
            httpClient,
            ownsHttpClient: false,
            pingProbe,
            downloadBytes,
            uploadBytes,
            idleSampleCount,
            loadedProbeIntervalMs
        ) { }

    private SpeedBufferbloatService(
        HttpClient httpClient,
        bool ownsHttpClient,
        Func<CancellationToken, Task<double?>> pingProbe,
        int downloadBytes,
        int uploadBytes,
        int idleSampleCount,
        int loadedProbeIntervalMs
    )
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(pingProbe);

        _httpClient = httpClient;
        _ownsHttpClient = ownsHttpClient;
        _pingProbe = pingProbe;
        _downloadBytes = Math.Max(1024, downloadBytes);
        _uploadBytes = Math.Max(1024, uploadBytes);
        _idleSampleCount = Math.Max(1, idleSampleCount);
        _loadedProbeIntervalMs = Math.Max(25, loadedProbeIntervalMs);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _httpClient.Dispose();
    }

    public static double? ComputeJitterMs(IReadOnlyList<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        if (samples.Count < 2)
            return null;

        double totalDiff = 0;
        for (var i = 1; i < samples.Count; i++)
            totalDiff += Math.Abs(samples[i] - samples[i - 1]);

        return Math.Round(totalDiff / (samples.Count - 1), 1);
    }

    public static BufferbloatGrade EvaluateGrade(
        double? idleMs,
        double? downloadLoadedMs,
        double? uploadLoadedMs
    )
    {
        if (!idleMs.HasValue || (!downloadLoadedMs.HasValue && !uploadLoadedMs.HasValue))
            return BufferbloatGrade.Unknown;

        var dlDelta = downloadLoadedMs.HasValue
            ? Math.Max(0.0, downloadLoadedMs.Value - idleMs.Value)
            : 0.0;
        var ulDelta = uploadLoadedMs.HasValue
            ? Math.Max(0.0, uploadLoadedMs.Value - idleMs.Value)
            : 0.0;
        var maxDelta = Math.Max(dlDelta, ulDelta);

        return maxDelta switch
        {
            < 5.0 => BufferbloatGrade.APlus,
            < 30.0 => BufferbloatGrade.A,
            < 60.0 => BufferbloatGrade.B,
            < 150.0 => BufferbloatGrade.C,
            < 300.0 => BufferbloatGrade.D,
            _ => BufferbloatGrade.F,
        };
    }

    public static bool HasUploadSaturationRisk(
        double? uploadMbps,
        double? idleMs,
        double? uploadLoadedMs
    )
    {
        if (uploadMbps is < UploadSaturationMbpsThreshold)
            return true;

        if (
            idleMs.HasValue
            && uploadLoadedMs.HasValue
            && (uploadLoadedMs.Value - idleMs.Value) >= UploadSaturationDeltaMsThreshold
        )
        {
            return true;
        }

        return false;
    }

    public async Task<SpeedBufferbloatResult> RunTestAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            progress?.Report("A medir latência e jitter em repouso...");
            var idleSamples = await MeasureIdleSamplesAsync(cancellationToken)
                .ConfigureAwait(false);
            double? idleMs = idleSamples.Count > 0 ? Math.Round(idleSamples.Average(), 1) : null;
            var jitterMs = ComputeJitterMs(idleSamples);

            progress?.Report("A medir velocidade de Download e latência sob carga...");
            var (downloadMbps, downloadLoadedMs) = await MeasureDownloadWithLoadAsync(
                    cancellationToken
                )
                .ConfigureAwait(false);

            progress?.Report("A medir velocidade de Upload e bufferbloat de saída...");
            var (uploadMbps, uploadLoadedMs) = await MeasureUploadWithLoadAsync(cancellationToken)
                .ConfigureAwait(false);

            if (!downloadMbps.HasValue && !uploadMbps.HasValue)
            {
                return new SpeedBufferbloatResult(
                    Succeeded: false,
                    IdleLatencyMs: idleMs,
                    IdleJitterMs: jitterMs,
                    DownloadMbps: null,
                    DownloadLoadedLatencyMs: downloadLoadedMs,
                    UploadMbps: null,
                    UploadLoadedLatencyMs: uploadLoadedMs,
                    Grade: BufferbloatGrade.Unknown,
                    UploadSaturationWarning: false,
                    SummaryNote: "Não foi possível concluir o teste de velocidade.",
                    ErrorMessage: "Sem resposta dos servidores de teste (verifique a ligação à internet ou firewall)."
                );
            }

            var grade = EvaluateGrade(idleMs, downloadLoadedMs, uploadLoadedMs);
            var uploadRisk = HasUploadSaturationRisk(uploadMbps, idleMs, uploadLoadedMs);
            var summary = BuildSummaryNote(grade, uploadRisk);

            return new SpeedBufferbloatResult(
                Succeeded: true,
                IdleLatencyMs: idleMs,
                IdleJitterMs: jitterMs,
                DownloadMbps: downloadMbps,
                DownloadLoadedLatencyMs: downloadLoadedMs,
                UploadMbps: uploadMbps,
                UploadLoadedLatencyMs: uploadLoadedMs,
                Grade: grade,
                UploadSaturationWarning: uploadRisk,
                SummaryNote: summary,
                ErrorMessage: null
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SpeedBufferbloatResult(
                Succeeded: false,
                IdleLatencyMs: null,
                IdleJitterMs: null,
                DownloadMbps: null,
                DownloadLoadedLatencyMs: null,
                UploadMbps: null,
                UploadLoadedLatencyMs: null,
                Grade: BufferbloatGrade.Unknown,
                UploadSaturationWarning: false,
                SummaryNote: "O teste de velocidade falhou.",
                ErrorMessage: ex.Message
            );
        }
    }

    private async Task<List<double>> MeasureIdleSamplesAsync(CancellationToken cancellationToken)
    {
        var samples = new List<double>(_idleSampleCount);
        for (var i = 0; i < _idleSampleCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ms = await SafeProbeAsync(cancellationToken).ConfigureAwait(false);
            if (ms.HasValue)
                samples.Add(ms.Value);

            if (i + 1 < _idleSampleCount)
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        return samples;
    }

    private async Task<(double? Mbps, double? LoadedLatencyMs)> MeasureDownloadWithLoadAsync(
        CancellationToken cancellationToken
    )
    {
        using var stageCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stageCts.CancelAfter(StageTimeout);

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(stageCts.Token);
        var loadedSamples = new List<double>();
        var probeTask = RunLoadedProbeLoopAsync(loadedSamples, probeCts.Token);

        double? mbps = null;
        try
        {
            var url = $"https://speed.cloudflare.com/__down?bytes={_downloadBytes}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var sw = Stopwatch.StartNew();
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stageCts.Token)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response
                    .Content.ReadAsStreamAsync(stageCts.Token)
                    .ConfigureAwait(false);
                var buffer = new byte[32768];
                long totalBytes = 0;
                int read;
                while (
                    (
                        read = await stream
                            .ReadAsync(buffer.AsMemory(0, buffer.Length), stageCts.Token)
                            .ConfigureAwait(false)
                    ) > 0
                )
                {
                    totalBytes += read;
                }

                sw.Stop();
                if (totalBytes > 0 && sw.Elapsed.TotalSeconds > 0.001)
                    mbps = Math.Round((totalBytes * 8.0) / (sw.Elapsed.TotalSeconds * 1_000_000.0), 1);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Return null Mbps gracefully when download stage fails or times out.
        }
        finally
        {
            probeCts.Cancel();
            await probeTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        double? loadedAvg = loadedSamples.Count > 0 ? Math.Round(loadedSamples.Average(), 1) : null;
        return (mbps, loadedAvg);
    }

    private async Task<(double? Mbps, double? LoadedLatencyMs)> MeasureUploadWithLoadAsync(
        CancellationToken cancellationToken
    )
    {
        using var stageCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stageCts.CancelAfter(StageTimeout);

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(stageCts.Token);
        var loadedSamples = new List<double>();
        var probeTask = RunLoadedProbeLoopAsync(loadedSamples, probeCts.Token);

        double? mbps = null;
        try
        {
            var payload = new byte[_uploadBytes];
            Random.Shared.NextBytes(payload);

            using var content = new ByteArrayContent(payload);
            var sw = Stopwatch.StartNew();
            using var response = await _httpClient
                .PostAsync("https://speed.cloudflare.com/__up", content, stageCts.Token)
                .ConfigureAwait(false);
            sw.Stop();

            if (response.IsSuccessStatusCode && sw.Elapsed.TotalSeconds > 0.001)
                mbps = Math.Round((_uploadBytes * 8.0) / (sw.Elapsed.TotalSeconds * 1_000_000.0), 1);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Return null Mbps gracefully when upload stage fails or times out.
        }
        finally
        {
            probeCts.Cancel();
            await probeTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        double? loadedAvg = loadedSamples.Count > 0 ? Math.Round(loadedSamples.Average(), 1) : null;
        return (mbps, loadedAvg);
    }

    private async Task RunLoadedProbeLoopAsync(
        List<double> samples,
        CancellationToken cancellationToken
    )
    {
        var delayMs = Math.Min(35, _loadedProbeIntervalMs);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                delayMs = _loadedProbeIntervalMs;
                var ms = await SafeProbeAsync(cancellationToken).ConfigureAwait(false);
                if (ms.HasValue)
                    samples.Add(ms.Value);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<double?> SafeProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _pingProbe(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string BuildSummaryNote(BufferbloatGrade grade, bool uploadSaturationWarning)
    {
        if (grade is BufferbloatGrade.D or BufferbloatGrade.F)
        {
            return uploadSaturationWarning
                ? "Bufferbloat severo com saturação de Upload: a ligação sofre atrasos fortes sob carga. Evite torrents/backups durante jogos, ative QoS/SQM no router ou use cabo Ethernet."
                : "Bufferbloat severo: a ligação sofre atrasos fortes sob carga. Recomenda-se QoS/SQM no router ou cabo Ethernet.";
        }

        if (uploadSaturationWarning)
        {
            return "Atenção ao Upload: velocidade de subida limitada ou picos de latência sob carga. Evite torrents, backups na cloud ou uploads durante jogos (ou ative QoS/SQM no router).";
        }

        return grade switch
        {
            BufferbloatGrade.APlus =>
                "Excelente estabilidade: praticamente sem aumento de latência sob carga.",
            BufferbloatGrade.A =>
                "Muito boa resposta: bufferbloat reduzido, ideal para jogos online e videochamadas.",
            BufferbloatGrade.B =>
                "Estabilidade moderada: aceitável para jogos, com ligeiro aumento de ping em downloads pesados.",
            BufferbloatGrade.C =>
                "Bufferbloat elevado: downloads ou uploads pesados podem causar picos de latência em jogos.",
            _ => "Teste concluído com dados parciais de latência.",
        };
    }

    private static async Task<double?> DefaultPingProbeAsync(CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        var reply = await ping
            .SendPingAsync("1.1.1.1", TimeSpan.FromMilliseconds(1000), null, null, cancellationToken)
            .ConfigureAwait(false);
        return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
    }

    private static HttpClient CreateDefaultHttpClient() =>
        new() { Timeout = TimeSpan.FromSeconds(15) };
}
