using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Dịch vụ chia sẻ màn hình hỗ trợ từ xa hiệu năng cao (20–24 FPS giống UltraViewer),
/// BẮT BUỘC có chấp thuận rõ ràng từ người dùng Client.
/// - Tái sử dụng Bitmap &amp; MemoryStream (giảm tối đa cấp phát GC).
/// - So sánh nhanh hash khung hình bằng LockBits để bỏ qua khung tĩnh khi màn hình không đổi.
/// - Dùng SignalR SendAsync không chặn khứ hồi (kèm InvokeAsync định kỳ kiểm tra trạng thái Active).
/// - Chỉ chạy khi SupportRequest.SessionState == Active; dừng tức thì khi kết thúc phiên.
/// </summary>
public sealed class ConsentScreenShareService(ILogger<ConsentScreenShareService> logger) : IAsyncDisposable
{
    private static readonly ImageCodecInfo JpegEncoder =
        ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private Guid? _activeSupportRequestId;

    // Cấu hình mặc định tối ưu độ mượt (20 FPS • 960px • JPEG 44) — Admin có thể đổi trực tiếp khi đang xem
    private volatile int _targetFps = 20;
    private volatile int _maxWidthPx = 960;
    private volatile int _jpegQuality = 44;

    public bool IsSharing => _cts is not null && !_cts.IsCancellationRequested;
    public Guid? ActiveSupportRequestId => _activeSupportRequestId;

    public void ApplyQualityProfile(SupportStreamQualityDto quality)
    {
        if (_activeSupportRequestId.HasValue && quality.SupportRequestId != _activeSupportRequestId.Value)
        {
            return;
        }

        _targetFps = Math.Clamp(quality.TargetFps, 5, 30);
        _maxWidthPx = Math.Clamp(quality.MaxWidthPx, 640, 1440);
        _jpegQuality = Math.Clamp(quality.JpegQuality, 25, 85);
        logger.LogInformation("Cập nhật cấu hình stream hỗ trợ: {Fps} FPS, MaxWidth={Width}px, Quality={Quality}.",
            _targetFps, _maxWidthPx, _jpegQuality);
    }

    public void StartConsentedSharing(
        SupportRequestDto activeRequest,
        RadminVpnNetworkService networkService,
        Func<Task>? ensureConnected = null,
        Action<string>? onError = null)
    {
        if (activeRequest.SessionState != SupportSessionState.Active)
        {
            throw new InvalidOperationException("Không được phép chia sẻ màn hình khi phiên hỗ trợ chưa ở trạng thái Active.");
        }

        StopSharing();

        _activeSupportRequestId = activeRequest.Id;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        logger.LogInformation("Bắt đầu chia sẻ màn hình hỗ trợ tốc độ cao ({Fps} FPS) cho phiên {RequestId}.",
            _targetFps, activeRequest.Id);

        _captureTask = Task.Run(async () =>
        {
            Bitmap? fullBmp = null;
            Bitmap? scaledBmp = null;
            using var jpegStream = new MemoryStream(131072);
            var sw = new Stopwatch();
            var consecutiveErrors = 0;
            long sentFrameCount = 0;
            ulong lastFrameHash = 0;
            long lastSentTick = 0;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    sw.Restart();
                    var targetFrameMs = Math.Clamp(1000 / Math.Max(1, _targetFps), 33, 250);

                    try
                    {
                        if (networkService.CurrentState != ConnectionState.Connected && ensureConnected is not null)
                        {
                            await ensureConnected();
                        }

                        var frame = CaptureFrameReusable(
                            activeRequest.Id,
                            activeRequest.DeviceId,
                            _maxWidthPx,
                            _jpegQuality,
                            ref fullBmp,
                            ref scaledBmp,
                            jpegStream,
                            ref lastFrameHash,
                            ref lastSentTick);

                        if (frame is not null)
                        {
                            // Khung đầu tiên và mỗi 30 khung dùng InvokeAsync để xác minh Server vẫn đang Active;
                            // 29 khung còn lại dùng SendAsync không chờ ACK khứ hồi -> tăng 3–5 lần FPS thực tế!
                            var requireAck = (sentFrameCount % 30) == 0;
                            var sent = requireAck
                                ? await networkService.TryInvokeHubAsync("PublishSupportFrame", frame, token)
                                : await networkService.TrySendHubAsync("PublishSupportFrame", frame, token);

                            if (sent)
                            {
                                sentFrameCount++;
                                consecutiveErrors = 0;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        var isSessionClosed = ex.Message.Contains("SUPPORT_SESSION_NOT_ACTIVE", StringComparison.OrdinalIgnoreCase)
                                           || ex.Message.Contains("CLIENT_IDENTITY_MISMATCH", StringComparison.OrdinalIgnoreCase);
                        consecutiveErrors++;

                        if (isSessionClosed || consecutiveErrors >= 6)
                        {
                            logger.LogWarning("Dừng chia sẻ màn hình do lỗi truyền tải/phiên kết thúc: {Error}", ex.Message);
                            onError?.Invoke(ex.Message);
                            break;
                        }

                        logger.LogWarning("Lỗi tạm thời khi gửi khung hình ({Count}/6): {Error}", consecutiveErrors, ex.Message);
                    }

                    var remainingMs = targetFrameMs - (int)sw.ElapsedMilliseconds;
                    if (remainingMs > 2)
                    {
                        await Task.Delay(remainingMs, token);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Dừng sạch theo yêu cầu.
            }
            finally
            {
                scaledBmp?.Dispose();
                fullBmp?.Dispose();
            }
        }, token);
    }

    public void StopSharing()
    {
        if (_cts is null)
        {
            return;
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Ignore
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _activeSupportRequestId = null;
            logger.LogInformation("Đã dừng chia sẻ màn hình hỗ trợ.");
        }
    }

    private static SupportScreenFrameDto? CaptureFrameReusable(
        Guid requestId,
        Guid deviceId,
        int maxWidthPx,
        int jpegQuality,
        ref Bitmap? fullBmp,
        ref Bitmap? scaledBmp,
        MemoryStream jpegStream,
        ref ulong lastFrameHash,
        ref long lastSentTick)
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        if (fullBmp is null || fullBmp.Width != bounds.Width || fullBmp.Height != bounds.Height)
        {
            fullBmp?.Dispose();
            fullBmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        }

        var cursorPos = Cursor.Position;
        using (var g = Graphics.FromImage(fullBmp))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);

            if (bounds.Contains(cursorPos))
            {
                var relX = cursorPos.X - bounds.X;
                var relY = cursorPos.Y - bounds.Y;
                var pointer = new[]
                {
                    new Point(relX, relY),
                    new Point(relX, relY + 18),
                    new Point(relX + 5, relY + 13),
                    new Point(relX + 12, relY + 13)
                };
                using var fill = new SolidBrush(Color.White);
                using var outline = new Pen(Color.FromArgb(220, 38, 38), 1.8f);
                g.FillPolygon(fill, pointer);
                g.DrawPolygon(outline, pointer);
            }
        }

        int targetW = bounds.Width;
        int targetH = bounds.Height;
        Bitmap outputBmp = fullBmp;

        if (bounds.Width > maxWidthPx)
        {
            var scale = maxWidthPx / (double)bounds.Width;
            targetW = maxWidthPx;
            targetH = Math.Max(1, (int)Math.Round(bounds.Height * scale));

            if (scaledBmp is null || scaledBmp.Width != targetW || scaledBmp.Height != targetH)
            {
                scaledBmp?.Dispose();
                scaledBmp = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
            }

            using var gScaled = Graphics.FromImage(scaledBmp);
            gScaled.CompositingMode = CompositingMode.SourceCopy;
            gScaled.CompositingQuality = CompositingQuality.HighSpeed;
            gScaled.InterpolationMode = InterpolationMode.Low;
            gScaled.SmoothingMode = SmoothingMode.None;
            gScaled.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            gScaled.DrawImage(fullBmp, 0, 0, targetW, targetH);
            outputBmp = scaledBmp;
        }

        // Bỏ qua khung tĩnh giống hệt khung trước (tiết kiệm băng thông, vẫn gửi keyframe mỗi 900ms)
        var nowTick = Environment.TickCount64;
        var hash = ComputeFastSampleHash(outputBmp, cursorPos.X, cursorPos.Y);
        if (hash == lastFrameHash && (nowTick - lastSentTick) < 900)
        {
            return null;
        }

        lastFrameHash = hash;
        lastSentTick = nowTick;

        jpegStream.SetLength(0);
        jpegStream.Position = 0;
        using var encParams = new EncoderParameters(1);
        encParams.Param[0] = new EncoderParameter(Encoder.Quality, (long)jpegQuality);
        outputBmp.Save(jpegStream, JpegEncoder, encParams);

        var buffer = jpegStream.GetBuffer();
        var length = (int)jpegStream.Length;

        return new SupportScreenFrameDto(
            requestId,
            deviceId,
            targetW,
            targetH,
            Convert.ToBase64String(buffer, 0, length),
            DateTimeOffset.UtcNow);
    }

    private static ulong ComputeFastSampleHash(Bitmap bmp, int cursorX, int cursorY)
    {
        ulong hash = 14695981039346656037UL;
        hash = (hash ^ (ulong)(uint)cursorX) * 1099511628211UL;
        hash = (hash ^ (ulong)(uint)cursorY) * 1099511628211UL;

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var stride = Math.Abs(data.Stride);
            var totalBytes = stride * bmp.Height;
            var step = Math.Max(64, totalBytes / 512);
            for (var offset = 0; offset + 8 <= totalBytes; offset += step)
            {
                var sample = (ulong)Marshal.ReadInt64(data.Scan0, offset);
                hash = (hash ^ sample) * 1099511628211UL;
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return hash;
    }

    public async ValueTask DisposeAsync()
    {
        StopSharing();
        if (_captureTask is not null)
        {
            try { await _captureTask; } catch { }
            _captureTask = null;
        }
    }
}
