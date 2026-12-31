using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using FamilyLaptopManager.Shared.DTOs;
using FamilyLaptopManager.Shared.Enums;
using FamilyLaptopManager.Shared.Network;
using Microsoft.Extensions.Logging;

namespace FamilyLaptopManager.Client.Services;

/// <summary>
/// Dịch vụ chia sẻ màn hình hỗ trợ từ xa BẮT BUỘC có chấp thuận rõ ràng từ người dùng Client.
/// Chỉ chạy khi SupportRequest.SessionState == Active; dừng ngay lập tức khi kết thúc phiên
/// hoặc khi thanh chỉ báo đỏ bị đóng. Không bao giờ chạy ngầm hay không có chỉ báo hiển thị.
/// </summary>
public sealed class ConsentScreenShareService(ILogger<ConsentScreenShareService> logger) : IAsyncDisposable
{
    private const int MaxWidthPx = 1280;
    private const long JpegQuality = 60L;

    private CancellationTokenSource? _cts;
    private Task? _captureTask;
    private Guid? _activeSupportRequestId;

    public bool IsSharing => _cts is not null && !_cts.IsCancellationRequested;
    public Guid? ActiveSupportRequestId => _activeSupportRequestId;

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

        logger.LogInformation("Bắt đầu chia sẻ màn hình hỗ trợ có chấp thuận cho phiên {RequestId}.", activeRequest.Id);

        _captureTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(600));
            var consecutiveErrors = 0;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (networkService.CurrentState != ConnectionState.Connected && ensureConnected is not null)
                    {
                        await ensureConnected();
                    }

                    var frame = CaptureScaledJpegFrame(activeRequest.Id, activeRequest.DeviceId);
                    if (frame is not null)
                    {
                        var sent = await networkService.TryInvokeHubAsync("PublishSupportFrame", frame, token);
                        if (sent)
                        {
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

                    if (isSessionClosed || consecutiveErrors >= 5)
                    {
                        logger.LogWarning("Dừng chia sẻ màn hình do lỗi truyền tải/phiên kết thúc: {Error}", ex.Message);
                        onError?.Invoke(ex.Message);
                        break;
                    }

                    logger.LogWarning("Lỗi tạm thời khi gửi khung hình ({Count}/5): {Error}", consecutiveErrors, ex.Message);
                }

                if (!await timer.WaitForNextTickAsync(token))
                {
                    break;
                }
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

    private static SupportScreenFrameDto? CaptureScaledJpegFrame(Guid requestId, Guid deviceId)
    {
        var bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        using var fullBmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(fullBmp))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }

        int targetW = bounds.Width;
        int targetH = bounds.Height;
        Bitmap outputBmp = fullBmp;
        bool ownsOutput = false;

        if (bounds.Width > MaxWidthPx)
        {
            var scale = MaxWidthPx / (double)bounds.Width;
            targetW = MaxWidthPx;
            targetH = Math.Max(1, (int)Math.Round(bounds.Height * scale));
            outputBmp = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
            ownsOutput = true;
            using var gScaled = Graphics.FromImage(outputBmp);
            gScaled.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            gScaled.DrawImage(fullBmp, 0, 0, targetW, targetH);
        }

        try
        {
            using var ms = new MemoryStream();
            var jpegEncoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
            outputBmp.Save(ms, jpegEncoder, encParams);

            return new SupportScreenFrameDto(
                requestId,
                deviceId,
                targetW,
                targetH,
                Convert.ToBase64String(ms.ToArray()),
                DateTimeOffset.UtcNow);
        }
        finally
        {
            if (ownsOutput)
            {
                outputBmp.Dispose();
            }
        }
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
