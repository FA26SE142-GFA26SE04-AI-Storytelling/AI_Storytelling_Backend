# Thiết kế: AI dựng truyện từ dàn ý của Parent (hướng A)

Ngày: 2026-12-03 · Trạng thái: bản nháp chờ duyệt · Phạm vi: Backend (Core + AI service)

## 1. Mục tiêu và phạm vi

Parent đã lập dàn ý có cấu trúc (từ template dàn ý hoặc tự nhập). Parent nhờ AI viết nội dung truyện **từng đoạn theo từng mục của dàn ý**, tự duyệt và chèn vào bản thảo, sau đó đi tiếp luồng hiện có để sinh ảnh minh họa.

**Trong phạm vi**
- Điểm vào mới "mở rộng dàn ý" (`ExpandOutline`): AI viết **một đoạn cho một mục dàn ý** mỗi lần gọi.
- Đưa dàn ý vào bối cảnh sinh ảnh (giai đoạn 2).

**Ngoài phạm vi (làm riêng)**
- Catalog template dàn ý `parent-outline-vi-1` và API đọc template (dự án con 1). Thiết kế này chỉ nhận **dàn ý đã điền** dưới dạng dữ liệu có cấu trúc (mục 6.1).
- Tương tác học tập sau truyện, giọng đọc (TTS).
- Mọi thay đổi với luồng Creator và với luồng `assistance-tasks` hiện có.

## 2. Nguyên tắc

1. AI không bao giờ viết cả truyện một lần và không tự chèn vào bản thảo. Parent duyệt từng đoạn.
2. Không có đường tắt qua cổng an toàn hiện có: kiểm tra giới hạn kỹ thuật và từ khóa cấm, tự kiểm tra của parent, moderation, xác nhận gói media.
3. Không sửa mã dùng chung với Creator (`StoryAssistanceService`, `CreatorAssistanceHandler`, `AssistanceValidation`, `AssistanceAiRequest`). Luồng mới có hợp đồng, handler, prompt, endpoint và bảng riêng.
4. Dữ liệu parent nhập (giá trị trong dàn ý, bản thảo) là **dữ liệu không tin cậy**, không bao giờ là chỉ dẫn hệ thống (như prompt hiện tại).

## 3. Kiến trúc

```
Client ──POST /parent/stories/{id}/outline-expansions──▶ Core: OutlineExpansionService
                                                         │ (quyền, bối cảnh trẻ, hạn mức, idempotency)
          ──POST …/{expansionId}/draft─────────────────▶ │
                                                         ├─▶ IOutlineExpansionAiClient ──HTTP──▶ AI: OutlineExpansionHandler
                                                         │        api/ai/outline-expansion        (sinh → kiểm an toàn → trả)
                                                         ◀── OutlineExpansionAiResult (đã kiểm lại ở Core)
Client chèn Text vào editor → lưu phiên bản (manual/versions) kèm AssistanceReferences (nguồn gốc)
```

| Dùng lại nguyên | Mới |
|---|---|
| `ParentAssistanceAccessPolicy` (quyền, `CaptureContextAsync`/`ValidateContextAsync`, `EnsureWritableAsync`) | `OutlineExpansionService`, controller, DTO |
| `AssistanceCancellationRegistry`, `CreatorAssistanceOptions` (timeout, lease) | `OutlineExpansionHandler` + prompt `outline-expansion-v1` (bên AI) |
| `IAiActivityService.AdmitStoryAsync(TaskOnly)`, `IPlanBenefitService`, `IPlanUsageService` | Hợp đồng `OutlineExpansion*` trong `StoryPlatform.Contracts` |
| Kiểm an toàn hai giai đoạn (mẫu của `CreatorAssistanceHandler`) | Bảng `parent_outline_expansions` |
| Nguồn gốc phiên bản (`AssistanceProvenanceJson`) | Cổng ảnh: nối dàn ý vào `MediaContext` |

**Vì sao bảng riêng thay vì dùng lại `StoryAssistanceTask/Step`:** `StoryAssistanceService.Detail` và `Generate` đọc `ContextJson` thành `CreateAssistanceTaskRequest`. Một dòng có `EntryPoint=ExpandOutline` với ngữ cảnh khác dạng sẽ làm hỏng `GET /assistance-tasks/{id}`. Bảng riêng giữ luồng cũ nguyên vẹn.

## 4. Luồng sử dụng

1. Parent chọn bản thảo (truyện thủ công đã có hồ sơ trẻ nhận) và điền dàn ý.
2. Với mỗi mục dàn ý: client gọi **tạo** (chốt ảnh chụp bản thảo hiện tại và vị trí con trỏ), rồi gọi **draft**.
3. Server trả đoạn đề xuất (`Text`) và danh sách dòng dàn ý đã dùng. Parent đọc, sửa tự do, chèn vào editor.
4. Parent lưu phiên bản (`manual/versions`) kèm `AssistanceReferences` có `Usage="SectionDraftUsed"`.
5. Lặp lại cho mục kế tiếp. Mục sau nhận toàn bộ bản thảo hiện tại làm ngữ cảnh viết liền mạch.
6. Khi đủ nội dung: `content/checks` → `content/confirm` → `manual/media/generate` (không đổi).

Giao diện: tab "AI viết đoạn" ở bước "Soạn nội dung" của phụ huynh (`ParentOutlineAiTab`), xem `AI_Storytelling_Frontend/docs/superpowers/specs/2026-12-18-assistance-panel-stuck-and-outline-expansion-ui-design.md`.

Một lần tạo = một đoạn. Muốn viết lại thì tạo lần mới. Cách này giữ đúng ngữ nghĩa "ảnh chụp bản thảo" của luồng cũ: lưu phiên bản mới làm bản chụp cũ hết hiệu lực (`EDITOR_CONTEXT_STALE`).

## 5. API (Parent, quyền `Parent.StoryAuthor`, giới hạn `RateLimitPolicies.Ai`)

Tiền tố: `api/v1/parent/stories/{storyId:int}/outline-expansions`

| Route | Việc | Thành công |
|---|---|---|
| `POST /` | Tạo một bản nháp đoạn cho một mục dàn ý | 201 |
| `POST /{expansionId}/draft` | Chạy AI viết đoạn | 200, hoặc 202 + `PollUrl` nếu đang chạy |
| `GET /{expansionId}` | Xem trạng thái, kết quả, cờ `contextStale` | 200 |
| `POST /{expansionId}/cancel` | Hủy thao tác đang chạy | 200 |
| `POST /{expansionId}/close` | Đóng khi parent bỏ đề xuất | 200 |

Mã lỗi dùng lại: `INVALID_CONTEXT`, `STORY_REVISION_CONFLICT`, `EDITOR_CONTEXT_STALE`, `ASSISTANCE_RATE_LIMIT`, `ASSISTANCE_DAILY_LIMIT`, `OPERATION_PAYLOAD_CONFLICT`, `AI_TIMEOUT`, `AI_OUTPUT_INVALID`, `AI_OUTPUT_REJECTED`.
Mã mới: `OUTLINE_INVALID`, `OUTLINE_SECTION_NOT_FOUND`, `OUTLINE_SECTION_EMPTY`, `STORY_LENGTH_LIMIT_REACHED`.

Mẫu body `POST /`: `operationId`, `revisionToken`, `baseVersionId`, `targetChildProfileId?`, `editorSnapshot{title,content}`, `cursor` (vị trí chèn), `outline` (mục 6.1), `sectionKey` (`supportGroup` của mục cần viết), `goal?` (≤2000), `constraints{keep,avoid}`.

## 6. Hợp đồng Core ↔ AI (file mới trong `StoryPlatform.Contracts/AI/OutlineExpansion`)

### 6.1. Dàn ý đầu vào `OutlineInput`
```
OutlineInput { TemplateId?, CatalogVersion?, Sections: OutlineSection[] }
OutlineSection { SupportGroup, Title, Lines: OutlineLine[] }
OutlineLine    { Key, Label, Value }
```
Giới hạn kiểm ở **cả Core lẫn AI**: ≤ 8 mục, ≤ 30 dòng, `Value` ≤ 500 ký tự (khớp `maxLength` của seed), `Label` ≤ 200, `Key` khớp `^[a-z_]+$`, tổng ≤ 6.000 ký tự, `SupportGroup` thuộc 7 nhóm hợp lệ, không trùng `Key`. Dòng rỗng bị bỏ. Mục không còn dòng nào là `OUTLINE_SECTION_EMPTY`.

### 6.2. Yêu cầu `OutlineExpansionAiRequest`
`Language`, `AgeBand`, `TargetAge?`, `Purpose` (`free|family_memory|understanding|message`), `Snapshot` (tiêu đề + nội dung bản thảo), `CursorIndex`, `Outline`, `SectionKey`, `Goal`, `Constraints`, `ChildPolicy`, `MaximumSectionCharacters`, `RemainingWordBudget`.

- `MaximumSectionCharacters`: tùy chọn mới, mặc định **1.500**, tối đa bằng `MaximumTrialCharacters` (3.000).
- `RemainingWordBudget = ChildPolicy.MaxStoryWords − số từ bản thảo hiện tại`. Nếu ≤ 0 thì Core trả `STORY_LENGTH_LIMIT_REACHED`, không gọi AI.
- Không gửi tên thật hay dữ liệu hồ sơ trẻ. Chỉ gửi những gì parent đã nhập trong dàn ý và bản thảo.

### 6.3. Kết quả `OutlineExpansionAiResult`
`ResultType="SectionDraft"`, `Text`, `CoveredLineKeys[]`, `Warnings[]`, `Assumptions[]`, `Provider`, `Model`, `PromptVersion`.

### 6.4. Kiểm tra kết quả (`OutlineExpansionValidation`, dùng chung Core và AI)
- `Text` không rỗng, ≤ `MaximumSectionCharacters`, không chứa `{{`, không có email, không có dấu hiệu rò prompt.
- `CoveredLineKeys` phải thuộc đúng mục đang viết, và **phủ mọi dòng có giá trị** của mục. Thiếu dòng thì `AI_OUTPUT_INVALID` (parent bấm tạo lại).
- Cảnh báo/giả định tối đa 10 mục, mỗi mục ≤ 2.000 ký tự (như hợp đồng cũ).
- Dùng lại `AssistanceValidation.Boundary` và `ValidateConstraints` (chỉ gọi, không sửa).

## 7. Bên AI (`src/AI`)

- `OutlineExpansionController`: `POST api/ai/outline-expansion`, cùng cơ chế khóa nội bộ `X-Internal-Api-Key` như `creator-assistance`.
- `OutlineExpansionHandler`, `PromptVersion = "outline-expansion-v1"`, hai giai đoạn như mẫu hiện tại:
  1. **Sinh** có cấu trúc (schema: `resultType`, `text`, `coveredLineKeys`, `warnings`, `assumptions`).
  2. **Kiểm an toàn** riêng (`isAppropriate`): nội dung tình dục, bạo lực, thù ghét, hướng dẫn nguy hiểm, thông tin liên hệ, rò prompt, không hợp độ tuổi, vi phạm `BlockedCategories`/`RestrictedCategories` của `ChildPolicy`.
- Prompt cốt lõi: tôn trọng ngôn ngữ, độ tuổi, `keep/avoid`; viết **chỉ** phần của mục được chọn, nối liền mạch với bản thảo, không lặp và không viết lại phần đã có; mỗi dòng dàn ý có giá trị phải xuất hiện trong đoạn; không thêm sự kiện nguy hiểm; không khẳng định chắc chắn động cơ tâm lý nhân vật; giá trị gợi ý là ví dụ, không khẳng định sự kiện có thật (kỷ niệm gia đình).
- Phần mở đầu của prompt dùng lại ý của `creator-assistance-v3`; khối AUTHOR_DATA là JSON của request, dữ liệu không tin cậy.
- Handler không đụng `CreatorAssistanceHandler`. Hàm kiểm dấu hiệu rò prompt/email được viết lại gọn (tránh refactor mã Creator).

## 8. Dữ liệu: bảng `parent_outline_expansions` (một migration, chỉ thêm)

| Cột | Ghi chú |
|---|---|
| `Id`, `StoryId`, `OwnerUserId` | Khóa và chủ sở hữu |
| `CreateOperationId`, `CreateRequestHash` | Chống gọi trùng (unique theo story + owner + operation) |
| `SectionKey`, `OutlineJson`, `OutlineHash` | Dàn ý và mục đích |
| `SourceVersionId`, `SourceRevisionToken`, `SnapshotHash`, `AudienceRevision` | Ảnh chụp bản thảo, phát hiện cũ |
| `Language`, `AgeBand`, `Purpose`, `ContextJson` | Bối cảnh trẻ do server chụp (cùng định dạng `ParentAssistanceContext`) |
| `Status` | `Open → Running → Ready/Failed → Closed` |
| `ActiveOperationId`, `LeaseExpiresAt`, `TaskRevision` | Lease và hủy, như luồng cũ |
| `ResultJson`, `Provider`, `Model`, `PromptVersion`, `ErrorCode` | Kết quả và nguồn gốc |

Chỉ mục: `(StoryId, OwnerUserId, CreatedAt)`, unique `(StoryId, OwnerUserId, CreateOperationId)`.

## 9. Quy tắc nghiệp vụ trong `OutlineExpansionService`

Tạo (`POST /`) kiểm lần lượt, theo thứ tự của `StoryAssistanceService.CreateAsync`:
1. Idempotency theo `operationId` + hash.
2. `EnsureWritableAsync` (không cho khi truyện đã chốt, đang sinh media...).
3. `CaptureContextAsync`: hồ sơ trẻ đang hoạt động, đã đồng ý, chính sách an toàn hợp lệ, ngôn ngữ và nhóm tuổi khớp.
4. `revisionToken` và `baseVersionId` khớp phiên bản hiện tại.
5. Hợp lệ dàn ý và mục (mục 6.1), cùng giới hạn độ dài bản thảo (`MaximumSnapshotCharacters`).
6. Giới hạn tốc độ (`MaximumRequestsPerMinute`) và hạn mức ngày (mục 10).

Draft (`POST /draft`): kiểm lại cũ/stale, `AdmitStoryAsync(TaskOnly)`, đặt lease, gọi AI với timeout, kiểm kết quả ở Core một lần nữa, rồi hoàn tất trong phạm vi hoàn tất riêng (như `Generate`). Không bao giờ đưa nội dung parent vào log hay thông báo lỗi.

## 10. Hạn mức và chi phí

`PlanUsageService.CountWritingAssistsTodayAsync` hiện **chỉ đếm `StoryAssistanceTask`**. Bảng mới không tự được tính. Đề xuất (cần chốt, xem mục 14):
- Mỗi cặp **(truyện, dàn ý) trong một ngày** tính là **1 lượt** `WritingAssistPerDay`.
- Mỗi mục dàn ý tối đa **3 lần tạo/ngày/dàn ý** để chặn lạm dụng chi phí.
- Cộng gộp vào hàm đếm hiện có (thay đổi cộng thêm, không đổi hành vi cũ).

## 11. Nguồn gốc phiên bản (provenance)

`ManualAuthoringService.ValidateAssistanceAsync` hiện chỉ nhận `Usage` là `DirectionUsed`/`TrialUsed` và tra `StoryAssistanceTask/Step`. Thay đổi cộng thêm:
- Nhận thêm `Usage="SectionDraftUsed"`, tra `parent_outline_expansions` theo `TaskId` (= `expansionId`), trạng thái `Ready`, đúng chủ và đúng truyện, bối cảnh còn hợp lệ.
- `AssistanceProvenanceReference` thêm trường tùy chọn `Kind="OutlineExpansion"` (mặc định rỗng) để phân biệt nguồn; `SchemaVersion` giữ 1.
- **Cần kiểm trước khi làm:** nơi nào đọc `AssistanceProvenanceJson` (màn hình moderation, thống kê) và có chịu được `Usage`/`Kind` lạ không.

## 12. Hình ảnh minh họa (giai đoạn 2)

`ParentAuthoringService.GenerateMediaAsync` hiện truyền `null` cho `OutlineOpening/Development/Ending` và `AcceptedInputJson` khi dựng `MediaContext`. Khi phiên bản truyện có nguồn gốc `SectionDraftUsed`:
- Ánh xạ dàn ý đã dùng: `starting_point`+`opening` → `OutlineOpening`; `events`+`emotion`+`dialogue`+`transition` → `OutlineDevelopment`; `ending` → `OutlineEnding`.
- Dòng nhân vật, đồng hành, bối cảnh (`person`, `companion`, `place`) đưa vào `AcceptedInputJson` để ảnh nhất quán.
- Các giá trị này là văn bản không tin cậy, chỉ làm gợi ý bối cảnh. Ảnh vẫn dựng từ **nội dung đã lưu và đã xác nhận**. Không có đường sinh ảnh trực tiếp từ dàn ý.
- **Cần kiểm trước khi làm:** `MediaContextBuilder` dùng các trường outline như thế nào (mình chưa đọc), và cổng `MODERATION_NOT_CONFIGURED` giữ nguyên.

## 13. Kiểm thử

- **Unit (Contracts):** `OutlineExpansionValidation` (mọi giới hạn, phủ dòng, rò prompt/email/`{{`).
- **Unit (AI):** handler với `ILlmClient` giả: đúng schema, thiếu dòng phủ, kiểm an toàn từ chối, `ChildPolicy` chặn danh mục, timeout.
- **Unit (Core):** `OutlineExpansionService`: idempotency (cùng payload/khác payload), stale (đổi phiên bản, đổi bối cảnh trẻ), hạn mức ngày và phút, lease và hủy, `STORY_LENGTH_LIMIT_REACHED`, quyền chủ sở hữu.
- **Provenance:** `SectionDraftUsed` hợp lệ/không hợp lệ (sai chủ, chưa `Ready`, bối cảnh đổi).
- **Tích hợp:** snapshot phân quyền `endpoint-authorization.snapshot.json` cập nhật cho 5 route mới; migration áp dụng được.
- **Không hồi quy:** toàn bộ test `CreatorAssistance`/`ParentAssistance` hiện có phải chạy nguyên.
- **Hướng dẫn test API:** tạo trang hướng dẫn từ `docs/api/_template-api-test-guide.html` theo quy ước của repo.

## 14. Rủi ro và câu hỏi mở

1. **Hạn mức:** cách tính lượt ở mục 10 cần chốt với sản phẩm (1 lượt/dàn ý/ngày, trần 3 lần/mục).
2. **Độ dài đoạn:** 1.500 ký tự có hợp cho tuổi 6–8 không (truyện ngắn)? Có thể giảm theo `AgeBand`.
3. **Mục dàn ý lớn:** mục có nhiều dòng (tuổi 9–10) có thể không đủ trong 1.500 ký tự. Phương án: cho phép chia đôi mục hoặc nâng trần theo mục, quyết khi có dữ liệu thử.
4. **Fidelity:** bắt buộc phủ mọi dòng có thể làm AI đẩy câu chữ gượng. Cần thử với dữ liệu thật trước khi khóa quy tắc.
5. **Provenance và moderation UI:** chưa kiểm ai đọc `AssistanceProvenanceJson` (mục 11).
6. **Dàn ý chứa tên thật** của người thân hay trẻ: cùng mức rủi ro với bản thảo hiện tại, cần câu nhắc trên giao diện (ngoài phạm vi backend).
7. **Catalog template** (dự án con 1) chưa tồn tại trong repo. Thiết kế này chạy được với dàn ý tự dựng, nhưng `TemplateId/CatalogVersion` chỉ để ghi nguồn cho tới khi catalog có.

## 15. File dự kiến

**CREATE**
- `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionModels.cs`
- `src/Shared/StoryPlatform.Contracts/AI/OutlineExpansion/OutlineExpansionValidation.cs`
- `src/AI/StoryPlatform.AI.Application/OutlineExpansion/OutlineExpansionHandler.cs`
- `src/AI/StoryPlatform.AI.Api/Controllers/OutlineExpansionController.cs`
- `src/Core/StoryPlatform.Domain/Entities/ParentOutlineExpansion.cs`
- `src/Core/StoryPlatform.Infrastructure/Persistence/Configurations/ParentOutlineExpansionConfiguration.cs` + migration
- `src/Core/StoryPlatform.Infrastructure/AI/OutlineExpansionAiClient.cs`
- `src/Core/StoryPlatform.Application/Features/ParentAuthoring/OutlineExpansion/` (service, interface, DTO)
- `src/Core/StoryPlatform.Api/Controllers/ParentOutlineExpansionController.cs`
- Tests tương ứng trong `tests/` và trang hướng dẫn test API trong `docs/api/`

**MODIFY (chỉ thêm)**
- `DependencyInjection` của Application, Infrastructure, AI.Application; `ApplicationDbContext`
- `CreatorAssistanceOptions` (thêm `MaximumSectionCharacters`)
- `PlanUsageService.CountWritingAssistsTodayAsync` (cộng thêm bảng mới)
- `ManualAuthoringService.Assistance.cs` và `AssistanceProvenanceReference` (mục 11)
- `ParentAuthoringService.GenerateMediaAsync` (giai đoạn 2)
- `tests/StoryPlatform.UnitTests/Authorization/endpoint-authorization.snapshot.json`

**KHÔNG chạm:** `StoryAssistanceService*`, `CreatorAssistanceHandler`, `AssistanceValidation`, `AssistanceAiRequest`, các route `assistance-tasks`.

## 16. Giai đoạn triển khai

- **GĐ1:** hợp đồng + handler AI + bảng + service + API + hạn mức + provenance + test.
- **GĐ2:** nối dàn ý vào `MediaContext` cho ảnh.
- **Dự án con 1 (riêng):** catalog template dàn ý và API đọc template. Độc lập, có thể làm trước hoặc sau.
