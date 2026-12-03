namespace StoryPlatform.Domain.Enums;

public enum StoryModerationOutcome
{
    None = 0,
    Approved = 1,
    RequestEditAndResubmit = 2,
    RemoveAndLock = 3
}
