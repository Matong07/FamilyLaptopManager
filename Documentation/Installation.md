# Hướng dẫn cài đặt — Family Laptop Manager v1.0.0

## Yêu cầu hệ thống
- **Laptop ADMIN:** Windows 11 (64-bit), Radmin VPN đã cài và tham gia mạng riêng.
- **Laptop CLIENT:** Windows 10 (64-bit, bản 1903+ khuyến nghị), Radmin VPN đã cài và tham gia cùng mạng riêng.
- **.NET 8 Runtime** (hoặc dùng bản đóng gói `self-contained` từ `scripts/publish-release.ps1`).
- Không cần VPS hoặc server trung gian trên Internet.

## 1. Đóng gói bản phát hành (Release)
Chạy từ thư mục gốc repository:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1
```

Các thư mục đầu ra:
- `publish\Server\` — Dịch vụ ASP.NET Core Web API + SignalR + SQLite chạy trên **laptop Client**.
- `publish\Client\` — Ứng dụng WPF + System Tray chạy trên **laptop Client (Windows 10)**.
- `publish\Admin\` — Ứng dụng WPF quản trị chạy trên **laptop Admin (Windows 11)**.

## 2. Cài đặt trên Laptop CLIENT (Windows 10)
1. Cài đặt và mở **Radmin VPN**, tham gia mạng riêng của gia đình (mật khẩu mạnh).
2. Ghi lại địa chỉ IPv4 Radmin VPN của máy Client (`26.x.x.x`).
3. Sao chép `publish\Server\` và `publish\Client\` sang máy Client (ví dụ `C:\Program Files\FamilyLaptopManager\`).
4. Tạo chứng thư TLS hợp lệ cho IP Radmin VPN của máy Client (không tắt kiểm tra TLS):
   ```powershell
   $env:FLM_TLS_CERT_PASSWORD = "<MatKhauManhTuDat>"
   powershell -ExecutionPolicy Bypass -File .\scripts\generate-vpn-cert.ps1 -RadminVpnIp <IP_Client_Radmin> -TrustCaLocally
   ```
   - Cấu hình `Security:TlsCertificatePath` của `Server` trỏ tới `certs\flm-server.pfx`.
   - Sao chép tệp công khai `certs\flm-root-ca.cer` (KHÔNG chứa private key) sang máy **Admin** và cấu hình `Network:PinnedCaCertificatePath` (hoặc cài vào `CurrentUser\Root`).
   - Không tắt `ValidateServerCertificate` trên Admin để né lỗi TLS.
5. Tạo quy tắc Windows Firewall tối thiểu (chỉ cho phép cổng `5443/TCP` từ IP Radmin VPN của Admin trên interface `Radmin VPN` — xem [NetworkSetup.md](NetworkSetup.md)).
6. Khởi chạy `FamilyLaptopManager.Server.exe` và `FamilyLaptopManager.Client.exe`.
7. (Tùy chọn) Chỉ bật **Tự khởi động cùng Windows** trong giao diện Client nếu chủ thiết bị đồng ý (mặc định **TẮT**).

## 3. Cài đặt trên Laptop ADMIN (Windows 11)
1. Cài đặt và mở **Radmin VPN**, tham gia **cùng mạng riêng** với máy Client.
2. Sao chép `publish\Admin\` sang máy Admin.
3. Chạy `FamilyLaptopManager.Admin.exe`.
4. Vào mục **Settings**:
   - Nhập **IP Radmin VPN của Client** (`26.x.x.x`) và **Cổng** (`5443`).
   - Nhấn **Kiểm tra kết nối**.
   - Trên máy Client, nhấn **Tạo mã ghép nối dùng một lần**, sau đó nhập mã vào Admin và nhấn **Ghép nối & lưu thiết bị**.
   - Nhấn **Kết nối SignalR** để kích hoạt heartbeat và nhận sự kiện thời gian thực.

## 4. Gỡ cài đặt & thu hồi hoàn toàn
1. Trên Admin → **Devices** → chọn Client → **Thu hồi / Hủy ghép nối**.
2. Trên Client → **Kết nối & Ghép nối** → **Ngắt ghép nối cục bộ** (xóa token DPAPI và cache chính sách).
3. Gỡ quy tắc Windows Firewall:
   ```powershell
   Remove-NetFirewallRule -DisplayName "Family Laptop Manager (Radmin VPN Only)"
   ```
4. Tắt tùy chọn tự khởi động trong Client (nếu đã bật) và xóa thư mục ứng dụng + `%LocalAppData%\FamilyLaptopManager\`.
