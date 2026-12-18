using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.Learning.DTOs;

public class LearningProfileDto
{
    public int Id { get; set; }
    public int ChildProfileId { get; set; }
    public int ReadingLevel { get; set; }
    public string ReadingMode { get; set; } = string.Empty;
    /// <summary>Chuỗi mô tả mục tiêu, tự dựng từ tên các kỹ năng đã chọn (dùng làm ngữ cảnh cho AI).</summary>
    public string? ComprehensionGoal { get; set; }
    public List<LearningProfileSkillDto> TargetSkills { get; set; } = new();
    public List<LearningProfileTopicDto> Topics { get; set; } = new();
}

public class LearningProfileSkillDto
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Domain { get; set; } = string.Empty;
    public string DomainName { get; set; } = string.Empty;
}

public class LearningProfileTopicDto
{
    public string Topic { get; set; } = string.Empty;
    public string Relation { get; set; } = string.Empty;
}

public class SetLearningProfileRequestDto
{
    [Range(1, 5, ErrorMessage = "Reading level phải từ 1 đến 5.")]
    public int ReadingLevel { get; set; }

    /// <summary>null: tạo mới dùng mặc định theo tuổi; cập nhật giữ nguyên.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ReadingMode? ReadingMode { get; set; }

    /// <summary>Mã kỹ năng mục tiêu (tối đa 3), phải thuộc kỹ năng của lộ trình theo đúng tuổi của bé.</summary>
    public List<string> TargetSkillCodes { get; set; } = new();

    public List<SetLearningProfileTopicRequestDto> Topics { get; set; } = new();
}

public class SetLearningProfileTopicRequestDto
{
    [Required(ErrorMessage = "Tên chủ đề không được để trống.")]
    [StringLength(150, ErrorMessage = "Tên chủ đề tối đa 150 ký tự.")]
    public string Topic { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TopicRelation Relation { get; set; } = TopicRelation.FavoriteTopic;
}
