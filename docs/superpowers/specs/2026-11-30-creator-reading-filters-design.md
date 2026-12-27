# Bộ lọc chi tiết cho thống kê lượt đọc của Creator — thiết kế

Ngày: 2026-11-30 · Trạng thái: đã triển khai (Codex), Claude đã review và chạy test; chờ chủ repo commit

## 1. Vì sao cần sửa

Tab "Lượt đọc" trong trang Thống kê của Creator hiện chỉ lọc được theo thời gian (Tháng này, Tháng trước, 3 tháng, Tuỳ chọn). Bảng "Theo từng truyện" luôn xếp theo lượt hợp lệ giảm dần và chỉ có truyện **đang xuất bản**. Creator không có cách nào để:
- tìm nhanh một truyện;
- so sánh theo độ tuổi hay thể loại;
- xem lại truyện đã gỡ nhưng vẫn có lượt đọc trong kỳ;
- sắp xếp theo cột khác (ví dụ tìm truyện có tỉ lệ đọc xong thấp);
- xem biểu đồ 6 tháng của riêng một truyện.

Backend đã nhận `storyId` ở `GET /CreatorStatistics/reading`, nhưng Frontend chưa dùng.

## 2. Mục tiêu, không làm, phản mục tiêu

**Mục tiêu**
- Tab Lượt đọc có:
  - tìm theo tên;
  - lọc theo độ tuổi, thể loại, trạng thái;
  - sắp xếp theo mọi cột;
  - nút "Xem riêng" một truyện.
- Các ô tổng tính lại theo các truyện đang hiện trong bảng.
- Biểu đồ 6 tháng theo truyện đang xem riêng, hoặc theo tất cả.

**Không làm**
- Không lọc theo bé, gia đình hay bất kỳ dữ liệu nào của trẻ.
- Không thêm bộ lọc cho tab Thu nhập, Nội dung hay Nhận tiền.
- Không đổi cách tính lượt xem, đọc xong, hợp lệ hay yêu thích.
- Không đưa bộ lọc lên server. Lọc, tìm và sắp xếp chạy trên trình duyệt, vì mỗi Creator chỉ có vài chục truyện.
- Không lưu bộ lọc khi tải lại trang.

**Phản mục tiêu**
- Response lộ mã hoặc tên hồ sơ trẻ. Test hiện có đã kiểm điều này và phải tiếp tục pass.
- Creator xem được truyện của Creator khác qua `storyId`. Backend đã trả 403 và phải giữ nguyên.
- Ô tổng không khớp với tổng các dòng đang hiện.
- Tab chậm rõ rệt vì gọi API mỗi lần gõ phím.

## 3. Phương án

| Phương án | Kết luận |
|---|---|
| **A. Backend trả thêm thông tin mỗi dòng (độ tuổi, thể loại, trạng thái) và gồm cả truyện đã gỡ có hoạt động trong kỳ; Frontend lọc, tìm, sắp xếp trên trình duyệt; "Xem riêng" dùng `storyId` có sẵn** | **Chọn** |
| B. Mỗi bộ lọc là một tham số API, lọc trên server | Loại. API phức tạp hơn mà không nhanh hơn với vài chục truyện |

## 4. Backend

### 4.1 Thêm trường cho mỗi dòng truyện

`CreatorStoryReadingDto` thêm:

| Thuộc tính (C#) | JSON | Giá trị |
|---|---|---|
| `AgeBand` | `ageBand` | `Story.AgeBand` (ví dụ `"6-8"`, `"9-10"`) |
| `Genre` | `genre` | `Story.Genre`, có thể `null` |
| `IsPublished` | `isPublished` | `true` nếu truyện đang xuất bản. Dùng đúng hàm `IsCurrentlyPublished` hiện có trong `CreatorStatisticsService` |

Không thêm trường nào khác. Không thêm dữ liệu của trẻ.

### 4.2 Gồm cả truyện đã gỡ có hoạt động trong kỳ

Trong `GetReadingAsync`, khi **không** truyền `storyId`, danh sách dòng gồm:
- mọi truyện của Creator **đang xuất bản**, như hiện tại, kể cả khi 0 lượt; và
- mọi truyện của Creator **không còn xuất bản** (đã gỡ, bị từ chối, về nháp) nhưng có **ít nhất 1 lượt xem** (phiên mở trong kỳ) **hoặc ít nhất 1 lượt hợp lệ** trong kỳ.

Các ô tổng (`Views`, `CompletedReadings`, `ValidReads`, `Favorites`, `CompletionRate`) vẫn là tổng của mọi dòng trả về. Đây là thay đổi có chủ đích: tổng nay gồm cả truyện đã gỡ có hoạt động trong kỳ, khớp với tab Thu nhập vốn đã liệt kê truyện đã gỡ có lượt hợp lệ.

Khi truyền `storyId`, giữ nguyên hành vi hiện tại:
- truyện của mình thì trả đúng một dòng, dù trạng thái nào;
- truyện của người khác trả 403;
- không tồn tại trả 404.

Thứ tự dòng không quan trọng vì Frontend tự sắp xếp. Giữ `OrderBy(story.Id)` như hiện tại.

### 4.3 File Backend

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/DTOs/CreatorStatisticsDtos.cs` | 3 trường mới ở `CreatorStoryReadingDto` |
| `src/Core/StoryPlatform.Application/Features/CreatorStatistics/Services/CreatorStatisticsService.cs` | `GetReadingAsync`: chọn dòng theo mục 4.2, điền 3 trường mới. Không đổi `SelectOwnStories` nếu các nơi khác (`GetRevenueAsync`) đang dùng; thêm logic riêng cho tab Lượt đọc |

Không đổi schema, không migration.

## 5. Frontend

### 5.1 Giao diện

```
[Tháng này] [Tháng trước] [3 tháng] [Tuỳ chọn]                      ← giữ nguyên

🔍 Tìm truyện…   [Độ tuổi: Tất cả ▾] [Thể loại: Tất cả ▾] [Trạng thái: Đang xuất bản ▾]

(khi đang xem riêng)  Đang xem riêng: «Mưu lược trên dòng Bạch Đằng»  [✕ Xem tất cả]

 Lượt xem | Đọc xong | Tỉ lệ hoàn thành | Lượt đọc hợp lệ | Yêu thích   ← tổng các dòng đang hiện
 Lượt đọc hợp lệ 6 tháng gần nhất                                       ← tất cả, hoặc truyện xem riêng

 Theo từng truyện
 Truyện ▲▼ | Độ tuổi | Thể loại | Xem ▲▼ | Đọc xong ▲▼ | Tỉ lệ ▲▼ | Hợp lệ ▲▼ | Yêu thích ▲▼ | (Xem riêng)
```

### 5.2 Quy tắc

| Bộ lọc | Quy tắc |
|---|---|
| Tìm truyện | Lọc theo tên, không phân biệt hoa thường **và không phân biệt dấu tiếng Việt** (ví dụ gõ "bach dang" ra "Bạch Đằng"). Áp ngay khi gõ, không gọi API |
| Độ tuổi | `Tất cả` / `6–8 tuổi` / `9–10 tuổi`. Danh sách lấy từ các giá trị `ageBand` có trong dữ liệu |
| Thể loại | `Tất cả` + các giá trị `genre` khác nhau có trong dữ liệu, xếp theo ABC. `genre` null hiện là "Chưa phân loại" |
| Trạng thái | *(Cập nhật 27/12/2026: mặc định là `Tất cả`, xem `AI_Storytelling_Frontend/src/docs/superpowers/specs/2026-12-27-creator-statistics-clarity-design.md`)* `Đang xuất bản` (mặc định cũ) / `Đã gỡ` (`isPublished == false`) / `Tất cả` |
| Sắp xếp | Bấm tiêu đề cột: Truyện (ABC theo tiếng Việt), Xem, Đọc xong, Tỉ lệ, Hợp lệ, Yêu thích. Bấm lần nữa đổi chiều. Mặc định: Hợp lệ giảm dần, giống hiện tại. Cột đang sắp xếp có mũi tên chỉ chiều. Bằng nhau thì xếp theo tên |
| Ô tổng | Tính từ các dòng **đang hiện sau khi lọc**: tổng `views`, `completedReadings`, `validReads`, `favorites`. Tỉ lệ hoàn thành = tổng đọc xong ÷ tổng xem, xem = 0 thì 0. Không lấy tổng từ API khi đang lọc |
| Xem riêng | Nút ở mỗi dòng. Khi bấm: ô tổng chỉ tính dòng đó; biểu đồ 6 tháng gọi lại API với `storyId` cho từng tháng; hiện dải "Đang xem riêng: …" kèm nút "Xem tất cả". Đổi kỳ thời gian thì vẫn giữ truyện đang xem riêng |
| Không có dòng nào khớp | Bảng hiện "Không có truyện nào khớp bộ lọc." Ô tổng hiện 0 |
| Biểu đồ khi không xem riêng | Giữ như hiện tại: tổng `validReads` của API theo từng tháng, không theo bộ lọc. Có ghi chú nhỏ "Tính trên tất cả truyện" để không gây hiểu nhầm |

Mọi chữ hiển thị bằng tiếng Việt. Màu chỉ dùng token, cỡ chữ theo thang `--fs-*`, theo `src/AGENTS.md`. Bảng giữ class `stack-table` để hiện tốt trên điện thoại. Ô chọn dùng control có sẵn của dự án nếu có, không thêm thư viện mới.

### 5.3 File Frontend (tính từ `AI_Storytelling_Frontend/src`)

| File | Thay đổi |
|---|---|
| `app/types/backendContracts.ts` | `CreatorStoryReadingDto` thêm `ageBand: string; genre: string \| null; isPublished: boolean` |
| `app/services/creatorStatisticsService.ts` | `reading(periodStart, periodEnd, signal?, storyId?)`: thêm `storyId` tùy chọn vào query |
| `app/features/staff/CreatorReadingTab.tsx` | Giữ việc tải dữ liệu và bố cục. Dùng hai component mới |
| `app/features/staff/creator-reading/CreatorReadingFilters.tsx` (**mới**) | Ô tìm và ba ô chọn |
| `app/features/staff/creator-reading/CreatorReadingTable.tsx` (**mới**) | Bảng có sắp xếp theo cột và nút "Xem riêng" |
| `app/features/staff/creator-reading/readingFilters.ts` (**mới**) | Hàm thuần: bỏ dấu tiếng Việt, lọc, sắp xếp, tính tổng. Dễ test riêng |
| CSS (nếu cần) | Trong `app/styles/features/staff/…` theo quy ước, chỉ dùng token |

Lý do tách file: `CreatorReadingTab.tsx` hiện 152 dòng, thêm bộ lọc và sắp xếp sẽ vượt mức khoảng 250 dòng của quy ước.

## 6. Trường hợp biên

| Tình huống | Kết quả |
|---|---|
| Truyện đã gỡ trước kỳ, không có lượt nào trong kỳ | Không xuất hiện |
| Truyện gỡ giữa kỳ, có lượt xem trong kỳ | Xuất hiện, `isPublished = false`. Chỉ hiện khi chọn "Đã gỡ" hoặc "Tất cả" |
| Truyện đang xuất bản, 0 lượt | Xuất hiện như hiện tại |
| `genre` null | Hiện "Chưa phân loại", lọc được |
| Gõ "BẠCH đằng", "bach dang", "Bach Dang" | Đều khớp "Mưu lược trên dòng Bạch Đằng" |
| Xem riêng một truyện rồi đổi bộ lọc khiến dòng đó bị ẩn | Vẫn giữ chế độ xem riêng (ô tổng và biểu đồ theo truyện đó) cho tới khi bấm "Xem tất cả" |
| `storyId` của Creator khác (gọi tay) | 403 như hiện tại |

## 7. Test

Viết test trước, chạy cho thấy fail, rồi mới sửa code.

### Backend — `tests/StoryPlatform.UnitTests/Features/CreatorStatistics/CreatorStatisticsServiceTests.cs`
- `Reading_RowsIncludeAgeBandGenreAndPublishedFlag`.
- `Reading_IncludesUnpublishedStoryWithViewsInPeriod`: truyện đã gỡ, 1 phiên mở trong kỳ. Có dòng, `IsPublished == false`, tổng gồm cả nó.
- `Reading_IncludesUnpublishedStoryWithValidReadsInPeriod`: tương tự với 1 lượt hợp lệ (gỡ sau lúc đọc, không vì vi phạm).
- `Reading_ExcludesUnpublishedStoryWithoutActivity`.
- `Reading_PublishedStoryWithoutActivity_StillListed`.

Test cũ có thể đổi kỳ vọng tổng nếu dữ liệu của chúng có truyện đã gỡ kèm hoạt động trong kỳ. Nếu vậy thì **dừng và báo**, không tự sửa.

### Backend — integration
`tests/StoryPlatform.IntegrationTests/Api/CreatorStatisticsApiTests.cs`: test hiện có phải pass. Thêm kiểm response mỗi dòng có `ageBand`, `genre`, `isPublished`, và vẫn **không** chứa `childProfile` hay tên trẻ.

### Frontend
- `tests/unit/staff/creatorReadingFilters.test.ts` (mới) cho các hàm thuần:
  - bỏ dấu ("Bạch Đằng" khớp "bach dang");
  - lọc theo tuổi, thể loại (gồm null), trạng thái;
  - sắp xếp từng cột và đổi chiều, hòa thì theo tên;
  - tổng và tỉ lệ (xem = 0 thì 0).
- `tests/unit/staff/creatorStatistics.test.tsx`:
  - mặc định chỉ hiện truyện đang xuất bản, xếp theo Hợp lệ giảm dần (giữ hành vi cũ);
  - chọn "Tất cả" thì hiện cả truyện đã gỡ;
  - ô tổng đổi theo bộ lọc;
  - "Xem riêng" gọi `reading` kèm `storyId` cho biểu đồ và hiện dải "Đang xem riêng";
  - không khớp thì hiện "Không có truyện nào khớp bộ lọc.".
- Fixture `CreatorStoryReadingDto` có sẵn: thêm 3 trường mới. Không đổi kỳ vọng cũ.

### Lệnh chạy

```
# Backend
dotnet build StoryPlatform.sln
dotnet test tests/StoryPlatform.UnitTests
dotnet test tests/StoryPlatform.IntegrationTests

# Frontend (AI_Storytelling_Frontend/src)
npm test        # coreCompletion.test.ts đang fail sẵn trên main, ngoài phạm vi
npm run build
```

## 8. Tương thích khi deploy

- Backend chỉ **thêm** trường, nên Frontend cũ vẫn chạy. Tổng ở Frontend cũ có thể tăng nhẹ vì đã gồm truyện đã gỡ có hoạt động; đây là hành vi mới có chủ đích.
- Frontend mới cần 3 trường mới. **Deploy Backend trước, Frontend sau.**

## 9. Tài liệu cần cập nhật (Claude viết sau khi code xong)

- `docs/PARENT_PLANS_PAYMENT_API_GUIDE.md` mục 7.1 (`GET /CreatorStatistics/reading`):
  - thêm 3 trường mỗi dòng;
  - ghi rằng danh sách gồm cả truyện không còn xuất bản nhưng có hoạt động trong kỳ.

## 10. Ràng buộc khi triển khai

- Nhánh `feat/creator-reading-filters` đã có ở cả hai repo. Codex không tạo branch, không commit, không push.
- Chỉ sửa file ở mục 4.3, 5.3 và test ở mục 7.
- Không thêm thư viện.
- Không đọc `appsettings.*.json`, `.env`, connection string.
