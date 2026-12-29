namespace StoryPlatform.Application.Features.ReadingSessions;

public class ChildStoryQueryDto
{
    public string? Search { get; set; }
    /// <summary>"mine" = Truyện của bé; "library" = Thư viện; "reading" = Đọc dở; để trống = cả hai.</summary>
    public string? Source { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = ChildReadingPolicy.DefaultPageSize;
}

public class ChildStoryItemDto
{
    public int StoryId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? CoverImageUrl { get; set; }
    public string? Description { get; set; }
    public string Source { get; set; } = string.Empty;
    /// <summary>true nếu bé đang đọc dở truyện này (phiên đọc mới nhất chưa xong).</summary>
    public bool InProgress { get; set; }
    /// <summary>Trang bé sẽ đọc tiếp khi đang đọc dở; null nếu không đọc dở.</summary>
    public int? LastPage { get; set; }
    /// <summary>Số cảnh (trang) của bản truyện ở phiên đọc mới nhất; null nếu bé chưa đọc lần nào.</summary>
    public int? TotalPages { get; set; }
    /// <summary>% hoàn thành truyện (0-100, gộp đọc, tương tác khi nghe và câu đố); null nếu chưa có số liệu.</summary>
    public int? CompletionPercent { get; set; }
}

/// <summary>Tiến độ đọc của bé với một truyện, do IChildStoryProgressReader tính.</summary>
public sealed record ChildStoryProgressDto(bool InProgress, int? LastPage, int? TotalPages, int? CompletionPercent);

public class ChildStoryPageDto
{
    public string? Message { get; set; }
    public List<ChildStoryItemDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int PageIndex { get; set; }
    public int PageSize { get; set; }
}

public class StartReadingRequestDto
{
    public int? FamilyConfirmationId { get; set; }
    public int? StoryId { get; set; }
}

public class ReadingSessionStartedDto
{
    public int SessionId { get; set; }
    public int StoryId { get; set; }
    public bool Resumed { get; set; }
    public int LastPage { get; set; }
    /// <summary>Chế độ đọc đã lưu gần nhất; null nếu trẻ chưa lưu chế độ.</summary>
    public string? LastReadingMode { get; set; }
    /// <summary>Chế độ đọc phụ huynh chọn trong hồ sơ học tập (chưa có hồ sơ thì theo nhóm tuổi); ListenFirst thì app tự kể khi mở truyện.</summary>
    public string PreferredReadingMode { get; set; } = string.Empty;
    public bool IsBookmarked { get; set; }
    public bool IsFavorited { get; set; }
}

public class ReadingContentDto
{
    public int SessionId { get; set; }
    public int StoryId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Lesson { get; set; }
    /// <summary>Lời nhắn bé nghe ngay sau khi đọc xong, trước cảm xúc và câu đố; null thì app bỏ qua trang này.</summary>
    public string? LessonMessage { get; set; }
    /// <summary>Giọng đọc của LessonMessage; null (chưa tạo xong) thì app đọc bằng giọng máy.</summary>
    public string? LessonAudioUrl { get; set; }
    public string? LessonWordTimingsJson { get; set; }
    /// <summary>"Chỉ nghe truyện" của truyện này; true thì app không dừng để hỏi tương tác.</summary>
    public bool ListenOnly { get; set; }
    /// <summary>Hội thoại cùng người kể có được bật trên máy chủ không; false thì app ẩn nút hỏi và không tự mời.</summary>
    public bool StorytellingConversationEnabled { get; set; }
    /// <summary>Phụ huynh cho micro ở lượt nào: Off / WindowOnly / PushToTalk / WindowAndPushToTalk (EP-07).</summary>
    public string StorytellingVoiceInputMode { get; set; } = nameof(ReadingSessions.StorytellingVoiceInputMode.WindowAndPushToTalk);
    /// <summary>Tiếng gọi người kể ở chế độ rảnh tay để màn đọc chỉ cho bé ("Tale ơi" hoặc "Kể chuyện ơi").</summary>
    public string StorytellingWakePhrase { get; set; } = StorytellingWakeWord.NamePhrase;
    /// <summary>Bedtime: không lời mời, coi như Chỉ nghe, tốc độ mặc định chậm hơn.</summary>
    public bool StorytellingBedtimeMode { get; set; }
    /// <summary>Tốc độ kể khởi đầu theo sở thích của bé (và Bedtime).</summary>
    public double StorytellingPlaybackRate { get; set; } = 1.0;
    /// <summary>Bé đã tự tắt hội thoại ở lần trước.</summary>
    public bool StorytellingConversationMuted { get; set; }
    public int? StorytellingPackageRevision { get; set; }
    public List<ReadingSceneDto> Scenes { get; set; } = new();
    public List<ReadingVocabularyDto> Vocabulary { get; set; } = new();
    /// <summary>Đoạn luyện đọc to: hiện sau scene cuối (sau Sắp xếp), trước quiz; null nếu chưa có hoặc thiếu audio.</summary>
    public ReadAloudPracticeDto? ReadAloudPractice { get; set; }
}

public class ReadingSceneDto
{
    /// <summary>Dùng làm sceneIds khi trẻ đánh cờ chỗ còn thắc mắc cuối truyện.</summary>
    public int SceneId { get; set; }
    public int SceneIndex { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? IllustrationUrl { get; set; }
    /// <summary>
    /// Mọi tranh của scene (1–3), theo thứ tự beat. Mỗi tranh minh hoạ đoạn chữ [StartOffset, EndOffset) của Text,
    /// để app đổi tranh khi giọng đọc tới đoạn đó. IllustrationUrl giữ nguyên cho app cũ.
    /// </summary>
    public List<ReadingIllustrationDto> Illustrations { get; set; } = new();
    public List<ReadingSegmentDto> Segments { get; set; } = new();
    /// <summary>Tương tác hiện khi nghe hết scene này; null nếu không có.</summary>
    public ReadingInteractionDto? Interaction { get; set; }
    /// <summary>Lời mời hội thoại chủ động do máy chủ cấp kèm audio đã duyệt; null nếu chưa kích hoạt.</summary>
    public ReadingStorytellingCueDto? StorytellingCue { get; set; }
    /// <summary>Trẻ đã thử tương tác này trong phiên hiện tại, nên mở lại thì không hỏi nữa.</summary>
    public bool AttemptedInSession { get; set; }
}

public sealed class ReadingStorytellingCueDto
{
    public string CueId { get; set; } = string.Empty;
    public int SegmentId { get; set; }
    public string Trigger { get; set; } = "AFTER_PROGRESS";
    public double ProgressRatio { get; set; } = 0.55;
    public string PromptText { get; set; } = string.Empty;
    public string? PromptAudioUrl { get; set; }
    public IReadOnlyList<string> AcceptedIntents { get; set; } = [];
    public int TimeoutMs { get; set; } = 7000;
    public bool Skippable { get; set; } = true;
}

/// <summary>Tương tác lúc nghe cho trẻ. Không có đáp án: không IsMatch, CorrectOrder, HiddenWord, Explanation.</summary>
public class ReadingInteractionDto
{
    public IReadOnlyList<ReadingFactDto>? Facts { get; set; }
    public IReadOnlyList<ReadingMapNodeDto>? Subjects { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? CompareCards { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? PlanCards { get; set; }
    public int? PlanSlots { get; set; }
    public IReadOnlyList<int>? AllowedPlanLengths { get; set; }
    public string? ChainStart { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? ChainCards { get; set; }
    public IReadOnlyList<ReadingTrackDto>? Tracks { get; set; }
    public string? MeetingSlot { get; set; }
    public string? Situation { get; set; }
    public IReadOnlyList<ReadingVerdictDto>? Verdicts { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? Reasons { get; set; }
    public IReadOnlyList<ReadingRetoldSentenceDto>? RetoldSentences { get; set; }
    public IReadOnlyList<ReadingMapNodeDto>? Nodes { get; set; }
    public IReadOnlyList<ReadingMapEdgeDto>? Edges { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? Cards { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? EditSentences { get; set; }
    public int? KeepLimit { get; set; }
    public string? Question { get; set; }
    public IReadOnlyList<ReadingInteractionOptionDto>? Outcomes { get; set; }
    public bool AllowsFreeAnswer { get; set; }
    public int? FreeAnswerMaxLength { get; set; }
    public string? SearchImageUrl { get; set; }
    public string? SearchTarget { get; set; }
    public List<ReadingStatementDto>? Statements { get; set; }
    public List<ReadingActionItemDto>? ActionItems { get; set; }
    public ReadingActionItemDto? ActionTarget { get; set; }
    /// <summary>FollowAction: ảnh đích đã có đúng vật, hiện thay ảnh đích khi bé thả đúng; null với truyện chưa có ảnh này.</summary>
    public string? ActionResultImageUrl { get; set; }
    public List<ReadingWordCardDto>? WordCards { get; set; }
    public int? SlotCount { get; set; }
    /// <summary>TrueFalse: Id câu đang mở để bé trả lời (null khi đã xong cả hai câu). Gửi câu khác câu này sẽ bị 400.</summary>
    public int? OpenStatementId { get; set; }
    /// <summary>
    /// RelationshipMap, CompareTable, ConsequenceChain, ParallelTracks: lần thử gần nhất của bé trong phiên và đúng/sai từng ô,
    /// để mở lại giữa chừng thì khoá các ô đã đúng (đổi ô đã đúng sẽ bị 400). Null khi chưa thử.
    /// </summary>
    public ReadingPreviousAttemptDto? PreviousAttempt { get; set; }
    public int? TargetAge { get; set; }
    public string? MaskedName { get; set; }
    public IReadOnlyList<string?>? NameUnits { get; set; }
    public IReadOnlyList<ReadingLetterOptionDto>? LetterOptions { get; set; }
    public string? SpeakerLine { get; set; }
    /// <summary>InferenceQuestion: đoạn truyện bé nghe (2–3 câu); manh mối chỉ lộ trong kết quả sau khi trả lời.</summary>
    public string? Passage { get; set; }
    /// <summary>AlternateReading: hai nhân vật bé có thể chọn.</summary>
    public IReadOnlyList<string>? Characters { get; set; }
    /// <summary>AlternateReading: các lượt thoại theo thứ tự truyện, mỗi lượt có người nói và audio.</summary>
    public List<ReadingLineDto>? Lines { get; set; }
    /// <summary>CauseEffect: thẻ "chuyện xảy ra" (đã xáo, không có số cặp).</summary>
    public List<ReadingPairCardDto>? Effects { get; set; }
    /// <summary>CauseEffect: thẻ "vì sao" (đã xáo, không có số cặp).</summary>
    public List<ReadingPairCardDto>? Causes { get; set; }
    /// <summary>SceneTitle, ThoughtBubble: tranh của đoạn.</summary>
    public string? SceneImageUrl { get; set; }
    public IReadOnlyList<ReadingSpeakerDto>? Speakers { get; set; }
    public int MaxChoices { get; set; } = 1;
    public bool Graded { get; set; } = true;
    /// <summary>Tuổi 6: tối đa hai lần đọc lại sau lần nói đầu tiên.</summary>
    public int? MaxVoiceRetries { get; set; }
    /// <summary>Dùng làm interactionId khi gửi câu trả lời.</summary>
    public int Id { get; set; }
    /// <summary>Checkpoint, RolePlay, FillBlank, EventOrdering, PicturePrediction, CharacterLetter hoặc WhoSaidIt.</summary>
    public string Type { get; set; } = string.Empty;
    /// <summary>Checkpoint: Prediction, Emotion, Opinion hoặc Literal.</summary>
    public string? Kind { get; set; }
    /// <summary>Câu hỏi (Checkpoint, PicturePrediction).</summary>
    public string? Prompt { get; set; }
    /// <summary>
    /// Câu hướng dẫn cố định cho RolePlay, FillBlank, EventOrdering (loại không có Prompt).
    /// Audio ở AudioUrls["instruction"]; truyện tạo media trước khi có phần này thì không có audio.
    /// </summary>
    public string? Instruction { get; set; }
    /// <summary>RolePlay: nhân vật trẻ nói theo.</summary>
    public string? CharacterName { get; set; }
    /// <summary>CharacterLetter: chân dung nhân vật để trẻ nhận ra tên cần điền.</summary>
    public string? CharacterImageUrl { get; set; }
    /// <summary>RolePlay: câu thoại để trẻ nói theo.</summary>
    public string? ModelSentence { get; set; }
    /// <summary>RolePlay: audio của đoạn truyện chứa câu thoại.</summary>
    public string? ModelAudioUrl { get; set; }
    /// <summary>FillBlank: câu có ô trống "____".</summary>
    public string? MaskedSentence { get; set; }
    /// <summary>FillBlank: gợi ý, không chứa đáp án.</summary>
    public string? Hint { get; set; }
    /// <summary>PicturePrediction: phát ngay khi trẻ chọn hình.</summary>
    public string? WaitFeedback { get; set; }
    /// <summary>PicturePrediction: nghe hết scene này rồi mới phát phản hồi của hình đã chọn.</summary>
    public int? RevealSceneIndex { get; set; }
    /// <summary>Audio của cả tương tác theo AudioPartKey: prompt, instruction, wait, match, noMatch, hint, text.</summary>
    public Dictionary<string, string> AudioUrls { get; set; } = new();
    /// <summary>
    /// Mốc thời gian từng chữ theo AudioPartKey (text, name, prompt), cùng định dạng WordTimingsJson của đoạn truyện,
    /// để chữ sáng lên theo giọng đọc. Trống nếu nhà cung cấp giọng đọc không có mốc (màn hình sáng cả câu một lần).
    /// </summary>
    public Dictionary<string, string> AudioWordTimings { get; set; } = new();
    /// <summary>Thẻ của Checkpoint, PicturePrediction, EventOrdering (đã xáo). Rỗng với RolePlay, FillBlank.</summary>
    public List<ReadingInteractionOptionDto> Options { get; set; } = new();
}

public sealed record ReadingPlacementResultDto(int EdgeIndex, string? SlotKey, int CardOptionId, bool Matched);
public sealed record ReadingPreviousAttemptDto(int AttemptCount, IReadOnlyList<ReadingPlacementResultDto> Placements);
public sealed record ReadingVerdictDto(string Code, string Label);
public sealed record ReadingFactDto(int Id, string Text, string? AudioUrl, string? WordTimings);
public sealed record ReadingTrackDto(int Row, int SubjectOptionId, IReadOnlyList<ReadingTrackEventDto> Events);
public sealed record ReadingTrackEventDto(int Position, string? SlotKey, string? Text, string? AudioUrl, string? WordTimings);
public sealed record ReadingCrossLinkDto(int FromRow, int ToRow);
public sealed record ReadingRetoldSentenceDto(int Index, string Text);
public sealed record ReadingMapNodeDto(int Id, string Name, string? ImageUrl, string? AudioUrl);
public sealed record ReadingMapEdgeDto(int Index, int FromNodeId, int ToNodeId);

public class ReadingLineDto
{
    public int Id { get; set; }
    public string Speaker { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
    /// <summary>Mốc thời gian từng chữ (có khi nhà cung cấp giọng đọc hoặc bước bù mốc có), để lời sáng lên theo giọng đọc.</summary>
    public string? WordTimings { get; set; }
}

public class ReadingPairCardDto
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
}

public class ReadingStatementDto
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
}

public class ReadingActionItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? AudioUrl { get; set; }
}

public class ReadingWordCardDto
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
}

public class ReadingLetterOptionDto
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? SoundAudioUrl { get; set; }
}

public class ReadingSpeakerDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? NameAudioUrl { get; set; }
}

public class ReadingInteractionOptionDto
{
    /// <summary>Dùng làm optionId hoặc trong orderedOptionIds khi gửi câu trả lời.</summary>
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>PicturePrediction và Checkpoint Literal (tuổi 6): hình của lựa chọn. EventOrdering: tranh minh hoạ của đoạn truyện có sự kiện đó (null nếu chưa có tranh).</summary>
    public string? ImageUrl { get; set; }
    /// <summary>Audio đọc chữ trên thẻ.</summary>
    public string? AudioUrl { get; set; }
    /// <summary>Mốc thời gian từng chữ của AudioUrl (cùng định dạng WordTimingsJson); null nếu audio chưa có mốc.</summary>
    public string? WordTimings { get; set; }
    /// <summary>Phản hồi khi chọn thẻ này; chỉ Checkpoint và PicturePrediction.</summary>
    public string? Feedback { get; set; }
    public string? FeedbackAudioUrl { get; set; }
}

/// <summary>Một tranh của scene, gắn với đoạn chữ [StartOffset, EndOffset) trong Text của scene.</summary>
public class ReadingIllustrationDto
{
    public int BeatOrder { get; set; }
    public int StartOffset { get; set; }
    public int EndOffset { get; set; }
    public string? Url { get; set; }
}

public class ReadingSegmentDto
{
    /// <summary>Mã đoạn (StorySegment.Id), dùng làm segmentId khi gửi đọc to.</summary>
    public int SegmentId { get; set; }

    public int SegmentOrder { get; set; }
    /// <summary>Vị trí đoạn trong Text của scene: [StartOffset, EndOffset), dùng để biết tranh nào ứng với đoạn đang đọc.</summary>
    public int StartOffset { get; set; }
    public int EndOffset { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
    /// <summary>JSON mốc thời gian từng từ, dùng cho karaoke.</summary>
    public string? WordTimingsJson { get; set; }
}

/// <summary>Đoạn luyện đọc to: bé nghe audio mẫu rồi nói theo, hoặc tự đọc chữ, rồi gửi giọng đọc để chấm.</summary>
public class ReadAloudPracticeDto
{
    /// <summary>Dùng làm interactionId khi gửi giọng đọc (POST read-aloud-practice).</summary>
    public int InteractionId { get; set; }
    /// <summary>Câu trích nguyên văn trong truyện.</summary>
    public string Text { get; set; } = string.Empty;
    /// <summary>Audio đọc mẫu riêng của câu này.</summary>
    public string? AudioUrl { get; set; }
    public string? PraiseFeedback { get; set; }
    public string? PraiseAudioUrl { get; set; }
}

public class ReadingVocabularyDto
{
    public int Id { get; set; }
    public string Term { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
    public string? SourceQuote { get; set; }
}

public class SaveProgressRequestDto
{
    /// <summary>Trang hiện tại, bắt đầu từ 1 (= SceneIndex + 1).</summary>
    public int Page { get; set; }
    /// <summary>"ListenFirst" hoặc "ReadFirst".</summary>
    public string? ReadingMode { get; set; }
    public int AddedSeconds { get; set; }
}

public class ReadingProgressDto
{
    public int SessionId { get; set; }
    public int Page { get; set; }
    public string? ReadingMode { get; set; }
    public int TimeSpentSeconds { get; set; }
}

public class ReadingCompletedDto
{
    /// <summary>EXP vừa nhận khi hoàn thành (0 nếu đọc lại hoặc gọi lần hai).</summary>
    public int ExpGained { get; set; }
    /// <summary>Mã các huy hiệu vừa mở.</summary>
    public List<string> NewBadges { get; set; } = new();

    public int SessionId { get; set; }
    public int StoryId { get; set; }
    public bool IsRetake { get; set; }
    public bool RoadmapStepCompleted { get; set; }
}

public class SetFlagRequestDto
{
    public bool Value { get; set; }
}

public class ReadingFlagsDto
{
    public bool IsBookmarked { get; set; }
    public bool IsFavorited { get; set; }
    /// <summary>"Chỉ nghe truyện" của truyện này.</summary>
    public bool ListenOnly { get; set; }
}

public class SetFeelingRequestDto
{
    /// <summary>"VeryLike", "Like", "Neutral" hoặc "Dislike".</summary>
    public string? Feeling { get; set; }
}

public class ReadingFeelingDto
{
    public int SessionId { get; set; }
    public string Feeling { get; set; } = string.Empty;
    /// <summary>Nhãn tiếng Việt để hiển thị ("Rất thích", …).</summary>
    public string Label { get; set; } = string.Empty;
}

public class ReadingEventRequestDto
{
    public string EventType { get; set; } = string.Empty;
    public string? Payload { get; set; }
}

public class VocabularyDefinitionDto
{
    public int VocabularyId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
    public bool IsCollected { get; set; }
    public string? AudioUrl { get; set; }
}

public class VocabularyAudioDto
{
    public int VocabularyId { get; set; }
    public string? AudioUrl { get; set; }
}

public class CollectVocabularyRequestDto
{
    public int VocabularyId { get; set; }
}

public class NotebookEntryDto
{
    public int EntryId { get; set; }
    public int VocabularyId { get; set; }
    public string Term { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
    public string? AudioUrl { get; set; }
    public int StoryId { get; set; }
    public string StoryTitle { get; set; } = string.Empty;
    /// <summary>Cảnh đầu tiên có từ này, để nút "Đọc lại đoạn này" nhảy tới; null nếu không tìm thấy.</summary>
    public int? SceneIndex { get; set; }
    public DateTime CollectedAt { get; set; }
    /// <summary>EXP vừa nhận khi lưu từ (chỉ có ở kết quả lưu; 0 khi lưu lại từ đã xóa).</summary>
    public int ExpGained { get; set; }
    /// <summary>Mã huy hiệu vừa mở khi lưu từ.</summary>
    public List<string> NewBadges { get; set; } = new();
}
