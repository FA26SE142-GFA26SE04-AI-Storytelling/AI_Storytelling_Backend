# Đồng bộ cấu hình prod với appsettings mới (2026-12-21)

Trạng thái: **chờ duyệt**. Chưa sửa CDK, chưa deploy.

## 1. Lý do

Nhóm có `appsettings.json` và `appsettings.Development.json` mới. Core API trên prod không đọc hai file này: chúng nằm trong `.gitignore` nên không có trong image. Prod lấy cấu hình từ:

1. biến môi trường và secret trong `infra/aws-cdk/src/StoryPlatformCoreStack.cs`;
2. giá trị mặc định trong các lớp `*Options` khi không có biến môi trường.

Vì vậy "cập nhật appsettings cho prod" nghĩa là thêm biến môi trường vào CDK rồi chạy `cdk deploy`. Workflow Deploy Core API không chạy `cdk deploy`.

## 2. Mục tiêu / không làm / phản mục tiêu

- **Mục tiêu:** prod có các giá trị mới phù hợp với prod mà hiện còn thiếu.
- **Không làm:** đổi secret, đổi kho media, đổi database, sửa AI API trên Cloud Run, sửa code ứng dụng.
- **Phản mục tiêu:** chép nguyên giá trị dev lên prod; nới lỏng kiểm duyệt nội dung cho trẻ.

## 3. Phương án

Thêm các biến sau vào khối `if (mediaWorkerEnabled)`. Giá trị là hằng số, không thêm context mới.

| Biến môi trường | Prod hiện tại (mặc định code) | Giá trị mới | Tác dụng |
|---|---|---|---|
| `AI__ImageGeneration__FallbackLocations__0` | trống | `us` | Có thêm khu vực vẽ tranh khi hết lượt |
| `AI__ImageGeneration__FallbackLocations__1` | trống | `eu` | Như trên |
| `AI__MediaGeneration__Images__QuotaRetryMaxDelaySeconds` | 120 | `30` | Chờ ngắn hơn sau lỗi 429 |
| `AI__MediaGeneration__EnableNarrationPreview` | false | `true` | Nghe thử giọng kể diễn cảm |
| `AI__MediaGeneration__EnableAiNarrationDirector` | false | `true` | Gemini viết chỉ dẫn cho bản nghe thử |
| `AI__MediaGeneration__EnableStorytellingAudio` | false | `true` | Mở mục soạn "Hội thoại cùng người kể" |
| `AI__MediaGeneration__EnableAiStorytellingResponses` | false | `true` | Gemini soạn sẵn lời đáp, người tạo duyệt |
| `AI__StorytellingIntent__Model` | trống | `gemini-2.5-flash` | Trùng model mặc định của bước gợi ý dữ kiện |
| `AI__StorytellingIntent__ThinkingBudget` | không gửi | `0` | Tắt suy nghĩ ở bước gợi ý dữ kiện |

Khi dùng khu vực dự phòng, nội dung cảnh được xử lý tại `us` hoặc `eu`.

### Cần người dùng quyết định

`AI__StorytellingConversation__Enabled=true` mở phần hội thoại cho **trẻ** trên prod. Chú thích trong `StorytellingConversationDtos.cs` yêu cầu chỉ bật ở môi trường thử nghiệm cho tới khi Gate 0 được nghiệm thu. **Mặc định của spec: không bật.** Khi đó người tạo soạn được gói hội thoại nhưng trẻ chưa dùng được.

## 4. Giá trị trong file mới không đưa lên prod

| Cấu hình | File mới | Giữ trên prod | Lý do |
|---|---|---|---|
| `StorytellingIntent:LiveGenerativeAiEnabled` | true | không đặt (false) | Chú thích trong `StorytellingIntentOptions.cs`: điều khoản Google cấm dùng trong ứng dụng hướng tới người dưới 18 tuổi nếu chưa có xác nhận bằng văn bản |
| `GrayZoneModeration` Warning / Block | 50 / 100 | 30 / 70 | Giá trị mới nới lỏng kiểm duyệt |
| `TTS:EnableWordTimings` | false | true | Giá trị mới làm mất mốc từng chữ |
| `ResendSettings` From | `onboarding@resend.dev` | `no-reply@taletale.site`, `MagicTales` | Địa chỉ mới là địa chỉ thử của Resend |
| `Supabase:Storage` | project khác | S3, và project Supabase hiện có | File mới trỏ sang project khác |
| `Database:RunMigrationsOnStartup` | false | không đặt (true) | Prod tự chạy migration khi khởi động |
| `FixMigrationHistory:RunOnStartup` | true | false | Chỉ dùng một lần khi cần sửa lịch sử |
| `Logging`, `MediaGeneration:LogLevel` | Information/Debug, Full | Warning, Summary | Mức log của dev |
| Connection string, JWT, Resend key, `BaseUrl`, `CredentialsPath` | giá trị local | Secrets Manager / CDK | Giá trị local |

Các khóa còn lại trong hai file đã trùng với prod hoặc mặc định trong code.

## 5. File cần sửa

- `infra/aws-cdk/src/StoryPlatformCoreStack.cs`
- `infra/aws-cdk/test/StoryPlatformCoreStackTests.cs`
- `infra/aws-cdk/RUNBOOK.md` (Claude viết)

Làm trên nhánh tạo từ `origin/main` mới nhất. Nhánh `fix/payment-untracked-transfers` đang chậm hơn main 10 commit.

## 6. Test

1. Mở rộng `Stack_WithMediaWorkerEnabled_TurnsOnTheWorkerOnVertex`: có đủ chín biến với đúng giá trị.
2. Cùng test: không có `AI__StorytellingIntent__LiveGenerativeAiEnabled` và `AI__StorytellingConversation__Enabled`.
3. Test khi worker tắt: không có `AI__ImageGeneration__` và `AI__StorytellingIntent__`.
4. Test ngưỡng kiểm duyệt 30 / 70 hiện có vẫn pass, không sửa.

Lệnh: `dotnet test infra/aws-cdk/test/StoryPlatform.Infra.Tests.csproj`.

## 7. Triển khai và kiểm chứng

1. `npx cdk diff --profile storyplatform`: chỉ được đổi task definition và service. Có thay đổi khác thì dừng.
2. Người dùng đồng ý rồi mới chạy `npx cdk deploy --profile storyplatform --require-approval broadening`.
3. Kiểm tra ECS chạy ổn định, `/health` trả 200, task definition có đủ biến.
4. Tạo thử tranh và bản nghe thử trên một truyện thử.

Quay lại: `aws ecs update-service` về task definition revision 30, rồi hoàn tác thay đổi CDK.

## 8. Trường hợp biên

- `us` hoặc `eu` không có model vẽ tranh: xem log khi thử; bỏ khu vực đó nếu trả 404.
- Các cờ mới làm tăng số lần gọi Gemini và chi phí.
- Task prod có 0,25 vCPU: theo dõi CPU khi nhiều người soạn gói hội thoại cùng lúc.
