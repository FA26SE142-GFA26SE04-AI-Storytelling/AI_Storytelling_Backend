# Thiết kế: truyện trong lộ trình mẫu bị báo "đọc được" sai

Ngày: 2026-12-18. Phạm vi: chỉ Backend (`AI_Storytelling_Backend`).

Trạng thái: người dùng đã duyệt ngày 2026-12-18. Ngày 2026-12-18 người dùng cho Claude code task này (Codex hết hạn mức). Đã triển khai trên nhánh `fix/roadmap-story-availability`, chưa commit.

## 1. Lý do

Lúc test trên prod (2026-12-18), tài khoản phụ huynh mở lộ trình mẫu "Những người bạn đọng vật". Truyện đầu tiên, "Món Quà Giáng Sinh Của Nhím Gai" (truyện #79), không có trong thư viện cộng đồng và `GET /api/v1/Story/79` trả 404. Dù vậy, `GET /api/v1/RoadmapLibrary/{id}` vẫn trả `isAvailable = true` cho truyện này. Kết quả là dialog không gắn nhãn "Không còn đọc được" và thẻ lộ trình vẫn ghi "3 truyện".

Nguyên nhân là backend có ba quy tắc khác nhau cho câu hỏi "truyện này còn đọc được không":

| Nơi | Quy tắc hiện tại |
|---|---|
| Thư viện cộng đồng, `StoryService.LoadPublishedCreatorStoriesAsync` | Hiện truyện khi: chưa xóa, `Scope = Creator`, `IsPublished`, `Status = Ready`, `ArchivedAt`, `TrashedAt` và `WorkspaceRemovedAt` đều null |
| Thêm truyện cho bé, `ChildRoadmapEligibility.EvaluateCoreAsync` | Coi là không đọc được (`StoryUnavailable`) khi: đã xóa, **hoặc** `Status != Ready`, **hoặc** đã lưu trữ, **hoặc** truyện Creator có `!IsPublished` |
| Lộ trình mẫu, `RoadmapNeedsUpdate.IsRetired` | Chỉ coi là "retired" khi: null, đã xóa, `Status = Rejected`, hoặc đã lưu trữ |

Hai luồng gỡ truyện của kiểm duyệt (`ContentReportReviewService.Decision.cs`) đặt `IsPublished = false` mà không làm `IsRetired` đổi kết quả:

- **Yêu cầu sửa và gửi lại** (`RequestEditAndResubmit`). Truyện bị gỡ **tạm thời**: Creator sửa xong, gửi lại và được duyệt thì truyện lại được công khai.
- **Gỡ và khóa nhưng không lưu trữ** (nhánh `else if` khoảng dòng 440: `IsPublished = false`, `ModerationOutcome = RemoveAndLock`, `Status` giữ nguyên). Truyện bị gỡ **vĩnh viễn**, nhưng `IsRetired` không nhận ra nên admin không được báo lộ trình mẫu "cần cập nhật".

Phần của bé đã đúng. Cả hai luồng gỡ đều chạy `ChildRoadmapArchiveHandler`, chuyển các chặng Waiting/Open sang `Skipped` (`StoryUnavailable`). Khi chép lộ trình mẫu cho bé, `ChildRoadmapEligibility` cũng bỏ qua truyện này. Lỗi chỉ nằm ở phần **hiển thị cho phụ huynh** và **cờ cảnh báo cho admin**.

Chưa xác nhận truyện #79 rơi vào luồng nào, vì log prod chỉ giữ 7 ngày. Có thể kiểm tra bằng câu truy vấn chỉ đọc sau:

```sql
SELECT "Id", "Title", "Scope", "Status", "IsPublished", "UnpublishedAt", "ModerationOutcome",
       "ArchivedAt", "TrashedAt", "WorkspaceRemovedAt", "IsDeleted"
FROM stories WHERE "Id" = 79;
```

## 2. Mục tiêu

1. `isAvailable` của từng truyện trong `GET /api/v1/RoadmapLibrary/{roadmapId}` dùng **cùng điều kiện** với bước thêm truyện cho bé. Truyện mà bé sẽ không nhận được thì phụ huynh phải thấy `isAvailable = false`.
2. Truyện Creator bị **gỡ và khóa vĩnh viễn** (`ModerationOutcome = RemoveAndLock`) được coi là retired. Nhờ vậy lộ trình mẫu chứa truyện đó có `needsUpdate = true` và được tính vào `retiredStoryCount` / `retiredStoryIds` ở các màn của admin và kiểm duyệt.
3. Điều kiện "đọc được ngay lúc này" chỉ viết ở một chỗ. `ChildRoadmapEligibility` và `RoadmapLibraryService` cùng gọi chỗ đó, để ba quy tắc không lệch nhau thêm lần nữa.

## 3. Không làm

- Không đổi giao diện frontend. Nhãn "Không còn đọc được" trong `TemplateDialog.tsx` vẫn giữ nguyên, kể cả với truyện chỉ bị gỡ tạm thời. Đổi chữ là việc riêng của frontend nếu nhóm muốn.
- Không đổi `StoryCount` trên thẻ lộ trình (vẫn đếm mọi chặng). Dialog đã tự đếm số truyện đọc được từ `isAvailable`.
- Không đổi API, DTO, schema hay migration. Không đổi dữ liệu prod, kể cả lỗi chính tả "đọng vật": admin tự sửa tên trên màn quản lý.
- Không đổi logic chép lộ trình, đẩy chặng tiếp theo (`ChildRoadmapAdvancer`) hay `ChildRoadmapArchiveHandler`.

## 4. Phản mục tiêu (sửa xong mà xảy ra là sai)

- Truyện **tạm thời** chưa Ready (ví dụ `MediaProcessing` khi Creator làm lại media) hoặc bị **yêu cầu sửa** làm lộ trình mẫu bị gắn `needsUpdate`. Admin sẽ thay truyện không cần thay. Test cũ `NotReadyStory_IsNotRetired` phải tiếp tục pass.
- Hành vi của bé thay đổi: bé nhận được truyện trước đây bị chặn, hoặc bị chặn truyện trước đây nhận được. Thay `ChildRoadmapEligibility` bằng hàm dùng chung không được làm đổi kết quả của nó, kể cả với truyện Parent (`Scope = Parent`, không cần `IsPublished`) và truyện editor của gia đình (kiểm tra `IsEditorStory` giữ nguyên vị trí và thứ tự).

## 5. Phương án

**A. Mở rộng `IsRetired` thành "mọi truyện Creator chưa công khai".** Ít code nhất, nhưng bị gỡ tạm thời (yêu cầu sửa) cũng thành retired. Admin sẽ nhận cảnh báo giả, và `MyRoadmapService` ẩn các chặng cũ có truyện đó. Loại vì vi phạm mục 4.

**B. Tách hai khái niệm (đã chọn).**
- *Retired*: truyện mất hẳn, admin cần thay. Quy tắc cũ cộng thêm trường hợp gỡ và khóa. Dùng cho `needsUpdate`, `retiredStory*` và `MyRoadmapService`, đúng những chỗ đang dùng hôm nay.
- *Readable now*: bé có nhận được truyện ngay lúc này không. Dùng cho `isAvailable` của lộ trình mẫu và cho `ChildRoadmapEligibility`.

**C. Sửa ở frontend bằng cách đối chiếu với danh sách cộng đồng.** Loại: dữ liệu sai vẫn nằm ở API, cảnh báo của admin vẫn sai, và quy tắc vẫn bị nhân bản.

## 6. Quy tắc nghiệp vụ

Trong `RoadmapNeedsUpdate` (`src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapNeedsUpdate.cs`):

```csharp
// Truyện mất hẳn: admin cần thay trong lộ trình mẫu. Tạm thời chưa đọc được thì không tính.
public static bool IsRetired(Story? story) =>
    story == null
    || story.IsDeleted
    || story.Status == StoryStatus.Rejected
    || story.ArchivedAt != null
    || (story.Scope == StoryScope.Creator && story.ModerationOutcome == StoryModerationOutcome.RemoveAndLock);

// Bé nhận được truyện này ngay lúc này không (cùng điều kiện với bước thêm truyện cho bé).
public static bool IsReadableNow(Story? story) =>
    story != null
    && !story.IsDeleted
    && story.Status == StoryStatus.Ready
    && story.ArchivedAt == null
    && (story.Scope != StoryScope.Creator || story.IsPublished);
```

Tên và vị trí là quyết định của thiết kế này. Codex không tự đổi.

Áp dụng như sau:

| Chỗ | Trước | Sau |
|---|---|---|
| `RoadmapLibraryService.GetAsync`, `IsAvailable` (khoảng dòng 157) | `!IsRetired(story)` | `IsReadableNow(story)` |
| `ChildRoadmapEligibility.EvaluateCoreAsync`, khối `Status != Ready \|\| ArchivedAt != null \|\| (Creator && !IsPublished)` (khoảng dòng 70–75) | điều kiện viết tại chỗ | `if (!RoadmapNeedsUpdate.IsReadableNow(story)) return ChildRoadmapSkipReason.StoryUnavailable;`. Kiểm tra `story == null \|\| IsDeleted` → `SourceDeleted` và kiểm tra `IsEditorStory` giữ nguyên, đứng **trước** dòng này |
| `RoadmapLibraryService.GetAsync`, `needsUpdate` truyền cho `Fill` | `stepDtos.Any(step => !step.IsAvailable)` | `items.Any(item => IsRetired(story của item))`. Quyết định thêm lúc triển khai: trước đây `IsAvailable` luôn bằng `!IsRetired` nên hai cách tính trùng nhau; sau khi tách thì phải tính `needsUpdate` theo `IsRetired`, nếu không truyện tạm gỡ sẽ bật cờ (vi phạm mục 4) |
| Mọi chỗ khác đang gọi `IsRetired` / `RetiredStoriesByRoadmapAsync` | không đổi lời gọi | tự nhận thêm trường hợp gỡ và khóa |

`RoadmapNeedsUpdate` đang là `internal static class` trong assembly Application, nên `ChildRoadmapEligibility` (cùng assembly) gọi được. Application chưa có `InternalsVisibleTo` (đã kiểm ngày 2026-12-18), nên test đi qua service như test hiện có (`RoadmapTemplateService`, `RoadmapLibraryService`, `ChildRoadmapEligibility`). **Không** đổi `internal` thành `public`, và không thêm `InternalsVisibleTo`.

`MyRoadmapService` vẫn dùng `IsRetired` để lọc chặng hiển thị. Sau thay đổi, chặng có truyện bị gỡ và khóa sẽ bị ẩn khỏi lộ trình của bé, kể cả chặng đã đọc xong. Hôm nay truyện bị lưu trữ cũng bị ẩn như vậy, nên đây là hành vi nhất quán và được chấp nhận. Các chặng Waiting/Open của truyện đó đã bị `ChildRoadmapArchiveHandler` chuyển sang Skipped từ lúc gỡ.

## 7. Trường hợp biên

| Truyện | `IsRetired` | `IsReadableNow` | `isAvailable` (lộ trình mẫu) |
|---|---|---|---|
| Creator, Ready, đã công khai | false | true | true |
| Creator, bị yêu cầu sửa (`IsPublished = false`, `RequestEditAndResubmit`, `Status` vẫn Ready) | false | false | false |
| Creator, gỡ và khóa không lưu trữ (`IsPublished = false`, `RemoveAndLock`) | **true** | false | false |
| Creator, gỡ và khóa có lưu trữ (`Rejected` + `ArchivedAt`) | true | false | false |
| Creator, đã công khai nhưng đang `MediaProcessing` | false | false | false |
| Creator, `RemoveAndLock` nhưng sau đó được duyệt lại (`ModerationOutcome` đổi khác `RemoveAndLock`) | false | theo các trường còn lại | theo `IsReadableNow` |
| Parent (`Scope = Parent`), Ready, `IsPublished = false` | false | true | true |
| Không tìm thấy (`story == null`) hoặc `IsDeleted` | true | false | false |

Code có gán lại `ModerationOutcome = Approved` ở luồng duyệt. Quy tắc chỉ đọc giá trị hiện tại, không cần lịch sử, nên nếu truyện được duyệt lại thì cờ retired tự tắt.

## 8. File cần sửa

- `src/Core/StoryPlatform.Application/Features/RoadmapTemplates/RoadmapNeedsUpdate.cs`: thêm điều kiện gỡ và khóa vào `IsRetired`, thêm `IsReadableNow`.
- `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/RoadmapLibraryService.cs`: `IsAvailable` dùng `IsReadableNow`.
- `src/Core/StoryPlatform.Application/Features/ChildRoadmaps/Services/ChildRoadmapEligibility.cs`: thay khối điều kiện viết tại chỗ bằng `IsReadableNow`, không đổi kết quả.
- `tests/StoryPlatform.UnitTests/Features/RoadmapTemplates/RoadmapNeedsUpdateTests.cs`: test mới (mục 9).
- `tests/StoryPlatform.UnitTests/Features/ChildRoadmaps/RoadmapLibraryServiceTests.cs`: test mới (mục 9).
- Nếu cần, thêm test cho `ChildRoadmapEligibility` vào file test hiện có của nó, không tạo file mới khi đã có file phù hợp.

Không sửa file nào khác. Không sửa kỳ vọng của test cũ.

## 9. Test cần viết (viết trước, chạy thấy fail rồi mới sửa code)

Trong `RoadmapNeedsUpdateTests` (dùng `RoadmapHarness`, mặc định truyện là Creator, Ready, đã công khai):

1. `RemovedAndLockedStory_IsRetired`: truyện 11 có `IsPublished = false`, `ModerationOutcome = RemoveAndLock`, `Status` vẫn Ready → hàng có `NeedsUpdate = true`, `RetiredStoryCount = 1`, `RetiredStoryIds = [11]`.
2. `StoryAwaitingCreatorEdit_IsNotRetired`: truyện 11 có `IsPublished = false`, `ModerationOutcome = RequestEditAndResubmit` → `NeedsUpdate = false`, `RetiredStoryCount = 0`.

Trong `RoadmapLibraryServiceTests` (luồng phụ huynh, `GetAsync`):

3. `Get_UnpublishedCreatorStory_IsNotAvailable_ButTemplateDoesNotNeedUpdate`: một truyện bị yêu cầu sửa → `IsAvailable = false` cho truyện đó, các truyện khác vẫn `true`, `detail.NeedsUpdate = false`.
4. `Get_RemovedAndLockedStory_IsNotAvailable_AndTemplateNeedsUpdate`: → `IsAvailable = false`, `detail.NeedsUpdate = true`.
5. `Get_StoryInMediaProcessing_IsNotAvailable`: `Status = MediaProcessing`, vẫn công khai → `IsAvailable = false`, `detail.NeedsUpdate = false`.

Cho `ChildRoadmapEligibility` (giữ nguyên hành vi). Nếu đã có test phủ các trường hợp này thì chỉ cần chạy lại, nếu chưa có thì thêm:

6. Truyện Parent, Ready, `IsPublished = false` → không bị `StoryUnavailable`.
7. Truyện Creator chưa công khai → `StoryUnavailable`; truyện đã xóa → `SourceDeleted`.

Test cũ phải pass nguyên vẹn, nhất là `NotReadyStory_IsNotRetired`, `Get_ReturnsOrderedStoriesWithDaysAndAvailability`, `PublishedRoadmapWithArchivedStories_IsFlaggedWithCountAndIds` và các test trong `PublishedContentReviewServiceTests`, `ChildRoadmapArchiveHandlerTests`. Nếu test cũ nào hỏng thì dừng và báo lại, không sửa kỳ vọng.

Lệnh kiểm chứng:

```
dotnet build StoryPlatform.slnx
dotnet test tests/StoryPlatform.UnitTests --filter "FullyQualifiedName~RoadmapNeedsUpdate|FullyQualifiedName~RoadmapLibraryService|FullyQualifiedName~ChildRoadmap|FullyQualifiedName~PublishedContentReview|FullyQualifiedName~RoadmapTemplate"
dotnet test StoryPlatform.slnx
```

## 10. Tài liệu cần cập nhật (Claude làm sau khi review)

- `docs/API_FRONTEND_ACTOR_FLOWS.md`, dòng mô tả `GET /api/v1/RoadmapLibrary/{roadmapId}` (khoảng dòng 204): ghi rõ `isAvailable = false` khi bé không nhận được truyện ngay lúc này, gồm cả truyện bị gỡ tạm thời. Ghi rõ `needsUpdate` chỉ bật khi truyện mất hẳn: xóa, từ chối, lưu trữ, hoặc gỡ và khóa.

## 11. Ràng buộc

- Không đổi API/DTO/schema, không migration, không chạm dữ liệu prod.
- Ràng buộc an toàn trẻ em giữ nguyên. Thay đổi chỉ làm phụ huynh và admin thấy **nhiều** truyện không đọc được hơn. Không được mở thêm đường nào cho bé đọc truyện chưa công khai.
- Tôn trọng kiến trúc hiện có: quy tắc nằm ở Application, không đẩy xuống Domain hay Api.
- Không đọc, in hay chép `appsettings.*.json`, `.env` hay connection string.
