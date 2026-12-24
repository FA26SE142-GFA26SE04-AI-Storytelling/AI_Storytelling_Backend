namespace StoryPlatform.Application.Features.ReadingSessions.Interfaces;

/// <summary>Một đoạn của truyện để so với lời bé kể.</summary>
public sealed record RetellScene(int SceneIndex, string Text);

/// <param name="Retelling">Lời bé kể đã bỏ biệt danh; không chứa thông tin riêng.</param>
public sealed record RetellAssessmentRequest(string Retelling, IReadOnlyList<RetellScene> Scenes);

/// <summary>
/// Nhận ra bé đã kể lại những đoạn nào, kể cả khi bé dùng lời khác với truyện. Chỉ trả số thứ tự đoạn, không soạn lời cho bé;
/// không chắc hoặc lỗi thì trả null để Core tự so chữ.
/// </summary>
public interface IStorytellingRetellAssessor
{
    bool CanDispatch(RetellAssessmentRequest request);
    Task<IReadOnlyList<int>?> AssessAsync(RetellAssessmentRequest request, CancellationToken ct = default);
}
