# 3 — Chấm điểm kỹ năng, báo cáo và đề xuất lộ trình — Thiết kế

Ngày: 2026-11-30. Nguồn nghiệp vụ: `Plan_lo_trinh_To_Ke_Chuyen.docx` mục 6, 7 và 9 bước 3–5, kèm các điều chỉnh đã chốt. Phụ thuộc 2A (kỹ năng của bộ mẫu) và 2B (đăng ký lộ trình). **Không thêm bảng hay migration**: điểm tính khi đọc từ các lần trả lời đã lưu.

## 1. Mục tiêu

Phụ huynh thấy con tiến bộ ở kỹ năng nào: hồ sơ kỹ năng theo tuổi hiện tại, báo cáo từng lộ trình (trước và sau), và gợi ý lộ trình tiếp theo. Mọi kết luận chỉ đưa ra khi đủ dữ liệu; bỏ qua hay thiếu dữ liệu không bị coi là yếu; hệ thống không tự đổi lộ trình đang học.

## 2. Quyết định đã chốt

| Câu hỏi | Chọn |
|---|---|
| Đủ mẫu để so sánh trước / sau | Mỗi mốc ít nhất 1 lượt hợp lệ; nếu một mốc dưới 5 lượt thì gắn `smallSample = true` ("mẫu nhỏ, chỉ tham khảo") |
| Hồ sơ kỹ năng theo tuổi | Chỉ kỹ năng của **tuổi hiện tại** của bé (`ChildProfile.Age`) |
| Chế độ B (rubric) | MVP chấm như A (rubric nhiều tiêu chí để sau) |
| Ngưỡng và cửa sổ | 80 / 60; 30 ngày gần nhất; tối thiểu 5 lượt thuộc ít nhất 2 truyện; trọng số bằng nhau |

## 3. Chấm điểm một tương tác (`ListeningScoreCalculator`)

Với một bé và một tương tác, chỉ xét các lần thử trong **phiên đầu tiên** có thử tương tác đó (bé đọc lại không tăng mẫu), xếp theo `AttemptedAt` rồi `Id`:
- Không có lần thử nào → không tham gia (`Participated = false`).
- Mọi lần thử có `IsMatch = null` (loại chỉ ghi nhận) → `Participated = true`, không điểm.
- Chưa "xong" theo `ChildListeningContent.IsAttempted` (chưa khớp và chưa đủ số lần để lộ đáp án) → `Participated = true`, không điểm.
- Mỗi đơn vị: lần thử đầu khớp → **100**; khớp ở lần sau → **50**; không khớp lần nào mà đã xong → **0**.
- Đơn vị: `CauseEffect` và `TrueFalse` tính theo từng thẻ (nhóm theo `SelectedOptionId`) rồi lấy trung bình; mọi loại khác là một đơn vị.
- Thời điểm của lượt = `AttemptedAt` của lần thử đầu tiên; tương tác phải có `ParentStoryPackageId = null`, chưa xóa.

## 4. Dữ liệu điểm của một bé (`ChildSkillScores`)

- `LoadAsync(unitOfWork, childProfileId)` trả `ScoredInteraction { InteractionId, Type, TargetAge, StoryId, ReadingLevel, At, Score?, Participated }` cho mọi tương tác bé đã thử.
- `LoadVoiceAsync(unitOfWork, childProfileId)` trả `VoiceRecord { Type, TargetAge, StoryId, At, Good, Retry, Skipped, Total }` từ `read_aloud_recordings` có `ListeningInteractionId`.

## 5. Hồ sơ kỹ năng (`SkillProfileBuilder`)

Với mỗi kỹ năng của tuổi hiện tại, trong 30 ngày gần nhất, chỉ tính tương tác cùng loại của kỹ năng và `TargetAge` = tuổi kỹ năng:
- **Chế độ A / B:** `validTurns` = số lượt có điểm, `storyCount` = số truyện khác nhau. Đủ khi `validTurns ≥ 5` và `storyCount ≥ 2`: `score` = trung bình; nhãn `Good` (≥ 80) / `Developing` (60 đến dưới 80) / `NeedsPractice` (dưới 60). Chưa đủ: `InsufficientData`, `score = null`, nhưng `observedScore` vẫn cho xem.
- **Chế độ C:** không điểm; `Voice` = tổng từ nhận rõ / cần đọc lại / bỏ qua / tổng từ và số bản ghi; nhãn `VoiceObservation` (hoặc `InsufficientData` khi chưa có bản ghi).
- **Chế độ D:** không điểm; `participatedCount`; nhãn `ParticipationOnly`.
- Văn bản nhãn: `Good` "Thực hiện tốt", `Developing` "Đang phát triển", `NeedsPractice` "Cần ưu tiên rèn luyện", `InsufficientData` "Chưa đủ dữ liệu", `VoiceObservation` "Quan sát riêng", `ParticipationOnly` "Chỉ ghi nhận".

## 6. Báo cáo một đăng ký (`EnrollmentReportBuilder`)

Với mỗi kỹ năng của bộ mẫu: các lượt có điểm của tương tác cùng loại, đúng `targetAge` của bộ, trên truyện thuộc đăng ký (không giới hạn 30 ngày).
- `overallScore` / `overallTurns`: trung bình toàn đăng ký (quan sát); C có `voice`, D có `participatedCount`.
- So sánh (chỉ A / B): mốc **trước** = truyện giai đoạn `Familiarize`, mốc **sau** = giai đoạn `Apply`. Cần mỗi mốc ≥ 1 lượt có điểm và chênh lệch trung bình reading level giữa hai mốc ≤ 1. Đạt: `status = "Compared"`, `delta = sau − trước`, `smallSample = trước < 5 hoặc sau < 5 lượt`. Không đạt: `status = "NotComparable"`, `reason` ∈ `no_before`, `no_after`, `difficulty_gap`, `difficulty_unknown`, `mode_not_scored`; không kết luận tiến bộ.
- `validInteractionCount` = số lượt có điểm trên truyện của đăng ký (đúng tuổi bộ); `neededRetryCount` = số lượt có điểm dưới 100.
- Kèm `enrollment` (chi tiết đăng ký của 2B, gồm tiến độ truyện).

## 7. Đề xuất lộ trình (`RoadmapRecommender`)

- Bé chưa có tuổi cụ thể (`Age` null hoặc ngoài 6–10) → `mode = "NoAge"`, danh sách rỗng.
- Kỹ năng yếu = kỹ năng chế độ A / B có nhãn `NeedsPractice`.
- Ứng viên = bộ `Published`, chưa lưu trữ, `TargetAge` = tuổi bé, **loại các bộ bé đang có đăng ký mở** (`NotStarted` / `InProgress`).
- Có kỹ năng yếu: lọc ứng viên có kỹ năng trùng; xếp theo (1) số kỹ năng yếu bao phủ giảm dần, (2) reading level của bé (`LearningProfile.ReadingLevel`) nằm trong khoảng của bộ trước, (3) bộ chưa từng hoàn thành trước, (4) công khai mới hơn, (5) `Id`. `mode = "Targeted"`. Không có ứng viên trùng → `mode = "NoMatch"`, trả toàn bộ ứng viên theo tuổi (xếp mới nhất trước), không kết luận thiếu hụt.
- Không có kỹ năng yếu: không kỹ năng A / B nào đủ dữ liệu → `mode = "NoData"`; ngược lại → `mode = "NoWeakSkill"`. Cả hai trả ứng viên theo tuổi, mới nhất trước.
- Kỹ năng C / D không bao giờ làm kỹ năng yếu. Chỉ đọc, không ghi, không tự gán.

## 8. API (chủ hồ sơ, `ChildRoadmapController`)

| API | Trả |
|---|---|
| `GET /api/v1/ChildRoadmap/{childProfileId}/skills` | `ChildSkillProfileDto { childProfileId, age?, windowDays, skills[], message? }`; bé chưa có tuổi → `skills = []`, `message = "Hồ sơ chưa có tuổi cụ thể nên chưa có hồ sơ kỹ năng."` |
| `GET /api/v1/ChildRoadmap/{childProfileId}/enrollments/{enrollmentId}/report` | `ChildEnrollmentReportDto` |
| `GET /api/v1/ChildRoadmap/{childProfileId}/recommendations` | `ChildRoadmapRecommendationsDto { childProfileId, age?, mode, message?, weakSkills[], roadmaps[] }` |

Quyền như các API lộ trình: `Parent.ChildProfileManage` + chủ hồ sơ (`EnsureOwnerAsync`); đăng ký không thuộc bé → 404 `"Đăng ký lộ trình"`.

## 9. Ngoài phạm vi
Rubric nhiều tiêu chí (B), chấm theo từng ô cho các loại xếp thẻ lớn, theo dõi "gợi ý" ngoài việc thử lại, thông báo, biểu đồ, màn hình bé, frontend, lời mời lộ trình (giai đoạn 4).

## 10. Kiểm thử
Unit: máy chấm (100 / 50 / 0 / null, phiên đầu, `CauseEffect`, `TrueFalse`, `EventOrdering`, chỉ ghi nhận); nạp điểm (phiên đầu, loại tương tác gói phụ huynh / đã xóa); hồ sơ kỹ năng (ngưỡng 5 lượt / 2 truyện, 80 / 60, cửa sổ 30 ngày, tuổi khác, C, D); báo cáo (so sánh đạt / từng lý do không đạt, `smallSample`, đếm); đề xuất (mọi `mode`, xếp hạng, loại bộ đang học); dịch vụ (quyền, 404, bé chưa có tuổi); controller và snapshot phân quyền. Chạy `dotnet build`, `dotnet test`. Tài liệu test API: `docs/api/bao-cao-ky-nang-api-test-guide.html` (có kịch bản SQL tạo lần thử mẫu vì seed chưa có lần thử nào).
