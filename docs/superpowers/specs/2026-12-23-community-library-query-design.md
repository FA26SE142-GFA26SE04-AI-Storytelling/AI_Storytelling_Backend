# Thư viện cộng đồng: đếm trong DB và chỉ lấy cột cần dùng

- **Ngày:** 2026-12-23
- **Trạng thái:** Đã duyệt ngày 2026-12-23
- **Repo:** Backend (phần chính), Frontend (chuông thông báo)
- **Nguồn số liệu:** đọc code, chưa đo trên hệ thống chạy thật.

## 1. Lý do

`StoryService.BuildCommunityDtosAsync` dựng thống kê cho mỗi trang thư viện cộng đồng (tối đa 100 truyện):

| Dữ liệu cần | Hiện nay tải về RAM |
|---|---|
| Số lượt đọc của từng truyện | Mọi dòng `ReadingSession` của các truyện trong trang |
| Số lượt thích | Mọi dòng `ReadingProgress` được đánh dấu thích |
| Điểm trung bình, số đánh giá | Mọi dòng `StoryRating` đang hiện, gồm cả lời nhận xét |
| Có quiz hay không | Cả dòng `StoryVersion`, gồm toàn văn truyện, chỉ để lấy `StoryId` |
| Có tô sáng chữ hay không | Lại cả dòng `StoryVersion`, chỉ để lấy `StoryId` |

Lượng dữ liệu tăng theo số lượt đọc của mọi bé. Hàm này phục vụ:
- `GET /Story/community`, danh sách truyện công khai của Creator và `community/showcase`: có cache 1 phút, mỗi bộ lọc và mỗi trang một khóa.
- Gợi ý truyện cho bé (`GetRecommendedForChildAsync`): **không có cache**, nên chạy lại ở mỗi request.

API và các worker dùng chung 0,25 vCPU, nên việc dựng và đếm hàng nghìn đối tượng ảnh hưởng cả những request khác.

Hai việc nhỏ làm kèm:
- `GetStorySummaryAsync` (`GET /Story/summary`) gọi `ToList()` đồng bộ: giữ luồng xử lý trong lúc chờ DB và không dừng khi request bị hủy (góp ý của CodeRabbit trên PR #370).
- `NotificationBell` hỏi số thông báo chưa đọc mỗi phút kể cả khi tab đang ẩn.

## 2. Mục tiêu

1. Thống kê thư viện cộng đồng trả tối đa một dòng cho mỗi truyện ở mỗi truy vấn, bất kể có bao nhiêu lượt đọc.
2. Không tải nội dung `StoryVersion` khi chỉ cần biết có quiz hoặc có tô sáng chữ.
3. Các truy vấn mới và `GetStorySummaryAsync` chạy bất đồng bộ và nhận `CancellationToken`.
4. Chuông thông báo không hỏi định kỳ khi tab ẩn, và cập nhật ngay khi tab hiện lại.

### Không làm
- Không đổi API, DTO, schema, index, quyền, thời gian cache hay thứ tự sắp xếp.
- Không bỏ `content` khỏi `GET /Story/community`. Khung đọc thử (`usePreviewPages.ts`) và số từ trên thẻ (`toCard`) đang dùng trường này, nên muốn bỏ phải có thiết kế riêng.
- Không đổi cách Frontend tải mọi trang thư viện, hay cách màn lộ trình lấy ảnh bìa từ danh sách cộng đồng.
- Không giảm số truy vấn. Mỗi trang vẫn chạy cùng số truy vấn; phần giảm là số dòng và số cột trả về.
- Không sửa sự kiện, đối soát, số dư và thống kê Creator.

### Phản mục tiêu
- Không để lộ truyện nháp, đã gỡ, đã lưu trữ hoặc thuộc danh mục phụ huynh chặn: điều kiện chọn truyện giữ nguyên từng chữ.
- Con số hiển thị không được khác trước.

## 3. Phương án đã chọn

### B1. Hàm chạy truy vấn bất đồng bộ
Tầng Application không tham chiếu EF Core, nên chưa có cách chạy `Query()` bất đồng bộ. Thêm một extension (để `public` vì project test không thấy được kiểu `internal`):

```csharp
// src/Core/StoryPlatform.Application/Common/QueryableExtensions.cs
public static class QueryableExtensions
{
    public static Task<List<T>> ReadListAsync<T>(this IQueryable<T> query, CancellationToken cancellationToken)
}
```

- Truy vấn cài `IAsyncEnumerable<T>` (truy vấn của EF Core có cài): duyệt bằng `await foreach` với `WithCancellation(cancellationToken)`.
- Ngược lại (dữ liệu trong bộ nhớ của unit test): kiểm tra token, rồi dùng `ToList()`.

Không đặt tên `ToListAsync`: .NET 10 đã có `AsyncEnumerable.ToListAsync`, trùng tên làm lời gọi bị nhập nhằng.

**Phương án không chọn:** thêm hàm vào `IGenericRepository`. Repo có 16 lớp repository giả và nhiều mock Moq; hàm mới trên mock sẽ trả rỗng mà không báo lỗi, làm test cũ sai lặng lẽ.

### B2. Thống kê trong `BuildCommunityDtosAsync`
Chỉ thay năm truy vấn thống kê. Phần bìa, danh mục và cách ghép DTO giữ nguyên.

| Dữ liệu | Truy vấn mới |
|---|---|
| Lượt đọc | `ReadingSession` lọc theo `storyIds`, `GroupBy(StoryId)`, lấy `Count()` |
| Lượt thích | `ReadingProgress` có `IsFavorited`, `GroupBy(StoryId)`, lấy `Count()` |
| Đánh giá | `StoryRating` với điều kiện hiện có, `GroupBy(StoryId)`, lấy `Sum(Rating)` và `Count()` |
| Có quiz, có tô sáng chữ | Giữ nguyên điều kiện hiện có trên `StoryVersion`, thêm `Select(version => version.StoryId)` |

Quy tắc:
- Điểm trung bình tính ở C#: `Math.Round((double)sum / count, 1, MidpointRounding.AwayFromZero)`. Không làm tròn trong SQL, vì cách làm tròn có thể khác.
- Truyện không có dòng nào vẫn nhận 0 lượt đọc, 0 lượt thích, `AverageRating = null`, `RatingCount = 0`.
- Trang không có truyện nào thì không chạy năm truy vấn này.
- Các truy vấn chạy lần lượt, vì một `DbContext` không cho chạy song song.
- Bộ lọc xóa mềm của EF áp dụng cho `Query()` giống `FindAsync`, vì cả hai đi qua cùng `DbSet`.

### B3. `GetStorySummaryAsync`
Dùng `ReadListAsync` của B1 thay cho `ToList()` và `Task.FromResult`. Vẫn là một truy vấn `GROUP BY`, cùng điều kiện, cùng kết quả.

### F1. `NotificationBell`
- Vòng hỏi 60 giây bỏ qua lượt khi `document.visibilityState === "hidden"`.
- Khi tab chuyển sang hiện, hỏi ngay một lượt bằng đúng hàm `poll` đang có: số chưa đọc tăng thì tải lại trang thông báo.
- Gỡ listener `visibilitychange` khi component bị gỡ.
- Lần tải đầu và thông báo realtime (`subscribeNotifications`) không đổi, kể cả khi tab ẩn.

## 4. File cần sửa

| File | Thay đổi |
|---|---|
| `src/Core/StoryPlatform.Application/Common/QueryableExtensions.cs` | Tạo mới (B1) |
| `src/Core/StoryPlatform.Application/Features/Stories/Services/StoryService.cs` | B2, B3 |
| `tests/StoryPlatform.UnitTests/StoryScopeBoundaryTests.cs` | Test B2 |
| `tests/StoryPlatform.UnitTests/ParentStoryReadAccessTests.cs` | Test B3 |
| `tests/StoryPlatform.UnitTests/QueryableExtensionsTests.cs` | Tạo mới, test B1 |
| `tests/StoryPlatform.IntegrationTests/Postgres/CommunityLibraryPostgresTests.cs` | Tạo mới, test trên PostgreSQL thật |
| Frontend `src/app/components/shell/NotificationBell.tsx` | F1 |
| Frontend `src/tests/unit/components/notificationBell.test.tsx` | Test F1 |

Tài liệu API không cần sửa vì hợp đồng không đổi.

## 5. Trường hợp biên

| Trường hợp | Kết quả mong đợi |
|---|---|
| Truyện chưa có lượt đọc, lượt thích, đánh giá | 0, 0, `null` và 0 |
| Đánh giá bị ẩn hoặc đã xóa mềm | Không tính, như hiện nay |
| Điểm 4 và 5 với tổng 17 trên 4 lượt (4,25) | 4,3 (làm tròn xa số 0) |
| Quiz chỉ thuộc gói của một phụ huynh, hoặc chỉ ở phiên bản cũ | `HasQuiz = false` |
| Trang vượt quá trang cuối | Danh sách rỗng, không chạy truy vấn thống kê |
| Request bị hủy khi đang đọc DB | Truy vấn dừng và ném `OperationCanceledException` |
| Tab ẩn rồi hiện nhiều lần liên tiếp | Mỗi lần hiện hỏi một lượt; đây là truy vấn đếm nhẹ nên không cần giãn cách |

## 6. Test

**Backend, unit**
1. `ReadListAsync` với truy vấn trong bộ nhớ trả đúng dữ liệu và thứ tự.
2. `ReadListAsync` với nguồn cài `IAsyncEnumerable` duyệt bất đồng bộ, không gọi `GetEnumerator()` đồng bộ.
3. `ReadListAsync` với token đã hủy ném `OperationCanceledException`, cho cả hai loại nguồn.
4. Thư viện cộng đồng không gọi `FindAsync` trên `ReadingSession`, `ReadingProgress`, `StoryRating` và `StoryVersion`. Test này phải fail trước khi sửa.
5. Trang rỗng không gọi `Query()` hay `FindAsync` cho năm thống kê.
6. Điểm trung bình 4,25 làm tròn thành 4,3.
7. `GetStorySummaryAsync` với token đã hủy ném `OperationCanceledException`.
8. Mọi test `CommunityList_*`, `Recommended_*` và `Summary_*` hiện có vẫn pass, không sửa kết quả mong đợi.

**Backend, PostgreSQL thật** (`[PostgresFact]`, chỉ chạy khi có `STORYPLATFORM_TEST_PG`)

9. Tạo hai truyện công khai với lượt đọc, lượt thích, đánh giá đang hiện và đã ẩn, quiz và audio có mốc chữ. Kết quả thư viện khớp từng con số.
10. `GetStorySummaryAsync` trả đúng số theo nhóm.

**Frontend, unit**

11. Tab ẩn: sau 60 giây không gọi thêm API đếm.
12. Tab hiện lại: gọi ngay một lượt; số tăng thì tải lại danh sách, số không tăng thì không tải.
13. Gỡ component: listener được gỡ và không còn lượt hỏi nào.

**Kiểm chứng thêm khi review:** in SQL của các truy vấn bằng `ToQueryString()` với provider Npgsql. Ba truy vấn đếm phải có `GROUP BY`; hai truy vấn phiên bản chỉ chọn cột `StoryId`.

## 7. Ràng buộc và triển khai

- Hai repo độc lập, mỗi repo một PR, deploy theo thứ tự nào cũng được. Không có migration.
- Branch mới tách từ `origin/main` ở mỗi repo.
- Người code: Codex. Codex hết hạn mức đến 23:09 ngày 06/01/2027; Claude chỉ code thay khi người dùng cho phép cho riêng phần này.
- Không commit, push hay mở PR khi người dùng chưa yêu cầu.

## 8. Việc để sau

- Tách `content` khỏi danh sách cộng đồng, và để màn lộ trình lấy bìa theo mã truyện thay vì tải cả danh sách. Cả hai cần đổi API hoặc màn đọc thử; chỉ làm khi đo thấy danh sách này nặng.
- Index mới: chưa cần. `ReadingSession(StoryId)` và `StoryRating(StoryId, Status)` đã có.
