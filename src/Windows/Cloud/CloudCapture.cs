using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Apap.Core;

namespace Apap.Windows;

// Native stream or viewport JPEG -> 1920x1080 BGRA8 recognition frame.
public sealed partial class CloudDevice
{
    private const int Stride = GameWidth * 4;
    private const int FrameBytes = GameWidth * GameHeight * 4;
    private const int FrameIntervalMs = 100;
    private const int IdleIntervalMs = 1000;
    private const int JpegQuality = 86;
    private long _prepareUntil;

    public void PrepareForTask()
    {
        Interlocked.Exchange(ref _prepareUntil, Environment.TickCount64 + 2000);
        WakeCapture();
    }

    private readonly SemaphoreSlim _captureWake = new(0, 1);
    private void WakeCapture()
    {
        if (_captureWake.CurrentCount == 0)
            try { _captureWake.Release(); } catch (SemaphoreFullException) { }
    }
    private const int ShotTimeoutMs = 8000;
    private static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(5);
    // A dead page fails on every tick: log the first failure and then every Nth, not ten lines a second.
    private const int NoFrameLogEvery = 10;
    // Dark frames are normal while the stream starts; only a sustained run is worth a log line.
    private const int BlackLogAfter = 15;
    private const int DarkLumaLimit = 8;
    private const int DarkSampleStep = 8192;
    private const int SurfaceRetryMs = 1000;
    private const int VideoStallMs = 2000;
    private const int ReusableFrameMs = 300;
    private const double RateWindowSeconds = 10.0;
    private static readonly double TimestampToSeconds = 1.0 / Stopwatch.Frequency;

    private readonly object _slot = new();
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private Frame? _latest;
    private byte[]? _previewJpeg;
    private byte[]? _maskedPreview;
    private volatile bool _previewVisible;

    // Expose only the last published capture while the read-only view is on screen.
    // The recognition loop has already decoded this JPEG. No second shot or encode.
    public byte[]? PreviewJpeg
    {
        get { lock (_slot) return _previewVisible && Ready ? _previewJpeg : null; }
    }

    // A viewer may ask twice for the same frame. Never encode under the capture lock.
    public byte[]? MaskedPreview(Func<Frame, byte[]> encode)
    {
        Frame? frame;
        lock (_slot)
        {
            if (_previewJpeg == null || !Ready) return null;
            if (_maskedPreview != null) return _maskedPreview;
            frame = _latest?.Retain();
        }
        if (frame == null) return null;
        using (frame)
        {
            var image = encode(frame);
            lock (_slot)
            {
                if (_previewJpeg == null || !Ready || _latest?.CaptureId != frame.CaptureId) return null;
                if (_latest == frame) _maskedPreview = image;
            }
            return image;
        }
    }

    public void SetPreview(bool visible)
    {
        lock (_slot)
        {
            if (_previewVisible == visible) return;
            _previewVisible = visible;
            _previewJpeg = _maskedPreview = null;
        }
        if (visible) WakeCapture();
    }

    private CancellationTokenSource? _captureLife;
    private Task _captureLoop = Task.CompletedTask;
    private long _sequence;
    private double _surfaceStamp;
    private CloudSurface? _lastSurface;
    private volatile GameDisplaySize? _loadingSize;

    // Never substitute the viewport or the fixed recognition buffer for stream pixels.
    public GameDisplaySize? StreamSize
    {
        get
        {
            if (!Connected) return null;
            if (Phase == CloudPhase.Loading) return _loadingSize;
            lock (_slot)
                return Phase == CloudPhase.Play && _surfaceStamp != 0 &&
                    _lastSurface is { VideoWidth: > 0, VideoHeight: > 0 } source
                    ? new(source.VideoWidth, source.VideoHeight) : null;
        }
    }

    private long _lastFrameAt;
    private int _running;
    private int _stopped;

    // Latest published frame for one caller reference; the caller disposes it.
    internal Frame? RetainLatest()
    {
        EnsureCapture();
        if (!Ready) return null;
        lock (_slot) return _latest?.Retain();
    }

    internal bool CaptureReady => Connected && Phase == CloudPhase.Play;

    internal Task WaitCaptureAsync() { lock (_slot) return _captureLoop; }

    // A single shot can invalidate a lost source, but never publishes or issues a binding.
    // Failure is reported to the caller as device.noFrame, the same key the local device uses.
    internal Frame CaptureSingle(DeviceOptions options, CancellationToken cancel)
    {
        if (Connected)
        {
            lock (_slot)
                if (_latest is { } latest && Environment.TickCount64 - latest.CapturedMs <= ReusableFrameMs &&
                    latest.Retain() is { } kept) return kept;
        }
        var browser = _browser;
        if (_closing || browser is not { IsOpen: true }) throw new DataError("device.noFrame");
        return CaptureSerializedAsync(browser, cancel, single: true).GetAwaiter().GetResult().Frame
            ?? throw new DataError("device.noFrame");
    }

    // Stop is synchronous and never waits for a CDP round trip: shutdown calls it inline. The frame
    // slot is dropped here so no reader keeps a picture from a page that is going away.
    internal void StopCapture()
    {
        // Sticky: shutdown calls this once and the device never publishes again.
        Volatile.Write(ref _stopped, 1);
        CancellationTokenSource? life;
        lock (_slot) { life = _captureLife; _captureLife = null; }
        try { life?.Cancel(); }
        catch (ObjectDisposedException) { }
        DropLatest();
    }

    private void DropLatest()
    {
        Frame? previous;
        lock (_slot) { previous = _latest; _latest = null; _previewJpeg = _maskedPreview = null; _surfaceStamp = 0; Unbind(); }
        previous?.Dispose();
    }

    // A lost picture ends the binding: input is refused (capture id 0) until a frame of the next binding
    // arrives under a newly issued id, so an action recognised on the old stream can never drive the new one.
    private void Unbind()
    {
        if (Volatile.Read(ref _captureId) != 0) BindCapture(0);
    }

    // The phase a connection reports is only the one ConnectAsync happened to observe: the page can
    // enter the stream later with nobody probing again. So the loop is armed by the first frame request
    // of a ready connection and starts only after the injected guard reports a stable surface.
    private void EnsureCapture()
    {
        if (Volatile.Read(ref _running) != 0 || Volatile.Read(ref _stopped) != 0 || _closing ||
            !Connected || Phase != CloudPhase.Play) return;
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
        try
        {
            lock (_slot)
            {
                if (!CaptureReady || Volatile.Read(ref _stopped) != 0 || _closing)
                {
                    Volatile.Write(ref _running, 0);
                    return;
                }
                var life = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
                _captureLife = life;
                _captureLoop = Task.Run(() => RunCaptureAsync(life));
            }
        }
        catch (ObjectDisposedException)
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task RunCaptureAsync(CancellationTokenSource life)
    {
        var token = life.Token;
        int failures = 0, dark = 0, frames = 0;
        bool announced = false;
        long windowMark = Stopwatch.GetTimestamp();
        try
        {
            var browser = _browser;
            if (_closing || browser is not { IsOpen: true }) return;

            while (!token.IsCancellationRequested)
            {
                var page = _browser?.Page;
                if (_closing || page is not { IsOpen: true }) break;
                var watch = Stopwatch.StartNew();
                Frame? frame = null;
                byte[] jpeg = [];
                Exception? problem = null;

                try
                {
                    if (Phase == CloudPhase.Play) (frame, jpeg) = await CaptureSerializedAsync(browser, token).ConfigureAwait(false);
                    else break;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error) when (error is not OutOfMemoryException) { problem = error; }

                if (token.IsCancellationRequested || !CaptureReady || browser != _browser)
                {
                    frame?.Dispose();
                    break;
                }
                // A repeated presentation is a normal tick: keep the binding and the original frame age.
                if (problem is not null)
                {
                    failures++;
                    MarkSurface(false);
                    DropLatest();
                    if (failures == 1 || failures % NoFrameLogEvery == 0)
                        Report(ProblemKey(problem), $"failures={failures} {ProblemDetail(problem)}");
                }
                else if (frame is not null)
                {
                    if (failures > 0) Report("device.captureRecovered", $"after={failures}");
                    failures = 0;
                    dark = IsDark(frame.Pixels) ? dark + 1 : 0;
                    if (dark >= BlackLogAfter)
                    {
                        if (dark == BlackLogAfter) Report("device.black", $"frames={dark}");
                        MarkSurface(false);
                        DropLatest();
                        frame.Dispose();
                        frame = null;
                    }
                    else
                    {
                        if (!announced)
                        {
                            announced = true;
                            Report("device.captureInit", $"cloud {GameWidth}x{GameHeight}");
                        }
                        MarkSurface(true);
                        PublishFrame(frame, jpeg);
                    }
                }
                if (frame is not null)
                {
                    frames++;
                    long span = Stopwatch.GetTimestamp() - windowMark;
                    if (span * TimestampToSeconds >= RateWindowSeconds)
                    {
                        double fps = frames / (span * TimestampToSeconds);
                        Interlocked.Exchange(ref _fpsBits, BitConverter.DoubleToInt64Bits(fps));
                        var surface = _lastSurface;
                        var source = surface?.NativeVideo == true ? "video" : "viewport";
                        var video = surface?.TotalVideoFrames is long total
                            ? $" videoTotal={total} videoDropped={surface.DroppedVideoFrames}" : "";
                        Report("cloud.captureRate", $"{fps:0.0} fps frames={frames} source={source} " +
                            $"stream={surface?.VideoWidth}x{surface?.VideoHeight} view={surface?.Width:0}x{surface?.Height:0}{video} " +
                            $"preview={_previewVisible} keyRenewals={Interlocked.Read(ref _keyRenewals)}/{Interlocked.Read(ref _keyRenewalAttempts)}");
                        frames = 0;
                        windowMark = Stopwatch.GetTimestamp();
                    }
                }

                if (SampleNetworkDelay && Environment.TickCount64 >= Interlocked.Read(ref _nextDelayProbeAt))
                    _ = RefreshDelayAsync(token);
                int interval = problem != null || dark >= BlackLogAfter ? SurfaceRetryMs :
                    Volatile.Read(ref _owner) != 0 || Environment.TickCount64 < Interlocked.Read(ref _prepareUntil)
                        ? FrameIntervalMs : _previewVisible ? 140 : IdleIntervalMs;
                int spent = (int)watch.ElapsedMilliseconds;
                if (spent >= interval) continue;
                try { await _captureWake.WaitAsync(interval - spent, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            lock (_slot) if (ReferenceEquals(_captureLife, life)) _captureLife = null;
            Interlocked.Exchange(ref _fpsBits, 0);
            MarkSurface(false);
            DropLatest();
            Volatile.Write(ref _running, 0);
            try { life.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task<(Frame? Frame, byte[] Jpeg)> CaptureSerializedAsync(ICloudBrowser browser, CancellationToken token, bool single = false)
    {
        await _captureGate.WaitAsync(token).ConfigureAwait(false);
        try { return await CaptureFrameAsync(browser, token, single).ConfigureAwait(false); }
        finally { _captureGate.Release(); }
    }

    // Owned by _captureGate, not the publication slot: retries must remember a stalled source
    // even after DropLatest clears the binding. A new element gets a new guard stamp.
    private CloudSurface? _videoSample;
    private long _videoProgressAt;

    private bool VideoRepeated(CloudSurface surface, long now, bool single)
    {
        var last = _videoSample;
        var dropped = surface.DroppedVideoFrames;
        if (surface.TotalVideoFrames is not long total || total <= 0 || dropped is < 0 || dropped >= total)
        {
            if (!single) _videoSample = null;
            return false;
        }
        // A manual shot must not consume the loop's next presentation.
        if (!single) _videoSample = surface;
        if (last is null || !last.Matches(surface) || last.DroppedVideoFrames.HasValue != dropped.HasValue ||
            total < last.TotalVideoFrames || dropped < last.DroppedVideoFrames ||
            last.TotalVideoFrames - (last.DroppedVideoFrames ?? 0) != total - (dropped ?? 0))
        {
            if (!single) _videoProgressAt = now;
            return false;
        }
        if (now - _videoProgressAt >= VideoStallMs)
        {
            DropLatest();
            throw new DataError("device.noFrame", new InvalidDataException(
                $"video stalled total={total} dropped={dropped}"));
        }
        // Total alone can detect a dead stream, but cannot identify a presented frame.
        return !single && dropped.HasValue;
    }

    private async Task<(Frame? Frame, byte[] Jpeg)> CaptureFrameAsync(ICloudBrowser browser, CancellationToken token, bool single)
    {
        var before = await browser.SurfaceAsync(token).ConfigureAwait(false)
            ?? throw new DataError("device.noFrame");
        bool published, changed;
        lock (_slot)
        {
            changed = _surfaceStamp != 0 && _lastSurface != null && !_lastSurface.Matches(before);
            published = _latest != null && !changed;
        }
        if (changed) DropLatest();
        long capturedMs = Environment.TickCount64;
        if (VideoRepeated(before, capturedMs, single) && published) return (null, []);
        string data = await browser.Page.CaptureScreenshotAsync(JpegQuality, ShotTimeoutMs, before, token).ConfigureAwait(false);
        var after = await browser.SurfaceAsync(token).ConfigureAwait(false);
        if (after is null || !before.Matches(after))
        {
            DropLatest();
            throw new DataError("device.noFrame", new InvalidDataException("surface changed during capture"));
        }
        token.ThrowIfCancellationRequested();
        // The video may have advanced while the screenshot was in flight.
        if (!single) VideoRepeated(after, Environment.TickCount64, single: false);
        byte[] jpeg = Convert.FromBase64String(data);
        var decode = DecodeAsync(jpeg);
        byte[] pixels;
        try { pixels = await decode.WaitAsync(DecodeTimeout, token).ConfigureAwait(false); }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            // WaitAsync can abandon a still-running decoder. Only return its buffer after it finishes.
            _ = decode.ContinueWith(static done => ArrayPool<byte>.Shared.Return(done.Result),
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            throw;
        }
        lock (_slot) { _surfaceStamp = after.Stamp; _lastSurface = after; }
        return (new Frame(0, Interlocked.Increment(ref _sequence), capturedMs,
            GameWidth, GameHeight, Stride, pixels, new PixelRect(0, 0, GameWidth, GameHeight), CaptureMode.Cloud, pooled: true), jpeg);
    }

    // Copy once from the native bitmap into Frame's rental, without an intermediate managed BGRA array.
    private static async Task<byte[]> DecodeAsync(byte[] jpeg)
    {
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        if (await stream.WriteAsync(jpeg.AsBuffer()) != jpeg.Length)
            throw new DataError("device.noFrame", new InvalidDataException("incomplete JPEG write"));
        stream.Seek(0);
        var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
        var transform = new global::Windows.Graphics.Imaging.BitmapTransform
        {
            ScaledWidth = GameWidth,
            ScaledHeight = GameHeight,
        };
        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            global::Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            transform,
            global::Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
            global::Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
        if (bitmap.PixelWidth != GameWidth || bitmap.PixelHeight != GameHeight)
            throw new DataError("device.noFrame", new InvalidDataException($"decoded {bitmap.PixelWidth}x{bitmap.PixelHeight}"));
        var pixels = ArrayPool<byte>.Shared.Rent(FrameBytes);
        try
        {
            bitmap.CopyToBuffer(pixels.AsBuffer(0, FrameBytes));
            return pixels;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(pixels);
            throw;
        }
    }

    // The single publication point. A binding is issued one capture id when its first frame arrives and
    // keeps it until the stream breaks, which is what GameDevice.Publish does: every frame of one
    // binding shares the id, so Send keeps accepting actions recognised on any of those frames.
    private void PublishFrame(Frame frame, byte[] jpeg)
    {
        Frame? previous;
        lock (_slot)
        {
            Interlocked.Exchange(ref _lastFrameAt, frame.CapturedMs);
            long captureId = Volatile.Read(ref _captureId);
            if (captureId == 0)
            {
                captureId = Interlocked.Increment(ref _captureBindings);
                BindCapture(captureId);
            }
            frame.CaptureId = captureId;
            previous = _latest;
            _latest = frame;
            _previewJpeg = _previewVisible ? jpeg : null;
            _maskedPreview = null;
        }
        previous?.Dispose();
    }

    // A frame is dark when every sampled pixel is near black; one bright sample clears it. Sampling
    // every 8 KiB keeps the check free next to the decode.
    private static bool IsDark(byte[] pixels)
    {
        var span = pixels.AsSpan(0, FrameBytes);
        for (int i = 0; i + 3 < span.Length; i += DarkSampleStep)
        {
            int luma = span[i] * 29 + span[i + 1] * 150 + span[i + 2] * 77;
            if (luma > DarkLumaLimit * 256) return false;
        }
        return true;
    }

    private static string ProblemKey(Exception? error) => error is DataError problem ? problem.Key : "device.noFrame";

    private static string ProblemDetail(Exception? error) => error switch
    {
        null => "",
        DataError { InnerException: { } inner } => $"{inner.GetType().Name}:{inner.Message}",
        DataError problem => problem.Key,
        _ => $"{error.GetType().Name}:{error.Message}",
    };
}
