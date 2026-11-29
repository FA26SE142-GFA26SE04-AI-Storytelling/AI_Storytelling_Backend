# 2A — Lộ trình mẫu theo tuổi, lĩnh vực và kỹ năng — Thiết kế

Ngày: 2026-11-29. Nguồn nghiệp vụ: `Plan_lo_trinh_To_Ke_Chuyen.docx` (mục 2, 3, 4, 5.1, 8, 10) với các điều chỉnh đã chốt với user. Phần 2B (đăng ký lộ trình của bé) và 3 (chấm điểm, báo cáo) là spec riêng.

## 1. Mục tiêu

Hiện lộ trình mẫu (`ReadingRoadmap`) chỉ có nhóm tuổi, chủ đề chính và danh sách truyện; quy tắc `ComboUnique` chỉ cho một bộ công khai cho mỗi cặp nhóm tuổi + chủ đề, nên các lộ trình giống nhau.

Sau thay đổi: mỗi mẫu có **tuổi đích** (6–10), **lĩnh vực trọng tâm**, **một hoặc nhiều kỹ năng mục tiêu** và **mục tiêu đầu ra**. Mỗi truyện trong mẫu có **giai đoạn** (Làm quen / Rèn luyện / Vận dụng) và **tương tác trọng tâm**. Không giới hạn số mẫu mỗi tuổi. Gửi duyệt bị chặn nếu truyện không có tương tác trọng tâm dùng được cho đúng tuổi.

## 2. Danh mục kỹ năng (trong code)

File mới `RoadmapSkillCatalog` (Application, `Features/RoadmapTemplates`). Không lưu bảng.

Lĩnh vực (`SkillDomain`, enum Domain): `Cognition` (NT — Nhận thức và ghi nhớ), `Language` (NN — Ngôn ngữ và diễn đạt), `Thinking` (TD — Tư duy và suy luận), `SocialEmotional` (XH — Cảm xúc và xã hội), `ProblemSolving` (GQ — Giải quyết vấn đề).

Chế độ chấm (`SkillScoringMode`, Application): `A` đáp án xác định, `B` rubric, `C` chấm mềm giọng nói, `D` chỉ ghi nhận. 2A chỉ hiển thị; phần 3 dùng để chấm.

| Tuổi | Mã | Tên | Lĩnh vực | Tương tác | Chế độ |
|---|---|---|---|---|---|
| 6 | `DetailRecall` | Hiểu chi tiết | NT | Checkpoint | A |
| 6 | `DialogueMemory` | Ghi nhớ lời thoại | NT | WhoSaidIt | A |
| 6 | `Pronunciation` | Phát âm | NN | RolePlay | C |
| 6 | `LetterRecognition` | Nhận diện chữ | NN | CharacterLetter | A |
| 6 | `Prediction` | Dự đoán | TD | PicturePrediction | D |
| 7 | `Observation` | Quan sát | NT | PictureSearch | A |
| 7 | `Verification` | Kiểm chứng | NT | TrueFalse | A |
| 7 | `FollowInstructions` | Thực hiện chỉ dẫn | TD | FollowAction | A |
| 7 | `Sequencing` | Trình tự | TD | EventOrdering | A |
| 7 | `SentenceBuilding` | Xây dựng câu | NN | SentenceBuilder | B |
| 7 | `SentenceReadAloud` | Đọc to câu | NN | SentenceBuilder | C |
| 8 | `OralReading` | Đọc thành tiếng | NN | AlternateReading | C |
| 8 | `Inference` | Suy luận | TD | InferenceQuestion | A |
| 8 | `CauseEffect` | Nhân quả | TD | CauseEffect | A |
| 8 | `MainIdea` | Ý chính | TD | SceneTitle | A |
| 8 | `CharacterThought` | Hiểu suy nghĩ nhân vật | XH | ThoughtBubble | B |
| 9 | `Reasoning` | Lập luận, suy luận giả định | TD | CharacterTrial, WhatIf | D |
| 9 | `Inconsistency` | Phát hiện bất nhất | TD | FindWrongDetail | A |
| 9 | `MainIdeaSelection` | Chọn lọc ý chính | TD | StoryEditor | B |
| 9 | `Relationships` | Hiểu quan hệ có hướng | XH | RelationshipMap | B |
| 10 | `Logic` | Logic | TD | LogicPuzzle | A |
| 10 | `Comparison` | So sánh | TD | CompareTable | A |
| 10 | `Planning` | Tính khả thi, trình tự | GQ | ProblemPlan | B |
| 10 | `MultiStepCause` | Nhân quả nhiều bước | TD | ConsequenceChain | A |
| 10 | `StorylineLinking` | Liên kết tuyến truyện | TD | ParallelTracks | A |

Mã kỹ năng là duy nhất toàn hệ thống. Danh mục cung cấp: `ForAge(age)`, `Find(code)`, `DomainsForAge(age)` (lĩnh vực có ít nhất một kỹ năng), `TypesFor(codes)`.

API: `GET /api/v1/RoadmapTemplate/skills?age=8` (quyền xem bộ mẫu như các API đọc hiện có) trả `{ age, domains: [{ code, name, skills: [{ code, name, scoringMode, interactionTypes }] }] }`. `age` ngoài 6–10 → 400 `"Tuổi phải từ 6 đến 10."`.

## 3. Dữ liệu (một migration EF, PostgreSQL)

- `reading_roadmaps`: thêm `TargetAge int NULL`, `Domain text NULL` (enum lưu chuỗi như các enum khác), `OutcomeGoal varchar(500) NULL`. Mẫu cũ giữ NULL.
- Bảng mới `reading_roadmap_skills`: `Id`, `ReadingRoadmapId` (FK, cascade), `SkillCode varchar(50)`, `CreatedAt`, `IsDeleted`; unique `(ReadingRoadmapId, SkillCode)`. Entity `ReadingRoadmapSkill`, navigation `ReadingRoadmap.Skills`.
- `reading_roadmap_items`: thêm `Phase text NULL` (`RoadmapPhase`: `Familiarize`, `Practice`, `Apply`), `FocusInteractionType text NULL` (`ListeningInteractionType`).
- **Bỏ unique index** `(AgeBand, MainCategoryId)` lọc `"Status" = 'Published' AND NOT "IsDeleted"` trên `reading_roadmaps` (đang là bản DB của `ComboUnique`, sẽ chặn nhiều bộ cùng nhóm tuổi + chủ đề). Không thay bằng index mới: tập kỹ năng nằm ở bảng con nên kiểm trùng chỉ ở `combo_unique` (mục 5). Cập nhật `Luong5ModeratorSchemaModelTests` cho khớp. `Down` tạo lại index (thất bại nếu đã có hai bộ Published cùng cặp; ghi rõ trong migration).
- `AgeBand` của mẫu luôn suy từ `TargetAge` (6–8 → `Age_6_8`, 9–10 → `Age_9_10`) khi lưu.

## 4. Moderator soạn mẫu

### 4.1 Lưu thông tin (`POST/PUT /api/v1/RoadmapTemplate`)
`SaveRoadmapRequestDto` thêm `int? TargetAge`, `string? Domain`, `List<string> SkillCodes`, `string? OutcomeGoal`. `AgeBand` thành tùy chọn.

Kiểm (thứ tự, sau các kiểm hiện có về tên / mô tả / chủ đề / reading level / số ngày):
1. `TargetAge` thiếu hoặc ngoài 6–10 → 400 `"Phải chọn tuổi mục tiêu từ 6 đến 10."`
2. `AgeBand` gửi lên mà khác nhóm của `TargetAge` → 400 `"Độ tuổi không khớp tuổi mục tiêu."`
3. `Domain` thiếu / không hợp lệ / không có kỹ năng ở tuổi đó → 400 `"Lĩnh vực không có kỹ năng cho bé {age} tuổi."`
4. `SkillCodes` rỗng → 400 `"Phải chọn ít nhất một kỹ năng mục tiêu."`; trùng mã được gộp.
5. Mã không có, hoặc khác tuổi / lĩnh vực → 400 `"Kỹ năng không thuộc tuổi {age} và lĩnh vực {domain}: {codes}."`
6. `OutcomeGoal` quá 500 ký tự → 400 `"Mục tiêu đầu ra tối đa 500 ký tự."`

Lưu kỹ năng: thay toàn bộ dòng `reading_roadmap_skills` của mẫu. Audit `RoadmapTemplateCreated/Updated` thêm `targetAge`, `domain`, `skills`. Đổi tuổi / lĩnh vực / kỹ năng không tự sửa truyện; kiểm gửi duyệt sẽ báo lệch.

### 4.2 Truyện trong mẫu (`PUT /{id}/items`)
`RoadmapItemInputDto` thêm `string? Phase`, `string? FocusInteractionType`.
- Giá trị không hợp lệ → 400 `"Giai đoạn hoặc tương tác trọng tâm không hợp lệ: {storyIds}."`
- `FocusInteractionType` không thuộc loại tương tác của các kỹ năng của mẫu → 400 `"Tương tác trọng tâm không thuộc kỹ năng của bộ: {storyIds}."`
- Thiếu `Phase` / `FocusInteractionType` vẫn lưu được (bản nháp); kiểm gửi duyệt báo thiếu.
- Audit `RoadmapTemplateItemsSet` thêm `phase`, `focus` theo từng truyện.

### 4.3 Truyện ứng viên (`GET /candidates`)
`CandidateQueryDto` thêm `int? TargetAge`, `string? InteractionType`. Khi có `TargetAge`: lọc nhóm tuổi tương ứng và mỗi truyện trả `ReadyInteractionTypes` (loại tương tác dùng được cho tuổi đó). Khi có thêm `InteractionType`: chỉ trả truyện có loại đó trong `ReadyInteractionTypes`.

**Tương tác dùng được** (`RoadmapInteractionReadiness`, dùng chung cho ứng viên và kiểm gửi duyệt) = điều kiện bé nhận tương tác trong `ChildListeningContent`: thuộc phiên bản `IsCurrent` chưa xóa của truyện, `ParentStoryPackageId == null`, `TargetAge == tuổi`, `StorySceneId != null`, `!IsDeleted`, `Type != ReadAloud`.

### 4.4 Nhân bản (`POST /{id}/clone`)
Sao chép thêm `TargetAge`, `Domain`, `OutcomeGoal`, kỹ năng, `Phase`, `FocusInteractionType`.

### 4.5 Hiển thị
`RoadmapDetailDto`, `RoadmapListItemDto`, `RoadmapReviewInfoDto` thêm `TargetAge`, `Domain` (`{ code, name }`), `OutcomeGoal`, `Skills` (`[{ code, name, scoringMode }]`). `RoadmapStoryDto` thêm `Phase`, `FocusInteractionType`, `FocusReady` (bool).

## 5. Kiểm khi gửi duyệt (`RoadmapSubmissionChecker`)

`RoadmapCheck` thêm `bool IsWarning` (mặc định false); `RoadmapCheckDto` thêm `IsWarning`. `CanSubmit` = mọi kiểm không phải cảnh báo đều đạt. Gửi duyệt (`submit`) vẫn chặn theo `CanSubmit`.

Giữ: `not_empty`, `stories_ready`, `age_match`, `level_in_range`, `no_duplicate_stories`. Thêm:

| Mã | Đạt khi | Thông báo khi lỗi |
|---|---|---|
| `skills_valid` | `TargetAge`, `Domain` có và ≥ 1 kỹ năng, mọi kỹ năng thuộc tuổi + lĩnh vực | `"Bộ phải có tuổi, lĩnh vực và kỹ năng hợp lệ."` |
| `phases_complete` | Mọi truyện có giai đoạn, đủ 3 giai đoạn, theo `Position` giai đoạn không giảm | `"Mỗi truyện cần giai đoạn; bộ cần đủ Làm quen, Rèn luyện, Vận dụng theo đúng thứ tự."` |
| `focus_ready` | Mọi truyện có tương tác trọng tâm thuộc kỹ năng của bộ và dùng được cho `TargetAge` | `"Truyện chưa có tương tác trọng tâm dùng được cho bé {age} tuổi: {storyIds}."` |
| `skills_covered` | Mỗi kỹ năng là trọng tâm của ≥ 1 truyện | `"Kỹ năng chưa có truyện luyện: {names}."` |
| `enough_evidence` (cảnh báo) | Không kỹ năng nào chế độ C/D và mỗi kỹ năng có ≥ 5 truyện | `"Dữ liệu đánh giá ít: {names}."` |

Mẫu không có `TargetAge` (mẫu cũ được nhân bản) trượt `skills_valid` nên không gửi duyệt được cho tới khi bổ sung; các kiểm `phases_complete`, `focus_ready`, `skills_covered`, `enough_evidence` bỏ qua (đạt) khi `skills_valid` trượt vì thiếu tuổi, để không báo lỗi trùng.

`combo_unique` đổi thành: trượt khi có bộ khác (không phải chính nó, không phải bộ nguồn) đang `Published`, chưa lưu trữ, **cùng `TargetAge` và cùng tập kỹ năng**. Thông báo `"Đã có bộ công khai cùng tuổi và cùng kỹ năng (bộ {id}). Hãy Nhân bản bộ đó thay vì tạo bộ mới."`. Mẫu cũ (TargetAge NULL) không còn chặn ai.

Duyệt bởi Moderator khác, checklist, claim, quyết định: không đổi.

## 6. Phụ huynh — Kho lộ trình (`/api/v1/RoadmapLibrary`)

- `RoadmapLibraryQueryDto` thêm `int? TargetAge`, `string? Domain`, `string? SkillCode`. Giá trị sai → 400 như mục 4.1. Lọc theo `SkillCode` dùng `reading_roadmap_skills`.
- `RoadmapLibraryItemDto` thêm `TargetAge`, `Domain`, `Skills`, `OutcomeGoal`, `TotalDays` (= tổng `Days ?? DefaultDaysPerStory`). `RoadmapLibraryStoryDto` thêm `Phase`, `FocusInteractionType`.
- Xem trước / sao chép: nếu bé có `Age` và `Age != TargetAge` → thêm `"target_age_mismatch"` vào `Warnings` của bé. Không chặn sao chép. Logic chép vào `child_roadmap_items` không đổi (2B làm tiếp).

## 7. Seed

- `40_reading_roadmaps.sql`: gán `TargetAge`, `Domain`, `OutcomeGoal` cho 6 bộ hiện có (1, 2, 4, 6 → 7 tuổi; 3, 5 → 9 tuổi) và thêm bộ 7 `Thám tử nhí tìm manh mối` (8 tuổi, TD, Draft, Moderator 11).
- File mới `99_reading_roadmap_skills.sql`: kỹ năng cho bộ 1–7 (bộ 7: `Inference`, `CauseEffect`, `MainIdea`). `Seed-Database.ps1` bắt buộc số liên tục 01..N bằng số bảng trong snapshot; hiện cuối là `98_event_votes.sql`, bảng mới thành 99.
- `41_reading_roadmap_items.sql`: gán `Phase` / `FocusInteractionType` cho các dòng hiện có; thêm 3 truyện cho bộ 7 (truyện Creator công khai 6–8: 13 Làm quen `InferenceQuestion`, 14 Rèn luyện `CauseEffect`, 16 Vận dụng `SceneTitle`).
- Các truyện này chưa có tương tác tuổi 8, nên gửi duyệt bộ 7 trượt `focus_ready` — dùng làm test âm. Đường đạt được phủ bằng unit test. Không seed tương tác mới cho truyện Creator trong 2A.

## 8. Ngoài phạm vi

Đăng ký lộ trình / trạng thái lộ trình của bé (2B); chấm A/B/C/D, tổng hợp, đề xuất, báo cáo (3); tháng/năm sinh (giai đoạn 1); lời mời lộ trình (giai đoạn 4); rubric nhiều tiêu chí; độ khó riêng của tương tác (MVP dùng `Story.ReadingLevel` — đã có khoảng reading level của bộ); frontend (`AI_Storytelling_Frontend`, làm sau).

## 9. Kiểm thử

Unit (`tests/StoryPlatform.UnitTests/Features/RoadmapTemplates`, `.../ChildRoadmaps`):
- Danh mục: 25 kỹ năng, mỗi tuổi chỉ dùng loại thuộc bộ tuổi đó trong `ListeningInteractionPlanner`/`ListeningAgeCatalog`; mã duy nhất; `DomainsForAge`.
- Lưu mẫu: từng lỗi 4.1; suy `AgeBand`; thay kỹ năng; audit.
- Lưu truyện: phase/focus không hợp lệ; focus ngoài kỹ năng.
- Ứng viên: `ReadyInteractionTypes` theo đúng điều kiện dùng được (tuổi khác, chưa gắn cảnh, phiên bản cũ, gói phụ huynh, ReadAloud bị loại); lọc theo loại.
- Checker: từng mã mới đạt / trượt; cảnh báo không chặn `CanSubmit`; `combo_unique` mới; mẫu không tuổi.
- Clone sao chép trường mới.
- Kho: lọc tuổi / lĩnh vực / kỹ năng; DTO trường mới; cảnh báo `target_age_mismatch`.
- `SeedDataAlignmentTests`: kỹ năng trong `99_reading_roadmap_skills.sql` có trong danh mục, đúng tuổi + lĩnh vực của bộ; `FocusInteractionType` trong `41_` thuộc kỹ năng của bộ.
- Integration `Luong5ModeratorSchemaModelTests`: không còn unique `(AgeBand, MainCategoryId)`; có bảng `reading_roadmap_skills` với unique `(ReadingRoadmapId, SkillCode)`.

Chạy `dotnet build`, `dotnet test`. Tài liệu test API: `docs/api/lo-trinh-ky-nang-api-test-guide.html` dựng từ `_template-api-test-guide.html`.
