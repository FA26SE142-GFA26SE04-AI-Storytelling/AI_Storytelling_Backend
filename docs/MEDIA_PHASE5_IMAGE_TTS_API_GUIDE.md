# Phase 5: Image/TTS độc lập và tạo lại media

## Quy trình

Người dùng vẫn yêu cầu tạo cả gói qua luồng xác nhận nội dung hiện tại. Coordinator chuẩn bị context, scenes, beats và segments rồi tạo hai job con. Image và TTS worker có DbContext, lease, token và lịch retry riêng. Lỗi một nhánh không ngăn nhánh còn lại hoàn tất.

Khi retry, nhánh lỗi chỉ được đưa lại vào hàng chờ trong transaction hoàn tất preparation của coordinator. Nhánh đã hoàn tất được giữ nguyên. Worker gặp job cha đang chờ hoặc đang chuẩn bị sẽ để job con chờ, không hủy job chỉ vì coordinator chưa sẵn sàng.

`MediaProcessing` → đủ media hợp lệ → `MediaReview` → người dùng xác nhận gói → `Ready`.

Creator vẫn gửi Moderator duyệt trước khi công khai; Parent vẫn xác nhận giao cho trẻ. Parent chỉ văn bản không tự phát sinh AI.

## Progress và package

Tiếp tục dùng `GET /api/v1/stories/{storyId}/media/progress` và `/package`, với tài khoản Parent/ContentCreator có quyền truy cập truyện.

Progress giữ các trường cũ, bổ sung `images` và `audio`:

```json
{
  "status": "Pending",
  "requiredCount": 5,
  "readyCount": 3,
  "errorCode": "GEMINI_IMAGE_HTTP_429",
  "nextRetryAt": "2026-10-23T08:00:15Z"
}
```

`Preparing` nghĩa là cấu trúc chưa được chuẩn bị xong; số lượng bằng 0 lúc này không có nghĩa hoàn tất. Lỗi nhánh có thể xuất hiện trong khi `jobStatus` tổng vẫn `Processing`. Khi hai nhánh đã kết thúc mà còn lỗi, job tổng chuyển `Failed`. Gọi API retry sau trạng thái này; không tự gửi retry khi còn đang backoff.

Package bổ sung `replacements`, mỗi item gồm `candidateAssetId`, `previousAssetId`, `type`, `targetId` và `status` (`Generating`, `Failed`, `Applied`, `Kept`). `targetId` là beat ID với Illustration, segment ID với TtsAudio. Các URL xem trước vẫn nằm trên media current, được ký có thời hạn; ứng viên chưa đạt không được đưa vào danh sách media sử dụng.

Số lượng ready tính asset current. Khi đang thay một ảnh cũ đã đạt, readyCount vẫn có thể bằng requiredCount: cần đọc trạng thái job/replacement và `isAwaitingConfirmation`, không suy khả năng confirm chỉ từ số lượng.

## Tạo lại một ảnh hoặc audio

- `POST /api/v1/stories/{storyId}/media/illustration-beats/{beatId}/regenerate`
- `POST /api/v1/stories/{storyId}/media/segments/{segmentId}/regenerate`

```json
{
  "operationId": "replace-image-001",
  "storyVersionId": 38,
  "packageRevision": 1,
  "expectedConfirmed": false
}
```

Các ID, revision và expectedConfirmed lấy từ package hiện tại. `operationId` bắt buộc, tối đa 100 ký tự, mới cho mỗi thao tác logic. Retry request mạng bằng cùng operationId và payload; backend replay, không tạo thêm ứng viên hay tăng revision lần nữa. Đổi payload phải dùng ID mới. Hai endpoint trả `202`, sau đó poll progress/package.

Backend tăng revision gói và hủy xác nhận cũ. Trong lúc sinh bản mới, ảnh/audio cũ tiếp tục current và vẫn xem được. File mới có đường dẫn riêng. Khi bản mới đạt kiểm tra, backend đổi current trong một transaction; bản cũ được giữ trong lịch sử. Chỉ nhánh và target được chọn cần gọi lại provider. Không tạo StoryVersion mới.

Chỉ cho một yêu cầu regenerate hoạt động trên mỗi gói. Không regenerate bản chưa hoàn tất; dùng retry cho lần sinh ban đầu bị lỗi. Gói chờ Moderator/đã phát hành hoặc Parent đã giao tiếp tục chịu quy tắc khóa hiện có.

## Khi tạo lại thất bại

Giữ ảnh/audio cũ. Người dùng có hai lựa chọn:

1. `POST /api/v1/stories/{storyId}/media/retry`: queue lại phần lỗi/chưa hoàn tất, không tăng revision, không tạo lại media đã đạt.
   - `POST /api/v1/stories/{storyId}/media/listening-interactions/{interactionId}/skip`: bỏ hẳn một tương tác lúc nghe có tranh / âm thanh đã dừng vì lỗi (`listeningIssues[].canSkip = true`), phần còn lại của gói chạy tiếp. 409 `LISTENING_INTERACTION_REQUIRED` khi đó là tương tác cuối của độ tuổi, `LISTENING_INTERACTION_NOT_STUCK` khi tương tác không lỗi.
   - `media/progress` có thêm `listening` (số ảnh / âm thanh tương tác đã xong) và `images.waitingCount`, `waitingSince`, `stopsWaitingAt` khi dịch vụ vẽ quá tải. Quá tải liên tục quá `AI:MediaGeneration:Images:MaxProviderWaitMinutes` (mặc định 30) thì ảnh dừng với mã `MEDIA_PROVIDER_WAIT_EXCEEDED`; bấm retry để thử lại.
2. `POST /api/v1/stories/{storyId}/media/replacements/{candidateAssetId}/keep-current`:

```json
{
  "operationId": "keep-image-001",
  "storyVersionId": 38,
  "packageRevision": 2
}
```

`candidateAssetId` lấy từ replacements của revision hiện tại. Keep-current chỉ nhận khi yêu cầu thay thế đã thất bại và không còn job đang chạy. Trả `200` cùng progress; chỉ quay lại `MediaReview` nếu phần còn lại của gói đạt readiness. Thao tác này kết thúc yêu cầu thay thế, không khôi phục xác nhận cũ.

Sau khi thay thành công hoặc giữ bản cũ, gọi `POST /api/v1/stories/{storyId}/media/confirm` với `storyVersionId` và `packageRevision` mới. Chưa xử lý xong replacement thì confirm trả `409`.

## Lỗi và kiểm thử Swagger

- `MEDIA_OPERATION_ID_REQUIRED`: thiếu/không hợp lệ operationId; API validation có thể trả 400 trước service.
- `MEDIA_OPERATION_ID_CONFLICT`: operationId đã dùng với payload/actor/version khác.
- `STALE_MEDIA_PACKAGE`: phiên bản, revision hoặc expectedConfirmed không còn khớp.
- `MEDIA_JOB_ACTIVE`: còn công việc đang hoạt động.
- `MEDIA_REPLACEMENT_UNRESOLVED`: chưa kết thúc yêu cầu thay thế.
- `MEDIA_REPLACEMENT_NOT_FAILED`: candidate sai truyện/revision, đã xử lý hoặc chưa thất bại.
- `MEDIA_REGENERATION_NOT_ALLOWED`: chưa ở bước cho phép tạo lại.

Kiểm thử happy path: tạo gói → thấy ảnh/audio hoàn tất → confirm → regenerate một ảnh → ảnh cũ vẫn có trong package khi chờ → chỉ ảnh đó đổi assetId/URL → revision tăng → confirm lại.

Kiểm thử thất bại: gây lỗi provider bằng test double → audio vẫn hoàn tất nếu ảnh lỗi → sửa provider rồi retry; hoặc với regenerate thất bại chọn keep-current → ảnh cũ còn current → confirm revision mới. Không thay policy/consent để làm ca test qua.

## Cấu hình và triển khai

`AI:MediaGeneration:Images` và `Audio` có `Concurrency` (mặc định Image = 2, Audio = 1), `ProviderTimeoutSeconds` (120), `RateLimit` và `CircuitBreaker` riêng. Image concurrency là số tác vụ tranh mỗi tiến trình; mỗi vòng lặp tạo DI scope/DbContext riêng. `AI:MediaGeneration:MaxConcurrentImagesPerStory` mặc định 2, được kiểm tra dưới transaction/story lock trong database, kể cả khi chạy nhiều tiến trình. Cấu hình Images.Concurrency đã có trước vẫn được ưu tiên nếu có giá trị explicit. Shared HTTP rate limiter hiện có vẫn giới hạn tổng request HTTP. Cấu hình timeout của provider hiện hữu cũng được giữ; timeout hiệu lực không vượt giới hạn thấp hơn của transport/provider.

### Tác vụ từng tranh và đo thời gian

Nhánh Image tổng không gọi provider tuần tự cho toàn truyện. Coordinator tạo asset chờ và `MediaAssetGenerationTask` cho từng tranh cần xử lý, sau khi đã chuẩn bị context/scenes/beats. Mỗi tác vụ có claim token, lease và lịch retry riêng. Một tranh lỗi không chặn các tranh còn lại hoặc audio. Nhánh Image chỉ hoàn tất khi mọi tác vụ đã hoàn tất; gói vẫn cần readiness và xác nhận như trước. Retry không tạo thêm tác vụ cho cùng asset. Regenerate tạo candidate asset mới và tác vụ riêng, giữ file cũ đến khi đổi current thành công.

Progress `images` bổ sung `queuedCount`, `runningCount`, `failedCount`. `nextRetryAt` là lịch retry sớm nhất của tác vụ tranh đang chờ. Số lượng media ready vẫn tính theo asset current; không đồng nhất nó với số tác vụ hoàn tất.

Progress bổ sung `issues` để định vị từng lỗi bằng scene/asset/beat hoặc segment. `sceneIndex` từ 0, `itemNumber` từ 1 trong cảnh, có `status`, `errorCode`, `attemptCount`, `nextRetryAt`. UI Parent/Creator hiển thị tranh hoặc đoạn giọng đọc cụ thể; Parent có thể bấm chuyển cảnh. Mục Pending/Processing hiển thị đang chờ/đang thử lại. Khi chưa có scene/asset, chỉ hiển thị lỗi gói và nói rõ chưa xác định vị trí. Các trường này dùng dữ liệu có sẵn, không cần migration. Kiểm chứng: 176 backend tests; 5 frontend unit tests; browser fixture kiểm tra chọn cảnh, bỏ lỗi đã hoàn tất, theme sáng/tối. Browser fixture không chứng minh backend runtime đã cập nhật; cần build/restart Core để endpoint thật trả `issues`.

Log `Media stage` đo `ImageGeneration`, `ImageAlignment`, `ImageSafety`, `ImageUpload`, `TtsGeneration`, `AudioUpload`; log `Media timing` có queue/total milliseconds, task/story/version/revision/asset/attempt. Provider gate và HTTP limiter ghi thời gian chờ giới hạn request. Dùng logging scope để liên kết task với log provider; không ghi nội dung truyện hoặc credentials. Khi thử nghiệm hiệu năng, báo riêng tổng thời gian gói, thời gian đến ảnh đầu tiên, p50/p95 của từng công đoạn, số tranh, số lần gọi và tỷ lệ 429/retry trên cùng workload.

Từ 2026-12-18, khi rảnh các worker (outline, content, media, image, TTS) nghỉ tăng dần từ `IdleDelaySeconds` (2) lên tối đa `MaxIdleDelaySeconds` (30). Mỗi lần một `StoryGenerationJob` được lưu qua `ApplicationDbContext`, mọi worker được đánh thức ngay, nên job mới không phải chờ. Job chèn từ ngoài app hoặc job thử lại có hẹn giờ được nhận chậm nhất sau 30 giây. Chuỗi tạo bù của worker media (audio câu hướng dẫn, audio câu đố, khung đồ vật, mốc từng chữ), khi đã hết việc, chỉ kiểm lại sau `AI:MediaGeneration:BackfillIntervalSeconds` (120). Outline và content đặt `MaxIdleDelaySeconds` trong `AI:OutlineWorker` và `AI:ContentGenerationWorker`. Spec: `docs/superpowers/specs/2026-12-18-idle-worker-and-permission-cache-design.md`.

Từ 2026-12-21, chạy bù có điểm dừng để không trả tiền Google mãi cho mục không đạt. Audio đã nghe lại mà không căn được chữ được đánh dấu `media_assets.WordTimingUnavailable` và không nghe lại nữa; tạo lại audio thì tính từ đầu. Đồ vật không thấy trên cùng một tranh được hỏi tối đa 3 lần (`HotspotMisses`, `HotspotMissAssetId`): câu Đúng/Sai dừng hẳn, còn Tìm trong tranh hỏi lại mỗi 24 giờ vì thiếu khung thì gói media chưa đủ. Lỗi mạng, HTTP hoặc kho lưu trữ không tính là một lần. Đổi tên đồ vật, đổi câu trích hoặc thay tranh thì đếm lại từ đầu. Spec: `docs/superpowers/specs/2026-12-21-stop-endless-media-backfill-retries-design.md`.

`AI:MediaGeneration:ParallelImageEvaluation` mặc định true từ thay đổi tối ưu ngày 2026-10-26. Alignment và safety chạy đồng thời trên cùng ảnh bất biến, cùng cancellation/timeout; cả hai phải đạt trước upload. Các evaluator dùng request/response riêng và không truy cập DbContext. Có thể đặt false để quay về tuần tự; không giảm số tranh mặc định hoặc bỏ kiểm tra an toàn.

### Điều tiết 429 và nghiệm thu ngày 2026-10-26

Image provider gate dùng chung trong một tiến trình có thời gian nghỉ sau `GEMINI_IMAGE_HTTP_429`. Thời gian chờ tăng dần từ `Images.QuotaRetryBaseDelaySeconds` (15) đến `QuotaRetryMaxDelaySeconds` (120), cộng jitter; `Retry-After` lớn hơn luôn được giữ. Worker khác bị hoãn với `MEDIA_PROVIDER_COOLDOWN`, kể cả worker đã chờ token rate limiter trước khi 429 xảy ra. Một request thành công từ trước thời điểm 429 không xóa thời gian nghỉ mới.

Giữ nguyên concurrency mặc định Image = 2 và tối đa mỗi truyện = 2. Rate limit riêng Image mặc định 12 request/phút, burst 1; cấu hình explicit được ưu tiên. HTTP limiter chung vẫn áp dụng cho các request kiểm tra/chuẩn bị. Đây là mức khởi đầu cần đo, không phải thông số quota được provider cam kết. Cooldown trong bộ nhớ không đồng bộ giữa nhiều tiến trình; giới hạn task theo truyện trong database vẫn giữ nguyên.

Task bị chặn trước khi tạo ảnh không tiêu hao `MediaAsset.AttemptCount` hoặc `MediaAssetGenerationTask.AttemptNo`; scheduler giữ task Pending, tôn trọng lịch mở lại và thêm jitter. Nếu ảnh đã được tạo nhưng evaluator báo circuit mở, lượt tạo vẫn được tính để tránh tạo ảnh lặp vô hạn. 429 thật vẫn tiêu hao lượt thử theo giới hạn hiện tại. Ảnh Ready không được tạo lại. Log mới `Image retry scheduled` có deadline/lượt thử; `Media evaluation completed` có tổng thời gian hai evaluator và kết quả từng gate, liên kết story/task/asset, không ghi prompt, ảnh hoặc credentials.

Regression tests và phép đo kiểm soát chạy bằng unit test, với cùng dữ liệu và evaluator có độ trễ 200/100 ms. Lượt kiểm tra mở rộng sau khi hoàn thiện: 173 tests qua; 5 mẫu mỗi chế độ, trung bình khoảng 338 ms tuần tự và 226 ms song song cho xử lý một task. Đây là phép đo bằng test doubles, không phải mức tăng tốc Vertex AI. Không dùng test timing làm ngưỡng CI. Kết quả local: `.artifacts/media-optimization/results/media-optimization.trx`.

Đã thử đo trực tiếp bằng ảnh hiện có của Story 33, Version 49, Asset 28. Database ở transaction read-only, không tạo ảnh/upload/đổi trạng thái truyện. Tải ảnh thành công; lần gọi evaluator đầu hết thời gian chờ trước khi có cặp kết quả. Vì vậy chưa có benchmark provider thật hoặc bằng chứng tỷ lệ 429 thực tế đã giảm; chưa tăng concurrency. Công cụ lặp lại phép đo: [`tools/MediaEvaluationBenchmark`](../tools/MediaEvaluationBenchmark/README.md).

Sau khi build và khởi động lại Core, theo dõi log thời gian đến ảnh đầu tiên, tổng gói, tỷ lệ 429 và lượt thử trên cùng workload. Chỉ tăng concurrency từng mức khi có số đo cải thiện; rollback bằng `AI__MediaGeneration__ParallelImageEvaluation=false` và điều chỉnh `Images:RateLimit` qua cấu hình. Thay đổi này không cần migration hoặc đổi API frontend.

Schema tác vụ ảnh đã được gom cùng học liệu vào [`AddMediaAssetTasksAndLearningArtifactBatches`](../src/Core/StoryPlatform.Infrastructure/Migrations/20261023113952_AddMediaAssetTasksAndLearningArtifactBatches.cs), tạo `media_asset_generation_tasks`, FK/index/unique MediaAssetId. Đã cập nhật snapshot và database local `localhost:5432/AIStorytellingDB` ngày 2026-10-23; không cần tạo riêng migration `AddMediaAssetGenerationTasks`. Các môi trường khác cần áp dụng migration trước khi chạy worker mới. Các job Image đã chuẩn bị ở bản cũ được coordinator đối chiếu, tạo tác vụ còn thiếu và giữ media Ready; không chạy worker cũ/mới đồng thời.

Retry asset được scheduler quản lý; Image/TTS REST không cộng thêm retry transport. Giữ tối đa AssetMaxAttempts (mặc định 3) lần gọi cho một lượt thử. Retry có backoff/jitter, tôn trọng Retry-After. Circuit đang mở không tiêu tốn lượt gọi sinh nội dung. Retry chủ động mở lượt thử mới. Alignment/safety evaluator vẫn giữ pipeline kiểm tra riêng.

Migration [`SplitPhaseFiveMediaJobs`](../src/Core/StoryPlatform.Infrastructure/Migrations/20261023033058_SplitPhaseFiveMediaJobs.cs) đã có trong lịch sử database local được kiểm tra ngày 2026-10-23; các môi trường khác cần kiểm tra riêng. Migration thêm trường job và asset, thay index unique theo asset current, thêm FK/unique cho ứng viên chưa xử lý. `ReplacementResolvedAt` phân biệt ứng viên đã bị bỏ qua với ứng viên còn cần xử lý. Rollback bị chặn nếu đã có job con hoặc dữ liệu thay thế mà schema cũ không thể lưu đầy đủ.

Backfill asset cũ là current theo liên kết đang dùng; giữ RequestedPackageRevision NULL cho media cũ. Không tự chọn một bản nếu dữ liệu cũ có nhiều asset hợp lệ cùng target. Giữ revision và xác nhận gói cũ; không reset hoặc seed thay thế dữ liệu.

Dừng worker cũ, đợi request/lease kết thúc rồi mới áp dụng migration được cho phép và bật ba worker mới. Job cũ chưa hoàn tất sẽ chuẩn bị/tái sử dụng cấu trúc và media đã đạt để tạo hai nhánh còn thiếu. Không chạy hai phiên bản worker đồng thời. Chưa chạy runtime mới trên schema cũ.

### Vẽ chung một tấm rồi cắt (2026-12-23)

Vertex đếm số lần gọi, không đếm số ảnh, nên các ảnh cùng loại của một truyện được vẽ chung trong một lần gọi theo lưới 2x2 hoặc 3x3 rồi cắt ra (`ImageSheetProvider`). Tranh truyện và ảnh tương tác nằm ở hai tấm riêng. Từng ảnh vẫn được chấm an toàn riêng; tranh vẽ chung hoặc vẽ bằng model nhanh còn được chấm khớp nội dung, trừ lượt thử cuối. Ảnh bị loại được vẽ lại riêng.

Cấu hình `AI:ImageGeneration`:

- `UseSheets` (mặc định `true`): tắt thì mỗi ảnh một lần gọi như trước.
- `SheetGatherMilliseconds` (`700`): thời gian chờ thêm ảnh trước khi vẽ tấm chung.
- `SheetImageSize` (`2K`), `LargeSheetImageSize` (`4K`): cỡ tấm 2x2 và cỡ tấm 3x3 của tranh truyện.
- `FastModel` (`gemini-3.1-flash-lite-image`): vẽ ảnh lẻ và ảnh phải vẽ lại; để trống là tắt. Chỉ dùng với Vertex, chỉ có ở location `global`.

Cấu hình `AI:MediaGeneration`: `ImageEvaluationSecondCallMilliseconds` (`6000`, `0` là tắt) gửi thêm một lượt chấm y hệt khi lượt đầu bị treo và lấy kết quả về trước. `MaxConcurrentImagesPerStory` và `Images:Concurrency` cần đủ lớn (`24`) để cả truyện cùng chờ một tấm. `RateLimit` (`300`/phút, burst `40`) là nhịp chung của các lượt chấm.

Nếu mạng có quảng bá IPv6 nhưng IPv6 không ra được Internet, mỗi lần gọi Google chậm thêm hàng chục giây. Các profile trong `launchSettings.json` đã đặt `DOTNET_SYSTEM_NET_DISABLEIPV6=1`; chạy cách khác trên mạng như vậy thì đặt biến này trước.
