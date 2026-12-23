# Tự tạo lại giọng đọc khi lời kể không khớp văn bản

Trạng thái: đã duyệt (22/12/2026).

## Lý do
- Prod: 2/83 đoạn lời kể đã xem không có mốc từng chữ. Một đoạn (asset 8508) đọc 52 chữ trong 11,9 giây; sau câu đầu,
  35 chữ còn lại chỉ mất 5–6 giây. Suy ra giọng AI đọc sót khoảng một câu.
- `SttAlignedTtsProvider` phát hiện độ phủ dưới 80% nhưng vẫn giữ audio đó, nên bé nghe thiếu chữ và chữ tô bị lệch.
- Log không ghi audio nào và độ phủ bao nhiêu.

## Mục tiêu
- Lời kể không đạt độ phủ thì tự tạo lại đúng một lần, giữ bản khớp tốt hơn.
- Log đủ để tìm ra audio không đạt.

## Không làm
- Không chặn truyện khi cả hai lần đều không đạt: giữ audio, nhãn "Cần nghe kỹ phát âm" để người duyệt nghe lại.
- Không đổi ngưỡng 80%, API, DTO, schema, vân tay cấu hình giọng đọc, hay audio đã có.
- Không ghi nội dung truyện hoặc chữ nghe được vào log.

## Quy tắc
1. Chỉ tạo lại khi STT đã trả lời và độ phủ dưới `MinAlignmentCoverage`, và văn bản có từ `RegenerateMinWords` (20) chữ.
   Câu ngắn (từ vựng, đáp án) dễ trượt chỉ vì STT nghe sai một chữ, nên không tạo lại.
2. Tạo lại tối đa một lần, cùng văn bản và cùng chỉ dẫn đọc.
3. Lần hai đạt: dùng lần hai. Cả hai không đạt: dùng bản có độ phủ cao hơn; bằng nhau thì giữ bản đầu. Vẫn đánh dấu
   `wordTimingRejected`.
4. Lần hai lỗi, quá giờ, hoặc STT không trả lời: giữ bản đầu, không làm hỏng audio đã có.
5. Hủy từ bên ngoài vẫn được ném ra.
6. Ngân sách ngoài của một lần đọc là 120 giây. Chỉ tạo lại khi lần đầu mất dưới `RegenerateBudgetSeconds` (50) giây,
   và lần hai cũng bị giới hạn bằng số giây đó. Đặt 0 để tắt tạo lại.
7. Metadata `wordTimingCoverage` ghi độ phủ của bản được giữ khi không đạt. Khi lưu lời kể không đạt, ghi một cảnh báo có
   Story, Segment, Asset, Coverage.

## File
- `WordTimingAligner.cs`: thêm `Align` trả cả mốc và độ phủ; `BuildWordTimingsJson` giữ nguyên hành vi.
- `TtsServiceOptions.cs`, `SttAlignedTtsProvider.cs`, `MediaGenerationService.cs`.

## Test
Lần hai đạt; cả hai không đạt (chọn bản tốt hơn, cả hai chiều); câu ngắn không tạo lại; lần hai lỗi; STT lần hai lỗi;
lần hai quá giờ; lần đầu quá lâu; tắt bằng 0; giữ chỉ dẫn đọc; hủy từ ngoài; STT lần đầu lỗi không tạo lại.

## Chi phí
Mỗi đoạn không đạt tốn thêm một lần TTS và một lần STT, được ghi vào thống kê chi phí như mọi lời gọi khác.
