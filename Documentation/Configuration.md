# Cấu hình hệ thống — Family Laptop Manager v1.0.0

## 1. Cấu trúc tệp cấu hình
- `Server/appsettings.json` & `appsettings.{Environment}.json`
- `Admin/appsettings.json` & `appsettings.{Environment}.json`
- `Client/appsettings.json` & `appsettings.{Environment}.json`
- **Không** lưu mật khẩu, token hay khóa ký JWT trong `appsettings.json` hoặc mã nguồn.

## 2. Nhóm cấu hình `Network`
| Khóa | Mặc định | Ý nghĩa |
|---|---|---|
| `TransportMode` | `RadminVpnDirect` | Chế độ giao vận (`RadminVpnDirect`, `WireGuardDirect`, `RelayServer`). |
| `TargetHost` | `""` | IP Radmin VPN máy đích; để trống để tự phát hiện interface. |
| `Port` | `5443` | Cổng HTTPS + SignalR. |
| `RestrictBindToVpnInterface` | `true` | Chỉ bind vào IP giao diện Radmin VPN, không mở `0.0.0.0`. |
| `PreferredVpnInterfaceName` | `"Radmin VPN"` | Tên adapter VPN ưu tiên. |
| `RequireHttps` | `true` | Bắt buộc mã hóa TLS cho REST API & SignalR. |
| `ValidateServerCertificate` | `true` | Luôn kiểm tra chứng thư TLS. |
| `PinnedCaCertificatePath` | `null` | Đường dẫn tệp `.cer` công khai của Local CA để xác minh `CustomRootTrust` mà không tắt TLS. |
| `HeartbeatIntervalSeconds` | `15` | Chu kỳ heartbeat (giây). |
| `ReconnectDelaysSeconds` | `[2,5,10,20,30]` | Độ trễ tự kết nối lại khi mạng gián đoạn. |
| `AllowedPeerAddresses` | `[]` | Danh sách IP Radmin VPN được phép (bổ sung cho xác thực JWT). |

## 3. Nhóm cấu hình `Security` & Biến môi trường
- `FLM_JWT_SIGNING_KEY` (tùy chọn): Chuỗi Base64 của khóa ký JWT tối thiểu 32 byte. Nếu không đặt, Server tự sinh CSPRNG 384-bit và bảo vệ bằng **Windows DPAPI**.
- `FLM_TLS_CERT_PASSWORD`: Mật khẩu tệp chứng thư TLS `.pfx` (nếu cấu hình `Security:TlsCertificatePath`).
- `AccessTokenLifetimeMinutes`: Mặc định `60` phút.
- `PairingCodeLifetimeSeconds`: Mặc định `180` giây (tối đa 5 lần nhập sai).
- `AuditLogRetentionDays`: Mặc định `90` ngày (Server tự dọn log quá hạn khi khởi động).

## 4. Lưu trữ dữ liệu cục bộ (không nhạy cảm)
- SQLite DB (Server): `data/family_laptop_manager.db` (chế độ WAL + foreign keys).
- Structured JSON Logs: `logs/*.jsonl` (xoay vòng 10 MB, giữ tối đa 14 tệp, tự ẩn token/password).
- Profile kết nối: `%LocalAppData%\FamilyLaptopManager\{admin|client}_connection.json`.
- Cache chính sách ngoại tuyến: `%LocalAppData%\FamilyLaptopManager\client_policy_cache.json`.
- Bí mật thiết bị (mã hóa Windows DPAPI): `%LocalAppData%\FamilyLaptopManager\secrets\*.sec`.

## 5. Mở rộng sang WireGuard hoặc Relay Server
Toàn bộ giao tiếp đi qua `INetworkService` và `NetworkServiceFactory`. Khi chuyển từ Radmin VPN sang WireGuard hoặc server trung gian, chỉ cần bổ sung lớp triển khai `INetworkService` mới và cập nhật `Network:TransportMode` — không phải viết lại giao diện hay nghiệp vụ.
