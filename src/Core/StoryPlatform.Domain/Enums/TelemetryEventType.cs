namespace StoryPlatform.Domain.Enums;

public enum TelemetryEventType
{
    SessionStarted = 1,
    SessionCompleted = 2,
    PageViewed = 3,
    PageCompleted = 4,
    TtsStarted = 5,
    TtsCompleted = 6,
    AsrWordResult = 7,
    PronunciationError = 8,
    VocabularyOpened = 9,
    VocabularyCollected = 10,
    QuizAnswered = 11,
    QuizCompleted = 12,
    RewardGranted = 13,
    BadgeUnlocked = 14,
    StoryBookmarked = 15,
    StoryFavorited = 16,
    LibrarySearched = 17,
    /// <summary>Một lượt hội thoại cùng người kể đã được server phân giải; chỉ server ghi, không chứa transcript hay audio.</summary>
    StorytellingTurn = 18,
    StorytellingAiDispatchReserved = 19,
    /// <summary>
    /// Một lần nghe xem bé có gọi "Tale ơi" không (rảnh tay). Chỉ có kết quả, độ dài đoạn ghi và thời gian chờ: không chữ nào
    /// nghe được, vì đoạn ghi có thể là tiếng người khác trong phòng.
    /// </summary>
    StorytellingWakeCheck = 20,
    /// <summary>Bé kể lại truyện cho người kể nghe. Chỉ có mức, số đoạn và thời gian chờ, không có lời bé kể.</summary>
    StorytellingRetell = 21
}
