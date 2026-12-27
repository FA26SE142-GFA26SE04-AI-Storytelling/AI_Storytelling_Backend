using System.Text.Json;

namespace StoryPlatform.AI.Application.Common;

internal static class GenerationSchemas
{
    public static JsonElement GroundedVocabulary => Grounded(Vocabulary, false);
    public static JsonElement GroundedQuiz => Grounded(Quiz, true);
    private static JsonElement Grounded(JsonElement original, bool quiz)
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(original.GetRawText())!;
        root["properties"]!["shortfallReason"] = System.Text.Json.Nodes.JsonNode.Parse("{\"type\":\"string\"}");
        root["required"]!.AsArray().Add("shortfallReason");
        var items = root["properties"]!["items"]!;
        items["minItems"] = 0;
        var item = items["items"]!;
        foreach (var name in quiz ? new[] { "sourceQuote", "learningGoal", "hint" } : new[] { "sourceQuote", "example" })
        {
            item["properties"]![name] = System.Text.Json.Nodes.JsonNode.Parse("{\"type\":\"string\"}");
            item["required"]!.AsArray().Add(name);
        }
        if (quiz)
        {
            item["properties"]!["learningGoal"] = System.Text.Json.Nodes.JsonNode.Parse(
                "{\"type\":\"string\",\"enum\":[\"recall\",\"sequence\",\"cause\",\"inference\",\"vocabulary\"]}");
            foreach (var name in new[] { "question", "explanation", "hint", "sourceQuote" })
                item["properties"]![name]!["minLength"] = 1;
            item["properties"]!["optionFeedback"] = System.Text.Json.Nodes.JsonNode.Parse("{\"type\":\"array\",\"items\":{\"type\":\"string\"}}");
            item["required"]!.AsArray().Add("optionFeedback");
        }
        return JsonSerializer.SerializeToElement(root);
    }
    public static JsonElement Outline => Parse("""
        {
          "type":"object",
          "properties":{
            "title":{"type":"string"},
            "lesson":{"type":"string"},
            "outline":{"type":"object","properties":{"opening":{"type":"string"},"development":{"type":"string"},"ending":{"type":"string"}},"required":["opening","development","ending"],"additionalProperties":false}
          },
          "required":["title","lesson","outline"],
          "additionalProperties":false
        }
        """);

    public static JsonElement StoryPackage => Parse("""
        {
          "type":"object",
          "properties":{
            "title":{"type":"string"},"ageBand":{"type":"string"},"readingLevel":{"type":"string"},"vocabularyLevel":{"type":"string"},
            "storySections":{"type":"array","items":{"type":"object","properties":{"order":{"type":"integer"},"heading":{"type":"string"},"content":{"type":"string"}},"required":["order","heading","content"],"additionalProperties":false}},
            "lesson":{"type":"string"},
            "vocabulary":{"type":"array","items":{"type":"object","properties":{"word":{"type":"string"},"meaning":{"type":"string"},"example":{"type":"string"}},"required":["word","meaning","example"],"additionalProperties":false}},
            "quiz":{"type":"array","minItems":3,"items":{"type":"object","properties":{"type":{"type":"string","enum":["multiple_choice","true_false","short_answer"]},"question":{"type":"string"},"options":{"type":"array","items":{"type":"string"}},"correctOptionIndex":{"type":"integer"},"correctAnswer":{"type":"string"},"explanation":{"type":"string"}},"required":["type","question","options","correctOptionIndex","correctAnswer","explanation"],"additionalProperties":false}}
          },
          "required":["title","ageBand","readingLevel","vocabularyLevel","storySections","lesson","vocabulary","quiz"],
          "additionalProperties":false
        }
        """);

    public static JsonElement StoryContent => Parse("""
        {
          "type":"object",
          "properties":{
            "title":{"type":"string"},
            "description":{"type":"string"},
            "storySections":{"type":"array","minItems":1,"items":{"type":"object","properties":{"order":{"type":"integer"},"heading":{"type":"string"},"content":{"type":"string"}},"required":["order","heading","content"],"additionalProperties":false}},
            "lesson":{"type":"string"},
            "lessonMessage":{"type":"string"}
          },
          "required":["title","storySections","lesson","lessonMessage"],
          "additionalProperties":false
        }
        """);

    public static JsonElement Vocabulary => Parse("""
        {
          "type":"object",
          "properties":{
            "items":{"type":"array","minItems":1,"items":{"type":"object","properties":{"term":{"type":"string"},"definition":{"type":"string"}},"required":["term","definition"],"additionalProperties":false}}
          },
          "required":["items"],
          "additionalProperties":false
        }
        """);

    public static JsonElement Quiz => Parse("""
        {
          "type":"object",
          "properties":{
            "items":{"type":"array","minItems":3,"items":{"type":"object","properties":{"type":{"type":"string","enum":["multiple_choice","true_false","short_answer"]},"question":{"type":"string"},"options":{"type":"array","items":{"type":"string"}},"correctOptionIndex":{"type":"integer"},"correctAnswer":{"type":"string"},"explanation":{"type":"string"}},"required":["type","question","options","correctOptionIndex","correctAnswer","explanation"],"additionalProperties":false}}
          },
          "required":["items"],
          "additionalProperties":false
        }
        """);

    public static JsonElement StoryElementSuggestion => Parse("""
        {
          "type":"object",
          "properties":{
            "characters":{"type":"array","items":{"type":"object","properties":{
              "name":{"type":"string"},"description":{"type":"string"}},
              "required":["name","description"],"additionalProperties":false}},
            "setting":{"type":"string"}
          },
          "required":["characters","setting"],
          "additionalProperties":false
        }
        """);

    public static JsonElement ContentSafety => Parse("""
        {
          "type":"object",
          "properties":{
            "riskLevel":{"type":"string","enum":["none","low","moderate","high","critical"]},
            "safetyScore":{"type":"number","minimum":0,"maximum":100},
            "evidence":{"type":"array","items":{"type":"string"}},
            "isAllowed":{"type":"boolean"},
            "canRefine":{"type":"boolean"},
            "reasonCode":{"type":"string"},
            "violations":{"type":"array","items":{"type":"string"}}
          },
          "required":["riskLevel","safetyScore","evidence","isAllowed","canRefine","reasonCode","violations"],
          "additionalProperties":false
        }
        """);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private const string FragmentString = "{\"type\":\"string\"}";

    private static string FragmentObject(params string[] names) =>
        "{\"type\":\"object\",\"properties\":{" + string.Join(",", names.Select(n => $"\"{n}\":{FragmentString}")) +
        "},\"required\":[" + string.Join(",", names.Select(n => $"\"{n}\"")) + "]}";

    private const string FragmentQuiz =
        "{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\"},\"question\":{\"type\":\"string\"}," +
        "\"choices\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"correctAnswer\":{\"type\":\"string\"}," +
        "\"hint\":{\"type\":\"string\"},\"explanation\":{\"type\":\"string\"}}," +
        "\"required\":[\"type\",\"question\",\"choices\",\"correctAnswer\",\"hint\",\"explanation\"]}";

    private const string FragmentListening =
        "{\"type\":\"object\",\"properties\":{\"prompt\":{\"type\":\"string\"},\"hint\":{\"type\":\"string\"},\"explanation\":{\"type\":\"string\"}," +
        "\"targetLabel\":{\"type\":\"string\"},\"matchFeedback\":{\"type\":\"string\"},\"noMatchFeedback\":{\"type\":\"string\"},\"waitFeedback\":{\"type\":\"string\"}," +
        "\"options\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"sortOrder\":{\"type\":\"integer\"},\"text\":{\"type\":\"string\"}," +
        "\"feedback\":{\"type\":\"string\"},\"counterpoint\":{\"type\":\"string\"},\"evidenceLabel\":{\"type\":\"string\"}},\"required\":[\"sortOrder\",\"text\",\"feedback\",\"counterpoint\",\"evidenceLabel\"]}}}," +
        "\"required\":[\"prompt\",\"hint\",\"explanation\",\"targetLabel\",\"matchFeedback\",\"noMatchFeedback\",\"waitFeedback\",\"options\"]}";

    /// <summary>Schema {replacement, explanation}; hình dạng của replacement phụ thuộc loại phần. Trường tùy chọn dùng chuỗi rỗng.</summary>
    public static JsonElement FragmentRewrite(string partType)
    {
        var replacement = partType switch
        {
            "scene_text" => FragmentObject("text"),
            "metadata" => FragmentObject("title", "description", "lessonMessage", "lesson"),
            "vocabulary" => FragmentObject("term", "definition", "example"),
            "quiz" => FragmentQuiz,
            "listening" => FragmentListening,
            _ => throw new ArgumentException("Unsupported fragment part type.", nameof(partType))
        };
        return Parse("{\"type\":\"object\",\"properties\":{\"replacement\":" + replacement + ",\"explanation\":" + FragmentString +
                     "},\"required\":[\"replacement\",\"explanation\"]}");
    }
}
