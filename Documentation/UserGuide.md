# Hướng dẫn sử dụng — Family Laptop Manager v1.0.0

## 1. Mô hình Administrator-Controlled Device Management
- **Admin (Windows 11)** là thiết bị quản trị chính, có quyền quyết định các chính sách quản lý (Screen Time, ứng dụng, thông báo, cấu hình Client từ xa, bảo mật, thu hồi/khôi phục quyền) **mà không cần Client phê duyệt từng thay đổi thông thường**.
- **Client (Windows 10)** xác thực nguồn gửi bằng JWT + role `Admin` + `TokenVersion`, kiểm tra tính hợp lệ của chính sách, áp dụng ngay và gửi báo cáo thực thi ngược về Admin.
- **Client không được phép tự ý sửa hoặc vô hiệu hóa chính sách quản trị.**
- Các thao tác có nguy cơ mất dữ liệu (`Restart`, `Shutdown`, `LockScreen`) vẫn yêu cầu xác nhận an toàn tránh mất công việc chưa lưu.
- **Mọi phiên hỗ trợ/điều khiển màn hình từ xa BẮT BUỘC hiển thị thông báo rõ ràng và có chấp thuận của người đang dùng Client.**

## 2. Quy trình sử dụng hằng ngày trên Admin
1. **Dashboard:** Xem CPU %, RAM %, dung lượng ổ đĩa, pin, uptime kèm thời điểm đo thực tế (`CapturedAtUtc`).
2. **Devices:** Xem danh sách thiết bị, **Xoay vòng token**, **Thu hồi / Hủy ghép nối**, hoặc **Khôi phục quyền quản lý**.
3. **Screen Time:** Thiết lập giới hạn phút/ngày, cảnh báo trước khi hết giờ, gia hạn +30 phút, tạm dừng hoặc khôi phục chính sách.
4. **Applications:** Quét danh sách ứng dụng đã cài từ Windows Registry, theo dõi cảnh báo phần mềm mới (`Mới`) và bật/tắt hạn chế (ứng dụng hệ thống được bảo vệ).
5. **Security:** Kiểm tra Windows Firewall, Microsoft Defender, Windows Update và gửi yêu cầu quét/kiểm tra an toàn.
6. **Notifications:** Gửi thông báo văn bản tới Client, theo dõi yêu cầu hỗ trợ và đề nghị/kết thúc phiên hỗ trợ (chờ Client chấp thuận).
7. **Activity Logs:** Xem toàn bộ lịch sử thao tác, xác thực, từ chối quyền và áp dụng chính sách.
8. **Settings:** Nhập IP Radmin VPN của Client, cổng dịch vụ, kiểm tra kết nối, ghép nối thiết bị bằng mã dùng một lần và kết nối SignalR.

## 3. Danh sách kiểm thử nghiệm thu (Acceptance Checklist)
- [ ] Hai máy cùng tham gia mạng Radmin VPN và ping thông nhau hai chiều.
- [ ] Admin ghép nối Client bằng mã dùng một lần (mã hết hạn/sai 5 lần bị khóa).
- [ ] Admin xem được thông tin phần cứng thực tế và thời điểm cập nhật gần nhất.
- [ ] SignalR kết nối ổn định, heartbeat cập nhật định kỳ và tự kết nối lại khi mất mạng.
- [ ] Thiết bị lạ chỉ biết IP Radmin VPN bị từ chối `401`/`403` và được ghi nhật ký.
- [ ] Admin thay đổi chính sách Screen Time/Ứng dụng/Cấu hình từ xa có hiệu lực ngay; Client chỉ đọc và không thể tự sửa.
- [ ] Phiên hỗ trợ từ xa luôn yêu cầu Client chấp thuận và Client có thể kết thúc bất kỳ lúc nào.
- [ ] Thu hồi quyền làm vô hiệu JWT ngay lập tức; gỡ cài đặt không để lại cơ chế truy cập bí mật.
