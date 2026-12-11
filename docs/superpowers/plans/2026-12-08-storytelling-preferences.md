# EP-07 Storytelling Preferences Implementation Plan

> Thực hiện trực tiếp trong phiên (Native). Không có bước commit.

**Goal:** Parent storytelling settings (conversation, voice input mode, Bedtime) and long-term child preferences (playback rate, conversation muted), stored as two jsonb columns and enforced server-side.

**Architecture:** Typed records + a tolerant JSON codec in Application; entities hold `string?` jsonb like existing `ContextJson`. SafetyPolicyService reads/writes parent settings and resets child preferences; ChildReadingService projects effective values into the reading content; ChildStorytellingService enforces them and saves child preferences.

**Tech Stack:** .NET 10, EF Core + Npgsql, xUnit; Next.js, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-08-storytelling-preferences-design.md`

## Global Constraints
- Rate range 0.8–1.2, step 0.05; Bedtime default `min(saved ?? 0.9, 1.0)`.
- Defaults: conversationEnabled true, voiceInputMode `WindowAndPushToTalk`, bedtimeMode false, playbackRate null, conversationMuted false.
- Migration `AddStorytellingPreferences`: create only, never apply.
- No inference about the child's ability; store only the choice.

## Review Focus
- Corrupt or hand-edited jsonb → defaults, never 500.
- Parent PUT from an old client that omits the new fields → settings unchanged.
- Child PATCH for another child's session or an ended session → 404/403.
- Voice turn allowed by mode but voice permission withdrawn → still 403.
- Bedtime turned on mid-session → next STORYTELLER turn rejected.

---

### Task 1: Settings model, storage and parent API

**Việc này làm gì (nói dễ hiểu):** Tạo chỗ lưu cài đặt kể chuyện của phụ huynh và sở thích của bé trong database (hai cột dạng JSON), và cho màn An toàn đọc, sửa, đặt lại các cài đặt đó.

**Cần thêm / còn thiếu:**
- Đã có: `SafetyPolicy`, `ChildProfile`, `SafetyPolicyService` (Owner-only), cột jsonb dạng chuỗi.
- Cần thêm: `StorytellingSettings`/`StorytellingPreferences` + codec; 2 cột jsonb; migration; trường mới trong DTO/request; đặt lại sở thích.
- Còn thiếu / ngoài phạm vi: áp migration vào DB (người dùng tự áp).

**Files:** Create `Application/Features/ReadingSessions/StorytellingPreferenceModels.cs`; Modify `Domain/Entities/SafetyPolicy.cs`, `Domain/Entities/ChildProfile.cs`, their EF configurations, `SafetyPolicyDtos.cs`, `SafetyPolicyService.cs`; Create migration; Test `tests/.../ReadingSessions/StorytellingPreferenceModelsTests.cs`, `tests/.../Safety/SafetyPolicyStorytellingSettingsTests.cs`.

- [ ] Failing tests: codec defaults/clamp/corrupt; PUT saves settings; PUT without fields keeps them; reset clears child prefs; DTO shows child prefs.
- [ ] Implement; `dotnet ef migrations add AddStorytellingPreferences` (create only).
- [ ] Run filtered tests → PASS.

### Task 2: Reading content, enforcement and child preferences endpoint

**Việc này làm gì (nói dễ hiểu):** Khi bé mở truyện, máy chủ gửi kèm tốc độ đã nhớ, trạng thái tắt hội thoại, kiểu micro và Bedtime; máy chủ từ chối hội thoại khi phụ huynh tắt, từ chối micro sai kiểu, bỏ lời mời khi Bedtime; bé đổi tốc độ thì lưu lại.

**Cần thêm / còn thiếu:**
- Đã có: `ReadingContentDto.StorytellingConversationEnabled`, `RequireVoicePermissionAsync`, kiểm cue STORYTELLER.
- Cần thêm: 4 trường nội dung; kiểm `conversationEnabled`, `voiceInputMode`, Bedtime; `UpdatePreferencesAsync` + `PATCH .../storytelling/preferences`.
- Còn thiếu / ngoài phạm vi: HandsFree.

**Files:** Modify `ChildReadingDtos.cs`, `ChildReadingService.cs`, `ChildStorytellingService.cs`, its interface/DTOs, `ChildReadingController.cs`; Test existing `ChildStorytellingServiceTests.cs` + reading content tests.

- [ ] Failing tests for each row of spec §4 and the PATCH rules.
- [ ] Implement; run filtered tests → PASS.

### Task 3: Frontend — Safety "Kể chuyện" section

**Việc này làm gì (nói dễ hiểu):** Thêm mục "Kể chuyện" trên màn An toàn để phụ huynh bật/tắt hội thoại, chọn cách bé nói, bật Bedtime, xem và đặt lại sở thích của bé.

**Cần thêm / còn thiếu:**
- Đã có: `SafetyWorkspace`, `Toggle`, `confirmDialog`, luồng Lưu.
- Cần thêm: component `StorytellingSettingsSection`, kiểu dữ liệu, gửi trường mới khi đổi.
- Còn thiếu / ngoài phạm vi: không.

- [ ] Vitest failing → implement → PASS; tsc; eslint.

### Task 4: Frontend — reader uses preferences

**Việc này làm gì (nói dễ hiểu):** Màn đọc dùng tốc độ và trạng thái hội thoại đã nhớ, lưu lại khi bé đổi, áp Bedtime và kiểu micro.

**Cần thêm / còn thiếu:**
- Đã có: `narrationRate`, `conversationOff`, `listenOnly`, `useStorytellingTurn`.
- Cần thêm: đọc trường mới, gọi PATCH, khoá nút theo chế độ.
- Còn thiếu / ngoài phạm vi: E2E Edge (cần DB đã áp migration).

- [ ] Vitest failing → implement → PASS; full suites both repos.
