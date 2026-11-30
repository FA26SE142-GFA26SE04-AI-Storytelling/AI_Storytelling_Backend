# Dữ liệu mẫu kiểm thử tạo lộ trình

Các bản ghi dưới đây nằm trong seed PostgreSQL, dùng cho giao diện Moderator và phụ huynh. Chạy `Database/Seed-Database.ps1 -ValidateOnly` để kiểm tra cấu trúc bộ seed. Lệnh `Database/Seed-Database.ps1` thực sự nạp lại dữ liệu và xóa dữ liệu test hiện có trong các bảng seed; chỉ chạy trên database dùng để phát triển.

| Lộ trình | Trạng thái | Tuổi / lĩnh vực / kỹ năng | Truyện | Tương tác trọng tâm | Kết quả mong đợi |
| --- | --- | --- | --- | --- | --- |
| 8 | Nháp | 6 / Nhận thức / DetailRecall | 13, 14, 16 | Checkpoint | Gửi duyệt được, cảnh báo ít dữ liệu |
| 9 | Nháp | 7 / Nhận thức / Observation | 13, 14, 16 | PictureSearch | Gửi duyệt được, cảnh báo ít dữ liệu |
| 10 | Nháp | 8 / Tư duy / Inference | 13, 14, 16 | InferenceQuestion | Gửi duyệt được, cảnh báo ít dữ liệu |
| 11 | Nháp | 9 / Tư duy / MainIdeaSelection | 2000–2002 | StoryEditor | Gửi duyệt được, cảnh báo ít dữ liệu |
| 12 | Nháp | 10 / Tư duy / Logic | 2003–2005 | LogicPuzzle | Gửi duyệt được, cảnh báo ít dữ liệu |
| 13 | Công khai | 7 / Nhận thức / Verification | 13, 14, 16, 20, 21 | TrueFalse | Phụ huynh sao chép được; đủ 5 truyện cho bằng chứng |
| 14 | Công khai | 10 / Tư duy / Comparison | 2003–2005 | CompareTable | Phụ huynh sao chép được, cảnh báo ít dữ liệu |

Mỗi bộ mới có đủ ba giai đoạn theo thứ tự Làm quen → Rèn luyện → Vận dụng. Mức đọc của truyện 13, 14, 16, 20, 21 là **2**; truyện 2000–2005 là **4**. Bộ tuổi 6–8 cho phép mức **1–3**, bộ tuổi 9–10 cho phép mức **3–5**. Ngày đọc mặc định là **3 ngày/truyện**; từng truyện có giá trị riêng **2, 3, 4 ngày** để kiểm tra ghi đè và tổng ngày. Bộ 13 có thêm hai truyện Vận dụng, lần lượt **3 và 4 ngày**.

## Luồng thử trên giao diện

1. Mở danh sách bản nháp Moderator, chọn một trong các bộ 8–12. Thử thay tên, chủ đề, mục tiêu, khoảng mức đọc và ngày đọc mặc định.
2. Mở bộ chọn truyện. Lọc theo tuổi, khoảng mức đọc, chủ đề và loại tương tác. Các truyện trên phải hiện ở đúng bộ lọc: chủ đề **Tình bạn** cho bộ 8–10/13; **Đời sống hằng ngày** cho bộ 11–12/14.
3. Kiểm tra ba giai đoạn, thứ tự truyện, tương tác trọng tâm và ngày đọc từng truyện. Đổi ngày một truyện rồi lưu nháp; mở lại để kiểm tra dữ liệu đã lưu.
4. Xem kiểm tra trước khi gửi duyệt. Các bộ 8–12 không có lỗi chặn; cảnh báo ít dữ liệu là đúng vì mỗi kỹ năng mới có ba truyện. Thử bỏ một giai đoạn, chọn tương tác sai, hoặc thu hẹp khoảng mức đọc để thấy lỗi tương ứng; khôi phục rồi gửi duyệt.
5. Dùng tài khoản Moderator khác duyệt bộ chờ duyệt, hoặc từ chối để thử luồng sửa và gửi lại. Bộ 13 và 14 đã công khai để thử danh sách công khai và thao tác phụ huynh sao chép, đổi thứ tự/ngày đọc, rồi gán cho bé phù hợp tuổi.
6. Bộ 7 cũ cố ý thiếu tương tác tuổi 8 ở một số truyện; giữ lại để thử nhánh báo lỗi. Các bộ cũ khác vẫn phục vụ danh sách, lưu trữ và lịch sử.

Các tương tác bổ sung là **mẫu cho bộ chọn và kiểm tra readiness của lộ trình**: chúng có tuổi, phiên bản hiện tại và scene, nhưng không có đầy đủ đáp án/media để kiểm thử trải nghiệm nghe của trẻ. Dùng bộ tương tác 900–949 và dữ liệu liên quan khi kiểm thử luồng nghe. Các truyện 2000–2005 là bản sao nội dung để cung cấp đủ truyện công khai đúng tuổi, không đại diện cho nội dung biên tập cuối cùng.
