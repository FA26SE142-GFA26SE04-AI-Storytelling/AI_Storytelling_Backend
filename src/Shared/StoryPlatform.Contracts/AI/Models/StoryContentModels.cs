namespace StoryPlatform.Contracts.AI.Models;

public sealed record StoryOutlineDto(
    string Opening,
    string Development,
    string Ending);

public sealed record StorySectionDto(
    int Order,
    string Heading,
    string Content);

public sealed record VocabularyItemDto(
    string Word,
    string Meaning,
    string Example);

public sealed record QuizItemDto
{
    public string Type { get; init; } = string.Empty;
    public string Question { get; init; } = string.Empty;
    public IReadOnlyList<string> Options { get; init; } = [];
    public int CorrectOptionIndex { get; init; }
    public string CorrectAnswer { get; init; } = string.Empty;
    public string Explanation { get; init; } = string.Empty;
    public string LearningGoal { get; init; } = string.Empty;
    public string SourceQuote { get; init; } = string.Empty;
    public string Hint { get; init; } = string.Empty;
    public IReadOnlyList<string> OptionFeedback { get; init; } = [];
}

public sealed record DiscussionQuestionDto(string Question);

public sealed record StoryContentDto
{
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public IReadOnlyList<StorySectionDto> StorySections { get; init; } = [];
    public string Lesson { get; init; } = string.Empty;
    /// <summary>Lời nhắn nói với bé sau khi đọc xong, dựa trên truyện hoàn chỉnh; null khi truyện không có phần này.</summary>
    public string? LessonMessage { get; init; }
}

public sealed record GeneratedVocabularyItemDto(string Term, string Definition)
{
    public string SourceQuote { get; init; } = string.Empty;
    public string Example { get; init; } = string.Empty;
}

public sealed record StoryPackageDto
{
    public string Source { get; init; } = "ai";
    public string Title { get; init; } = string.Empty;
    public string AgeBand { get; init; } = string.Empty;
    public string ReadingLevel { get; init; } = string.Empty;
    public string VocabularyLevel { get; init; } = string.Empty;
    public StoryOutlineDto? Outline { get; init; }
    public IReadOnlyList<StorySectionDto> StorySections { get; init; } = [];
    public string Lesson { get; init; } = string.Empty;
    public IReadOnlyList<VocabularyItemDto> Vocabulary { get; init; } = [];
    public IReadOnlyList<QuizItemDto> Quiz { get; init; } = [];
    public IReadOnlyList<DiscussionQuestionDto> DiscussionQuestions { get; init; } = [];
    public IReadOnlyList<string> SafetyTags { get; init; } = [];
    public ReadabilityMetricsDto? ReadabilityMetrics { get; init; }
    public string GenerationVersion { get; init; } = string.Empty;
}

public sealed record ReadabilityMetricsDto
{
    public string Algorithm { get; init; } = string.Empty;
    public int WordCount { get; init; }
    public int SentenceCount { get; init; }
    public double AverageWordsPerSentence { get; init; }
    public double? FleschKincaidGradeLevel { get; init; }
    public double? FleschReadingEase { get; init; }
}

public sealed record ListeningStoryInfoDto
{
    public string Title { get; init; } = string.Empty;
    public string Lesson { get; init; } = string.Empty;
}

public sealed record ListeningBlockDto(string BlockId, string Text);

/// <summary>Câu nguyên văn Core cho phép AI chọn (một câu để ghép thẻ, hoặc đoạn hai, ba câu để hỏi suy luận): đã nghe tới vùng neo và nằm trong giới hạn chữ.</summary>
public sealed record ListeningSentenceDto(string BlockId, string Text);

/// <summary>Only the error codes of the previous attempt are sent back, never the generated text.</summary>
public sealed record ListeningPreviousErrorDto(string Code, int? ItemIndex, string? Field);

public sealed record ListeningChoiceDto
{
    public string? Text { get; init; }
    public string? Feedback { get; init; }
    public bool IsMatch { get; init; }
    /// <summary>Checkpoint Literal (tuổi 6): tranh của đáp án, lấy từ cảnh truyện.</summary>
    public string? ImageDescription { get; init; }
}

public sealed record CheckpointItemDto
{
    public string? Kind { get; init; }
    public string? AfterBlockId { get; init; }
    public string? Question { get; init; }
    public string? SourceQuote { get; init; }
    public string? Explanation { get; init; }
    public IReadOnlyList<ListeningChoiceDto> Options { get; init; } = [];
    public string? OtherFeedback { get; init; }
}

public sealed record RolePlayItemDto
{
    public string? AfterBlockId { get; init; }
    public string? CharacterName { get; init; }
    public string? LineQuote { get; init; }
    public string? PraiseFeedback { get; init; }
}

public sealed record FillBlankItemDto
{
    public string? AfterBlockId { get; init; }
    public string? SentenceQuote { get; init; }
    public string? HiddenWord { get; init; }
    public IReadOnlyList<string> AcceptedAnswers { get; init; } = [];
    public string? Hint { get; init; }
    public string? MatchFeedback { get; init; }
    public string? SuggestFeedback { get; init; }
}

public sealed record ListeningEventDto
{
    public int Order { get; init; }
    public string? BlockId { get; init; }
    public string? Text { get; init; }
    public string? SourceQuote { get; init; }
}

/// <summary>A verbatim passage selected from one story block for reading aloud.</summary>
public sealed record ReadAloudItemDto
{
    public string? BlockId { get; init; }
    public string? PassageQuote { get; init; }
    public string? PraiseFeedback { get; init; }
}

/// <summary>No afterBlockId: the backend always places event ordering after the last block.</summary>
public sealed record EventOrderingItemDto
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AfterBlockId { get; init; }
    public IReadOnlyList<ListeningEventDto> Events { get; init; } = [];
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
}

public sealed record PicturePredictionOptionDto
{
    public string? Label { get; init; }
    public string? ImageDescription { get; init; }
    public string? Feedback { get; init; }
    public bool IsMatch { get; init; }
}

public sealed record PicturePredictionItemDto
{
    public string? AfterBlockId { get; init; }
    public string? RevealBlockId { get; init; }
    public string? Question { get; init; }
    public string? SourceQuote { get; init; }
    public string? WaitFeedback { get; init; }
    public IReadOnlyList<PicturePredictionOptionDto> Options { get; init; } = [];
}

public sealed record CharacterLetterItemDto
{
    public string? ImageDescription { get; init; }
    public string? AfterBlockId { get; init; }
    public string? CharacterName { get; init; }
    public int? BlankIndex { get; init; }
    public string? PraiseFeedback { get; init; }
    public IReadOnlyList<ListeningChoiceDto> Options { get; init; } = [];
}

public sealed record ListeningSpeakerDto(string Name, bool IsMatch, string ImageDescription);

public sealed record WhoSaidItItemDto
{
    public string? AfterBlockId { get; init; }
    public string? SourceQuote { get; init; }
    public string? LineQuote { get; init; }
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
    public IReadOnlyList<ListeningSpeakerDto> Speakers { get; init; } = [];
}

public sealed record PictureSearchItemDto
{
    public string? AfterBlockId { get; init; }
    public string? SourceQuote { get; init; }
    public string? TargetLabel { get; init; }
    public string? Question { get; init; }
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
}

public sealed record TrueFalseStatementDto(string Text, bool IsTrue, string? EvidenceLabel);
public sealed record TrueFalseItemDto
{
    public string? AfterBlockId { get; init; }
    public IReadOnlyList<TrueFalseStatementDto> Statements { get; init; } = [];
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
}

public sealed record FollowActionItemOptionDto(string Name, bool IsCorrect, string ImageDescription);
public sealed record FollowActionTargetDto(string Name, string ImageDescription, string? ResultImageDescription = null);
public sealed record FollowActionItemDto
{
    public string? AfterBlockId { get; init; }
    public string? CharacterName { get; init; }
    public string? Question { get; init; }
    public IReadOnlyList<FollowActionItemOptionDto> Items { get; init; } = [];
    public FollowActionTargetDto? Target { get; init; }
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
}

public sealed record SentenceBuilderItemDto
{
    public string? AfterBlockId { get; init; }
    public string? SentenceQuote { get; init; }
    public IReadOnlyList<string> Cards { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<int>> AcceptedOrders { get; init; } = [];
    public string? MatchFeedback { get; init; }
    public string? RetryFeedback { get; init; }
}

public sealed record AlternateLineDto(string Speaker, string Text);
public sealed record AlternateReadingItemDto
{
    public string? AfterBlockId { get; init; }
    public IReadOnlyList<AlternateLineDto> Lines { get; init; } = [];
    public string? PraiseFeedback { get; init; }
}

public sealed record InferenceAnswerDto(string Text, bool IsCorrect);
public sealed record InferenceQuestionItemDto
{
    public string? AfterBlockId { get; init; }
    public string? Passage { get; init; }
    public string? Question { get; init; }
    public IReadOnlyList<InferenceAnswerDto> Answers { get; init; } = [];
    public IReadOnlyList<string> Clues { get; init; } = [];
    public string? Explanation { get; init; }
    public string? MatchFeedback { get; init; }
}

public sealed record CauseCardDto(string Text, string SourceQuote);
public sealed record CausePairDto(CauseCardDto Effect, CauseCardDto Cause);
public sealed record CauseEffectItemDto
{
    public string? AfterBlockId { get; init; }
    public IReadOnlyList<CausePairDto> Pairs { get; init; } = [];
    public string? MatchFeedback { get; init; }
}

public sealed record SceneTitleOptionDto(string Text, bool IsCorrect, string Feedback);
public sealed record SceneTitleItemDto
{
    public string? AfterBlockId { get; init; }
    public IReadOnlyList<SceneTitleOptionDto> Titles { get; init; } = [];
    public string? Explanation { get; init; }
    public string? MatchFeedback { get; init; }
}

public sealed record ThoughtBubbleOptionDto(string Text, bool IsCorrect, string Emotion);
public sealed record ThoughtBubbleItemDto
{
    public string? AfterBlockId { get; init; }
    public string? CharacterName { get; init; }
    public string? Question { get; init; }
    public string? SourceQuote { get; init; }
    public IReadOnlyList<ThoughtBubbleOptionDto> Bubbles { get; init; } = [];
    public string? MatchFeedback { get; init; }
}

public sealed record TrialReasonDto(string Text, string Positive, string Limitation);
public sealed record CharacterTrialItemDto(string AfterBlockId, string Situation, string DecisionQuote,
    IReadOnlyList<TrialReasonDto> Reasons, string MatchFeedback);
public sealed record WrongDetailChoiceDto(string Text, bool IsCorrect);
public sealed record FindWrongDetailItemDto(string AfterBlockId, string OriginalQuote, string Retold,
    string WrongDetail, IReadOnlyList<WrongDetailChoiceDto> Choices, string Explanation, string MatchFeedback);
public sealed record RelationCharacterDto(string Name, string ImageDescription);
public sealed record RelationEdgeDto(int From, int To, IReadOnlyList<int> Accepted, string Evidence, string Explanation);
public sealed record RelationshipMapItemDto(string AfterBlockId, IReadOnlyList<RelationCharacterDto> Characters,
    IReadOnlyList<string> Cards, IReadOnlyList<RelationEdgeDto> Relations, string MatchFeedback);
public sealed record EditorSentenceDto(string Text, bool IsMain, string WhyImportant);
public sealed record StoryEditorItemDto(string AfterBlockId, string Passage,
    IReadOnlyList<EditorSentenceDto> Sentences, string MatchFeedback);
public sealed record WhatIfOutcomeDto(string Text, string Because);
public sealed record WhatIfItemDto(string AfterBlockId, string DecisionQuote, string Question,
    IReadOnlyList<WhatIfOutcomeDto> Outcomes, string MatchFeedback);


public sealed record PuzzleFactDto(string Text, string SourceQuote);
public sealed record PuzzleAnswerDto(string Text, bool IsMatch);
public sealed record LogicPuzzleItemDto(string AfterBlockId, string Question, IReadOnlyList<PuzzleFactDto> Facts,
    IReadOnlyList<PuzzleAnswerDto> Answers, IReadOnlyList<int> UsedFacts, string Explanation,
    string MatchFeedback, string RetryFeedback);
public sealed record CompareCardDto(string Text, int Column, string SourceQuote, string Feedback);
public sealed record CompareTableItemDto(string AfterBlockId, string Question, IReadOnlyList<RelationCharacterDto> Subjects,
    IReadOnlyList<CompareCardDto> Cards, string MatchFeedback, string RetryFeedback);
public sealed record PlanCardDto(string Text, bool IsFeasible, string Positive, string Limitation);
public sealed record ProblemPlanItemDto(string AfterBlockId, string Problem, IReadOnlyList<PlanCardDto> Cards,
    IReadOnlyList<IReadOnlyList<int>> AcceptedOrders, string MatchFeedback, string RetryFeedback);
public sealed record ChainCardDto(string Text, string SourceQuote, bool IsMatch, int? Order, string Feedback);
public sealed record ConsequenceChainItemDto(string AfterBlockId, string StartQuote, string Question,
    IReadOnlyList<ChainCardDto> Cards, string MatchFeedback, string RetryFeedback);
public sealed record TrackCardDto(string Text, string SourceQuote, string Feedback);
public sealed record ParallelTrackEventDto(int Position, string SourceQuote, int? CardIndex);
public sealed record ParallelTrackDto(int NodeIndex, IReadOnlyList<ParallelTrackEventDto> Events);
public sealed record TrackCrossLinkDto(int FromRow, int ToRow);
public sealed record ParallelTracksLayoutDto(IReadOnlyList<ParallelTrackDto> Tracks, int MeetingCardIndex,
    string CrossExplanation, IReadOnlyList<TrackCrossLinkDto> CrossLinks);
public sealed record ParallelTracksItemDto(string AfterBlockId, string Question, IReadOnlyList<RelationCharacterDto> Subjects,
    IReadOnlyList<TrackCardDto> Cards, ParallelTracksLayoutDto Layout, string MatchFeedback, string RetryFeedback);
