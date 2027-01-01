using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryPlatform.Application.Features.StoryReview.Interfaces;

namespace StoryPlatform.Infrastructure.Dictionary;

/// <summary>
/// Tra nghĩa trên Wiktionary tiếng Việt. Chỉ gửi đi đúng từ cần tra. Wiktionary giới hạn số lượt, nên mỗi từ được nhớ lại
/// và khi bị chặn hoặc mất mạng thì tạm nghỉ thay vì gọi tiếp.
/// </summary>
public sealed partial class WiktionaryDictionary(IHttpClientFactory clients, TimeProvider clock) : IDictionaryLookup
{
    public const string ClientName = "wiktionary";

    /// <summary>Dài hơn mức này là câu trong truyện, không phải mục từ: không gửi ra ngoài.</summary>
    private const int MaxWords = 6;
    private const int MaxDefinitions = 4;
    private const int MaxRemembered = 2000;
    private static readonly TimeSpan RememberFor = TimeSpan.FromDays(7);
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, DictionaryEntry Entry)> _remembered = new();
    private long _pausedUntilTicks;

    public async Task<DictionaryEntry> LookupAsync(string term, CancellationToken cancellationToken = default)
    {
        if (term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is 0 or > MaxWords) return DictionaryEntry.NotFound;
        var now = clock.GetUtcNow();
        if (_remembered.TryGetValue(term, out var saved) && saved.Until > now) return saved.Entry;
        if (now.UtcTicks < Interlocked.Read(ref _pausedUntilTicks)) return DictionaryEntry.Unavailable;

        try
        {
            using var response = await clients.CreateClient(ClientName).GetAsync(
                "w/api.php?action=parse&prop=text&redirects=1&disableeditsection=1&disablelimitreport=1&disabletoc=1&format=json&formatversion=2&page="
                + Uri.EscapeDataString(term), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var retryAfter = response.Headers.RetryAfter;
                return Pause(retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - now : PauseAfterFailure));
            }
            if (Read(await response.Content.ReadAsStringAsync(cancellationToken)) is not { } entry) return Pause(PauseAfterFailure);
            if (_remembered.Count >= MaxRemembered) _remembered.Clear();
            _remembered[term] = (now + RememberFor, entry);
            return entry;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return Pause(PauseAfterFailure);
        }
    }

    private DictionaryEntry Pause(TimeSpan wanted)
    {
        var pause = wanted < PauseAfterFailure ? PauseAfterFailure : wanted > MaxPause ? MaxPause : wanted;
        Interlocked.Exchange(ref _pausedUntilTicks, (clock.GetUtcNow() + pause).UtcTicks);
        return DictionaryEntry.Unavailable;
    }

    /// <summary>null khi Wiktionary báo một lỗi khác với "không có từ này".</summary>
    private static DictionaryEntry? Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("error", out var error))
            return error.TryGetProperty("code", out var code) && code.GetString() is "missingtitle" or "invalidtitle" ? DictionaryEntry.NotFound : null;
        if (!document.RootElement.TryGetProperty("parse", out var page)) return null;
        var definitions = Definitions(page.GetProperty("text").GetString() ?? string.Empty);
        if (definitions.Count == 0) return DictionaryEntry.NotFound;
        var title = (page.GetProperty("title").GetString() ?? string.Empty).Replace(' ', '_');
        return new DictionaryEntry(true, definitions, "https://vi.wiktionary.org/wiki/" + Uri.EscapeDataString(title));
    }

    /// <summary>Các dòng đánh số trong phần Tiếng Việt, bỏ câu ví dụ, từ đồng nghĩa và trích dẫn lồng bên trong.</summary>
    private static List<string> Definitions(string html)
    {
        var from = html.IndexOf("id=\"Tiếng_Việt\"", StringComparison.Ordinal);
        if (from < 0) return [];
        var to = html.IndexOf("<h2", from, StringComparison.Ordinal);
        var section = html[(html.IndexOf('>', from) + 1)..(to < 0 ? html.Length : to)];

        var found = new List<string>();
        var text = new StringBuilder();
        string? skipping = null;
        var skipDepth = 0;
        bool inList = false, inItem = false;
        foreach (Match token in Token().Matches(section))
        {
            var name = token.Groups["name"].Value.ToLowerInvariant();
            var closing = token.Groups["close"].Length > 0;
            if (skipping is not null)
            {
                if (name == skipping) skipDepth += closing ? -1 : 1;
                if (skipDepth == 0) skipping = null;
            }
            else if (name.Length == 0) { if (inItem) text.Append(token.Value); }
            else if (!closing && (name is "dl" or "ul" or "sup" or "style" or "table" || name == "ol" && inList)) { skipping = name; skipDepth = 1; }
            else if (name == "ol") { inList = !closing; inItem = false; }
            else if (name == "li" && inList)
            {
                if (closing) Add(text.ToString());
                inItem = !closing;
                text.Clear();
            }
        }
        return found.Distinct().Take(MaxDefinitions).ToList();

        void Add(string raw)
        {
            var clean = Spaces().Replace(WebUtility.HtmlDecode(raw), " ").Trim();
            // Nhãn kiểu "(văn chương)" không thuộc phần nghĩa bé cần đọc.
            clean = Label().Replace(clean, string.Empty);
            if (clean.Length > 0) found.Add(clean);
        }
    }

    [GeneratedRegex(@"<!--.*?-->|<(?<close>/?)(?<name>[a-zA-Z][a-zA-Z0-9]*)[^>]*>|[^<]+", RegexOptions.Singleline)] private static partial Regex Token();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^\([^)]*\)\s*(?=\S)")] private static partial Regex Label();
}
