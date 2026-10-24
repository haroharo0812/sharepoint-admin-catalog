using System.Net;
using System.Net.Http;

namespace SpoCatalog.Core.Learn;

/// <summary>1 ページ分の取得結果。</summary>
public sealed record LearnResponse(int Status, string? Html, string? Error, string? FinalUrl = null)
{
    public bool Ok => Status == 200 && Html is not null && Error is null;

    public static LearnResponse Failure(string error, int status = 0) => new(status, null, error);
}

/// <summary>
/// Microsoft Learn からページを取る口。
/// 試験では通信しない差し替え版を渡すため、インターフェイスに切っている。
/// </summary>
public interface ILearnClient
{
    Task<LearnResponse> GetAsync(string url, CancellationToken cancel);
}

/// <summary>
/// 実際に HTTP で取りに行く実装。
/// Learn の配信元は短い間に多く取ると 429 (Too Many Requests) を返すので、429 を受けたら
/// 同時に走っている取得もまとめて止め (待ち時間は 15 秒から倍々で最大 2 分)、同じページを最大 6 回まで取り直す。
/// </summary>
public sealed class HttpLearnClient : ILearnClient, IDisposable
{
    /// <summary>User-Agent を付けない要求を拒む配信元があるので必ず名乗る。</summary>
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) SpoCatalog/1.0 (SharePoint admin catalog; manual refresh)";

    private const int MaxAttempts = 6;
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);

    private readonly HttpClient _http;
    private readonly object _gate = new();
    private DateTime _pauseUntil = DateTime.MinValue;
    private TimeSpan _backoff = TimeSpan.Zero;

    public HttpLearnClient(TimeSpan? timeout = null)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        };

        _http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(45) };
        _http.DefaultRequestHeaders.Add("User-Agent", UserAgent);
        _http.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/json");
    }

    /// <summary>429 を受けて待ち始めたときに、待つ時間を知らせる (画面の表示用)。</summary>
    public event Action<TimeSpan>? Throttled;

    /// <summary>今回の起動で 429 を受けた回数。</summary>
    public int ThrottleCount { get; private set; }

    public async Task<LearnResponse> GetAsync(string url, CancellationToken cancel)
    {
        for (var attempt = 1; ; attempt++)
        {
            await WaitForGateAsync(cancel).ConfigureAwait(false);
            try
            {
                using var response = await _http.GetAsync(url, cancel).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status == 429 && attempt < MaxAttempts)
                {
                    Pause(response.Headers.RetryAfter?.Delta);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    if (attempt < 3 && status >= 500)
                    {
                        await Task.Delay(1500 * attempt, cancel).ConfigureAwait(false);
                        continue;
                    }

                    return LearnResponse.Failure($"HTTP {status} {response.ReasonPhrase}", status);
                }

                var html = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
                Recover();
                return new LearnResponse(status, html, null, response.RequestMessage?.RequestUri?.ToString());
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempt < 3)
                {
                    await Task.Delay(1500 * attempt, cancel).ConfigureAwait(false);
                    continue;
                }

                return LearnResponse.Failure(ex.Message);
            }
        }
    }

    private async Task WaitForGateAsync(CancellationToken cancel)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_gate) wait = _pauseUntil - DateTime.UtcNow;
            if (wait <= TimeSpan.Zero) return;
            await Task.Delay(wait, cancel).ConfigureAwait(false);
        }
    }

    private void Pause(TimeSpan? retryAfter)
    {
        TimeSpan wait;
        lock (_gate)
        {
            // 同時に走っていた取得がまとめて 429 を受けても、待ち時間は 1 回分だけ延ばす
            if (_pauseUntil > DateTime.UtcNow) return;
            _backoff = _backoff == TimeSpan.Zero ? FirstBackoff : TimeSpan.FromTicks(Math.Min(_backoff.Ticks * 2, MaxBackoff.Ticks));
            wait = retryAfter is { } r && r > _backoff ? r : _backoff;
            _pauseUntil = DateTime.UtcNow + wait;
            ThrottleCount++;
        }

        Throttled?.Invoke(wait);
    }

    private void Recover()
    {
        lock (_gate)
        {
            if (_backoff > TimeSpan.Zero && _pauseUntil < DateTime.UtcNow) _backoff = TimeSpan.FromTicks(_backoff.Ticks / 2 < FirstBackoff.Ticks ? 0 : _backoff.Ticks / 2);
        }
    }

    public void Dispose() => _http.Dispose();
}
