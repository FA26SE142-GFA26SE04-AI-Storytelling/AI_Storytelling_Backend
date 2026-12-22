using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using StoryPlatform.Domain.Entities;
using StoryPlatform.Domain.Enums;
using Xunit;
using static StoryPlatform.IntegrationTests.Api.AuthApiTests;

namespace StoryPlatform.IntegrationTests.Api;

public sealed class StoryHistoryApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<HttpClient> Login(UserAccount user)
    {
        var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/v1/Auth/login",
            new { identifier = user.Username, password = ApiFactory.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await ReadJsonAsync(login)).GetProperty("data").GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync("/api/v1/" + path);
        Assert.True(response.IsSuccessStatusCode, $"{path} returned {response.StatusCode}");
        return (await ReadJsonAsync(response)).GetProperty("data");
    }

    [Fact]
    public async Task SavedVersions_AuthorAndModeratorBoundaries()
    {
        var parent = await factory.AddUserAsync(UserRole.User);
        var creator = await factory.AddUserAsync(UserRole.ContentCreator);
        var moderator = await factory.AddUserAsync(UserRole.Moderator);
        using var p = await Login(parent);
        using var c = await Login(creator);
        using var m = await Login(moderator);
        await factory.WithDbAsync(async db =>
        {
            db.Add(new ChildProfile { Id=501, OwnerUserId=parent.Id, Nickname="Bé", AgeBand=AgeBand.Age_6_8, Age=7, Status=ChildProfileStatus.Active });
            foreach (var id in new[]{11,12,21,22})
            {
                var manual = id%10==2;
                var family = id<20;
                db.Add(new Story { Id=id, AuthorUserId=family?parent.Id:creator.Id,
                    ChildProfileId=family&&!manual?501:null, CreateOperationId=manual?$"write-{id}":null,
                    Scope=family?StoryScope.Parent:StoryScope.Creator, Source=manual?StorySource.Manual:StorySource.Ai,
                    Status=StoryStatus.Ready, Title="Lời chào", AgeBand="6-8", Language="vi" });
                for(int n=1;n<=3;n++)
                {
                    var k=id*10+n;
                    var text=n==1?"Bé chào mẹ. Bé vui.":n==2?"Bé chào mẹ. Bé hơi lo.":"Bé chào mẹ. Bé buồn.";
                    var v=new StoryVersion { Id=k, StoryId=id, VersionNo=n, IsCurrent=n==3, Content=text,
                        Title=$"Lời chào {n}", Lesson=$"Bài học {n}", SafetyScore=90+n };
                    v.AuthoringMetadata.StoryId=id;
                    if(id==21 && n==1) { v.Moderation.ReviewStatus=VersionReviewStatus.Approved; v.Moderation.ReviewedAt=DateTime.UtcNow; }
                    db.Add(v);
                    db.Add(new StoryVocabulary { StoryVersionId=k, Term="Bé", Definition=$"Nghĩa {n}" });
                    db.Add(new QuizItem { StoryVersionId=k, Type=QuizType.ShortAnswer, Question="Bé chào ai?", CorrectAnswer=$"Đáp án {n}" });
                    db.Add(new ListeningInteraction { StoryVersionId=k, Type=ListeningInteractionType.Checkpoint,
                        TargetAge=7, AnchorOffset=10, Prompt=$"Nghe {n}" });
                    db.Add(new StoryScene { Id=k, StoryVersionId=k, SceneIndex=0, SceneText=text, TextRangeEnd=text.Length });
                    db.Add(new IllustrationBeat { Id=k, StorySceneId=k, BeatOrder=1, EndOffset=text.Length, VisualFocus="Bé" });
                    db.Add(new StorySegment { Id=k, StorySceneId=k, SegmentOrder=1, TextContent=text, EndOffset=text.Length });
                    foreach(var image in new[]{true,false})
                        db.Add(new MediaAsset { StoryVersionId=k, StorySceneId=k, IllustrationBeatId=image?k:null,
                            StorySegmentId=image?null:k, Type=image?MediaType.Illustration:MediaType.TtsAudio,
                            IsCurrent=true, Status=MediaStatus.Ready, ValidationStatus=ValidationStatus.Passed,
                            Url=$"https://cdn.test/{k}."+(image?"png":"mp3") });
                }
            }
            await db.SaveChangesAsync();
            db.Add(new ModerationItem { Id=71, StoryId=21, StoryVersionId=212, CreatedByUserId=creator.Id,
                ItemType=ModerationItemType.PublicStoryReview, Status=ModerationItemStatus.Rejected });
            db.Add(new ModerationItem { Id=72, StoryId=21, StoryVersionId=213, CreatedByUserId=creator.Id,
                ItemType=ModerationItemType.PublicStoryReview, Status=ModerationItemStatus.Claimed,
                IsResubmission=true, PreviousItemId=71, ClaimedByUserId=moderator.Id, ClaimedAt=DateTime.UtcNow });
        });
        // Truyện của phụ huynh đánh số theo từng lần lưu. Truyện Creator chỉ tăng số sau khi công khai: truyện 21 đã công khai bản đầu, truyện 22 thì chưa.
        foreach(var (client,role,id,numbers,listed) in new[]{
            (p,"parent",11,new[]{3,2,1},new[]{113,112,111}),(p,"parent",12,new[]{3,2,1},new[]{123,122,121}),
            (c,"creator",21,new[]{2,2,1},new[]{213,211}),(c,"creator",22,new[]{1,1,1},new[]{223})})
        {
            var path=$"{role}/stories/{id}/history";
            var list=await Get(client,path);
            Assert.Equal(numbers,list.EnumerateArray().Select(x=>x.GetProperty("versionNo").GetInt32()));
            Assert.Equal(listed,list.EnumerateArray().Where(x=>x.GetProperty("showInList").GetBoolean()).Select(x=>x.GetProperty("id").GetInt32()));
            var diff=await Get(client,$"{path}/compare?from={id}1&to={id}3");
            Assert.Equal(numbers[^1],diff.GetProperty("baseVersionNo").GetInt32());
            Assert.Equal(numbers[0],diff.GetProperty("currentVersionNo").GetInt32());
            Assert.Equal(3,diff.GetProperty("artifactChanges").GetArrayLength());
            var scene=diff.GetProperty("sceneChanges")[0];
            Assert.True(scene.GetProperty("imageChanged").GetBoolean());
            Assert.True(scene.GetProperty("audioChanged").GetBoolean());
            Assert.Equal(HttpStatusCode.NotFound,(await client.GetAsync($"/api/v1/{path}/compare?from=991&to={id}3")).StatusCode);
        }
        var prior=await Get(m,"PublicStoryReview/72/compare?against=previous");
        Assert.Equal(2,prior.GetProperty("baseVersionNo").GetInt32());
        var published=await Get(m,"PublicStoryReview/72/compare?against=public");
        Assert.Equal(1,published.GetProperty("baseVersionNo").GetInt32());
        if (Environment.GetEnvironmentVariable("TALE_HISTORY_EDGE") == "1")
        {
            var root = Environment.GetEnvironmentVariable("TALE_HISTORY_WORKSPACE")
                ?? throw new InvalidOperationException("Set TALE_HISTORY_WORKSPACE to the workspace root.");
            using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("node","tests/smoke/history-edge.mjs")
            {
                WorkingDirectory = Path.Combine(root,"AI_Storytelling_Frontend","src"),
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
            })!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            while(await child.StandardOutput.ReadLineAsync(timeout.Token) is string line)
            {
                if (line.StartsWith("CHECK ")) { Console.WriteLine(line); continue; }
                if (!line.StartsWith("REQ ")) continue;
                var url = line[4..];
                var client = url.StartsWith("/api/v1/parent/") ? p : url.StartsWith("/api/v1/creator/") ? c : m;
                Assert.StartsWith("/api/v1/",url);
                var response = await client.GetAsync(url);
                await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { status=(int)response.StatusCode, body=await response.Content.ReadAsStringAsync() }));
            }
            await child.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, child.ExitCode);
        }
        using var otherParent = factory.ClientFor(await factory.AddUserAsync(UserRole.User));
        using var otherCreator = factory.ClientFor(await factory.AddUserAsync(UserRole.ContentCreator));
        using var otherModerator = factory.ClientFor(await factory.AddUserAsync(UserRole.Moderator));
        foreach(var (client,path) in new[]{(p,"creator/stories/21/history"),(c,"parent/stories/11/history"),(m,"creator/stories/21/history"),(p,"PublicStoryReview/72/compare?against=public"),
            (otherParent,"parent/stories/11/history"),(otherCreator,"creator/stories/21/history/compare?from=211&to=213")})
            Assert.Contains((await client.GetAsync("/api/v1/"+path)).StatusCode,new[]{HttpStatusCode.Forbidden,HttpStatusCode.NotFound});
        Assert.Contains((await otherModerator.GetAsync("/api/v1/PublicStoryReview/72/compare?against=previous")).StatusCode,
            new[]{HttpStatusCode.Forbidden,HttpStatusCode.NotFound,HttpStatusCode.Conflict});
    }
}
