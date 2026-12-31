# Hướng dẫn sử dụng chi tiết — Family Laptop Manager v1.3.1

Tài liệu này hướng dẫn đầy đủ quy trình vận hành hằng ngày trên **Laptop Admin (Windows 11)** và **Laptop Client (Windows 10)** kết nối trực tiếp qua mạng riêng ảo **Radmin VPN**.

---

## 1. Mô hình quyền quản trị & nguyên tắc minh bạch

Hệ thống vận hành theo mô hình **Administrator-Controlled Device Management**:

- **Laptop Admin (Windows 11)** là thiết bị quản trị chính, có toàn quyền thiết lập và điều chỉnh chính sách (**Screen Time**, **Ứng dụng**, **Thông báo**, **Cấu hình Client từ xa**, **Bảo mật & Bảo trì**, **Mật khẩu khóa thoát Client**, **Thu hồi/Khôi phục quyền**) **mà không cần Client phê duyệt lại từng thay đổi**.
- **Laptop Client (Windows 10)** xác thực nguồn gửi bằng TLS + JWT + vai trò `Admin` + `TokenVersion`, áp dụng ngay chính sách nhận được và tự động gửi báo cáo kết quả thực thi về Admin.
- **Client không thể tự sửa hoặc vô hiệu hóa chính sách quản trị.**
- **Ranh giới minh bạch & an toàn bắt buộc:**
  - Không triển khai keylogger, không ghi mật khẩu/nội dung gõ phím, không bật webcam/micro bí mật, không chụp màn hình ngầm, không ẩn tiến trình.
  - Mọi phiên hỗ trợ/xem màn hình từ xa **bắt buộc có thông báo rõ ràng, sự chấp thuận chủ động từ người đang dùng Client**, và luôn hiển thị thanh chỉ báo đỏ nổi (`ActiveSupportBannerWindow`) có nút **KẾT THÚC PHIÊN NGAY**.
  - Các lệnh nguồn (`Khởi động lại`, `Tắt máy`) luôn có **đếm ngược 60 giây** kèm cảnh báo giúp người dùng kịp lưu tài liệu đang làm việc.

---

## 2. Kết nối & ghép nối lần đầu

> Trước khi bắt đầu, đảm bảo cả 2 laptop đã cài **Radmin VPN**, tham gia **cùng một mạng riêng**, và đã hoàn tất bước cài đặt tại [Installation.md](Installation.md).

### Trên máy Client (Windows 10)
1. Khởi chạy Server & Client bằng lệnh:
   ```powershell
   powershell -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\start-client.ps1
   ```
2. Mở tab **Kết nối & Ghép nối**:
   - Kiểm tra mục **IP Radmin VPN của máy này** đã hiện đúng IP dạng `26.x.x.x`.
   - Nhấn **Kiểm tra Server cục bộ** → xác nhận báo `Kết nối OK`.
   - Nhấn **Đăng ký máy Client này** để đăng ký định danh thiết bị với Server cục bộ.
   - Nhấn **Tạo mã ghép nối cho Admin** → ghi lại mã gồm 8 ký tự (`XXXX-XXXX`, chỉ dùng một lần và tự hết hạn; nhập sai 5 lần sẽ tự khóa).

### Trên máy Admin (Windows 11)
1. Mở `FamilyLaptopManager.Admin.exe`.
2. Chọn mục **Settings** ở thanh điều hướng bên trái:
   - Nhập **IP Radmin VPN của Client** (ví dụ `26.10.0.20`) và **Cổng** (`5443`).
   - Nhấn **Kiểm tra kết nối** → xác nhận trạng thái `OK` và xác minh TLS hợp lệ.
   - Nhập **Mã ghép nối** lấy từ máy Client → nhấn **Ghép nối & lưu thiết bị**.
   - Nhấn **Kết nối SignalR** để kích hoạt kết nối thời gian thực và heartbeat định kỳ.
3. Sau khi ghép nối thành công, Admin sẽ **tự động chọn máy Client làm thiết bị quản lý mặc định** (hiển thị trên thanh tiêu đề) và lưu cấu hình an toàn (token được mã hóa bằng Windows DPAPI).

---

## 3. Hướng dẫn chi tiết 9 mục trên ứng dụng Admin (Windows 11)

### 3.1. Dashboard (Tổng quan & Telemetry thời gian thực)
- Xem thông số phần cứng thật đo trực tiếp trên máy Client: **CPU %**, **RAM %**, **Pin**, **Dung lượng ổ đĩa**, **Uptime** kèm mốc thời gian đo (`CapturedAtUtc`).
- Theo dõi **biểu đồ lịch sử CPU / RAM** theo thời gian thực và **tiến độ thời gian sử dụng Screen Time hôm nay**.
- Nhấn **Cập nhật dữ liệu** để đo mới ngay, hoặc bật **Tự động làm mới** để Dashboard tự cập nhật định kỳ.
- Có thể chuyển đổi nhanh giao diện **Sáng / Tối (Dark / Light Mode)** ở góc ứng dụng.

### 3.2. Usage Report (Báo cáo sử dụng minh bạch)
- Chọn khoảng thời gian lọc (ví dụ `1`, `7`, `14`, `30` ngày) rồi nhấn **Tải báo cáo** để xem 3 bảng tổng hợp:
  1. **Lịch sử mở / tắt máy & thời lượng phiên:** Hiển thị giờ khởi động máy (`Boot`), giờ bắt đầu/kết thúc phiên, tổng số giờ/phút sử dụng và lý do kết thúc (`Running`, `Locked`, `UserLogoff`, `SystemShutdown`, `AdminAuthorizedExit`).
  2. **Ứng dụng đã mở:** Tên tiến trình, tên hiển thị ứng dụng, số lần mở và tổng thời gian sử dụng trong ngày *(chỉ ghi tên ứng dụng desktop, không ghi nội dung cửa sổ hay phím bấm)*.
  3. **Tệp đã tải xuống (`Downloads`):** Tên tệp, phần mở rộng, dung lượng và thời điểm tải xuống trong thư mục `Downloads` của người dùng Client.

### 3.3. Devices (Quản lý thiết bị & phân quyền)
- Xem danh sách các thiết bị đã ghép nối (Admin & Client), trạng thái hoạt động, lần cuối thấy trực tuyến (`LastSeenUtc`) và phiên bản token (`TokenVersion`).
- Các thao tác quản trị:
  - **Chọn làm thiết bị quản lý:** Chuyển mục tiêu quản trị nếu có nhiều thiết bị Client.
  - **Xoay vòng token:** Tạo token mới và vô hiệu hóa token cũ ngay lập tức.
  - **Thu hồi / Hủy ghép nối:** Vô hiệu toàn bộ JWT hiện hành của thiết bị tức thời (mọi yêu cầu sau đó trả về `401 Unauthorized` và ghi vào nhật ký).
  - **Khôi phục quyền quản lý:** Cấp lại quyền quản trị cho thiết bị đã thu hồi.

### 3.4. Screen Time (Giới hạn thời gian & lịch sử dụng)
- **Giới hạn hằng ngày:** Bật/tắt chính sách, đặt số phút tối đa mỗi ngày (`15–1440` phút) và thời gian cảnh báo trước khi hết giờ (ví dụ `15` phút).
- **Lịch khung giờ theo thứ trong tuần:** Thêm/xóa các khung giờ cụ thể (ví dụ `Học tập` hoặc `Giải trí` từ `19:00` đến `21:00` theo từng thứ trong tuần).
- Nhấn **Lưu chính sách** → chính sách có hiệu lực **ngay lập tức** trên Client mà không cần Client bấm xác nhận, đồng thời Client gửi xác nhận thực thi về Admin.
- **Điều chỉnh nhanh:**
  - **Gia hạn +30 phút:** Cộng thêm 30 phút cho ngày hôm nay.
  - **Tạm dừng 60 phút:** Tạm ngưng giới hạn trong 60 phút.
  - **Khôi phục chính sách:** Áp dụng lại bình thường ngay lập tức.

### 3.5. Applications (Quản lý ứng dụng)
- Nhấn **Quét ứng dụng trên Client** để đọc danh sách phần mềm đã cài đặt từ Windows Registry trên máy Windows 10.
- Các phần mềm mới phát hiện được đánh dấu nổi bật (**Mới**) để Admin dễ kiểm soát.
- Phân loại ứng dụng (`Học tập`, `Làm việc`, `Giải trí`, `Hệ thống`, `Khác`) và bật/tắt trạng thái **Hạn chế** → nhấn **Lưu thay đổi**.
- Các ứng dụng hệ thống quan trọng của Windows được bảo vệ tự động để tránh làm hỏng hệ điều hành.

### 3.6. Security (Bảo mật, bảo trì & mật khẩu khóa thoát Client)
- **Tình trạng bảo mật Windows:** Nhấn **Kiểm tra bảo mật** để truy vấn trạng thái thật của **Windows Firewall**, **Microsoft Defender**, **Windows Update** và dung lượng ổ hệ thống.
- **Tác vụ bảo trì:** Gửi lệnh **Yêu cầu quét Defender (Quick Scan)** hoặc **Kiểm tra Windows Update**.
- **Lệnh quản trị nguồn trực tiếp từ Admin:**
  - **Khóa màn hình ngay:** Khóa màn hình máy Client ngay lập tức (`LockWorkStation`), không làm mất dữ liệu đang mở.
  - **Khởi động lại (60s)** / **Tắt máy (60s):** Thực thi lệnh có đếm ngược 60 giây và thông báo rõ ràng trên màn hình Client để người dùng kịp lưu tài liệu.
- **Mật khẩu quản trị chống thoát ứng dụng Client:**
  - Nhập mật khẩu quản trị mạnh (tối thiểu 6 ký tự) → nhấn **Lưu mật khẩu khóa thoát Client**.
  - Mật khẩu được băm bằng `SHA-256 + salt` ngẫu nhiên trên Server và đồng bộ bản băm bảo vệ bằng Windows DPAPI xuống Client.
  - Sau khi thiết lập, người dùng trên máy Client **không thể chọn `Thoát hoàn toàn` ở System Tray, không thể bấm `Ngắt ghép nối cục bộ`, và không thể tắt `Tự khởi động cùng Windows`** nếu không nhập đúng mật khẩu của Admin.

### 3.7. Notifications & Hỗ trợ từ xa (Remote Support)
- **Gửi thông báo:** Nhập tiêu đề và nội dung → nhấn **Gửi thông báo** để hiển thị ngay trên giao diện và bong bóng System Tray của Client.
- **Hỗ trợ xem màn hình từ xa có chấp thuận:**
  1. Khi Client gửi yêu cầu hỗ trợ (hoặc Admin tạo đề nghị hỗ trợ), Admin nhấn **Đề nghị mở phiên hỗ trợ**.
  2. Trên máy Client sẽ xuất hiện thông báo mời người dùng chọn **Chấp thuận phiên** hoặc **Từ chối**.
  3. **Chỉ khi Client bấm Chấp thuận**, luồng hình ảnh mới được truyền qua SignalR về cửa sổ xem trên Admin, đồng thời trên máy Client luôn hiện thanh màu đỏ ở cạnh trên màn hình.
  4. Cả Admin lẫn Client đều có thể bấm **Kết thúc phiên** để dừng truyền tức thì bất cứ lúc nào.

### 3.8. Activity Logs (Nhật ký quản trị & kiểm toán)
- Ghi lại mọi sự kiện quan trọng: đăng nhập/ghép nối, từ chối truy cập trái phép (`401`/`403`), thay đổi chính sách, báo cáo thực thi, gửi thông báo, phiên hỗ trợ, lệnh nguồn, cập nhật OTA và xác thực mật khẩu thoát app.
- Hỗ trợ lọc theo **Loại sự kiện**, **Trạng thái** (`Success`, `Failed`, `Denied`) và **Số ngày gần nhất**.
- Mọi token/mật khẩu nhạy cảm đều tự động được che mờ (`SensitiveDataRedactor`).

### 3.9. Settings (Cấu hình kết nối, Cấu hình Client từ xa & Tự cập nhật OTA)
- **Kết nối Radmin VPN:** Thiết lập IP Client, cổng `5443`, kiểm tra kết nối, ghép nối thiết bị và bật/tắt SignalR.
- **Cấu hình Client từ xa:** Điều chỉnh chu kỳ Heartbeat (giây) hoặc chế độ áp dụng chính sách khi ngoại tuyến và đẩy thẳng xuống Client.
- **Tự cập nhật Client qua Radmin VPN (OTA):** Xem chi tiết ở mục 5 bên dưới.

---

## 4. Hướng dẫn sử dụng ứng dụng Client (Windows 10)

### 4.1. Mở lại giao diện & khay hệ thống (System Tray)
- Khi bấm nút đóng **`X`** trên cửa sổ Client, ứng dụng **thu gọn minh bạch xuống khay hệ thống (System Tray)** với biểu tượng chiếc khiên chứ không tắt dịch vụ giám sát.
- **Để mở lại cửa sổ giao diện Client**, thực hiện 1 trong 3 cách:
  1. Nhìn góc dưới bên phải thanh Taskbar (bấm mũi tên **`^`** nếu bị ẩn) → **nhấp đúp biểu tượng chiếc khiên** (hoặc chuột phải → **Mở Family Laptop Manager**).
  2. Nhấp đúp lối tắt trên Desktop (hoặc chạy `C:\FamilyLaptopManager\Client\FamilyLaptopManager.Client.exe`) — từ bản `v1.3.1`, ứng dụng hỗ trợ single-instance sẽ **tự đánh thức cửa sổ đang thu gọn hiện lên tiền cảnh**.
  3. Chạy lệnh PowerShell để đảm bảo cả Server và Client cùng chạy:
     ```powershell
     powershell -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\start-client.ps1
     ```

### 4.2. Các tab trên giao diện Client
1. **Kết nối & Ghép nối:** Xem IP Radmin VPN, trạng thái SignalR cục bộ, cấu hình IP Admin được phép, đăng ký Client, tạo mã ghép nối, ngắt ghép nối cục bộ (yêu cầu mật khẩu Admin nếu đã đặt) và tùy chọn **Tự khởi động cùng Windows** *(mặc định TẮT)*.
2. **Chính sách hiện hành (chỉ đọc):** Xem giới hạn Screen Time hôm nay, thanh tiến độ đã sử dụng, khung giờ hiện hành và danh sách ứng dụng đang được quản lý.
3. **Thông báo & Hỗ trợ:** Gửi yêu cầu hỗ trợ kỹ thuật tới Admin, đọc thông báo từ Admin, và bấm **Chấp thuận phiên / Từ chối / Kết thúc phiên** cho các phiên hỗ trợ màn hình.
4. **Nhật ký liên quan:** Xem minh bạch các thao tác quản trị đã thực hiện trên chính thiết bị này.

---

## 5. Hướng dẫn tự cập nhật Client từ xa qua Radmin VPN (OTA)

Khi có phiên bản mới, bạn không cần copy USB sang máy Client nữa:

1. Trên máy **Admin**, đóng gói bản cập nhật mới:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\build-update-package.ps1 -Version "1.3.1"
   ```
   Tệp đầu ra nằm tại `publish-updates\FamilyLaptopManager-Client-v1.3.1.zip` kèm tệp `.sha256`.
2. Mở ứng dụng **Admin** → vào **Settings** → mục **Tự cập nhật Client qua Radmin VPN**:
   - Nhấn **Kiểm tra phiên bản Client** để xem bản hiện tại trên máy Win 10.
   - Nhấn **Chọn gói (.zip)** và chọn tệp `FamilyLaptopManager-Client-v1.3.1.zip`.
   - Nhấn **Tải lên Client (SHA-256)** — Server trên máy Client sẽ kiểm tra cấu trúc ZIP, chống Zip-Slip và xác minh mã băm SHA-256.
   - Nhấn **Áp dụng & khởi động lại Client** — script `update-client.ps1` sẽ đồng bộ tệp bằng `robocopy` (**giữ nguyên hoàn toàn chứng thư TLS `certs\`, cơ sở dữ liệu `Server\data\`, `appsettings.json` và token ghép nối**) rồi tự khởi chạy lại cả Server và giao diện Client sau ~10 giây.
3. Chờ ~10–15 giây rồi nhấn **Kiểm tra phiên bản Client** trên Admin để xác nhận máy Client đã lên phiên bản mới.

---

## 6. Xử lý sự cố thường gặp

| Tình huống | Nguyên nhân phổ biến | Cách khắc phục |
|---|---|---|
| Admin báo `TIMEOUT` khi kết nối `5443` | Radmin VPN chưa bật, `Server.exe` trên Client đang dừng, hoặc Firewall chưa mở cổng `5443/TCP` cho IP Admin. | Kiểm tra `ping <IP_Client>`, chạy `start-client.ps1` trên Client và kiểm tra quy tắc Firewall trong [NetworkSetup.md](NetworkSetup.md). |
| Admin báo `TLS_UNTRUSTED` | Admin chưa cấu hình đúng `PinnedCaCertificatePath` trỏ tới `flm-root-ca.cer` của Client. | Copy lại `C:\FamilyLaptopManager\certs\flm-root-ca.cer` sang Admin và kiểm tra `Admin\appsettings.json` *(tuyệt đối không tắt `ValidateServerCertificate`)*. |
| Admin báo `PEER_IP_DENIED` | IP Radmin VPN của máy Admin thay đổi so với `AllowedPeerAddresses` trong `Server\appsettings.json`. | Cập nhật lại IP Admin trong `C:\FamilyLaptopManager\Server\appsettings.json` và quy tắc Windows Firewall trên Client. |
| Không thấy cửa sổ Client trên Windows 10 | Ứng dụng đang thu gọn trong System Tray (`^`) hoặc thiếu `Client\appsettings.json`. | Nhấp đúp biểu tượng chiếc khiên ở khay hệ thống hoặc chạy `powershell -ExecutionPolicy Bypass -File C:\FamilyLaptopManager\start-client.ps1`. |
| Cần kiểm tra chi tiết lỗi | Xem log cấu trúc JSONL và log nâng cấp. | Server log: `C:\FamilyLaptopManager\Server\logs\`<br>Client log: `C:\FamilyLaptopManager\Client\logs\`<br>Lỗi khởi chạy Client: `%LocalAppData%\FamilyLaptopManager\client-startup-error.log`<br>Log cập nhật OTA: `%LocalAppData%\FamilyLaptopManager\updates\last-update.log` |

---

## 7. Danh sách kiểm thử nghiệm thu (Acceptance Checklist)

- [ ] Hai máy cùng tham gia mạng Radmin VPN và `ping` thông nhau hai chiều.
- [ ] Admin ghép nối Client bằng mã dùng một lần (mã hết hạn / nhập sai 5 lần tự khóa) với TLS xác minh đầy đủ (`ValidateServerCertificate = true`).
- [ ] Admin xem được thông số phần cứng thực tế, biểu đồ lịch sử CPU/RAM và thời điểm đo gần nhất.
- [ ] SignalR kết nối ổn định, heartbeat cập nhật định kỳ và tự kết nối lại khi mạng gián đoạn.
- [ ] Thiết bị lạ chỉ biết IP Radmin VPN bị từ chối `401`/`403` và được ghi nhật ký kiểm toán.
- [ ] Admin thay đổi chính sách Screen Time / Lịch khung giờ / Ứng dụng / Cấu hình từ xa có hiệu lực ngay; Client chỉ đọc và báo cáo kết quả thực thi.
- [ ] Báo cáo sử dụng hiển thị chính xác thời gian mở/tắt máy, ứng dụng đang mở và tệp trong `Downloads`.
- [ ] Mật khẩu quản trị khóa thoát Client chặn thành công thao tác thoát trái phép khi nhập sai hoặc bấm Hủy.
- [ ] Phiên hỗ trợ màn hình luôn yêu cầu Client chấp thuận, hiển thị thanh chỉ báo đỏ nổi và Client có thể dừng tức thì bất kỳ lúc nào.
- [ ] Tự cập nhật OTA qua Radmin VPN giữ nguyên chứng thư TLS, cơ sở dữ liệu và kết nối ghép nối.
- [ ] Thu hồi quyền làm vô hiệu JWT ngay lập tức; gỡ cài đặt bằng `uninstall-client.ps1` không để lại cơ chế truy cập ngầm.
