using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StoryPlatform.Api.Extensions;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Common.Models;
using StoryPlatform.Application.Features.ReadingSessions;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;
using StoryPlatform.Api.Authorization;
using StoryPlatform.Application.Features.ChildProfiles.Safety;

namespace StoryPlatform.Api.Controllers;

/// <summary>Làm quiz sau khi đọc, phía trẻ (Luồng 3 — mục 8).</summary>
[ApiController]
[Authorize(Policy = ServiceExtensions.ChildSessionPolicy)]
[RequireChildFeature(ChildFeatures.Quiz)]
[Route("api/v1/child/quiz")]
public sealed class ChildQuizController : ControllerBase
{
    private readonly IChildQuizService _quiz;
    private readonly IChildReadAloudService _readAloud;

    public ChildQuizController(IChildQuizService quiz, IChildReadAloudService readAloud)
    {
        _quiz = quiz;
        _readAloud = readAloud;
    }

    private int ChildId => int.TryParse(
        User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var id)
        ? id : throw new UnauthorizedAccessException();

    /// <summary>Câu hỏi của truyện vừa đọc xong. Không bao giờ kèm đáp án.</summary>
    [HttpGet("sessions/{sessionId:int}")]
    public async Task<ActionResult<ApiResponse<QuizDto>>> GetQuiz(int sessionId, CancellationToken ct) =>
        Ok(ApiResponse<QuizDto>.Ok(await _quiz.GetQuizAsync(ChildId, sessionId, ct)));

    /// <summary>Nộp một câu. Bỏ qua = không gọi API này cho câu đó.</summary>
    [HttpPost("sessions/{sessionId:int}/answers")]
    public async Task<ActionResult<ApiResponse<QuizAnswerResultDto>>> SubmitAnswer(
        int sessionId, [FromBody] SubmitQuizAnswerRequestDto request, CancellationToken ct) =>
        Ok(ApiResponse<QuizAnswerResultDto>.Ok(await _quiz.SubmitAnswerAsync(ChildId, sessionId, request, ct)));

    /// <summary>Bé nói thay vì gõ: trả lại lời bé nói dạng chữ để điền vào ô trả lời. Không lưu âm thanh, không chấm.</summary>
    [HttpPost("sessions/{sessionId:int}/transcribe")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ReadAloudPolicy.MaxAudioBytes + 100_000)]
    [RequestFormLimits(MemoryBufferThreshold = ReadAloudPolicy.MaxAudioBytes + 100_000,
        MultipartBodyLengthLimit = ReadAloudPolicy.MaxAudioBytes + 100_000)]
    [RequireChildFeature(ChildFeatures.Voice)]
    public async Task<ActionResult<ApiResponse<QuizTranscriptDto>>> Transcribe(
        int sessionId, [FromForm] ReadAloudForm form, CancellationToken ct)
    {
        if (form.Audio is { Length: > ReadAloudPolicy.MaxAudioBytes })
            throw new BadRequestException(ReadAloudPolicy.AudioTooLargeMessage);
        byte[] audio = [];
        if (form.Audio is { Length: > 0 })
        {
            using var buffer = new MemoryStream();
            await form.Audio.CopyToAsync(buffer, ct);
            audio = buffer.ToArray();
        }

        var request = new ReadAloudRequest { Audio = audio, ContentType = form.Audio?.ContentType };
        return Ok(ApiResponse<QuizTranscriptDto>.Ok(await _readAloud.TranscribeQuizAnswerAsync(ChildId, sessionId, request, ct)));
    }

    [HttpGet("sessions/{sessionId:int}/result")]
    public async Task<ActionResult<ApiResponse<QuizResultDto>>> GetResult(int sessionId, CancellationToken ct) =>
        Ok(ApiResponse<QuizResultDto>.Ok(await _quiz.GetResultAsync(ChildId, sessionId, ct)));
}
