# Chuyển ReliefConnect sang Render Free

Frontend tiếp tục chạy ở [hotrocuutro.site](https://hotrocuutro.site/) trên Static Web Apps Free `reliefconnect-web`. Backend mới có [health check](https://reliefconnect-api-jgiu.onrender.com/health). Cả hai máy chủ dùng chung Supabase. Không sao chép database, chạy migration hoặc nhập dữ liệu thử vào production.

## Trước khi chuyển

- Nhánh triển khai là `deploy/render-free`. Render chạy Docker ở Singapore, gói Free, không tự deploy. Khi cập nhật hãy chọn đúng commit đã kiểm thử trong **Manual Deploy**. Để `Workers__Enabled=false` trong lúc Azure còn chạy tác vụ nền. Biến này cũng tắt Hangfire.
- Kiểm tra **Render → Billing → Monthly Included Usage**. Mọi web service Free trong workspace dùng chung 750 giờ mỗi tháng. Hết giờ thì tất cả bị treo đến tháng sau. Sau 15 phút không có truy cập, máy ngủ. Tác vụ SOS mỗi 5 phút và dọn dữ liệu chỉ chạy khi máy thức. Không dùng gói này cho vận hành cứu hộ cần trực liên tục. Đọc [giới hạn Render Free](https://render.com/docs/free).
- Ảnh tải lên đi qua Supabase Storage. Nếu upload thất bại, API Render từ chối ghi vào đĩa tạm. Kiểm tra lại thư mục uploads trên máy chủ cũ trước khi xoá.
- Giữ nguyên khoá JWT, thông tin kết nối Supabase, Gemini, Google và payOS trong biến môi trường bảo mật. Không thêm giá trị vào Git, log, client hoặc ảnh chụp. Nếu thay khoá JWT, các phiên đăng nhập cũ sẽ hết hiệu lực.

## Email

Render Free chặn SMTP. API dùng HTTPS POST đến `https://hotrocuutro.site/api/otp`. Dùng tên miền chính vì hostname Azure mặc định trả 301. Hàm Node 22 trong `mail-api` chạy cùng Static Web Apps. Chỉ chấp nhận yêu cầu có khoá, gửi mã 6 chữ số theo hai mẫu xác nhận hoặc đặt lại mật khẩu.

1. Tại [Azure Portal](https://portal.azure.com/), tìm **Static Web Apps → reliefconnect-web → Settings → Environment variables** (hoặc **Configuration**) → **Production**. Xác nhận tài khoản gửi trong `RC_SMTP_USER`.
2. Đăng nhập đúng tài khoản Google, bật xác minh hai bước và [tạo mật khẩu ứng dụng](https://myaccount.google.com/apppasswords) với tên ReliefConnect. Dán 16 ký tự vào `RC_SMTP_PASSWORD`, bỏ khoảng trắng phân nhóm. Lưu và chờ áp dụng. Nếu đổi tài khoản, sửa luôn `RC_SMTP_USER`. [Hướng dẫn Google](https://support.google.com/accounts/answer/185833?hl=vi).
3. Giữ nguyên `RC_RELAY_KEY` ở Azure và `MailRelay__Token` ở Render, chúng phải giống nhau. Không thêm biến có tiền tố VITE cho các khoá này.
4. Chạy từ gốc repo với PowerShell 7 và Azure CLI đã đăng nhập.

```powershell
dotnet test src/ReliefConnect.Tests/ReliefConnect.Tests.csproj -c Release
./scripts/check-render.ps1 -CheckMail
```

Mã 204 của phép thử mail chỉ xác minh kết nối và xác thực SMTP. Cần thử nhận thư bằng hộp thư do chủ dự án kiểm soát trước khi xoá máy chủ cũ. Mã 401 gợi ý khoá không khớp, 502 có thể do Gmail từ chối đăng nhập. Không đưa nội dung OTP lên log.

## Chuyển lưu lượng

1. Chạy kiểm tra trên và thử frontend với URL API mới. Kiểm tra đăng nhập, nhận OTP, đặt lại mật khẩu, kết nối realtime có xác thực, ảnh, bản đồ và lịch sử quyên góp. Tránh tạo yêu cầu SOS, thanh toán hay nhắn tin thật để thử.
2. Trong GitHub → Settings → Secrets and variables → Actions → Variables, đổi `VITE_API_URL` sang `https://reliefconnect-api-jgiu.onrender.com/api`. Chạy **Deploy Frontend → Run workflow** từ nhánh đã có `mail-api`. Cấu hình được đóng gói lúc build. Không chạy lại bản cũ thiếu hàm gửi mail. Kiểm tra [build-info](https://hotrocuutro.site/build-info.json) và tên miền gọi API trong Network.
3. Trên kênh payOS của ReliefConnect, lưu lại URL webhook cũ, chuyển sang `https://reliefconnect-api-jgiu.onrender.com/api/donation/webhook`, kiểm tra bằng mẫu của payOS. Không thay kênh nếu dùng chung với sản phẩm khác. [Tài liệu payOS](https://payos.vn/docs/api/).
4. Sau khi khách đã dùng API mới, dừng riêng App Service `reliefconnect-api` và bật `Workers__Enabled=true` trên Render, chọn **Save and deploy**. Kiểm tra lại frontend, worker và API. Theo dõi cả lần truy cập sau khi máy ngủ. Nếu lỗi, khôi phục ngay theo mục bên dưới.
5. Chỉ sau khi kiểm tra đạt, xác minh không có ứng dụng khác dùng `reliefconnect-plan`. Xoá riêng App Service cũ, rồi xoá plan B1 nếu còn. Kiểm tra plan đã biến mất trong Azure. Dừng app vẫn tốn phí. Giữ nguyên resource group, Static Web App, DNS và Supabase. Khi chốt chuyển, ngừng workflow triển khai backend Azure cũ trước tag mới và đưa thay đổi vào nhánh phát hành.

## Quay lại Azure khi B1 còn tồn tại

Tắt workers trên Render, triển khai lại, bật App Service Azure. Khôi phục URL webhook đã ghi lại. Đặt `VITE_API_URL` về `https://reliefconnect-api.azurewebsites.net/api`, build lại frontend cùng nhánh và xác nhận Network. App Service cũ dùng bộ biến Smtp riêng, cần cập nhật mật khẩu ứng dụng tương ứng nếu đã hết hiệu lực. Không dùng rollback code để hoàn tác dữ liệu Supabase.
