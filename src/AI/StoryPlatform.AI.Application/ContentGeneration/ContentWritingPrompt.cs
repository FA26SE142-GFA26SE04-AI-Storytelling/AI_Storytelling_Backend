using System.Globalization;
using StoryPlatform.Contracts.AI.Models;

namespace StoryPlatform.AI.Application.ContentGeneration;

internal static class ContentWritingPrompt
{
    public static string Append(string prompt, GenerationConstraintsDto constraints, int target,
        ContentRefinementFeedback? feedback = null, string? language = null)
    {
        if (constraints.MinimumWords > 0)
        {
            prompt += FormattableString.Invariant($"\nCount ONLY the storySections[].content body: {constraints.MinimumWords}-{constraints.MaximumWords} Unicode lexical units, target {target}. Whitespace-separated Vietnamese syllables count individually; do not use linguistic word segmentation. Exclude title, headings, description and lesson from this count. Aim near the target, not the upper bound; your own count tends to run low, so when unsure finish slightly above the target rather than below the minimum. Do not pad by repeating sentences.");
            var opening = (int)Math.Round(target * .2);
            var ending = opening;
            prompt += FormattableString.Invariant($"\nPlan the body before writing: opening about {opening}, development about {target - opening - ending}, ending about {ending} lexical units. Distribute these budgets across the required sections; do not add a planning section to the output.");
        }
        if (constraints.MinimumParagraphs > 0)
        {
            var maximum = Math.Max(constraints.MinimumParagraphs, constraints.MaximumParagraphs);
            prompt += FormattableString.Invariant($"\nWrite between {constraints.MinimumParagraphs} and {maximum} paragraphs in storySections[].content. Separate paragraphs with a blank line, either inside a section or by splitting sections. Each paragraph is about {target / constraints.MinimumParagraphs} lexical units and ends with a complete small moment. Do not use headings to reach the count.");
        }
        if (constraints.Readability is { } limits)
        {
            prompt += FormattableString.Invariant($"\nReading limits: grade <= {limits.MaximumGradeLevel}, ease >= {limits.MinimumEaseScore}, average lexical units per sentence <= {limits.MaximumAverageWordsPerSentence}. Use many short, complete sentences and concrete, familiar words. Aim for average sentence length comfortably below the limit. Reach the total length through events, actions and dialogue, not longer sentences.");
            var sentenceTarget = limits.SentenceTarget(language);
            prompt += "\nCore evaluates readability on the exact saved text.";
            prompt += FormattableString.Invariant($"\nAim for about {sentenceTarget} lexical units per sentence, with roughly {(int)Math.Ceiling((double)target / sentenceTarget)} complete sentences across the body. This is a planning aid, not an extra output field. Use sentence-ending punctuation; commas alone do not split long sentences.");
        }
        // Heading is a required schema field, but the saved text prepends it to each section; a title line breaks the narration for the child.
        prompt += "\nSet every storySections[].heading to an empty string. Do not name or title sections or paragraphs; the story must read as one continuous narration that flows from one paragraph to the next.";
        // Listening RolePlay/WhoSaidIt are planned only from quoted speech, so spoken lines must stay as direct quotes.
        prompt += "\nWrite character speech as direct dialogue inside double quotation marks, for example: Mít said, “Mình chia bánh cho bạn nhé.” Keep each spoken line short (at most 12 words) and attribute it to a named character. If the story idea (topic) or outline contains quoted speech, keep those lines verbatim as direct quotes in the story body; never turn them into reported speech. Put at least two spoken lines in paragraphs before the final paragraph, not only in the last one.";
        if (feedback is not null)
        {
            if (feedback.Readability is { } measured && feedback.FailedGateCodes.Contains("CONTENT_READABILITY_NOT_MET"))
            {
                prompt += FormattableString.Invariant($"\nCore readability measurement ({measured.Algorithm}): grade={measured.Grade} (maximum {measured.Limits.MaximumGradeLevel}), ease={measured.Ease} (minimum {measured.Limits.MinimumEaseScore}), average lexical units per sentence={measured.AverageWordsPerSentence} (maximum {measured.Limits.MaximumAverageWordsPerSentence}). Failed metrics: {string.Join(", ", measured.FailedMetrics)}. Split long sentences into short, complete sentences; use familiar, concrete words. Aim for about {measured.SentenceTarget} lexical units per sentence. Preserve story events and the required total body length; do not discard story content to raise ease.");
            }
            var delta = feedback.CurrentWordCount - feedback.TargetWords;
            prompt += FormattableString.Invariant($"\nCore measured {feedback.CurrentWordCount} body lexical units. Target {feedback.TargetWords}, valid range {feedback.MinimumWords}-{feedback.MaximumWords}. ");
            if (delta > 0 && feedback.FailedGateCodes.Contains("CONTENT_LENGTH_INVALID"))
                prompt += $"Remove approximately {delta.ToString(CultureInfo.InvariantCulture)} units by shortening repetition and nonessential description; preserve the main events and ending. ";
            else if (delta < 0 && feedback.FailedGateCodes.Contains("CONTENT_LENGTH_INVALID"))
                prompt += $"Add approximately {(-delta).ToString(CultureInfo.InvariantCulture)} units through relevant actions and dialogue. ";
            if (feedback.FailedGateCodes.Contains("CONTENT_LENGTH_INVALID") && delta != 0)
            {
                // AI hay đếm hụt nên sửa theo đúng mục tiêu thường rơi sát cận dưới; nhắm lệch về phía an toàn, vẫn trong khoảng cho phép.
                var landing = delta < 0
                    ? feedback.TargetWords + Math.Max(0, (feedback.MaximumWords - feedback.TargetWords) / 3)
                    : feedback.TargetWords - Math.Max(0, (feedback.TargetWords - feedback.MinimumWords) / 3);
                prompt += FormattableString.Invariant($"Plan the corrected body to land at about {landing} units, comfortably inside {feedback.MinimumWords}-{feedback.MaximumWords}; your own count tends to drift, so do not aim at the {(delta < 0 ? "minimum" : "maximum")} edge. ");
            }
            prompt += "Resolve the listed failed gates while preserving all other constraints. Keep unaffected details, section order, characters, lesson and approved outline. Return the complete corrected story, not commentary or a patch.";
        }
        return prompt;
    }
}
