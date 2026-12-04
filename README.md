# Rostek Industrial Gateway

Rostek Industrial Gateway là ứng dụng gateway cấu hình local cho các máy công nghiệp trong nhà máy. Mục tiêu của phiên bản hiện tại là quản lý cấu hình máy, template signal, apply cấu hình vào runtime, đọc dữ liệu thử từ thiết bị và hiển thị trạng thái vận hành trên dashboard.

## Công nghệ chính

- C# / .NET 10
- ASP.NET Core Razor Pages
- EF Core + SQLite cho cấu hình local
- Modular Monolith theo Clean Architecture, Ports and Adapters và DDD-lite
- Runtime đọc máy chạy trong RAM bằng immutable active configuration
- Modbus TCP và OPC UA runtime thử nghiệm

## Kiến trúc tổng quan

Solution được chia thành các project chính:

- `Rostek.Gateway.Host`: web host Razor Pages, API, background services và composition root.
- `Rostek.Gateway.Application`: application services, validation, dashboard, apply/version/rollback logic.
- `Rostek.Gateway.Domain`: entity và enum nghiệp vụ cấu hình gateway.
- `Rostek.Gateway.Infrastructure`: EF Core, SQLite persistence, migration và repository implementation.
- `Rostek.Gateway.Runtime`: runtime đọc máy, machine manager, Modbus TCP, OPC UA, value store trong RAM.
- `Rostek.Gateway.Contracts`: DTO và runtime contracts dùng để giữ dependency direction rõ ràng.

Chiều dependency chính:

```text
Host -> Application
Infrastructure -> Application / Domain / Contracts
Runtime -> Domain / Contracts
Application -> Domain / Contracts
```

Business logic không đặt trong Razor PageModel. PageModel chỉ nhận input, gọi Application service và trả view/result.

## Dữ liệu cấu hình

SQLite là nguồn cấu hình local chính. Cấu hình gồm:

- Machine Group
- Machine Template
- Template Signal
- Machine
- Machine Connection
- Signal Override
- Configuration Version
- Audit Log

Ứng dụng hỗ trợ draft, validate, apply, version history và rollback. Khi apply thành công, runtime nhận active configuration mới trong RAM và chỉ reload những máy bị thay đổi.

Đường dẫn dữ liệu mặc định:

```text
Windows: C:\Users\<user>\.gateway\data\config.db
Linux: /home/<user>/.gateway/data/config.db
```

## Runtime hiện tại

Runtime hiện có:

- Fake machine runtime để kiểm thử apply/reload.
- Modbus TCP runtime dùng NModbus, có request timeout, retry và reconnect backoff.
- OPC UA runtime thử nghiệm, hỗ trợ anonymous/no-security endpoint.
- Dashboard hiển thị trạng thái máy, trạng thái kết nối và các signal value mới nhất đang đọc được.

Dashboard đọc latest values từ RAM, không query trực tiếp database cho dữ liệu runtime realtime.

## Chạy ứng dụng

Trên Windows trong workspace hiện tại:

```powershell
cd E:\Rostek\CuuLong
$env:DOTNET_ROOT=(Resolve-Path .\.dotnet).Path
$env:PATH="$env:DOTNET_ROOT;$env:PATH"
.\.dotnet\dotnet run --project src\Rostek.Gateway.Host --urls http://0.0.0.0:8080
```

Mở trình duyệt:

```text
http://localhost:8080
```

Dừng app bằng `Ctrl+C` trong terminal đang chạy app.

## Lập lịch tạo session sản xuất

Mở **Lịch session** trên thanh điều hướng để tạo lịch một lần hoặc lịch lặp theo ngày trong tuần. Mỗi lịch áp dụng cho một/nhiều máy được chọn, hoặc **Tất cả máy đang bật**. Chế độ tất cả tự bao gồm máy được thêm sau này. Thời gian nhập và hiển thị là giờ Việt Nam (UTC+7).

Đến giờ, Gateway chốt session hiện tại của từng lệnh MES đang chạy rồi mở session mới, giữ nguyên lệnh, sản phẩm và metadata. Lệnh chạy thử `TEST_ORDER` không được chuyển; máy không có lệnh MES được ghi nhận bỏ qua. Session do lịch tạo có ID `SCH-<GUID>`; API `start`, `pause`, `stop` giữ nguyên contract.

Gateway kiểm tra lịch mỗi giây kể cả khi đồng bộ MES bị tắt. Sau thời gian ngừng hoạt động, Gateway chạy bù lượt gần nhất cho mỗi máy, bắt đầu session tại thời điểm thực hiện thực tế. Các lịch chồng lấn được gộp trên từng máy. Kết quả, retry và danh sách máy của mỗi lượt được lưu trong `oee.db`; restart không tạo lại session cho máy đã thành công. Máy lỗi được thử tối đa ba lần, cách nhau năm giây; các máy còn lại tiếp tục thực hiện.

Trang **Lịch sử** hiển thị 100 lượt gần nhất và chi tiết từng máy. Sửa/tắt/xóa lịch hủy các máy còn chờ trong lượt cũ; bật lại tính lần tiếp theo từ hiện tại. Lịch một lần đã qua giờ cần sửa sang thời điểm tương lai trước khi bật lại. Xóa lịch giữ lại lịch sử. Chỉ chạy một tiến trình Gateway trên mỗi bộ database.

## Build và test

```powershell
.\.dotnet\dotnet build Rostek.Gateway.sln
.\.dotnet\dotnet test Rostek.Gateway.sln --no-build
```

### Build và chạy trên Ubuntu server

Từ thư mục repository:

```bash
chmod +x scripts/build-server.sh scripts/run-server.sh
./scripts/build-server.sh
./scripts/run-server.sh
```

Script build chạy restore, build, test và publish vào `deploy/releases/<timestamp>`, sau đó cập nhật `deploy/current`. Dùng `RUN_TESTS=0` nếu cần bỏ qua test trong một lần build:

```bash
RUN_TESTS=0 ./scripts/build-server.sh
```

Script run chạy foreground; nhấn `Ctrl+C` để dừng. Cấu hình và SQLite tiếp tục nằm trong `~/.gateway`. Có thể override vị trí bằng biến môi trường:

```bash
ROSTEK_GATEWAY_HOME=/home/rostek/.gateway ./scripts/run-server.sh
```

### Chạy tự động bằng systemd

Sau khi build thành công, cài service một lần:

```bash
chmod +x scripts/install-systemd.sh
./scripts/install-systemd.sh
sudo systemctl start rostek-gateway
```

Các lệnh vận hành thường dùng:

```bash
sudo systemctl status rostek-gateway
sudo systemctl restart rostek-gateway
sudo systemctl stop rostek-gateway
sudo journalctl -u rostek-gateway -f
```

Service được enable để tự khởi động cùng Ubuntu. Sau khi chạy lại `build-server.sh`, dùng `sudo systemctl restart rostek-gateway` để chuyển sang release mới trong `deploy/current`.

## Ghi chú vận hành

- SQLite chỉ dùng local, không đặt file database trên network share.
- Secret không được lưu trong snapshot JSON.
- PostgreSQL remote cho dữ liệu sample/history OEE đang là hướng mở rộng tiếp theo, chưa thay thế SQLite config.
- OPC UA security nâng cao, Modbus RTU, telemetry pipeline và OEE aggregation chưa phải phạm vi hoàn chỉnh của phiên bản hiện tại.
