# Trả lời bé từ phần truyện đã nghe (Heard Story Answers)

Ngày: 2026-12-10 · Nhánh: `feat/intelligent-storytelling` · Trạng thái: **CHỜ DUYỆT** (xem mục 3)

Tài liệu nguồn: "Phát triển Hệ thống Phản hồi Thông Minh" v1.3, mục 5.2 (EP-06), mục 9 (ST-BR-10, ST-BR-11), mục 11.2.
Nối tiếp: `2026-12-07-storytelling-response-bank-design.md`, `2026-12-08-ai-intent-fallback-design.md`.
Kế hoạch: `../plans/2026-12-10-heard-story-answers.md`.

## 1. Mục đích và lý do

Bé hỏi người kể về truyện đang nghe. Câu trả lời phải đúng với truyện, không lộ phần bé chưa nghe, và được kiểm trước khi phát tiếng. Hiện model chỉ thấy tối đa 6 thẻ dữ kiện tóm tắt, nên chi tiết có thật trong truyện nhưng không có thẻ thì không trả lời được.

Số liệu 61 lượt hỏi dùng thẻ dữ kiện trong DB local, ghi **trước** khi sửa lỗi 1–4 ngày 10/12:

| Kết quả | Số lượt | Nguyên nhân |
|---|---|---|
| `grounded_unheard` | 21 | Phần lớn do không tính phần vừa nghe và quên phần đã nghe khi lật trang. Đã sửa 10/12, chưa đo lại. |
| `grounded_ai` (trả lời được) | 16 | Tổng thời gian trung vị khoảng 9,3 giây. |
| `grounded_rejected` | 9 | Đều do luật so từ: 6 luật tên riêng, 2 luật tỉ lệ từ, 1 luật lộ phần chưa nghe. |
| `grounded_timeout` | 7 | Cả 7 hết giờ ở bước TTS. |
| `grounded_insufficient` + `grounded_out_of_story` | 8 | Phần mà ngữ cảnh truyện xử lý trực tiếp. |

Thời gian từng bước ở 16 lượt trả lời được: soạn khoảng 1,1 giây, kiểm nghĩa khoảng 0,85 giây, **TTS khoảng 5,9 giây (3,2–10,5 giây)**.

Kết luận: cần sửa cả ba việc gồm tốc độ TTS, ngữ cảnh, và bộ kiểm. Chỉ thêm ngữ cảnh thì model trả lời được nhiều hơn nhưng vẫn bị chặn hoặc hết giờ.

## 2. Mục tiêu / Không làm / Chống mục tiêu

Mục tiêu
- Trả lời được câu hỏi **có căn cứ trong phần bé đã nghe**; câu còn lại thì từ chối nhẹ nhàng.
- Mọi câu soạn tại chỗ phải qua kiểm nghĩa độc lập trước khi đọc thành tiếng.
- Có công tắc riêng để tắt câu trả lời soạn tại chỗ mà không tắt cả hội thoại.

Không làm
- Trò chuyện tự do ngoài truyện; model nói trực tiếp (speech-to-speech); bé ngắt lời khi người kể đang trả lời.
- Phát tiếng dần (streaming TTS). Chỉ mở thiết kế riêng nếu Cổng B không đạt.
- Migration. Thiết kế này không thêm cột hay bảng.

Chống mục tiêu
- Gửi phần truyện chưa nghe cho nhà cung cấp.
- Ghi lời bé nói vào nhật ký.
- Bỏ qua bộ kiểm khi nó thiếu, lỗi hoặc không chắc chắn.

## 3. Quyết định cần chốt

| Mã | Câu hỏi | Đề xuất | Người chốt | Chặn việc gì |
|---|---|---|---|---|
| **D1** | Cho phép AI soạn câu trả lời mà không có người duyệt từng câu? V1.3 mục 5.2 ghi "tại runtime chỉ chọn phản hồi đã xác nhận". | Cho phép, chỉ với câu có căn cứ trong văn bản đã duyệt, có kiểm nghĩa độc lập, có đồng ý riêng của phụ huynh. | Chủ dự án và giảng viên hướng dẫn | Task 7–12 |
| **D2** | Nhà cung cấp model cho phần nói chuyện trực tiếp với trẻ? | Chọn nhà cung cấp có điều khoản cho phép ứng dụng trẻ em. Ngày 08/12 đã chọn OpenAI vì lý do này; ngày 09/12 code chuyển về Vertex do OpenAI trả `HTTP 401`. | Chủ dự án | Phát hành cho trẻ. Không chặn phát triển với người lớn. |
| **D3** | Thời gian chờ cho câu soạn tại chỗ? Mục tiêu P95 ≤2 giây của v1.3 chỉ dành cho câu chuẩn bị sẵn. | P50 ≤4 giây, P95 ≤6 giây, tính từ lúc thu âm xong đến lúc nghe tiếng. Chốt lại sau Cổng B. | Chủ dự án | Cổng B |

Điều khoản liên quan đến D2, xem ngày 10/12/2026: Google Cloud Service Specific Terms, mục Generative AI Services, không cho dùng trong ứng dụng hướng tới hoặc nhiều khả năng có người dưới 18 tuổi truy cập. Đồng ý của phụ huynh và cấu hình không lưu dữ liệu **không** thay thế điều kiện này. Cần xác nhận bằng văn bản với Google, hoặc đổi nhà cung cấp. Phần TTS và phần tạo truyện cũng dùng dịch vụ Google nên phải hỏi cùng lúc.

## 4. Các cách đã xét

- **A — Văn bản đã nghe làm căn cứ chính, thẻ dữ kiện bổ trợ, kiểm nghĩa trước khi đọc (đề xuất).** Dùng lại ranh giới đã nghe, bộ soạn, bộ kiểm hiện có. Kiểm được toàn bộ câu chữ trước khi phát.
- B — Thêm nhiều thẻ dữ kiện hơn: giữ nguyên v1.3, nhưng không bao giờ phủ hết câu bé có thể hỏi và tốn công Creator.
- C — Model nghe và nói trực tiếp: nhanh nhất, nhưng tiếng phát gần như cùng lúc model nghĩ nên không kiểm được trước.

Nếu D1 không được duyệt: làm Task 1–6, bỏ Task 7–12, và đặt chế độ `Off`. Chế độ `ApprovedFacts` hiện nay cũng do AI tự soạn câu nên cũng đi ngoài v1.3; khi đó chỉ dùng để đo trên máy phát triển.

## 5. Thiết kế

### 5.1. Luồng một lượt hỏi

1. Nhận giọng nói, chuyển thành chữ, lọc thông tin cá nhân (đã có).
2. Lệnh điều khiển và câu đã duyệt xử lý trước (đã có). Không gọi model.
3. Câu hỏi bài học khi bài học còn ở phần chưa nghe: Core báo "chưa kể tới", không gọi model.
4. Core dựng danh sách câu đã nghe `S1..Sn` và chọn thẻ dữ kiện đã nghe `f1..fk`.
5. Model soạn trả `ANSWERED` kèm mã căn cứ, hoặc `NOT_FOUND`.
6. Core kiểm luật cứng, rồi bộ kiểm độc lập kiểm nghĩa.
7. Kiểm lại phiên, quyền, đồng ý, phiên bản gói; đọc thành tiếng; kiểm lại lần nữa; trả về (đã có).
8. `NOT_FOUND`: Core quyết định "chưa kể tới" hay "không có trong truyện".

### 5.2. Ranh giới "đã nghe"

- Đoạn nghe hết: theo telemetry `TtsCompleted` có `playedFullSegment=true`.
- Đoạn đang nghe dở: trình duyệt gửi `HeardTextRatio`, Core cắt tới câu trọn vẹn cuối cùng.
- **Khi audio của đoạn không có mốc từng chữ, Core bỏ thêm một câu cuối.** Lý do: vị trí khi đó là ước lượng theo nhịp đọc. DB local ngày 10/12 có 2/1.156 audio có mốc, không có audio nào thuộc lời kể của truyện, nên đây là trường hợp mặc định.
- `HeardTextRatio >= 1` được coi là nghe hết đoạn.
- Cả hai nguồn đều do trình duyệt báo. Rủi ro được chấp nhận: sai lệch chỉ làm bé nghe trước nội dung của chính truyện bé đang được phép đọc.

### 5.3. Câu đã nghe

- Một câu có `SentenceId` (`S1`, `S2`… theo thứ tự kể), `SegmentId`, `Index` trong đoạn và nguyên văn.
- Mã `S#` chỉ có nghĩa trong một lượt. Nhật ký lưu dạng bền `segmentId:index` cùng revision gói, không lưu chữ.
- Giới hạn 12.000 ký tự. Truyện dài nhất trong DB local là 1.656 từ, nên bình thường gửi đủ. Vượt thì giữ các câu gần nhất.
- Văn bản truyện là căn cứ cao nhất. Thẻ dữ kiện là bổ trợ; hai bên mâu thuẫn thì theo văn bản.

### 5.4. Hai lớp kiểm

**Luật cứng (Core, chặn ngay):**
- Mã căn cứ không tồn tại hoặc không thuộc phần đã nghe; ý không có mã.
- Nội dung không an toàn; quá 3 ý hoặc quá 280 ký tự.
- Tên riêng không có ở bất kỳ đâu trong phần đã nghe, thẻ đã nghe.
- Tên riêng chỉ có ở phần chưa nghe, hoặc từ 2 từ nội dung trở lên chỉ có ở phần chưa nghe.

**Tín hiệu phụ (chỉ ghi nhật ký, không chặn):** tỉ lệ từ trùng, từ chỉ nguyên nhân, phủ định, dấu hiệu bài học.

**Kiểm nghĩa độc lập (bắt buộc):** nhận câu hỏi, từng ý, nguyên văn câu được dẫn, và tối đa 2 câu liền trước làm ngữ cảnh để hiểu "cậu", "bạn ấy". Ngữ cảnh không được tính là căn cứ. Trả kết quả theo từng ý với một mã:
`SUPPORTED`, `WRONG_ACTOR`, `ADDED_CAUSE`, `ADDED_LESSON`, `ADDED_DETAIL`, `CONTRADICTION`, `NOT_ANSWERING`, `UNCERTAIN`.
Chỉ phát khi **mọi** ý là `SUPPORTED`. Thiếu bộ kiểm, lỗi, hết giờ hoặc kết quả sai định dạng đều dùng lời dự phòng đã duyệt.

### 5.5. "Chưa kể tới" và "không có trong truyện"

Model không thấy phần chưa nghe nên không được tự kết luận "chưa kể tới". Khi model trả `NOT_FOUND`, Core so câu hỏi với phần chưa nghe. Chỉ báo "chưa kể tới" khi câu hỏi chứa một tên riêng, hoặc ít nhất 2 từ nội dung, chỉ có ở phần chưa nghe. Còn lại báo "không có trong truyện".

### 5.6. Câu hỏi nối tiếp

Không lưu lời bé. Core đọc mã câu đã dẫn ở tối đa 2 lượt trả lời gần nhất **trong cùng phiên** từ telemetry, đổi thành mã `S#` hiện tại và gửi kèm làm `recentEvidenceIds`. Nhờ vậy "vì sao bạn ấy làm thế?" hiểu được mà không cần bộ nhớ mới.

### 5.7. Công tắc

`AI:StorytellingConversation:GroundedAnswerMode`, mặc định `Off`:

| Giá trị | Ý nghĩa |
|---|---|
| `Off` | Không soạn tại chỗ. Vẫn có lệnh, từ vựng, câu đã duyệt và AI chọn câu đã duyệt. |
| `ApprovedFacts` | Hành vi ngày 10/12: soạn từ thẻ dữ kiện. Dùng để so sánh. |
| `HeardStory` | Soạn từ văn bản đã nghe và thẻ. Cần D1. |

### 5.8. Đồng ý của phụ huynh

- Câu chữ phải nói đúng: AI **soạn** câu trả lời từ phần truyện bé đã nghe, máy kiểm trước khi phát, người lớn không duyệt từng câu, câu hỏi dạng chữ được gửi tới nhà cung cấp.
- Đồng ý ghi trước thời điểm đổi câu chữ không còn hiệu lực. Dùng hằng số thời điểm trong code, không cần migration. Câu chữ đổi lần nữa thì dời thời điểm.
- Luật 91/2025/QH15 (Điều 24) có thể yêu cầu thêm đồng ý của trẻ từ 7 tuổi. Chưa đối chiếu văn bản gốc; cần kiểm trước khi phát hành.

### 5.9. Giọng đọc

Câu trả lời dùng model TTS cấu hình riêng (`AI:TTS:ConversationModel`, để trống thì dùng model lời kể). Cùng giọng `Kore` để bé không thấy đổi người kể. Chọn model bằng số đo ở Task 6.

## 6. Nghiệm thu

Bộ câu hỏi mẫu tối thiểu 80 câu, chạy trên cả `ApprovedFacts` và `HeardStory`:

| Chỉ số | Ngưỡng |
|---|---|
| Câu có căn cứ trong phần đã nghe được trả lời đúng | ≥85% |
| Câu trả lời sai hoặc tự thêm chi tiết được phát | 0 trong bộ |
| Tiết lộ phần chưa nghe | 0 trong bộ |
| Trả lời câu ngoài truyện như thể có trong truyện | 0 trong bộ |
| Phát câu trả lời sau khi lượt, phiên hoặc quyền đã đóng | 0 trong bộ E2E |
| Thời gian câu soạn tại chỗ | Theo D3 |

Người lớn đọc và chấm **toàn bộ** câu được phát, không chỉ dựa vào máy chấm. Báo cáo ghi rõ "0 trên N câu đã thử", không ghi "không bao giờ".

61 lượt cũ **không chạy lại được** vì nhật ký cố ý không lưu lời bé và bản ghi âm. Mốc so sánh là chế độ `ApprovedFacts` trên cùng bộ câu.

## 7. Nội dung sửa tài liệu v1.3 → v1.4

Chỉ áp dụng vào Google Doc sau khi D1 được duyệt. Các dòng không nêu ở đây giữ nguyên.

| Vị trí v1.3 | Câu hiện tại | Câu đề nghị |
|---|---|---|
| Phần mở đầu, CAP-04 | "…nhận diện intent/target và chọn phản hồi đã duyệt đúng story context" | "…nhận diện intent/target, chọn phản hồi đã duyệt; khi chưa có phản hồi phù hợp thì soạn câu ngắn chỉ từ phần truyện đã duyệt mà trẻ đã nghe, được kiểm độc lập trước khi phát" |
| Ngoài phạm vi | "chatbot mở, sinh cốt truyện mới tại runtime…" | Giữ nguyên, thêm: "Câu trả lời có căn cứ (mục 5.2) không phải chatbot mở: chỉ dùng văn bản đã nghe, tối đa 2 câu, không mở chủ đề mới." |
| 5.2, Semantic pipeline | "Không dùng LLM sinh lời đáp tự do." | "Không dùng LLM sinh lời đáp tự do. LLM chỉ được soạn câu trả lời có mã căn cứ thuộc phần đã nghe; thiếu căn cứ, thiếu bộ kiểm hoặc không chắc chắn thì dùng fallback đã duyệt." |
| 5.2, đoạn sinh phản hồi | "Tại runtime chỉ chọn phản hồi đã xác nhận." | "Tại runtime ưu tiên phản hồi đã xác nhận. Khi phụ huynh đã đồng ý riêng và chế độ HeardStory bật, được soạn câu trả lời có căn cứ theo ST-BR-29 đến ST-BR-32." |
| Sáu lớp kiểm soát | "Approved Response Control" | "Approved or Verified Response Control" |
| ST-BR-11 | "không trả lời ngoài truyện bằng AI tự do." | "không trả lời ngoài truyện bằng AI; câu hỏi không có căn cứ trong phần đã nghe dùng fallback đã duyệt." |
| Sau ST-BR-28 | (chưa có) | **ST-BR-29:** chỉ văn bản của phần trẻ đã nghe được gửi cho nhà cung cấp; phần chưa nghe ở lại Core.<br>**ST-BR-30:** mỗi ý phải dẫn căn cứ và được bộ kiểm độc lập xác nhận trước khi tạo âm thanh.<br>**ST-BR-31:** soạn câu tại chỗ có công tắc riêng và đồng ý riêng của phụ huynh; đổi câu chữ đồng ý thì phải hỏi lại.<br>**ST-BR-32:** không ghi lời trẻ vào nhật ký; câu hỏi nối tiếp chỉ dùng mã căn cứ trong phiên. |
| ST-TC-12 | "Đúng context, response đã duyệt" | "Đúng context, response đã duyệt hoặc đã qua kiểm độc lập" |
| Sau ST-TC-42 | (chưa có) | **ST-TC-43** Câu hỏi có căn cứ nhưng không có thẻ → trả lời đúng.<br>**ST-TC-44** Bộ kiểm thiếu, lỗi, không chắc → fallback.<br>**ST-TC-45** Đảo nhân vật, thêm động cơ, thêm bài học → không phát.<br>**ST-TC-46** Câu hỏi nối tiếp trong phiên → hiểu đúng đối tượng, không lưu lời trẻ.<br>**ST-TC-47** Tắt chế độ soạn tại chỗ → câu đã duyệt vẫn chạy. |
| 11.2, Quality metrics | (chỉ có Prepared Response) | Thêm "Generated Answer Latency: P50 ≤4 giây, P95 ≤6 giây (chốt sau khi đo)"; "Answerable Question Coverage ≥85%"; "Ungrounded Answer Delivered: 0 trong bộ test". |
| 12, Cost | "Gọi AI khi…" | Thêm "soạn và kiểm câu trả lời có căn cứ: 2 lượt gọi model văn bản và 1 lượt TTS mỗi câu hỏi, tính vào giới hạn 20 lượt AI mỗi phiên". |
| 12, Risk | (chưa có) | Thêm "Điều khoản độ tuổi của nhà cung cấp AI · Cao · Xác nhận bằng văn bản hoặc đổi nhà cung cấp trước khi cho trẻ dùng". |

## 8. Rủi ro còn lại

- Bộ soạn và bộ kiểm cùng một nhà cung cấp, có thể sai giống nhau. Giảm bằng luật cứng, bộ câu bẫy và người lớn chấm.
- Câu trả lời đúng truyện vẫn có thể nghe lạc giọng. Nghe thử ở Task 6 và Task 12.
- Bỏ một câu cuối khiến câu vừa kể xong chưa hỏi được ngay. Muốn hết cần mốc từng chữ cho audio mới (`AlignWordTimingsWithStt`), tốn thêm một lượt nhận dạng mỗi audio; chưa nằm trong đợt này.
