# Hướng dẫn cài đặt — Family Laptop Manager v1.3.1

## Yêu cầu hệ thống
- **Laptop ADMIN:** Windows 11 (64-bit), Radmin VPN đã cài và tham gia mạng riêng (ví dụ IP mẫu `26.10.0.10`).
- **Laptop CLIENT:** Windows 10 (64-bit, bản 1903+ khuyến nghị), Radmin VPN đã cài và tham gia **cùng mạng riêng** (ví dụ IP mẫu `26.10.0.20`).
- **.NET 8 SDK** trên máy phát triển/Admin để build (bộ cài Client tạo bằng `build-update-package.ps1` là bản `self-contained win-x64`, máy Client không cần cài thêm .NET Runtime).
- Không cần VPS hoặc server trung gian trên Internet.

---

## 1. Đóng gói bản phát hành trên máy Admin
Chạy từ thư mục gốc repository:

```powershell
# Build & kiểm thử toàn bộ (55 tests)
dotnet build FamilyLaptopManager.sln -c Release
dotnet test FamilyLaptopManager.sln -c Release --no-build

# Đóng gói bản phát hành Admin / Server / Client vào publish\
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1

# Đóng gói bộ cài & gói OTA độc lập (Self-Contained) cho máy Client vào publish-client-bundle\ và publish-updates\
powershell -ExecutionPolicy Bypass -File .\scripts\build-update-package.ps1 -Version "1.3.1"
```

Các thư mục đầu ra chính:
- `publish\Admin\` — Ứng dụng WPF quản trị chạy trên **laptop Admin (Windows 11)**.
- `publish-client-bundle\` — Bộ cài độc lập chứa `Server\`, `Client\`, `scripts\`, `setup-client.ps1`, `start-client.ps1`, `update-client.ps1`, `uninstall-client.ps1` để chép sang **laptop Client (Windows 10)**.
- `publish-updates\FamilyLaptopManager-Client-v1.3.1.zip` — Gói cập nhật từ xa OTA qua Radmin VPN kèm tệp `.sha256`.

---

## 2. Cài đặt tự động trên Laptop CLIENT (Windows 10)
1. Cài đặt và mở **Radmin VPN**, tham gia mạng riêng của gia đình (đặt mật khẩu mạnh).
2. Sao chép thư mục `publish-client-bundle\` sang máy Client Windows 10 (ví dụ `C:\FamilyLaptopManager-Client` hoặc ổ ngoài `E:\FamilyLaptopManager-Client`).
3. Mở **PowerShell bằng quyền Administrator** (`Run as Administrator`) trong thư mục vừa chép và chạy (thay đúng IP Radmin VPN thật của hai máy):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-client.ps1 -AdminRadminIp 26.10.0.10 -ClientRadminIp 26.10.0.20
   ```
   Script sẽ tự động:
   - Cài đặt Server & Client vào `C:\FamilyLaptopManager\`.
   - Sinh mật khẩu chứng thư TLS ngẫu nhiên bảo vệ bằng Windows DPAPI (`C:\FamilyLaptopManager\certs\tls_pass.dpapi`).
   - Sinh cặp Local CA + chứng thư TLS SAN hợp lệ cho IP Radmin VPN của Client và `127.0.0.1` (`flm-root-ca.cer`, `flm-server.pfx`).
   - Tạo quy tắc Windows Firewall tối thiểu: **chỉ cho cổng `5443/TCP` từ đúng IP Radmin VPN của Admin trên adapter `Radmin VPN`** *(không tắt Windows Firewall)*.
   - Xuất tệp CA công khai `flm-root-ca-from-client.cer` (KHÔNG chứa khóa bí mật) để sao chép sang máy Admin.
   - Khởi chạy Server & giao diện Client.
4. *(Tùy chọn)* Tạo lối tắt trên Desktop máy Client để mở nhanh về sau:
   ```powershell
   $ws = New-Object -ComObject WScript.Shell
   $sc = $ws.CreateShortcut("$env:USERPROFILE\Desktop\Family Laptop Manager - Client.lnk")
   $sc.TargetPath = "powershell.exe"
   $sc.Arguments = "-WindowStyle Hidden -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\start-client.ps1"
   $sc.WorkingDirectory = "C:\FamilyLaptopManager"
   $sc.Save()
   ```
5. *(Tùy chọn)* Chỉ bật **Tự khởi động cùng Windows** trong giao diện Client nếu chủ thiết bị đồng ý (mặc định **TẮT**).

---

## 3. Cài đặt & ghép nối trên Laptop ADMIN (Windows 11)
1. Cài đặt và mở **Radmin VPN**, tham gia **cùng mạng riêng** với máy Client.
2. Sao chép tệp CA công khai `flm-root-ca-from-client.cer` lấy từ máy Client vào `publish\Admin\certs\flm-root-ca.cer`.
3. Trong `publish\Admin\appsettings.json`, trỏ `Network:PinnedCaCertificatePath` tới đường dẫn đầy đủ của `flm-root-ca.cer` *(giữ nguyên `ValidateServerCertificate = true`)*.
4. Chạy `publish\Admin\FamilyLaptopManager.Admin.exe`.
5. Vào mục **Settings**:
   - Nhập **IP Radmin VPN của Client** (`26.10.0.20`) và **Cổng** (`5443`).
   - Nhấn **Kiểm tra kết nối**.
   - Trên máy Client, nhấn **Đăng ký máy Client này** → **Tạo mã ghép nối cho Admin**, sau đó nhập mã vào Admin và nhấn **Ghép nối & lưu thiết bị**.
   - Nhấn **Kết nối SignalR** để kích hoạt heartbeat và nhận sự kiện thời gian thực.

---

## 4. Gỡ cài đặt & thu hồi hoàn toàn
1. Trên Admin → **Devices** → chọn Client → **Thu hồi / Hủy ghép nối**.
2. Trên Client → **Kết nối & Ghép nối** → **Ngắt ghép nối cục bộ** (xóa token DPAPI và cache chính sách; nhập mật khẩu Admin nếu đã đặt).
3. Mở **PowerShell bằng quyền Administrator** trên máy Client và chạy script gỡ cài đặt sạch sẽ:
   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\uninstall-client.ps1
   ```
   Script sẽ dừng tiến trình, gỡ mục tự khởi động (nếu có), xóa quy tắc Windows Firewall `"Family Laptop Manager (Radmin VPN Only)"` và hướng dẫn xóa thư mục cài đặt + `%LocalAppData%\FamilyLaptopManager\`.
