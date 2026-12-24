using System.Net;
using Microsoft.Extensions.Options;

namespace StoryPlatform.Infrastructure.AI;

/// <summary>
/// Cổng Vertex cho các lần gọi AI ngắn của Tale. Một cổng có thể chậm hẳn trong khi cổng khác, cùng model, vẫn trả lời bình thường;
/// lần gọi dự phòng mà đi lại cổng đang chậm thì vô ích. Cổng chậm hoặc báo lỗi được cho nghỉ một lúc rồi thử lại.
/// </summary>
public sealed class StorytellingVertexRoutes(
    IOptions<VertexOptions> vertex, IOptions<StorytellingIntentOptions> intent, TimeProvider clock)
{
    /// <summary>Cổng còn lần gọi chờ lâu hơn mức này thì lần gọi tiếp theo đi cổng khác.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan RestFor = TimeSpan.FromMinutes(5);

    private readonly string[] _locations = new[] { vertex.Value.Location }.Concat(intent.Value.FallbackLocations)
        .Where(location => !string.IsNullOrWhiteSpace(location)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private readonly Dictionary<string, DateTimeOffset> _restingUntil = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Thời gian của lần gọi gần nhất, để khi cổng nào cũng từng chậm thì vẫn chọn cổng đỡ chậm nhất.</summary>
    private readonly Dictionary<string, TimeSpan> _lastTook = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, (string Location, DateTimeOffset StartedAt)> _calls = [];
    private readonly Lock _gate = new();
    private long _last;

    public (long Call, string Location) Start()
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            var location = _locations
                .OrderBy(candidate => _calls.Values.Any(call => call.Location.Equals(candidate, StringComparison.OrdinalIgnoreCase) && now - call.StartedAt >= StuckAfter))
                .ThenBy(candidate => _restingUntil.GetValueOrDefault(candidate) > now)
                .ThenBy(candidate => _restingUntil.GetValueOrDefault(candidate) > now ? _lastTook.GetValueOrDefault(candidate) : TimeSpan.Zero)
                .First();
            _calls[++_last] = (location, now);
            return (_last, location);
        }
    }

    /// <param name="answered">Null khi lần gọi bị huỷ giữa chừng: chỉ kết luận là chậm nếu đã chờ đủ lâu.</param>
    public void Finish(long call, bool? answered)
    {
        lock (_gate)
        {
            if (!_calls.Remove(call, out var started)) return;
            var now = clock.GetUtcNow();
            var took = now - started.StartedAt;
            // Bị huỷ khi chưa xong thì thời gian thật còn lâu hơn; bị từ chối thì coi như chậm nhất.
            if (answered == false || took >= SlowAfter)
            {
                _restingUntil[started.Location] = now + RestFor;
                _lastTook[started.Location] = answered switch { true => took, null => took * 2, false => RestFor };
            }
            else if (answered == true) _restingUntil.Remove(started.Location);
        }
    }
}

/// <summary>Đổi địa chỉ của lần gọi sang cổng mà <see cref="StorytellingVertexRoutes"/> chọn.</summary>
public sealed class StorytellingVertexRouteHandler(StorytellingVertexRoutes routes, IOptions<VertexOptions> vertex) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!vertex.Value.UseVertex || request.RequestUri is not { } address) return await base.SendAsync(request, ct);

        var (call, location) = routes.Start();
        request.RequestUri = new UriBuilder(address)
        {
            Host = VertexUrlResolver.ResolveHost(new VertexOptions { Location = location }),
            Path = address.AbsolutePath.Replace($"/locations/{vertex.Value.Location}/", $"/locations/{location}/", StringComparison.OrdinalIgnoreCase)
        }.Uri;
        bool? answered = null;
        try
        {
            var response = await base.SendAsync(request, ct);
            answered = response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
                && (int)response.StatusCode < 500;
            return response;
        }
        catch (HttpRequestException)
        {
            answered = false;
            throw;
        }
        finally
        {
            routes.Finish(call, answered);
        }
    }
}
