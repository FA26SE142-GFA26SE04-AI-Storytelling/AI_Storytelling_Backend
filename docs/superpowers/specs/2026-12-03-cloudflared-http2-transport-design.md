# Chuyển cloudflared sidecar sang giao thức HTTP/2 — Design

Ngày: 2026-12-03
Phạm vi: `infra/aws-cdk` (CDK stack của Core API) và `infra/aws-cdk/RUNBOOK.md`.

## 1. Lý do

Run [Deploy Core API #47089727489](https://github.com/FA26SE142-GFA26SE04-AI-Storytelling/AI_Storytelling_Backend/actions/runs/47089727489)
(merge PR #268, 2026-12-03 ~17:48 giờ VN) fail ở bước `Check the public health endpoint`. Từ khoảng 17:57,
`https://api.taletale.site/health` trả 502, sau đó 530.

Kết quả điều tra (AWS profile `storyplatform`, log group `/ecs/storyplatform-core-api`):

- `ApiContainer` khởi động bình thường (bind `http://+:8080`, không có exception), sau đó dừng với exit code 0 vì ECS dừng task.
- `CloudflaredContainer` (`cloudflare/cloudflared:2026.9.3`, `tunnel run`, `TUNNEL_TOKEN` từ AppSecrets) thoát với exit code 1
  khoảng 6 giây sau khi khởi động. Container này là essential nên cả task bị dừng theo. ECS khởi động lại liên tục
  (các task `8df3…`, `1289…`, `e158…`, `0ce1…`, `7c05…`, `42a2…`), lần nào cũng gặp cùng lỗi:
  ```
  ERR Register tunnel error from server side error="context deadline exceeded" ... protocol quic
  ERR initial tunnel connection failed error="control stream error: context deadline exceeded"
  ```
  Trước đó task `1289…` còn ghi được `failed to accept QUIC stream: Application error 0x0 (remote)`.
- Task của lần deploy trước (`5f964…`, 16:56) dùng **cùng image, cùng tunnel `d4b2475e…`, cùng token**, và đăng ký được 4 kết nối
  QUIC (sin24/sin08/sin23/sin16). Code, token và tunnel không đổi, nên nguyên nhân nằm ở đường QUIC (UDP 7844)
  giữa Fargate và edge Cloudflare Singapore, không nằm ở code API.

Hiện cloudflared chạy với giao thức mặc định (`auto`, log ghi `Initial protocol quic`). Thực tế quan sát được: khi lần
kết nối đầu tiên thất bại (`initial tunnel connection failed`), cloudflared không thử lại bằng HTTP/2 mà thoát ngay. Task vì thế
chết lặp đi lặp lại và cả production mất truy cập.

## 2. Mục tiêu / Không làm / Phản mục tiêu

**Mục tiêu**
- Ép cloudflared sidecar dùng HTTP/2 (TCP 7844) thay vì QUIC, để tunnel vẫn kết nối được khi QUIC/UDP tới edge bị lỗi.
- Cố định thay đổi này trong CDK, có test, để lần `cdk deploy` sau không quay lại QUIC.
- Ghi vào RUNBOOK cách nhận ra lỗi này và cách đổi giao thức.

**Không làm**
- Không đổi image cloudflared, token, tunnel, public hostname hay cấu hình Cloudflare dashboard.
- Không sửa code API, workflow `deploy-core-api.yml` hay bước health check.
- Không thêm ALB hay đường vào dự phòng.
- Không tự động hoá `cdk deploy` trong workflow (workflow hiện cố ý không chạy CDK).

**Phản mục tiêu** (không được xảy ra)
- Không làm đổi hay tạo lại secret `storyplatform/core/app-secrets`. `TUNNEL_TOKEN` vẫn lấy từ khóa `CloudflareTunnelToken` như cũ.
- Không mở inbound rule nào cho task security group (HTTP/2 vẫn là kết nối đi ra).
- Không đổi thứ tự khởi động: cloudflared vẫn chờ `ApiContainer` HEALTHY.

## 3. Phương án đã chọn

Thêm biến môi trường `TUNNEL_TRANSPORT_PROTOCOL=http2` cho `CloudflaredContainer` trong
`StoryPlatformCoreStack`. Đây là biến môi trường tương ứng cờ `--protocol` của `cloudflared tunnel`. Các giá trị hợp lệ là
`auto` | `http2` | `quic`.

Đặt giá trị trong một hằng `public const string CloudflaredTransportProtocol = "http2";` ngay cạnh `CloudflaredImage`,
để test và RUNBOOK cùng tham chiếu một chỗ.

Các phương án đã loại:
- *Thêm `--protocol http2` vào `Command`*: kết quả như nhau nhưng phải đổi `Command` đang được test khớp chính xác
  (`["tunnel","run"]`). Dùng env dễ đọc hơn và không đụng tới entrypoint.
- *Hạ hoặc nâng phiên bản cloudflared*: không có bằng chứng lỗi do phiên bản, vì cùng bản 2026.9.3 vẫn chạy tốt 1 giờ trước.
- *Sửa task definition tay bằng AWS CLI*: làm lệch trạng thái so với CDK, lần `cdk deploy` sau sẽ ghi đè mất. Chỉ dùng
  làm cứu cháy nếu người dùng chấp nhận (xem mục 8).

Đánh đổi: HTTP/2 qua TCP có độ trễ kết nối cao hơn QUIC một chút. Với lưu lượng hiện tại (một task, API REST) thì không đáng kể.
Khi cần quay lại QUIC thì chỉ đổi hằng số rồi chạy `cdk deploy`.

## 4. Quy tắc

- `CloudflaredContainer` có `Environment` chứa đúng khóa `TUNNEL_TRANSPORT_PROTOCOL` với giá trị `CloudflaredTransportProtocol` (`"http2"`).
- `Secrets` của container giữ nguyên: chỉ có `TUNNEL_TOKEN`.
- `Image`, `Command`, `Essential`, `DependsOn`, `Logging` giữ nguyên.
- `ApiContainer` và các tài nguyên khác không đổi. `cdk diff` chỉ được cho thấy thay đổi ở `AWS::ECS::TaskDefinition`
  (thêm env cho container cloudflared), cùng các thay đổi kéo theo tất yếu (revision mới của task definition, service trỏ sang revision đó).

## 5. File cần sửa

| File | Thay đổi |
|---|---|
| `infra/aws-cdk/src/StoryPlatformCoreStack.cs` | Thêm hằng `CloudflaredTransportProtocol`. Thêm `Environment = { ["TUNNEL_TRANSPORT_PROTOCOL"] = CloudflaredTransportProtocol }` vào `ContainerDefinitionOptions` của `CloudflaredContainer` (khoảng dòng 431–442). Cập nhật comment ngắn giải thích vì sao ép HTTP/2. |
| `infra/aws-cdk/test/StoryPlatformCoreStackTests.cs` | Mở rộng test `Stack_RunsPinnedCloudflaredSidecarWithTokenFromAppSecrets_AfterApiIsHealthy` (hoặc thêm một test riêng) theo mục 7. |
| `infra/aws-cdk/RUNBOOK.md` | Claude cập nhật (tài liệu): mục "Cloudflare Tunnel" và "Troubleshooting" theo mục 9. |

Không tạo file mới ngoài spec này.

## 6. Trường hợp biên

- **QUIC hồi phục sau này**: HTTP/2 vẫn chạy. Muốn quay về QUIC thì đổi hằng số rồi chạy `cdk deploy`.
- **Cả TCP 7844 cũng bị chặn hoặc edge sập hẳn**: HTTP/2 cũng không cứu được. Log sẽ vẫn có `initial tunnel connection failed`.
  Lúc đó cần xem cloudflarestatus.com hoặc liên hệ Cloudflare, và ghi rõ trong RUNBOOK.
- **Rolling deploy**: task cũ (nếu còn sống) dùng QUIC, task mới dùng HTTP/2. Cloudflare chấp nhận các connector khác giao
  thức trên cùng một tunnel, nên không gián đoạn.
- **Giá trị env sai chính tả**: cloudflared sẽ báo lỗi cờ và thoát ngay. Test khớp giá trị chính xác `"http2"` để tránh trường hợp này.

## 7. Test cần viết

Dự án test: `infra/aws-cdk/test/StoryPlatform.Infra.Tests.csproj` (assert trên template synth).

1. Trong `ContainerDefinitions`, phần tử `Name = "CloudflaredContainer"` có
   `Environment` chứa `{ Name = "TUNNEL_TRANSPORT_PROTOCOL", Value = "http2" }` (dùng `Match.ArrayWith` + `Match.ObjectLike`).
2. `StoryPlatformCoreStack.CloudflaredTransportProtocol == "http2"`.
3. Các assert sẵn có của test cloudflared (Image, Command `["tunnel","run"]`, Essential, DependsOn HEALTHY, Secrets
   chỉ `TUNNEL_TOKEN`) vẫn pass mà không sửa kỳ vọng.
4. Viết test trước, chạy cho thấy fail, rồi mới sửa stack.

Lệnh:
```
dotnet test infra/aws-cdk/test/StoryPlatform.Infra.Tests.csproj
```
Toàn bộ test hiện có của dự án này phải pass. Không sửa kỳ vọng của test cũ.

## 8. Triển khai (người dùng tự chạy, Claude/Codex không chạy)

Workflow Deploy Core API **không** chạy `cdk deploy`, nên sau khi merge phải deploy CDK bằng tay:

```powershell
cd infra/aws-cdk
cdk diff --profile storyplatform
cdk deploy --profile storyplatform
```

Kiểm tra sau deploy:
- Log stream `cloudflared/CloudflaredContainer/<task>` có `Registered tunnel connection ... protocol=http2`.
- `curl https://api.taletale.site/health` trả 200.
- Tunnel trên Cloudflare Zero Trust hiện *Healthy*.

**Cứu cháy trước khi merge** (tùy người dùng quyết định): có thể đăng ký tạm một revision task definition có env
trên bằng AWS CLI rồi `update-service`. Cách này lệch với CDK cho tới lần `cdk deploy` theo spec này. Spec không yêu cầu làm.

## 9. Tài liệu cần cập nhật

`infra/aws-cdk/RUNBOOK.md`, mục "Cloudflare Tunnel (public entry point)":
- Ghi rằng sidecar chạy với `TUNNEL_TRANSPORT_PROTOCOL=http2` (hằng `CloudflaredTransportProtocol`) và lý do (sự cố QUIC ngày 2026-12-03).
- Troubleshooting: lỗi 530 kèm log cloudflared `Register tunnel error from server side ... context deadline exceeded` /
  `initial tunnel connection failed` nghĩa là connector không đăng ký được với edge. Cần kiểm cloudflarestatus.com, rồi thử đổi giao thức
  (`http2` ↔ `quic`) bằng hằng số và chạy `cdk deploy`.

## 10. Ràng buộc

- Code (`.cs`) do Codex sửa theo spec này. RUNBOOK do Claude viết.
- Không đọc, in hay chép giá trị secret (`CloudflareTunnelToken`, AppSecrets).
- Không commit, push hay chạy `cdk deploy`. Người dùng tự làm.
