using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;

namespace IracingOverlay.Core.LiveTiming;

public enum LiveTimingState
{
    /// <summary>No address or key yet, or one that can't be right.</summary>
    NotSetUp,
    /// <summary>Waiting for a team session.</summary>
    Ready,
    Sending,
    /// <summary>The website accepted a test packet (the button, outside a team session).</summary>
    TestAccepted,
    /// <summary>The website doesn't know the key (401).</summary>
    KeyRefused,
    /// <summary>No answer, or any other one.</summary>
    Failing,
}

/// <param name="Problem">What's wrong, when not set up or failing.</param>
/// <param name="TeamSession">Packets go out by themselves; otherwise only a test, with the button.</param>
/// <param name="Trying">The button was pressed and there's no answer yet.</param>
/// <param name="NextTry">After a refusal or failure in a team session.</param>
/// <param name="NoRace">Sending, but the website has no race now to show it in: it only passes things on to the team.</param>
public sealed record LiveTimingStatus(LiveTimingState State, string Problem = "", bool TeamSession = false, bool Trying = false,
    DateTimeOffset? LastAccepted = null, DateTimeOffset? NextTry = null, bool NoRace = false);

/// <summary>
/// Sends <see cref="LiveTimingPacket"/>s to the team's website: once a second during a team session, from the moment
/// there's an address and a key. Its answer brings back what only the teammate who's driving knows (<see cref="Teammate"/>).
/// When it isn't accepted:
/// <list type="bullet">
/// <item>401, wrong key: again after an hour.</item>
/// <item>Anything else or no answer: again after 2, 4, 8, … seconds, up to every minute.</item>
/// </list>
/// Joining a session, its next part (qualifying, the race), another address or key, and the button all start over.
/// </summary>
public sealed class LiveTimingSender : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestFailureWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WrongKeyWait = TimeSpan.FromHours(1);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);
    private const int LongestAnswer = 64 * 1024; // it's about 1 KB
    /// <summary>Older than this, what a teammate sent says nothing about the car any more.</summary>
    private static readonly TimeSpan OldNews = TimeSpan.FromMinutes(5);

    private sealed record Target(Uri Url, string Key);

    private readonly string _appVersion;
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _closing = new();

    private readonly Lock _gate = new();
    private Target? _target;
    private LiveTimingStatus _status = new(LiveTimingState.NotSetUp);
    private (int SubSession, int Number) _session;
    private TimeSpan _next;
    private int _misses;
    private bool _waitingForAnswer, _tryNow;
    private (TeammateNews News, (int SubSession, int Number) Session, TimeSpan At, Turn? Heading)? _teammate;

    /// <param name="handler">Tests only: stands in for the network.</param>
    public LiveTimingSender(string appVersion, HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        _appVersion = appVersion;
        _clock = clock ?? TimeProvider.System;
        _started = _clock.GetTimestamp();
        // Following a redirect would drop the key and turn the POST into a GET; the settings tell the new address instead.
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10), // the website can move to another server
        }) { Timeout = AnswerTimeout };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IracingOverlay", appVersion));
    }

    /// <summary>Raised on any thread when <see cref="Status"/> changes.</summary>
    public event Action? Changed;

    public LiveTimingStatus Status { get { lock (_gate) return _status; } }

    /// <summary>
    /// The latest from the overlay of whoever drove your team's car during this part of the session, with its age by now.
    /// Null when there's none. Once you're out of the car it can be your own.
    /// </summary>
    public TeammateNews? Teammate((int SubSession, int Number) session)
    {
        lock (_gate)
        {
            if (_teammate is not { } last || last.Session != session || Now - last.At is var age && age >= OldNews) return null;
            return last.News with { Age = age.TotalSeconds, Share = last.News.Share == null ? null
                : last.News.Share with { Heading = last.Heading?.At(Now) } };
        }
    }

    /// <summary>The heading comes in once a second. In that time this turns from the one before to the new one, the short way.</summary>
    private sealed record Turn(double From, double To, TimeSpan Start)
    {
        public double At(TimeSpan now)
        {
            double turn = Math.IEEERemainder(To - From, 360) * Math.Clamp((now - Start) / Interval, 0, 1);
            return ((From + turn) % 360 + 360) % 360;
        }
    }

    private TimeSpan Now => _clock.GetElapsedTime(_started);

    /// <summary>Another address or key; without both, nothing is sent.</summary>
    public void Configure(string url, string key)
    {
        url = url.Trim();
        key = key.Trim();
        string problem = "";
        Uri? address = null;
        if (url.Length > 0 && (!Uri.TryCreate(url, UriKind.Absolute, out address) || address.Scheme is not ("http" or "https")))
            problem = "Enter the full URL, starting with http:// or https://.";
        else if (key.Any(c => c is <= ' ' or > '~'))
            problem = "The key has characters that can't be right. Copy it from the website again.";

        lock (_gate)
        {
            var target = problem.Length == 0 && address != null && key.Length > 0 ? new Target(address, key) : null;
            if (target != null && target == _target) return;
            _target = target;
            _teammate = null;
            _tryNow = _waitingForAnswer = false;
            StartOver();
            _status = new(target == null ? LiveTimingState.NotSetUp : LiveTimingState.Ready, problem, _status.TeamSession);
        }
        Changed?.Invoke();
    }

    /// <summary>The button: don't wait for the next try. Outside a team session this sends one test packet.</summary>
    public void TryNow()
    {
        lock (_gate)
        {
            if (_target == null) return;
            _tryNow = true;
            StartOver();
            _status = _status with { Trying = true };
        }
        Changed?.Invoke();
    }

    /// <summary>Sends a packet if it's time for one. Called on every telemetry update, so it never waits for the website.</summary>
    /// <param name="teamSession">In a live team session (not a replay of one).</param>
    /// <param name="session">Which one, and which part of it.</param>
    /// <param name="build">Makes the packet; only called when one is sent.</param>
    public void Update(bool teamSession, (int SubSession, int Number) session, Func<LiveTimingPacket> build)
    {
        bool changed = false;
        Target? target = null;
        lock (_gate)
        {
            if (teamSession != _status.TeamSession || teamSession && session != _session)
            {
                _session = session;
                StartOver();
                _status = _status with { TeamSession = teamSession };
                if (_target != null) _status = _status with { State = LiveTimingState.Ready, Problem = "", NextTry = null };
                changed = true;
            }
            if (_target != null && !_waitingForAnswer && (_tryNow || teamSession && Now >= _next))
            {
                target = _target;
                _waitingForAnswer = true;
                _tryNow = false;
                // From the planned moment, so it stays at one a second however the updates fall.
                _next = Now - _next < Interval ? _next + Interval : Now + Interval;
            }
        }
        if (changed) Changed?.Invoke();
        if (target == null) return;

        LiveTimingPacket packet;
        try
        {
            packet = build() with
            {
                App = _appVersion,
                SentAt = _clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                Test = !teamSession,
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LiveTimingSender] {ex}");
            Answered(target, session, !teamSession, LiveTimingState.Failing, $"The packet couldn't be made ({ex.Message}).");
            return;
        }
        _ = SendAsync(target, session, packet);
    }

    private async Task SendAsync(Target target, (int SubSession, int Number) session, LiveTimingPacket packet)
    {
        LiveTimingState state;
        string problem = "";
        LiveTimingAnswer? answer = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, target.Url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Key);
            request.Content = new ByteArrayContent(await Task.Run(packet.ToJson)); // off the telemetry thread
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, _closing.Token);
            (state, problem) = (int)response.StatusCode switch
            {
                >= 200 and < 300 => (packet.Test ? LiveTimingState.TestAccepted : LiveTimingState.Sending, ""),
                401 or 403 => (LiveTimingState.KeyRefused, ""),
                404 => (LiveTimingState.Failing, "The website doesn't have this address (404)."),
                405 => (LiveTimingState.Failing, "This address doesn't take packets (405)."),
                >= 300 and < 400 when response.Headers.Location is { } moved =>
                    (LiveTimingState.Failing, $"The website moved this address to {new Uri(target.Url, moved)}. Enter that one."),
                int code => (LiveTimingState.Failing, $"The website answered with an error ({code})."),
            };
            if (state == LiveTimingState.Sending) answer = await ReadAnswerAsync(response.Content);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { return; }
        catch (OperationCanceledException) { (state, problem) = (LiveTimingState.Failing, "The website didn't answer in time."); }
        catch (HttpRequestException) { (state, problem) = (LiveTimingState.Failing, "The website can't be reached."); }
        catch (Exception ex) { (state, problem) = (LiveTimingState.Failing, $"Sending failed ({ex.Message})."); }
        Answered(target, session, packet.Test, state, problem, answer);
    }

    /// <summary>Null when it's of no use. The website took the packet all the same.</summary>
    private async Task<LiveTimingAnswer?> ReadAnswerAsync(HttpContent content)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        timeout.CancelAfter(AnswerTimeout);
        try
        {
            await content.LoadIntoBufferAsync(LongestAnswer, timeout.Token);
            return LiveTimingAnswer.Parse(await content.ReadAsByteArrayAsync(timeout.Token));
        }
        catch (Exception ex) when (!_closing.IsCancellationRequested)
        {
            Debug.WriteLine($"[LiveTimingSender] {ex.Message}");
            return null;
        }
    }

    private void Answered(Target target, (int SubSession, int Number) session, bool test, LiveTimingState state, string problem,
        LiveTimingAnswer? answer = null)
    {
        lock (_gate)
        {
            if (target != _target) return; // about an address or key that was changed in the meantime
            _waitingForAnswer = false;
            if (!test && !_status.TeamSession) return; // left the session in the meantime

            bool accepted = state is LiveTimingState.Sending or LiveTimingState.TestAccepted;
            DateTimeOffset? nextTry = null;
            if (accepted) _misses = 0;
            else
            {
                _misses = state == _status.State ? _misses + 1 : 1;
                var wait = state == LiveTimingState.KeyRefused ? WrongKeyWait
                    : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, _misses), LongestFailureWait.TotalSeconds)); // 2, 4, 8, …
                _next = Now + wait;
                if (_status.TeamSession) nextTry = _clock.GetLocalNow() + wait;
            }
            if (answer?.Driver is { } driver)
            {
                // Right away when it's the first one in a while, or from someone else.
                var before = _teammate is { } last && last.Session == session && last.News.UserId == driver.UserId
                    && (Now - last.At).TotalSeconds < TeammateNews.UsualAge ? last.Heading?.At(Now) : null;
                _teammate = (driver, session, Now - TimeSpan.FromSeconds(driver.Age),
                    driver.Share?.Heading is double heading ? new(before ?? heading, heading, Now) : null);
            }
            _status = new(state, problem, _status.TeamSession, _tryNow, accepted ? _clock.GetLocalNow() : _status.LastAccepted, nextTry,
                answer?.NoRace == true);
        }
        Changed?.Invoke();
    }

    private void StartOver()
    {
        _misses = 0;
        _next = Now;
    }

    public void Dispose()
    {
        _closing.Cancel();
        _http.Dispose();
    }
}
