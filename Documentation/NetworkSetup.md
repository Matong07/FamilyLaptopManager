# Hướng dẫn cấu hình mạng Radmin VPN & Xử lý sự cố

## 1. Kiến trúc mạng phiên bản 1.0
```
Admin Application (Windows 11)  ──►  Radmin VPN (IPv4 26.x.x.x)  ──►  Client/Server (Windows 10)
```
- **Không** dùng VPS hoặc server trung gian trên Internet.
- **Không** mở cổng quản trị ra Internet (không Port Forwarding).
- **Không** tắt Windows Firewall.
- Cả hai laptop tham gia cùng một mạng riêng Radmin VPN với mật khẩu mạnh.

## 2. Kiểm tra địa chỉ IPv4 Radmin VPN
```powershell
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -like "*Radmin*" } | Select-Object InterfaceAlias, IPAddress, PrefixLength
```

## 3. Kiểm tra ping hai chiều
```powershell
# Từ Admin sang Client
ping <IP_Radmin_Cua_Client>

# Từ Client sang Admin
ping <IP_Radmin_Cua_Admin>
```

## 4. Quy tắc Windows Firewall tối thiểu (trên máy Client)
```powershell
# Chạy bằng PowerShell Administrator trên máy Client
New-NetFirewallRule `
  -DisplayName "Family Laptop Manager (Radmin VPN Only)" `
  -Direction Inbound `
  -Protocol TCP `
  -LocalPort 5443 `
  -RemoteAddress <IP_Radmin_Cua_Admin> `
  -InterfaceAlias "Radmin VPN" `
  -Action Allow `
  -Profile Private,Domain
```

## 5. Xử lý lỗi thường gặp
| Mã chẩn đoán | Nguyên nhân | Cách khắc phục |
|---|---|---|
| `INVALID_ENDPOINT` | IP trống hoặc cổng ngoài 1–65535 | Nhập đúng IPv4 Radmin VPN (`26.x.x.x`) và cổng `5443`. |
| `CONNECTION_REFUSED` | Server chưa chạy hoặc bind sai interface | Kiểm tra `FamilyLaptopManager.Server.exe` đang chạy và đã phát hiện adapter `Radmin VPN`. |
| `TIMEOUT` | Chưa cùng mạng VPN hoặc bị Windows Firewall chặn | Kiểm tra `ping` hai chiều và quy tắc Firewall cổng `5443/TCP`. |
| `TLS_UNTRUSTED` | Máy Admin chưa tin cậy chứng thư TLS của Client | Cài chứng thư CA/public cert của Server vào Trusted Root trên Admin (tuyệt đối không tắt kiểm tra TLS). |
| `PEER_IP_DENIED` | IP Admin thay đổi ngoài `AllowedPeerAddresses` | Cập nhật `AllowedPeerAddresses` trên Server hoặc kiểm tra IP Radmin VPN mới. |
| `UNAUTHORIZED` | Token hết hạn, đã xoay vòng hoặc bị thu hồi | Kiểm tra trạng thái thiết bị trên Admin hoặc ghép nối lại bằng mã dùng một lần. |
