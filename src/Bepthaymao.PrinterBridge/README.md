# Cầu nối in phiếu Bếp Thầy Mão

Cài .NET 10 Runtime nếu dùng gói framework-dependent. Với gói self-contained, giải nén và chạy ứng dụng từ PowerShell.

```powershell
$env:BTM_PRINTER_SERVER = 'https://dia-chi-api-cua-quan'
$env:BTM_PRINTER_BRANCH = Read-Host 'Mã cơ sở'
$env:BTM_PRINTER_KEY = Read-Host 'Mã thiết bị' -MaskInput
.\Bepthaymao.PrinterBridge.exe
```

Mở cấu hình máy in của cơ sở trên admin, chọn LAN hoặc USB và tạo mã thiết bị. Máy LAN dùng địa chỉ IPv4 nội bộ và TCP 9100. Máy USB cần được cài vào Windows, nhập đúng tên máy in trong hệ thống và hỗ trợ ESC/POS ở chế độ RAW. Chọn **In thử** và kiểm tra tiếng Việt, lề, khổ giấy và thao tác cắt phiếu trước khi bật in tự động.

Cầu nối chủ động kết nối HTTPS đến API. Giữ cửa sổ mở để nhận lệnh. Claim chỉ thực hiện một lần để tránh in trùng; nếu mất điện hoặc lỗi khi gửi, kiểm tra máy in rồi gửi lại bằng tay. Khi đổi máy hoặc nghi ngờ lộ mã, xoay mã thiết bị trong admin.

## Cấu hình server

Để admin tải được bản mới, publish dự án `Bepthaymao.PrinterBridge` cho `win-x64`, đóng gói ZIP và trỏ `Receipts__BridgePackagePath` đến đường dẫn tuyệt đối của ZIP trên API host. Có thể mount ZIP chỉ đọc. Đặt `Receipts__CustomerOrigin` thành địa chỉ HTTPS của site khách để phiếu khách có QR tra cứu. Với bản in ESC/POS raster, đặt thêm `Receipts__LogoPath` tới ảnh logo của quán và `Receipts__FontPath` tới phông TTF có đầy đủ tiếng Việt. Tiến trình API và Worker cần đọc được các tệp tương ứng.
