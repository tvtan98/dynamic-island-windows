# Dynamic Island cho Windows

"Đảo" màu đen ở giữa mép trên màn hình, chạy song song với Windows. Yêu cầu Windows 10 (1809+) hoặc 11, không cần cài thêm gì.

## Tải về

1. Vào [bản mới nhất](https://github.com/tvtan98/dynamic-island-windows/releases/latest), tải `DynamicIsland.exe`. Không cần cài đặt.
2. Để file vào một thư mục cố định, ví dụ `C:\DynamicIsland`, rồi mở.
3. Nếu Windows báo "Windows protected your PC" (ứng dụng chưa có chữ ký số): **More info** → **Run anyway**.
4. Chuột phải vào đảo để bật **Taskbar kiểu dock** (Windows 11) và **Khởi động cùng Windows**.

## Chạy

Mở `DynamicIsland.exe`. Muốn tắt: chuột phải vào đảo (hoặc biểu tượng ở khay hệ thống) → **Thoát**.

## Chức năng

| Trạng thái | Nội dung |
|---|---|
| Rảnh | Giờ, ngày, vòng đo CPU và RAM (xanh → cam từ 65% → đỏ từ 88%) |
| Đang phát nhạc/video | Ảnh bìa, tên bài, cột sóng theo âm lượng thật (Spotify, trình duyệt, trình phát có hỗ trợ điều khiển media của Windows) |
| Đang hẹn giờ | Đếm ngược |
| Có tin mới | Biểu tượng, tên ứng dụng, tiêu đề, nội dung (Zalo, Outlook, ...); chấm xanh cạnh đồng hồ khi chưa xem |
| Đổi bài | Ảnh bìa, tên bài, nghệ sĩ |
| Thông báo ngắn | Đổi âm lượng, cắm/rút sạc, pin yếu, Bluetooth kết nối/ngắt, có/mất mạng, hết giờ |
| Mở rộng | 3 tab: nhạc (tua, trộn, lặp, âm lượng, đổi nguồn phát), thông báo, đồng hồ + thông số máy (CPU, RAM, ổ C, pin, tốc độ mạng, thời gian bật máy) + hẹn giờ |

- Rê chuột hoặc bấm vào đảo: mở rộng. Lăn chuột trên đảo: chỉnh âm lượng.
- Chuột phải: khởi động cùng Windows, tắt mở rộng khi rê chuột, tự thu nhỏ / luôn thu nhỏ, nền trong suốt (tắt đi thì nền đen).
- Tab thông báo: bấm để mở ứng dụng, nút ✕ để xóa. Xóa ở đây cũng xóa trong trung tâm thông báo của Windows.
- Thông báo chỉ giữ trong bộ nhớ, không ghi ra đĩa hay gửi đi đâu. Không bật ra khi Windows đang ở chế độ Không làm phiền.
- Khi có cửa sổ nằm dưới (trình duyệt phóng to, ...), đảo tự thu thành dải cao 20 px sát mép trên: giờ, thanh CPU, thanh RAM. Chạm chuột để hiện thanh đầy đủ, dừng chuột hoặc bấm để mở bảng lớn.
- Taskbar kiểu dock (Windows 11; chuột phải → bật): taskbar thành một dock bo góc có viền sáng và bóng mờ như đảo, tự co giãn theo biểu tượng. Mọi cửa sổ phóng to dừng ngay trên dock nên không bị che; quanh dock thấy hình nền desktop. Muốn cửa sổ kéo dài ra sau dock: bật **Cửa sổ phóng to kéo dài ra sau taskbar**; khi đó vẫn giữ riêng từng ứng dụng ở trên dock được bằng **Không để dock che ứng dụng này**.
  - Thời tiết và khay hệ thống ẩn đi, đưa chuột tới góc dưới bên trái hoặc bên phải màn hình thì hiện lại. Muốn luôn hiện: chuột phải → **Luôn hiện thời tiết và khay hệ thống**.
  - Độ trong: chuột phải → **Độ trong của taskbar** (3 mức). Windows chỉ cho làm mờ cả taskbar nên càng trong thì biểu tượng càng nhạt.
  - Kính mờ cần bật Settings → Personalization → Colors → Transparency effects. Khi tắt, dock, đảo và khung chat có nền trong nhưng không mờ, và đậm hơn để dễ nhìn.
  - Thoát ứng dụng là taskbar trở về như cũ; nếu ứng dụng bị tắt ngang, chạy `DynamicIsland.exe --restore-taskbar`.
- Trợ lý Claude: nút bong bóng cam ở cuối dock, hoặc chuột phải → **Trợ lý Claude**.
  - Có khóa API của Claude Platform (nhập bằng biểu tượng chìa khóa): trả lời ngay trong khung. Khóa tính tiền theo lượng dùng, tách biệt với gói Claude Pro/Max; lưu mã hóa bằng DPAPI ở `%LOCALAPPDATA%\DynamicIsland\claude.key`. Cũng nhận biến môi trường `ANTHROPIC_API_KEY`.
  - Chưa có khóa: câu hỏi mở trong claude.ai.
  - Dùng model `claude-opus-5-6` (cần tổ chức cho phép lưu dữ liệu 30 ngày). Khi bộ lọc an toàn từ chối, một model Claude khác có thể trả lời thay (`fallbacks`). Lịch sử chat chỉ giữ trong bộ nhớ.
- Tự ẩn khi có ứng dụng toàn màn hình.

## Build

    powershell -ExecutionPolicy Bypass -File build.ps1

Dùng `csc.exe` có sẵn trong Windows (C# 5), nên không dùng được cú pháp C# 6 trở lên (`$""`, `?.`, ...).

- `DynamicIsland.exe --render <thư mục>` xuất ảnh các trạng thái để kiểm tra giao diện.
- Nhật ký lỗi: `%LOCALAPPDATA%\DynamicIsland\log.txt`. Thiết lập: `HKCU\Software\DynamicIsland`.
