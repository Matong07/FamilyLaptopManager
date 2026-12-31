# Family Laptop Manager v1.3.1 (Radmin VPN Direct • Administrator-Controlled)

Ứng dụng quản lý laptop gia đình kết nối trực tiếp qua mạng riêng ảo **Radmin VPN** (không cần VPS hoặc server trung gian trên Internet), vận hành theo mô hình **Administrator-Controlled Device Management** an toàn và minh bạch:

```
Admin Application (Windows 11)  ──►  Radmin VPN (IPv4 26.x.x.x • HTTPS + SignalR + JWT)  ──►  Client/Server (Windows 10)
```

## Tổng quan kiến trúc & tính năng
- **`Shared/`**: DTOs, Enums, `INetworkService` + `RadminVpnNetworkService` + `NetworkServiceFactory` (tách lớp mạng độc lập để dễ mở rộng sang WireGuard hoặc Relay Server), `VpnInterfaceDetector`, `TlsCertificateValidator` (`CustomRootTrust`), `ConnectionConfigStore`, `CryptoHelper`, `WindowsDpapiSecretStore`, `ScreenTimePolicyEvaluator`, `SensitiveDataRedactor`, `StructuredFileLoggerProvider`.
- **`Server/`**: ASP.NET Core Web API + SignalR Hub (`/hubs/family`) + EF Core SQLite (WAL mode, foreign keys, UTC ISO-8601 converters):
  - Ghép nối mã dùng một lần (chống brute-force sau 5 lần sai), JWT gắn `TokenVersion`, thu hồi/xoay vòng/khôi phục quyền thiết bị tức thời, chặn IP ngoài danh sách cho phép (`PeerAddressGuardMiddleware`).
  - Telemetry phần cứng thật (Win32 `GetSystemTimes`, `GlobalMemoryStatusEx`, `GetSystemPowerStatus`, `DriveInfo`) kèm timestamp đo.
  - Kiểm tra tình trạng bảo mật Windows (Windows Firewall, Microsoft Defender, Windows Update) và lệnh quản trị trực tiếp (khóa màn hình, khởi động lại / tắt máy có đếm ngược 60 giây kèm cảnh báo lưu tệp).
  - Chính sách Screen Time (giới hạn ngày, lịch khung giờ theo thứ trong tuần, gia hạn, tạm dừng, khôi phục) & quét ứng dụng đã cài từ Windows Registry.
  - **Báo cáo sử dụng minh bạch**: ghi nhận thời điểm mở/tắt máy, tổng thời lượng phiên, tên các ứng dụng đang mở và metadata tệp tải xuống trong thư mục `Downloads` (tuyệt đối không ghi phím bấm, mật khẩu hay nội dung riêng tư).
  - **Tự cập nhật từ xa (OTA) qua Radmin VPN**: tải gói `.zip` qua HTTPS + JWT, xác minh SHA-256 hai lần, chống Zip-Slip, đồng bộ an toàn bằng `robocopy` giữ nguyên chứng thư TLS, DB SQLite và cấu hình ghép nối.
- **`Admin/`**: Ứng dụng WPF MVVM (Windows 11) đầy đủ 9 mục điều hướng (`Dashboard`, `Usage Report`, `Devices`, `Screen Time`, `Applications`, `Security`, `Notifications`, `Activity Logs`, `Settings`), Dark/Light Mode, biểu đồ lịch sử CPU/RAM, bảo vệ thoát Client bằng mật khẩu quản trị (salted SHA-256 + DPAPI), và hỗ trợ xem màn hình từ xa có chấp thuận.
- **`Client/`**: Ứng dụng WPF MVVM (Windows 10) minh bạch 4 tab + System Tray (`NotifyIcon`), cơ chế single-instance tự bật cửa sổ khi mở lại, cache chính sách ngoại tuyến, opt-in tự khởi động Windows (mặc định TẮT), và thanh chỉ báo đỏ nổi cố định (`ActiveSupportBannerWindow`) có nút dừng tức thì trong mọi phiên chia sẻ màn hình được chấp thuận.
- **`Tests/`**: 55 bài kiểm thử xUnit tự động (bao gồm kiểm thử End-to-End chạy Kestrel HTTPS thật + chứng thư SAN + SignalR + Heartbeat + tự kết nối lại + phân quyền + bảo mật nhật ký).

## Nguyên tắc bảo mật & minh bạch
- Không tắt Windows Firewall; chỉ mở quy tắc tối thiểu đúng cổng `5443/TCP` từ đúng IP Radmin VPN của Admin.
- Không tắt kiểm tra chứng thư TLS (`ValidateServerCertificate = true` với Local CA riêng).
- Không lưu mật khẩu/token dạng văn bản thuần trong mã nguồn hoặc cấu hình; mọi bí mật cục bộ bảo vệ bằng Windows DPAPI.
- Không triển khai keylogger, thu thập mật khẩu, bật webcam/micro bí mật, chụp màn hình ngầm hay ẩn tiến trình.

## Tài liệu hướng dẫn
- [Cài đặt trên Windows 10/11](Documentation/Installation.md)
- [Cấu hình hệ thống & biến môi trường](Documentation/Configuration.md)
- [Thiết lập mạng Radmin VPN & Firewall](Documentation/NetworkSetup.md)
- [Hướng dẫn sử dụng & danh sách nghiệm thu](Documentation/UserGuide.md)

## Lệnh PowerShell

```powershell
# Khôi phục, build Release và chạy toàn bộ 55 kiểm thử
dotnet restore FamilyLaptopManager.sln
dotnet build FamilyLaptopManager.sln -c Release --no-restore
dotnet test FamilyLaptopManager.sln -c Release --no-build

# Đóng gói bản phát hành (win-x64)
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1

# Đóng gói tệp cập nhật Client OTA (.zip + .sha256)
powershell -ExecutionPolicy Bypass -File .\scripts\build-update-package.ps1 -Version "1.3.1"
```
