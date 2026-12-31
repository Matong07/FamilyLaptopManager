# Family Laptop Manager v1.7.0 (Radmin VPN Direct • Administrator-Controlled)

Ứng dụng quản lý laptop gia đình kết nối trực tiếp qua mạng riêng ảo **Radmin VPN** (không cần VPS hoặc server trung gian trên Internet), vận hành theo mô hình **Administrator-Controlled Device Management** an toàn và minh bạch:

```
Admin Application (Windows 11)  ──►  Radmin VPN (IPv4 26.x.x.x • HTTPS + SignalR + JWT)  ──►  Client/Server (Windows 10)
```

---

## Tính năng chính

- **Giao diện WPF hiện đại & mượt mà (`v1.4.0`):**
  - **Admin (Windows 11):** Tone màu **Đỏ Đen (Crimson Obsidian)** mặc định, control bo góc, hiệu ứng hover/click & chuyển mục mượt mà, hỗ trợ chuyển nhanh Đỏ Đen / Đỏ Trắng.
  - **Client (Windows 10):** Bộ chọn **tone màu tùy ý** ngay trên thanh tiêu đề (8 bảng màu gợi ý + nhập mã màu Hex `#RRGGBB` bất kỳ + chế độ Sáng/Tối, tự lưu bền vững).
- **Kết nối trực tiếp qua Radmin VPN:** Giao tiếp ASP.NET Core Web API + SignalR trên HTTPS (cổng `5443`) với Local CA riêng, JWT gắn `TokenVersion`, heartbeat định kỳ và tự động kết nối lại. Lớp mạng `INetworkService` tách độc lập để dễ mở rộng sang WireGuard hoặc Relay Server.
- **Dashboard & Telemetry phần cứng thật:** Theo dõi CPU %, RAM %, dung lượng ổ đĩa, pin, uptime, biểu đồ lịch sử CPU/RAM và thời gian Screen Time thực tế.
- **Báo cáo sử dụng minh bạch (`Usage Report`):** Ghi nhận thời điểm mở/tắt máy, tổng thời lượng phiên, danh sách ứng dụng đang mở và metadata tệp tải xuống trong `Downloads` *(tuyệt đối không ghi phím bấm, mật khẩu hay nội dung riêng tư)*.
- **Quản trị chính sách tập trung (Administrator Authority):** Thiết lập giới hạn thời gian sử dụng (`Screen Time`) kèm lịch khung giờ theo thứ trong tuần, quản lý danh sách ứng dụng cho phép/hạn chế, gửi thông báo, đẩy cấu hình Client từ xa và thu hồi/khôi phục quyền quản lý.
- **Bảo mật & Bảo trì:** Kiểm tra trạng thái Windows Firewall, Microsoft Defender, Windows Update; hỗ trợ lệnh trực tiếp từ Admin (**Khóa màn hình ngay**, **Khởi động lại / Tắt máy có đếm ngược 60 giây**); bảo vệ chống thoát ứng dụng Client khi chưa có mật khẩu Admin (salted SHA-256 + DPAPI).
- **Xuất & tự động cập nhật 1 tệp báo cáo tổng hợp `.txt` (`v1.7.0`):** Tự động gom toàn bộ lịch sử mở/tắt máy, tổng thời gian dùng, cảnh báo web đỏ đen, lịch sử duyệt web, ứng dụng đã mở, tệp tải xuống và nhật ký quản trị vào 1 tệp UTF-8 (`Documents\FamilyLaptopManager\NhatKy_SuDung_Client.txt`) cập nhật mỗi 60 giây, kèm nút mở nhanh bằng Notepad.
- **An toàn Web & Phát hiện Web Đỏ Đen (`Web Safety` — `v1.6.0`):** Đọc chỉ đọc lịch sử trình duyệt (Chrome, Edge, Cốc Cốc, Brave, Firefox — tự cắt query string/token, không đọc mật khẩu hay cookie), tự động phát hiện & bắn cảnh báo thời gian thực khi truy cập trang cờ bạc/cá độ/tài xỉu (kết hợp quét **Windows DNS Cache** để phát hiện cả khi mở chế độ Ẩn danh) và quản lý danh sách tên miền/từ khóa chặn tùy chỉnh.
- **Điều khiển & hỗ trợ màn hình từ xa có chấp thuận (giống UltraViewer):** Admin bấm 1 nút mời điều khiển từ xa; máy Client bật hộp thoại **Chấp thuận / Từ chối** rõ ràng; chỉ khi Client đồng ý mới truyền màn hình (~5 FPS kèm con trỏ chuột) và cho phép Admin điều khiển chuột/bàn phím trong cửa sổ lớn, đồng thời luôn hiển thị thanh chỉ báo đỏ cố định có nút **KẾT THÚC PHIÊN NGAY**.
- **Tự cập nhật từ xa (OTA) qua Radmin VPN:** Đẩy gói `.zip` từ Admin sang Client qua HTTPS + JWT, kiểm tra toàn vẹn SHA-256 hai lần, chống Zip-Slip, đồng bộ an toàn bằng `robocopy` giữ nguyên chứng thư TLS, DB SQLite và cấu hình ghép nối.

---

## Hướng dẫn cài đặt & sử dụng nhanh

### Yêu cầu hệ thống
- **Laptop ADMIN:** Windows 11 (64-bit), cài sẵn **Radmin VPN** (ví dụ IP `26.10.0.10`).
- **Laptop CLIENT:** Windows 10 (64-bit), cài sẵn **Radmin VPN** (ví dụ IP `26.10.0.20`), tham gia **cùng một mạng riêng Radmin VPN** với máy Admin.
- **.NET 8 SDK** trên máy build (bộ cài Client tạo bằng `build-update-package.ps1` là bản `self-contained`, máy Client không cần cài .NET Runtime).

### Bước 1 — Build & đóng gói trên máy Admin (Windows 11)
```powershell
# Khôi phục, build Release và chạy toàn bộ 55 bài kiểm thử
dotnet restore FamilyLaptopManager.sln
dotnet build FamilyLaptopManager.sln -c Release --no-restore
dotnet test FamilyLaptopManager.sln -c Release --no-build

# Đóng gói bản phát hành Admin/Server/Client
powershell -ExecutionPolicy Bypass -File .\scripts\publish-release.ps1

# Tạo bộ cài & gói cập nhật độc lập (Self-Contained) cho máy Client Windows 10
powershell -ExecutionPolicy Bypass -File .\scripts\build-update-package.ps1 -Version "1.7.0"
```

### Bước 2 — Cài đặt tự động trên máy Client (Windows 10)
1. Sao chép thư mục `publish-client-bundle\` sang máy Client Windows 10 (qua USB hoặc ổ ngoài).
2. Mở **PowerShell bằng quyền Administrator** trong thư mục vừa chép và chạy đúng 1 lệnh (thay IP Radmin VPN thật của hai máy):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup-client.ps1 -AdminRadminIp 26.10.0.10 -ClientRadminIp 26.10.0.20
   ```
   Script sẽ tự động:
   - Cài Server & Client vào `C:\FamilyLaptopManager`.
   - Sinh chứng thư TLS SAN hợp lệ cho IP Client và bảo vệ mật khẩu bằng Windows DPAPI.
   - Tạo quy tắc Windows Firewall tối thiểu **chỉ cho cổng `5443/TCP` từ đúng IP Admin trên adapter `Radmin VPN`** *(không tắt Windows Firewall)*.
   - Xuất tệp CA công khai `flm-root-ca-from-client.cer` (không chứa khóa bí mật) để mang sang máy Admin.
   - Khởi chạy Server & giao diện Client.
3. Trên giao diện Client vừa mở (tab **Kết nối & Ghép nối**):
   - Nhấn **Đăng ký máy Client này**.
   - Nhấn **Tạo mã ghép nối cho Admin** và ghi lại mã dùng một lần (`XXXX-XXXX`).

### Bước 3 — Tin cậy chứng thư TLS & ghép nối trên máy Admin (Windows 11)
1. Sao chép tệp công khai `flm-root-ca-from-client.cer` sang `publish\Admin\certs\flm-root-ca.cer` và khai báo đường dẫn vào `Network:PinnedCaCertificatePath` trong `publish\Admin\appsettings.json` (tuyệt đối giữ `ValidateServerCertificate = true`).
2. Mở `publish\Admin\FamilyLaptopManager.Admin.exe`.
3. Vào mục **Settings**:
   - Nhập **IP Radmin VPN của Client** (`26.10.0.20`) và **Cổng** (`5443`).
   - Nhấn **Kiểm tra kết nối** (xác nhận báo `OK` + TLS hợp lệ).
   - Nhập **Mã ghép nối** lấy từ máy Client → nhấn **Ghép nối & lưu thiết bị**.
   - Nhấn **Kết nối SignalR** để bật đồng bộ thời gian thực và heartbeat.

### Bước 4 — Sử dụng hằng ngày
| Mục trên Admin | Chức năng chính |
|---|---|
| **Dashboard** | Xem CPU, RAM, pin, ổ đĩa, biểu đồ lịch sử CPU/RAM, trạng thái Screen Time và bật tự động làm mới. |
| **Usage Report** | Xem giờ mở/tắt máy, tổng thời gian phiên, danh sách ứng dụng đã mở và tệp đã tải trong `Downloads`. |
| **Devices** | Quản lý thiết bị đã ghép nối: xoay vòng token, thu hồi hoặc khôi phục quyền quản trị tức thì. |
| **Screen Time** | Đặt giới hạn phút/ngày, cảnh báo trước hết giờ, lịch khung giờ theo ngày trong tuần, gia hạn/tạm dừng. |
| **Applications** | Quét ứng dụng cài trên Client, phân loại và bật/tắt hạn chế (ứng dụng hệ thống được bảo vệ). |
| **Security** | Kiểm tra Firewall/Defender/Windows Update, quét Defender, khóa màn hình/khởi động lại/tắt máy, đặt **mật khẩu quản trị chống thoát app Client**. |
| **Notifications** | Gửi thông báo tới Client và quản lý phiên hỗ trợ xem màn hình từ xa (bắt buộc Client chấp thuận). |
| **Activity Logs** | Tra cứu và lọc toàn bộ nhật ký quản trị, xác thực và thực thi chính sách. |
| **Settings** | Cấu hình kết nối Radmin VPN, đẩy cấu hình Client từ xa và **Tự cập nhật Client (.zip) qua Radmin VPN**. |

### Bước 5 — Mở lại Client & tự cập nhật về sau
- **Mở lại giao diện Client trên Windows 10:** Nhấp đúp biểu tượng chiếc khiên dưới khay hệ thống (System Tray) hoặc chạy:
  ```powershell
  powershell -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\start-client.ps1
  ```
- **Cập nhật phiên bản mới qua Radmin VPN:** Đóng gói `.zip` mới bằng `build-update-package.ps1`, mở Admin → **Settings → Tự cập nhật Client qua Radmin VPN** → **Chọn gói (.zip)** → **Tải lên Client (SHA-256)** → **Áp dụng & khởi động lại Client**.

---

## Nguyên tắc bảo mật & minh bạch
- Không tắt Windows Firewall; chỉ mở quy tắc tối thiểu đúng cổng `5443/TCP` từ đúng IP Radmin VPN của Admin.
- Không tắt kiểm tra chứng thư TLS (`ValidateServerCertificate = true` với Local CA riêng).
- Không lưu mật khẩu/token dạng văn bản thuần trong mã nguồn hoặc cấu hình; mọi bí mật cục bộ bảo vệ bằng Windows DPAPI.
- Không triển khai keylogger, thu thập mật khẩu, bật webcam/micro bí mật, chụp màn hình ngầm hay ẩn tiến trình.

## Tài liệu chi tiết
- **[Hướng dẫn sử dụng chi tiết (Admin, Client, OTA & Xử lý sự cố)](Documentation/UserGuide.md)**
- [Hướng dẫn cài đặt & gỡ cài đặt trên Windows 10/11](Documentation/Installation.md)
- [Cấu hình hệ thống & biến môi trường](Documentation/Configuration.md)
- [Thiết lập mạng Radmin VPN & Windows Firewall](Documentation/NetworkSetup.md)
