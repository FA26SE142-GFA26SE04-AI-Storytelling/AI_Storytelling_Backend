# Sinh tương tác nghe theo tuổi thật của bé — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Truyện tạo cho một bé chỉ sinh bộ tương tác nghe của đúng tuổi cấu hình trong hồ sơ bé (không sinh cả nhóm tuổi), và khi truyện ít đoạn thì bộ đó tự giảm cho phù hợp, có ghi lý do.

**Architecture:** Thêm một cột nullable `Story.ListeningTargetAge` ghi tuổi đích lúc tạo truyện. Một hàm duy nhất `ListeningAgeSets.RequiredAgesFor(...)` trả về danh sách tuổi bắt buộc: `[ListeningTargetAge]` nếu có, ngược lại cả nhóm tuổi như cũ (truyện cũ giữ nguyên hành vi). Mọi chỗ đang gọi `TargetAgesFor(band)` để quyết định "cần sinh / cần duyệt / cần media" chuyển sang hàm này.

**Tech Stack:** .NET 10, EF Core + PostgreSQL, xUnit, frontend Next.js (repo `AI_Storytelling_Frontend`).

**Spec:** Quyết định của người dùng trong phiên này (28/11/2026): (1) sinh bù khi cần cho bé tuổi khác; (2) truyện ít đoạn thì giảm số lượng, giữ thứ tự ưu tiên, ghi lý do ở màn duyệt; (3) bé chưa có `Age` thì chặn tạo truyện và yêu cầu chọn tuổi. Tài liệu nghiệp vụ "6–10 tuổi" cho từng bộ tuổi.

## Global Constraints

- Mọi tương tác vẫn phải được người duyệt xác nhận trước khi tới bé; không bỏ qua bước duyệt, không đổi luật kiểm an toàn.
- Truyện đã tạo trước thay đổi này (`ListeningTargetAge` null) giữ nguyên hành vi: sinh và yêu cầu đủ các tuổi của nhóm.
- Bé chỉ nhận tương tác có `TargetAge` đúng bằng `ChildProfile.Age` (đã làm ở phiên trước, không đổi).
- Không thêm dependency. Không đổi API công khai ngoài các điểm ghi rõ bên dưới.
- Giao tiếp và thông báo lỗi cho người dùng bằng tiếng Việt; mã lỗi, tên định danh bằng tiếng Anh.

---

## File Structure

| File | Việc |
|---|---|
| `src/Core/StoryPlatform.Domain/Entities/Story.cs` | MODIFY: thêm `ListeningTargetAge` |
| `src/Core/StoryPlatform.Infrastructure/Migrations/<ts>_AddStoryListeningTargetAge.cs` (+ Designer, snapshot) | CREATE qua `dotnet ef migrations add` |
| `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningAgeSets.cs` | MODIFY: thêm `RequiredAgesFor` |
| `src/Core/StoryPlatform.Application/Features/AIStoryInput/Services/AIStoryInputService.cs` | MODIFY: chặn bé chưa có tuổi, ghi tuổi đích |
| `src/Core/StoryPlatform.Application/Features/ContentGeneration/Services/ContentGenerationService.Listening.cs` | MODIFY: kế hoạch và chuỗi job chỉ theo tuổi đích |
| `src/Core/StoryPlatform.Application/Features/MediaGeneration/Services/MediaReadinessService.cs` | MODIFY: tuổi bắt buộc |
| `src/Core/StoryPlatform.Application/Features/StoryReview/Services/StoryReviewService.Listening.cs` | MODIFY: tuổi bắt buộc, lý do thiếu |
| `src/Core/StoryPlatform.Application/Features/StoryReview/Services/LearningArtifactService.cs` | MODIFY: sinh theo tuổi bắt buộc, cho phép sinh bù |
| `src/Core/StoryPlatform.Application/Features/ParentAuthoring/ParentStoryPackageProcessor.cs` | MODIFY: gói phụ huynh dùng tuổi của bé |
| `src/Core/StoryPlatform.Application/Features/ListeningInteractions/Services/ListeningInteractionPlanner.cs` | MODIFY: tự chỉnh khi ít đoạn |
| `src/Core/StoryPlatform.Application/Features/StoryReview/DTOs/ReviewDtos.cs` | MODIFY: thêm trường lý do thiếu |
| Frontend `ChildPickerHost.tsx`, `ListeningPanel.tsx`, `base.css` | MODIFY |
| Test mới/sửa trong `tests/StoryPlatform.UnitTests` | MODIFY file có sẵn; file test mới chỉ khi cần và sẽ nêu trước |

---

### Task 1: Ghi tuổi đích vào truyện và chặn bé chưa có tuổi

**Việc này làm gì (nói dễ hiểu):**
Khi phụ huynh tạo truyện cho một bé, hệ thống phải biết bé đó bao nhiêu tuổi để chỉ làm tương tác đúng tuổi. Tuổi này được lưu cùng truyện. Bé chưa có tuổi cụ thể thì không cho tạo truyện tương tác, vì không còn đoán từ nhóm tuổi.

**Cần thêm / còn thiếu:**
- Đã có: `ChildProfile.Age`, `Story.ChildProfileId`, bước dựng ngữ cảnh ở `AIStoryInputService` (dòng ~784 lấy `child.AgeBand`).
- Cần thêm: cột `Story.ListeningTargetAge` (int?, nullable); khi tạo truyện chế độ học (Learning) cho bé có `Age`, ghi `ListeningTargetAge = child.Age` nếu tuổi đó có bộ riêng (`HasOwnSet`); nếu bé chưa có `Age`, trả `ConflictException("CHILD_AGE_REQUIRED")`.
- Còn thiếu / ngoài phạm vi: truyện chế độ chỉ-đọc không sinh tương tác nên không bị chặn; vị trí chính xác nơi tạo story và xác định OutputMode phải đọc code khi làm task này trước khi sửa. Frontend ở Task 7.

**Files:** Modify `Story.cs`, `AIStoryInputService.cs`; Create migration `AddStoryListeningTargetAge`.

**Interfaces:**
- Produces: `Story.ListeningTargetAge: int?`; lỗi `CHILD_AGE_REQUIRED` (409).

- [ ] **Step 1:** Viết test: tạo truyện Learning cho bé `Age = 7` → `Story.ListeningTargetAge == 7`; bé `Age = null` → `ConflictException` `CHILD_AGE_REQUIRED`; truyện chỉ-đọc bé `Age = null` không bị chặn.
- [ ] **Step 2:** Chạy test, xác nhận fail.
- [ ] **Step 3:** Thêm thuộc tính, cấu hình EF (nullable, không index), chạy `dotnet ef migrations add AddStoryListeningTargetAge --project src/Core/StoryPlatform.Infrastructure --startup-project src/Core/StoryPlatform.Api`. Kiểm migration chỉ có `AddColumn` nullable.
- [ ] **Step 4:** Sửa `AIStoryInputService`: kiểm `Age`, ghi tuổi đích khi tạo story.
- [ ] **Step 5:** Chạy test, xác nhận pass.

---

### Task 2: Hàm trung tâm `RequiredAgesFor` và chuỗi sinh theo tuổi đích

**Việc này làm gì (nói dễ hiểu):**
Hiện mỗi nơi tự tính "truyện này cần tương tác của những tuổi nào" từ nhóm tuổi. Ta gom về một hàm: truyện có tuổi đích thì chỉ cần đúng tuổi đó, truyện cũ thì như trước. Sau đó chuỗi việc nền sinh tương tác chỉ chạy cho tuổi này.

**Cần thêm / còn thiếu:**
- Đã có: `ListeningAgeSets.TargetAgesFor(band)`, chuỗi job `ListeningNext` đi lần lượt từng tuổi của nhóm.
- Cần thêm: `ListeningAgeSets.RequiredAgesFor(AgeBand band, int? listeningTargetAge)`; `ListeningPlan(...)`, `ListeningNext(scope, ...)` và dòng 62–63 trong `ContentGenerationService.Listening.cs` dùng hàm này thay vì lấy tuổi đầu tiên của nhóm.
- Còn thiếu / ngoài phạm vi: job cũ đã xếp hàng chưa có `TargetAge` vẫn rơi về tuổi đầu của nhóm như hiện nay (giữ nguyên).

**Files:** Modify `ListeningAgeSets.cs`, `ContentGenerationService.Listening.cs`.

**Interfaces:**
- Produces: `static IReadOnlyList<int> RequiredAgesFor(AgeBand band, int? listeningTargetAge)` → `[age]` nếu `listeningTargetAge` thuộc `Built`, ngược lại `TargetAgesFor(band)`.

- [ ] **Step 1:** Test đơn vị `RequiredAgesFor`: `(Age_6_8, 7)` → `[7]`; `(Age_6_8, null)` → `[6,7,8]`; `(Age_6_8, 10)` (ngoài nhóm/chưa build) → `[6,7,8]`.
- [ ] **Step 2:** Chạy, xác nhận fail. Thêm hàm, chạy pass.
- [ ] **Step 3:** Sửa `ContentGenerationService.Listening.cs` để kế hoạch và chuỗi job chỉ qua tuổi đích. Test: truyện tuổi đích 7 chỉ sinh job loại của bộ tuổi 7, không sinh tuổi 6 và 8.
- [ ] **Step 4:** Chạy nhóm test `ContentGeneration`.

---

### Task 3: Duyệt, media sẵn sàng và sinh lại dùng tuổi bắt buộc

**Việc này làm gì (nói dễ hiểu):**
Màn duyệt, kiểm tra "media đã đủ chưa" và nút sinh lại tương tác phải chỉ quan tâm bộ của đúng tuổi đích, nên người duyệt chỉ thấy một bộ (tối đa 5) thay vì 9–15 mục lẫn nhau.

**Cần thêm / còn thiếu:**
- Đã có: `StoryReviewService.Listening` (dòng 194, 298, 346), `LearningArtifactService` (dòng 305), `MediaReadinessService` (dòng 72) đều gọi `TargetAgesFor(band)`.
- Cần thêm: đổi sang `RequiredAgesFor(band, story.ListeningTargetAge)`.
- Còn thiếu / ngoài phạm vi: bộ của tuổi khác đã sinh bù (Task 6) vẫn hiện cho người duyệt như "nội dung có gắn tuổi ngoài bắt buộc" (cơ chế `extra` hiện có).

**Files:** Modify ba file trên.

- [ ] **Step 1:** Test: truyện tuổi đích 6, chỉ có bộ tuổi 6 → `Inspect` hợp lệ, `MissingListeningMedia` không đòi `age:7:listening-set`; truyện cũ (target null) vẫn đòi đủ 6, 7, 8.
- [ ] **Step 2:** Chạy fail, sửa, chạy pass.
- [ ] **Step 3:** Chạy `StoryReview` và `MediaGeneration` test.

---

### Task 4: Gói truyện của phụ huynh theo tuổi của bé

**Việc này làm gì (nói dễ hiểu):**
Gói truyện phụ huynh làm riêng cho một bé cũng phải chỉ có tương tác đúng tuổi bé đó.

**Cần thêm / còn thiếu:**
- Đã có: `ParentStoryPackageProcessor` (dòng 256, 276) lặp qua `TargetAgesFor(audience.Profile.AgeBand)`.
- Cần thêm: dùng `RequiredAgesFor(audience.Profile.AgeBand, audience.Profile.Age)`.
- Còn thiếu / ngoài phạm vi: bé chưa có `Age` thì gói không có tương tác nghe (khớp nguyên tắc không đoán); thông báo cho phụ huynh ở UI để phiên sau.

**Files:** Modify `ParentStoryPackageProcessor.cs`.

- [ ] **Step 1:** Test: bé `Age = 8` trong nhóm 6–8 → chỉ tạo bộ tuổi 8. Chạy fail, sửa, chạy pass.

---

### Task 5: Truyện ít đoạn thì tự giảm và nói rõ lý do

**Việc này làm gì (nói dễ hiểu):**
Một bộ đủ 5 tương tác cần truyện đủ dài. Truyện ngắn thì chỉ giữ những tương tác hợp nhất với nội dung và nói rõ cho người duyệt vì sao không đủ 5, không cắt ngẫu nhiên.

**Cần thêm / còn thiếu:**
- Đã có: bộ lập kế hoạch cắt theo `Take(slots)` với `slots = số đoạn − 1`; tuổi 6 và 8 đã bỏ loại cần thoại khi truyện không có thoại.
- Cần thêm: (a) khi không đủ chỗ, bộ lập kế hoạch loại bỏ trước các loại không hợp nội dung (thiếu thoại, thiếu nhân vật tên riêng), rồi mới cắt theo thứ tự ưu tiên; (b) kết quả kế hoạch kèm lý do thiếu, `ListeningReviewDto` có thêm `ShortfallReason` (chuỗi tiếng Việt, ví dụ "Truyện có 4 đoạn nên chỉ đủ chỗ cho 3 tương tác. Cần ít nhất 6 đoạn để đủ 5.").
- Còn thiếu / ngoài phạm vi: không cho nhiều tương tác chung một chỗ trống; không bắt người tạo kéo dài truyện.

**Files:** Modify `ListeningInteractionPlanner.cs`, `ReviewDtos.cs`, `StoryReviewService.Listening.cs`.

- [ ] **Step 1:** Test planner cho tuổi 6 đến 9 với truyện 3, 4, 6 đoạn, có và không có thoại: số tương tác, loại được giữ, `Zones` hợp lệ.
- [ ] **Step 2:** Test review DTO có `ShortfallReason` khi `Plan` ít hơn 5, và null khi đủ.
- [ ] **Step 3:** Chạy fail, sửa, chạy pass.

---

### Task 6: Sinh bù bộ tuổi khác trong lúc duyệt

**Việc này làm gì (nói dễ hiểu):**
Nếu sau đó có một bé khác tuổi (cùng nhóm) cần đọc truyện này, người tạo có thể sinh thêm bộ của tuổi đó ngay trong lúc truyện còn đang duyệt, rồi duyệt như các bộ khác.

**Cần thêm / còn thiếu:**
- Đã có: `LearningArtifactService.GenerateListeningInternalAsync(..., targetAge)` và request `TargetAge`, hiện chỉ cho tuổi thuộc `TargetAgesFor(band)`.
- Cần thêm: cho phép `targetAge` là bất kỳ tuổi nào đã build trong nhóm (kể cả khi khác tuổi đích); sinh xong ghi nội dung bộ đó với đúng `TargetAge`, hiện ở màn duyệt dưới nhãn tuổi.
- Còn thiếu / ngoài phạm vi: truyện đã công khai bị khoá sửa (`CreatorPublicationGuard`), nên sinh bù chỉ làm được khi truyện chưa công khai; truyện đã công khai muốn thêm tuổi khác phải qua phiên bản mới (làm riêng nếu cần). Phục vụ cho bé tuổi khác chỉ sau khi bộ đó được duyệt cùng phiên bản.

**Files:** Modify `LearningArtifactService.cs`, test tương ứng.

- [ ] **Step 1:** Test: truyện tuổi đích 6 chưa công khai, yêu cầu sinh `TargetAge = 7` → có bộ tuổi 7; `TargetAge = 10` (chưa build) → `LISTENING_TARGET_AGE_INVALID`; truyện đã công khai → bị chặn như hiện nay.
- [ ] **Step 2:** Chạy fail, sửa, chạy pass.

---

### Task 7: Frontend

**Việc này làm gì (nói dễ hiểu):**
Màn chọn bé không cho tạo truyện cho bé chưa có tuổi cụ thể và hướng dẫn cách sửa. Màn duyệt chia theo tuổi, tên loại bằng tiếng Việt và hiện lý do khi không đủ 5.

**Cần thêm / còn thiếu:**
- Đã có: cảnh báo tạm ở `ChildPickerHost.tsx` (dòng "Chưa chọn tuổi cụ thể…") và nhãn tiếng Việt ở `ListeningPanel.tsx` (phiên trước).
- Cần thêm: thẻ bé chưa có tuổi bị vô hiệu hóa kèm lời nhắc "Vào Hồ sơ bé để chọn tuổi"; `ListeningPanel` nhóm theo `AgeSets` với tiêu đề "Tuổi N" và hiện `ShortfallReason`; xử lý lỗi `CHILD_AGE_REQUIRED` bằng thông báo tiếng Việt.
- Còn thiếu / ngoài phạm vi: nút "Sinh thêm bộ cho tuổi khác" gắn với Task 6 (thêm sau khi backend xong nếu người dùng muốn).

**Files:** Modify `ChildPickerHost.tsx`, `ListeningPanel.tsx`, `base.css`, `aiStory.ts` (kiểu dữ liệu).

- [ ] **Step 1:** Cập nhật kiểu `ListeningReviewDto` thêm `shortfallReason?`. Sửa component. `tsc --noEmit` không lỗi.
- [ ] **Step 2:** Xem trên trình duyệt: bé chưa tuổi bị khóa; màn duyệt hiện tiêu đề tuổi; không lỗi console.

---

### Task 8: Kiểm chứng tổng

- [ ] Chạy `dotnet build` và toàn bộ `dotnet test` (dùng `--artifacts-path` nằm trong repo nếu API đang khóa file; xóa thư mục tạm sau khi xong).
- [ ] Kiểm `git diff` hai repo, đối chiếu danh sách file ở trên.
- [ ] Chạy migration trên DB thử, xác nhận cột thêm nullable và không đổi dữ liệu cũ.

---

## Spec cross-check

| Yêu cầu | Task |
|---|---|
| Sinh theo tuổi cấu hình của bé | 1, 2, 3, 4 |
| Truyện ít đoạn tự giảm, giữ thứ tự ưu tiên, ghi lý do | 5, 7 |
| Sinh bù khi cần cho bé tuổi khác | 6 (chỉ khi truyện chưa công khai) |
| Bé chưa có tuổi: chặn và yêu cầu chọn tuổi | 1, 7 |

## Known risks

- Truyện công khai không thêm được bộ tuổi khác nếu không tạo phiên bản mới (Task 6).
- Truyện cũ (`ListeningTargetAge` null) không đổi hành vi, nên vẫn hiện đủ ba bộ ở màn duyệt.
- Vị trí tạo story trong Task 1 phải xác nhận khi đọc code; nếu có nhiều đường tạo (AI, phụ huynh, truyện có sẵn) thì cần chặn đủ các đường tương tác.

## Kết quả thực thi — 28/11/2026

- [x] Task 1–6: đã triển khai backend và bổ sung test trong các file test có sẵn.
- [x] Tạo migration `20261128150738_AddStoryListeningTargetAge`: `Up` chỉ thêm một cột `integer`, nullable, không default/index; snapshot không có thay đổi ngoài cột này.
- [x] Build toàn solution: thành công, 0 lỗi (6 cảnh báo package reference có sẵn).
- [x] Core unit tests: **5.566 đạt**; AI unit tests: **149 đạt**; AI integration tests: **148 đạt**.
- [x] Core integration tests sau khi cập nhật dữ liệu thử: **268 đạt**, **25 PostgreSQL bỏ qua**. Tổng: **6.131 đạt**, không còn bài lỗi ở các lượt kiểm chứng cuối của từng project.
- [x] `git diff --check`: đạt; giữ nguyên các thay đổi có sẵn của người dùng.
- [ ] Task 7: frontend ở repository `AI_Storytelling_Frontend`, nằm ngoài workspace được phép; chưa đọc/sửa hoặc chạy `tsc`/kiểm tra trình duyệt.
- [ ] Áp dụng migration trên PostgreSQL thử: chưa thực hiện vì chưa có DB thử cụ thể được chỉ định. Cần áp dụng migration trước khi chạy backend mới với DB hiện tại.

Chi tiết triển khai bổ sung khi đối chiếu code:

- `ParentPackageAudience.Profile` thực tế là snapshot không có `Age`; bổ sung `ChildAge` vào ngữ cảnh gói và fingerprint để phát hiện đổi tuổi. Gói cũ có fingerprint trước thay đổi có thể cần tạo lại khi báo `CHILD_CONTEXT_CHANGED`.
- Giữ `TargetAgesFor` để kiểm tra tuổi sinh bổ sung có được hỗ trợ trong nhóm; dùng `RequiredAgesFor` để chọn các tuổi mặc định/bắt buộc. Bộ sinh bổ sung đã tồn tại vẫn phải qua kiểm tra nội dung đầy đủ và xác nhận duyệt.
- Nhận diện nhân vật có tên trong planner dùng dấu hiệu chữ hoa và danh sách từ mở câu thông dụng; đây là heuristic, các luật kiểm tra nội dung và duyệt thủ công vẫn giữ nguyên.
- Lỗi `CHILD_AGE_REQUIRED` trả HTTP 409, mã lỗi riêng trong `errors` và hướng dẫn tiếng Việt qua `UserFacingMessages`.

Lệnh kiểm chứng dùng `--artifacts-path .artifacts/listening-age` để tránh DLL của API đang chạy. Khi chạy test trên Windows sandbox, đặt `Logging__EventLog__LogLevel__Default=None` cho riêng tiến trình test; bỏ `STORYPLATFORM_TEST_PG` để không chạy các test có tạo DB/migration PostgreSQL. Không thay đổi cấu hình logger của ứng dụng.

Log build: `listening-age-build.log`. Log Core integration cuối: `listening-age-integration.log`. Log solution `listening-age-all-tests.log` chứa lượt kiểm chứng AI/Core unit thành công và hai lỗi dữ liệu thử Core integration đã được sửa, chạy lại thành công trong log integration riêng.
