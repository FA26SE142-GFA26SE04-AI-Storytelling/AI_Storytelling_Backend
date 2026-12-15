# Nâng cấu hình task Fargate của Core API cho buổi demo

Ngày: 2026-12-07 · Trạng thái: người dùng đã duyệt ("Làm đi")

## Lý do

Prod (task def rev 28) chạy **0.25 vCPU / 1 GB** ARM64, một task. Task này gồm API, sidecar cloudflared và worker sinh media (`AI__MediaGeneration__WorkerEnabled=true`).

Số liệu CloudWatch 14 ngày (đến 2026-12-07):

- CPU ECS trung bình ~8%, nhưng **ngày nào cũng có lúc chạm 100%** (đỉnh 106%). RAM cao nhất 58%.
- RDS db.t4g.micro: CPU ~4%, CPU credit luôn đầy (288). DB không phải nút thắt.
- Log cloudflared 7 ngày: hàng chục lỗi `Incoming request ended abruptly: context canceled`. Các endpoint bị nhiều nhất: `ai-generation/capacity`, `stories/{id}/media/package`, `PublicStoryReview/{id}`, `CreatorStatistics/reading`. Ví dụ 2026-12-03 09:09 UTC: các request bị hủy trùng với lúc CPU ở 100% liên tục 09:07–09:09 UTC.

Kết luận: 0.25 vCPU không đủ khi worker media chạy, nên request thường phải xếp hàng và client bỏ đi.

## Mục tiêu

- Task definition Core API dùng **1 vCPU (1024) / 2 GB (2048)**, vẫn ARM64 / Linux.
- Deploy bằng `cdk deploy` từ `main`, không downtime (giữ MinHealthy 100 / MaxHealthy 200).

## Không làm

- Không nâng RDS.
- Không bật autoscaling, không tăng DesiredCount.
- Không đổi cấu hình container, health check, env hay secrets.

## Phản mục tiêu

- Không sửa `AppSecrets` trong CDK (sửa sẽ làm secret bị sinh lại).
- Không đăng ký task definition bằng tay qua CLI (gây drift với CloudFormation).

## Thay đổi

| File | Thay đổi |
|---|---|
| `infra/aws-cdk/src/StoryPlatformCoreStack.cs` | `ApiTaskDefinition`: `Cpu = 256 → 1024`, `MemoryLimitMiB = 1024 → 2048`. Thêm comment ngắn ghi lý do (demo, CPU chạm 100%) và rằng có thể hạ lại 256/1024 sau demo. |
| `infra/aws-cdk/test/StoryPlatformCoreStackTests.cs` | `Stack_CreatesApiTaskDefinitionWithArm64AndCorrectSizing`: kỳ vọng `"Cpu" = "1024"`, `"Memory" = "2048"`. |

1024 CPU đi với 2048 MiB là tổ hợp hợp lệ của Fargate (1 vCPU cho phép 2–8 GB).

## Test

- Sửa kỳ vọng của test sizing như bảng trên. Chạy trước khi sửa code để thấy fail, sau khi sửa thì pass.
- `dotnet test` trong `infra/aws-cdk/test` phải pass toàn bộ.

## Triển khai (Claude, sau review)

1. `npx cdk diff --profile storyplatform` từ `infra/aws-cdk` trên `main`. Kỳ vọng thấy đổi `Cpu` / `Memory` của task definition. Nếu thấy thêm `TUNNEL_TRANSPORT_PROTOCOL=http2` cho cloudflared thì cũng chấp nhận: code đã có từ trước nhưng prod rev 28 chưa nhận được.
2. `npx cdk deploy --profile storyplatform --require-approval broadening`.
3. Kiểm chứng: service chạy task def mới (1024/2048), `runningCount = 1`, `https://api.taletale.site/health` trả 200.

## Chi phí

Giá Fargate ARM ap-southeast-1: $0.04045/vCPU-giờ + $0.00442/GB-giờ.

- Hiện tại 0.25 vCPU / 1 GB: ~$0.35/ngày.
- Sau khi nâng 1 vCPU / 2 GB: ~$1.18/ngày (~$36/tháng).

Sau demo có thể hạ lại bằng cách đổi lại hai số này rồi `cdk deploy`.

## Tài liệu

Không cần sửa RUNBOOK. Spec này là ghi chép của thay đổi.

## Cập nhật 2026-12-15: hạ lại 0.25 vCPU / 1 GB

Người dùng yêu cầu hạ server về 0.25 vCPU (demo đã xong, tiết kiệm credit).

| File | Thay đổi |
|---|---|
| `infra/aws-cdk/src/StoryPlatformCoreStack.cs` | `ApiTaskDefinition`: `Cpu = 1024 → 256`, `MemoryLimitMiB = 2048 → 1024`. Thay comment demo bằng comment ngắn: 0.25 vCPU / 1 GB để tiết kiệm; từng chạm 100% CPU khi worker media chạy, nâng lên 1024/2048 nếu cần. |
| `infra/aws-cdk/test/StoryPlatformCoreStackTests.cs` | Test sizing kỳ vọng `"Cpu" = "256"`, `"Memory" = "1024"`. |

256 CPU + 1024 MiB là tổ hợp hợp lệ của Fargate. Rủi ro đã biết: CPU có thể lại chạm 100% lúc worker media chạy (xem mục Lý do). Triển khai: `cdk diff` rồi `cdk deploy --require-approval broadening`, kiểm chứng như trên. Chi phí về lại ~$0.35/ngày.
