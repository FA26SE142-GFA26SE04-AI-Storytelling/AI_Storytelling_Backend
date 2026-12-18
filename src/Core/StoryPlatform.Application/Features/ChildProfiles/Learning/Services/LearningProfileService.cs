using System.Text.Json;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Common.Exceptions;
using StoryPlatform.Application.Features.ChildProfiles.Learning.DTOs;
using StoryPlatform.Application.Features.ChildProfiles.Learning.Interfaces;
using StoryPlatform.Application.Features.ChildProfiles.Profiles.Interfaces;
using StoryPlatform.Application.Features.RoadmapTemplates;
using StoryPlatform.Application.Features.RoadmapTemplates.DTOs;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;

namespace StoryPlatform.Application.Features.ChildProfiles.Learning.Services;

public class LearningProfileService : ILearningProfileService
{
    /// <summary>Số kỹ năng mục tiêu đọc hiểu tối đa cho một bé.</summary>
    public const int MaxTargetSkills = 3;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IChildProfileAccessGuard _accessGuard;

    public LearningProfileService(IUnitOfWork unitOfWork, IChildProfileAccessGuard accessGuard)
    {
        _unitOfWork = unitOfWork;
        _accessGuard = accessGuard;
    }

    public async Task<LearningProfileDto> SetLearningProfileAsync(
        int childProfileId, int currentUserId, SetLearningProfileRequestDto request,
        CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(
            childProfileId, currentUserId, cancellationToken);
        ValidateRequest(request);

        var child = await _unitOfWork.Repository<ChildProfile>()
            .GetByIdAsync(childProfileId, cancellationToken)
            ?? throw new NotFoundException("Hồ sơ trẻ", childProfileId);

        var skills = ResolveTargetSkills(request.TargetSkillCodes, child.Age);
        var goal = BuildGoal(skills);

        var profileRepo = _unitOfWork.Repository<LearningProfile>();
        var topicRepo = _unitOfWork.Repository<LearningProfileTopic>();
        var skillRepo = _unitOfWork.Repository<LearningProfileSkill>();
        var profile = await profileRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId,
            cancellationToken: cancellationToken);

        string? previousConfig = null;
        if (profile == null)
        {
            profile = new LearningProfile
            {
                ChildProfileId = childProfileId,
                ReadingLevel = request.ReadingLevel,
                ComprehensionGoal = goal,
                ReadingMode = request.ReadingMode ?? ReadingModeDefaults.ForAgeBand(child.AgeBand)
            };
            await profileRepo.AddAsync(profile, cancellationToken);
        }
        else
        {
            var existingTopics = await topicRepo.FindAsync(
                value => value.LearningProfileId == profile.Id,
                cancellationToken: cancellationToken);
            var existingSkills = await skillRepo.FindAsync(
                value => value.LearningProfileId == profile.Id,
                cancellationToken: cancellationToken);
            previousConfig = SerializeConfig(
                profile.ReadingLevel, profile.ReadingMode, profile.ComprehensionGoal,
                existingSkills.Select(value => value.SkillCode),
                existingTopics.Select(value => (value.Topic, value.Relation)));

            profile.ReadingLevel = request.ReadingLevel;
            profile.ComprehensionGoal = goal;
            if (request.ReadingMode.HasValue)
            {
                profile.ReadingMode = request.ReadingMode.Value;
            }

            profile.UpdatedAt = DateTime.UtcNow;
            profileRepo.Update(profile);

            if (existingTopics.Count > 0)
            {
                topicRepo.DeleteRange(existingTopics);
            }

            if (existingSkills.Count > 0)
            {
                skillRepo.DeleteRange(existingSkills);
            }
        }

        foreach (var skill in skills)
        {
            await skillRepo.AddAsync(new LearningProfileSkill
            {
                LearningProfile = profile,
                SkillCode = skill.Code
            }, cancellationToken);
        }

        foreach (var topic in request.Topics)
        {
            await topicRepo.AddAsync(new LearningProfileTopic
            {
                LearningProfile = profile,
                Topic = topic.Topic.Trim(),
                Relation = topic.Relation
            }, cancellationToken);
        }

        var newConfig = SerializeConfig(
            profile.ReadingLevel, profile.ReadingMode, profile.ComprehensionGoal,
            skills.Select(value => value.Code),
            request.Topics.Select(value => (value.Topic.Trim(), value.Relation)));

        if (previousConfig != null
            && child.Status == ChildProfileStatus.Active
            && previousConfig != newConfig)
        {
            await _unitOfWork.Repository<ChildProfileVersionHistory>().AddAsync(
                new ChildProfileVersionHistory
                {
                    ChildProfileId = childProfileId,
                    Source = VersionHistorySource.Manual,
                    PreviousConfig = previousConfig,
                    NewConfig = newConfig,
                    AppliedByUserId = currentUserId,
                    VersionStatus = VersionHistoryStatus.ActiveVersion,
                    AppliedAt = DateTime.UtcNow
                }, cancellationToken);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new LearningProfileDto
        {
            Id = profile.Id,
            ChildProfileId = profile.ChildProfileId,
            ReadingLevel = profile.ReadingLevel,
            ReadingMode = profile.ReadingMode.ToString(),
            ComprehensionGoal = profile.ComprehensionGoal,
            TargetSkills = skills.Select(ToSkillDto).ToList(),
            Topics = request.Topics.Select(value => new LearningProfileTopicDto
            {
                Topic = value.Topic.Trim(),
                Relation = value.Relation.ToString()
            }).ToList()
        };
    }

    public async Task<LearningProfileDto> GetLearningProfileAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        var profile = await _unitOfWork.Repository<LearningProfile>().FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (profile == null)
        {
            throw new NotFoundException("Learning Profile của hồ sơ trẻ", childProfileId);
        }

        var topics = await _unitOfWork.Repository<LearningProfileTopic>().FindAsync(
            value => value.LearningProfileId == profile.Id, cancellationToken: cancellationToken);
        var skillCodes = (await _unitOfWork.Repository<LearningProfileSkill>().FindAsync(
            value => value.LearningProfileId == profile.Id, cancellationToken: cancellationToken))
            .Select(value => value.SkillCode).ToHashSet();

        return new LearningProfileDto
        {
            Id = profile.Id,
            ChildProfileId = profile.ChildProfileId,
            ReadingLevel = profile.ReadingLevel,
            ReadingMode = profile.ReadingMode.ToString(),
            ComprehensionGoal = profile.ComprehensionGoal,
            // Theo thứ tự danh mục; mã không còn trong danh mục bị bỏ.
            TargetSkills = RoadmapSkillCatalog.All.Where(skill => skillCodes.Contains(skill.Code)).Select(ToSkillDto).ToList(),
            Topics = topics.Select(t => new LearningProfileTopicDto { Topic = t.Topic, Relation = t.Relation.ToString() }).ToList()
        };
    }

    public async Task DeleteLearningProfileAsync(
        int childProfileId, int currentUserId, CancellationToken cancellationToken = default)
    {
        await _accessGuard.EnsureOwnerAsync(childProfileId, currentUserId, cancellationToken);

        var profileRepo = _unitOfWork.Repository<LearningProfile>();
        var profile = await profileRepo.FirstOrDefaultAsync(
            value => value.ChildProfileId == childProfileId, cancellationToken: cancellationToken);
        if (profile == null)
        {
            throw new NotFoundException("Learning Profile của hồ sơ trẻ", childProfileId);
        }

        var topicRepo = _unitOfWork.Repository<LearningProfileTopic>();
        var topics = await topicRepo.FindAsync(
            value => value.LearningProfileId == profile.Id, cancellationToken: cancellationToken);
        if (topics.Count > 0)
        {
            topicRepo.DeleteRange(topics);
        }

        var skillRepo = _unitOfWork.Repository<LearningProfileSkill>();
        var skills = await skillRepo.FindAsync(
            value => value.LearningProfileId == profile.Id, cancellationToken: cancellationToken);
        if (skills.Count > 0)
        {
            skillRepo.DeleteRange(skills);
        }

        profileRepo.Delete(profile);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public RoadmapSkillCatalogDto GetTargetSkillCatalog(int age)
    {
        if (age < RoadmapSkillCatalog.MinAge || age > RoadmapSkillCatalog.MaxAge)
        {
            throw new BadRequestException("Tuổi phải từ 6 đến 10.");
        }

        return RoadmapSkillDtos.Catalog(age);
    }

    private static void ValidateRequest(SetLearningProfileRequestDto request)
    {
        if (request.ReadingLevel is < 1 or > 5)
        {
            throw new BadRequestException("Reading level phải từ 1 đến 5.");
        }

        request.TargetSkillCodes ??= new List<string>();
        var codes = request.TargetSkillCodes.Select(code => code?.Trim() ?? string.Empty).ToList();
        if (codes.Distinct().Count() != codes.Count)
        {
            throw new BadRequestException("Kỹ năng mục tiêu bị trùng.");
        }

        if (codes.Count > MaxTargetSkills)
        {
            throw new BadRequestException($"Chỉ chọn tối đa {MaxTargetSkills} kỹ năng mục tiêu.");
        }

        if (codes.Any(code => RoadmapSkillCatalog.Find(code) is null))
        {
            throw new BadRequestException("Kỹ năng mục tiêu không hợp lệ.");
        }

        if (request.ReadingMode.HasValue && !Enum.IsDefined(request.ReadingMode.Value))
        {
            throw new BadRequestException("Chế độ đọc không hợp lệ.");
        }

        request.Topics ??= new List<SetLearningProfileTopicRequestDto>();
        foreach (var topic in request.Topics)
        {
            if (string.IsNullOrWhiteSpace(topic.Topic) || topic.Topic.Trim().Length > 150)
            {
                throw new BadRequestException("Tên chủ đề phải từ 1 đến 150 ký tự.");
            }

            if (!Enum.IsDefined(topic.Relation))
            {
                throw new BadRequestException("Quan hệ chủ đề không hợp lệ.");
            }
        }
    }

    /// <summary>Kỹ năng phải đúng tuổi hiện tại của bé; trả theo thứ tự danh mục.</summary>
    private static List<RoadmapSkill> ResolveTargetSkills(IEnumerable<string> codes, int? childAge)
    {
        var requested = codes.Select(code => code.Trim()).ToHashSet();
        if (requested.Count == 0)
        {
            return new List<RoadmapSkill>();
        }

        if (childAge is null)
        {
            throw new BadRequestException("Hồ sơ chưa có tuổi cụ thể nên chưa chọn được kỹ năng mục tiêu.");
        }

        var skills = RoadmapSkillCatalog.All.Where(skill => requested.Contains(skill.Code)).ToList();
        if (skills.Any(skill => skill.Age != childAge))
        {
            throw new BadRequestException("Kỹ năng mục tiêu phải thuộc đúng độ tuổi của bé.");
        }

        return skills;
    }

    private static string? BuildGoal(IReadOnlyCollection<RoadmapSkill> skills) =>
        skills.Count == 0 ? null : "Rèn kỹ năng: " + string.Join(", ", skills.Select(skill => skill.Name));

    private static LearningProfileSkillDto ToSkillDto(RoadmapSkill skill) => new()
    {
        Code = skill.Code,
        Name = skill.Name,
        Domain = skill.Domain.ToString(),
        DomainName = RoadmapSkillCatalog.DomainName(skill.Domain)
    };

    private static string SerializeConfig(
        int readingLevel, ReadingMode readingMode, string? comprehensionGoal,
        IEnumerable<string> skillCodes,
        IEnumerable<(string Topic, TopicRelation Relation)> topics) =>
        JsonSerializer.Serialize(new
        {
            readingLevel,
            readingMode = readingMode.ToString(),
            comprehensionGoal,
            skillCodes = skillCodes.Order(StringComparer.Ordinal).ToList(),
            topics = topics
                .OrderBy(value => value.Relation)
                .ThenBy(value => value.Topic, StringComparer.Ordinal)
                .Select(value => new { topic = value.Topic, relation = value.Relation.ToString() })
                .ToList()
        });
}
