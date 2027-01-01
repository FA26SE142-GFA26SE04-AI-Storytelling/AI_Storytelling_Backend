using StoryPlatform.Application.Features.Moderation;
using System.IO;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StoryPlatform.Application.Abstractions.Persistence;
using StoryPlatform.Application.Abstractions.AI;
using StoryPlatform.Application.Abstractions.Security;
using StoryPlatform.Application.Abstractions.Communication;
using StoryPlatform.Application.Abstractions.Payments;
using StoryPlatform.Application.Features.Outline.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration.Interfaces;
using StoryPlatform.Application.Features.ContentGeneration;
using StoryPlatform.Application.Features.MediaGeneration;
using StoryPlatform.Application.Features.MediaGeneration.Interfaces;
using StoryPlatform.Application.Features.MediaGeneration.Services;
using StoryPlatform.Infrastructure.AI;
using StoryPlatform.Infrastructure.BackgroundServices;
using StoryPlatform.Infrastructure.Caching;
using StoryPlatform.Infrastructure.Communication;
using StoryPlatform.Infrastructure.Dictionary;
using StoryPlatform.Infrastructure.Payments;
using StoryPlatform.Infrastructure.Persistence;
using StoryPlatform.Infrastructure.Persistence.Repositories;
using StoryPlatform.Infrastructure.Security;
using StoryPlatform.Infrastructure.Storage;
using StoryPlatform.Application.Features.MediaStorage.Interfaces;
using StoryPlatform.Application.Features.CreatorAuthoring;
using StoryPlatform.Application.Features.ReadingSessions.Interfaces;

namespace StoryPlatform.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Khóa lưu DB (không lưu trong container): secret QR Easy Login đã mã hóa phải giải được ở mọi instance
        // và sau mỗi lần deploy. Tên ứng dụng cố định để các instance dùng chung một key ring.
        services.AddDataProtection()
            .SetApplicationName("StoryPlatform.Core")
            .PersistKeysToDbContext<ApplicationDbContext>();
        services.AddScoped<StoryPlatform.Application.Features.ChildProfiles.AccessCredentials.Interfaces.IEasyLoginSecretProtector,
            StoryPlatform.Infrastructure.Security.EasyLoginSecretProtector>();
        services.AddOptions<StoryPlatform.Application.Features.CreatorAssistance.CreatorAssistanceOptions>()
            .Bind(configuration.GetSection(StoryPlatform.Application.Features.CreatorAssistance.CreatorAssistanceOptions.SectionName))
            .Validate(x => x.HasValidLimits(),
                "Creator assistance limits are invalid. Lease must include the 10-second completion budget and 5-second safety margin after timeout.").ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StoryPlatform.Application.Features.CreatorAssistance.CreatorAssistanceOptions>>().Value);
        services.AddScoped<StoryPlatform.Application.Features.CreatorAuthoring.Interfaces.IImportPreviewProtector,
            StoryPlatform.Infrastructure.Security.ImportPreviewProtector>();
        services.AddScoped<StoryPlatform.Application.Features.Events.Interfaces.IRewardRecipientProtector,
            StoryPlatform.Infrastructure.Security.RewardRecipientProtector>();
        services.AddOptions<CreatorAuthoringOptions>()
            .Bind(configuration.GetSection(CreatorAuthoringOptions.SectionName))
            .Validate(x => x.MaximumContentCharacters is > 0 and <= 200_000 &&
                           x.MaximumImportBytes is > 0 and <= 5_000_000 &&
                           x.ImportPreviewLifetimeHours is > 0 and <= 168 &&
                           x.SupportedLanguages is { Length: > 0 } && x.SupportedAgeBands is { Length: > 0 },
                "Creator authoring limits must remain within the import safety limits.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<CreatorAuthoringOptions>>().Value);
        var connectionString = ConnectionStringHelper.GetConnectionString(configuration);

        services.AddRedisCache(configuration);

        // Lưu StoryGenerationJob xong thì đánh thức worker ngay, để worker được nghỉ lâu khi rảnh mà job mới không phải chờ.
        services.AddSingleton<GenerationJobWakeSignal>();
        services.AddSingleton<GenerationJobWakeInterceptor>();
        services.AddDbContext<ApplicationDbContext>((provider, options) =>
        {
            if (!string.IsNullOrEmpty(connectionString))
            {
                options.UseNpgsql(connectionString, b => b.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName));
            }
            options.AddInterceptors(provider.GetRequiredService<GenerationJobWakeInterceptor>());
        });

        // Đăng ký Generic Repository và Unit of Work
        services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton(TimeProvider.System);
        services.Configure<OpenAiOptions>(configuration.GetSection(OpenAiOptions.SectionName));
        services.Configure<StorytellingIntentOptions>(configuration.GetSection(StorytellingIntentOptions.SectionName));
        services.AddSingleton<StorytellingVertexRoutes>();
        services.AddTransient<StorytellingVertexRouteHandler>();
        services.AddHttpClient<IStorytellingIntentClassifier, GeminiStorytellingIntentClassifier>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<StorytellingVertexRouteHandler>()
            .AddHttpMessageHandler<VertexAuthDelegatingHandler>();
        services.AddHttpClient<IStorytellingGroundedAnswerComposer, GeminiStorytellingGroundedAnswerComposer>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<StorytellingVertexRouteHandler>()
            .AddHttpMessageHandler<VertexAuthDelegatingHandler>();
        services.AddHttpClient<IStorytellingClaimVerifier, GeminiStorytellingClaimVerifier>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<StorytellingVertexRouteHandler>()
            .AddHttpMessageHandler<VertexAuthDelegatingHandler>();
        services.AddHttpClient<IStorytellingRetellAssessor, GeminiStorytellingRetellAssessor>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<StorytellingVertexRouteHandler>()
            .AddHttpMessageHandler<VertexAuthDelegatingHandler>();
        services.AddSingleton<IStorytellingAiDispatchLimiter>(sp => new PostgresStorytellingAiDispatchLimiter(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<StoryPlatform.Application.Features.ReadingSessions.StorytellingConversationOptions>().AiFirst
                ? PostgresStorytellingAiDispatchLimiter.AiFirstMaxRequests : PostgresStorytellingAiDispatchLimiter.DefaultMaxRequests));
        services.AddSingleton<IClientAttemptLimiter, InMemoryClientAttemptLimiter>();
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.Configure<ResendOptions>(configuration.GetSection(ResendOptions.SectionName));
        services.AddHttpClient<IEmailSender, ResendEmailSender>();
        services.AddHttpClient(WiktionaryDictionary.ClientName, client =>
        {
            client.BaseAddress = new Uri("https://vi.wiktionary.org/");
            client.Timeout = TimeSpan.FromSeconds(5);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
            // Wikimedia khuyên ghi thông tin liên hệ ở đây khi chạy thật; đặt qua Dictionary:UserAgent.
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                configuration["Dictionary:UserAgent"] is { Length: > 0 } agent ? agent : "StoryVocabularyLookup/1.0");
        });
        // Một bản dùng chung để nhớ các từ đã tra và cùng tạm nghỉ khi bị từ điển chặn.
        services.AddSingleton<StoryPlatform.Application.Features.StoryReview.Interfaces.IDictionaryLookup, WiktionaryDictionary>();

        services.Configure<AIServiceOptions>(options =>
        {
            configuration.GetSection(AIServiceOptions.SectionName).Bind(options);
            if (string.IsNullOrWhiteSpace(options.ApiKey))
            {
                options.ApiKey = configuration["GEMINI_API_KEY"]
                              ?? configuration["AI:Gemini:ApiKey"]
                              ?? configuration["AI__Gemini__ApiKey"]
                              ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
                              ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(options.InternalApiKey))
            {
                // Empty configuration placeholders must not suppress the shared credential fallback.
                options.InternalApiKey = new[]
                {
                    configuration["AIService:InternalApiKey"],
                    configuration["AIService__InternalApiKey"],
                    configuration["AI:InternalApiKey"],
                    configuration["AI__InternalApiKey"],
                    Environment.GetEnvironmentVariable("AI_INTERNAL_API_KEY")
                }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
            }
            options.InternalApiKey = options.InternalApiKey.Trim();
        });
        services.AddHttpClient<GeminiDirectClient>();
        // AI API trên Cloud Run bật IAM: mọi client gọi AI API gửi kèm ID token Google (bỏ qua khi không cấu hình audience).
        services.AddSingleton<IAiServiceIdTokenProvider, GoogleAiServiceIdTokenProvider>();
        services.AddTransient<AiServiceIdTokenHandler>();
        // Ngân sách token mỗi lượt: ghi token AI API báo về cho truyện đang chạy (chỉ 2 client của Luồng 2).
        services.AddSingleton<IStoryAiTokenRecorder, StoryAiTokenRecorder>();
        services.AddSingleton<IAiMediaUsageRecorder, AiMediaUsageRecorder>();
        services.AddTransient<AiTokenUsageHandler>();
        services.AddHttpClient<IAIStoryGenerationClient, AIStoryGenerationClient>().AddHttpMessageHandler<AiServiceIdTokenHandler>()
            .AddHttpMessageHandler<AiTokenUsageHandler>();
        services.AddHttpClient<IModelModerationProvider, VertexGrayZoneModerationProvider>().AddHttpMessageHandler<AiServiceIdTokenHandler>()
            .AddHttpMessageHandler<AiTokenUsageHandler>();
        services.AddHttpClient<StoryPlatform.Application.Features.CreatorAssistance.Interfaces.ICreatorAssistanceAiClient, CreatorAssistanceAiClient>().AddHttpMessageHandler<AiServiceIdTokenHandler>()
            .AddHttpMessageHandler<AiTokenUsageHandler>();
        services.AddHttpClient<StoryPlatform.Application.Features.ParentAuthoring.OutlineExpansion.IOutlineExpansionAiClient, OutlineExpansionAiClient>().AddHttpMessageHandler<AiServiceIdTokenHandler>()
            .AddHttpMessageHandler<AiTokenUsageHandler>();
        services.Configure<OutlineWorkerOptions>(configuration.GetSection(OutlineWorkerOptions.SectionName));
        services.AddSingleton<IOutlineJobFailureFinalizer, OutlineJobFailureFinalizer>();
        services.AddHostedService<OutlineGenerationWorker>();
        services.Configure<ContentGenerationWorkerOptions>(configuration.GetSection(ContentGenerationWorkerOptions.SectionName));
        var grayZoneOptions = new GrayZoneOptions();
        configuration.GetSection(GrayZoneOptions.SectionName).Bind(grayZoneOptions);
        services.AddSingleton(grayZoneOptions);
        var minorRevisionOptions = new MinorRevisionOptions();
        configuration.GetSection(MinorRevisionOptions.SectionName).Bind(minorRevisionOptions);
        services.AddSingleton(minorRevisionOptions);
        var aiFixOptions = new AiFixOptions();
        configuration.GetSection(AiFixOptions.SectionName).Bind(aiFixOptions);
        services.AddSingleton(aiFixOptions);
        var contentOptions = new ContentGenerationOptions();
        var learningOptions = new LearningBatchOptions();
        configuration.GetSection(LearningBatchOptions.SectionName).Bind(learningOptions);
        services.AddSingleton(learningOptions);
        services.AddSingleton<StoryPlatform.Application.Features.ContentGeneration.Interfaces.ILearningBatchRunner, LearningBatchRunner>();
        services.AddSingleton<StoryPlatform.Application.Features.ContentGeneration.Interfaces.ILearningRequestGate, LearningRequestGate>();
        services.AddScoped<StoryPlatform.Application.Features.ContentGeneration.Interfaces.ILearningBatchProcessor, StoryPlatform.Application.Features.ContentGeneration.Services.LearningBatchProcessor>();
        services.AddScoped<StoryPlatform.Application.Features.ContentGeneration.Interfaces.ILearningBatchService, StoryPlatform.Application.Features.ContentGeneration.Services.LearningBatchService>();
        configuration.GetSection(ContentGenerationOptions.SectionName).Bind(contentOptions);
        services.AddSingleton(contentOptions);
        services.AddSingleton<IContentGenerationJobFailureFinalizer, ContentGenerationJobFailureFinalizer>();
        services.AddSingleton<IContentGenerationJobLease>(sp => (ContentGenerationJobFailureFinalizer)sp.GetRequiredService<IContentGenerationJobFailureFinalizer>());
        services.AddHostedService<ContentGenerationWorker>();

        services.Configure<MediaGenerationOptions>(configuration.GetSection(MediaGenerationOptions.SectionName));
        var mediaOptions = new MediaGenerationOptions();
        configuration.GetSection(MediaGenerationOptions.SectionName).Bind(mediaOptions);
        services.AddSingleton(mediaOptions);
        var storytellingConversationOptions = new StoryPlatform.Application.Features.ReadingSessions.StorytellingConversationOptions();
        configuration.GetSection(StoryPlatform.Application.Features.ReadingSessions.StorytellingConversationOptions.SectionName)
            .Bind(storytellingConversationOptions);
        if (configuration.GetValue<int?>($"{StorytellingIntentOptions.SectionName}:GroundedTurnTimeoutMs") is { } intentGroundedTimeout
            && configuration.GetValue<int?>($"{StoryPlatform.Application.Features.ReadingSessions.StorytellingConversationOptions.SectionName}:GroundedTurnTimeoutMs") is null)
        {
            storytellingConversationOptions.GroundedTurnTimeoutMs = intentGroundedTimeout;
        }
        // Không có bộ nghe nhận gợi ý từ (chirp) thì "Tale" gần như không bao giờ được nghe đúng: chỉ bé gọi bằng chữ Việt thường gặp.
        var liveGenerativeAiEnabled = configuration.GetValue<bool>(
            $"{StorytellingIntentOptions.SectionName}:{nameof(StorytellingIntentOptions.LiveGenerativeAiEnabled)}");
        // Luôn suy ra từ các công tắc an toàn, không nhận giá trị ghi thẳng trong cấu hình.
        storytellingConversationOptions.AiFirst = liveGenerativeAiEnabled && mediaOptions.EnableAiIntentFallback
            && configuration.GetValue<bool>($"{StorytellingIntentOptions.SectionName}:{nameof(StorytellingIntentOptions.ZeroDataRetentionConfirmed)}");
        var wakeModel = configuration.GetSection(SpeechToTextOptions.SectionName).Get<SpeechToTextOptions>()?.WakeModel
                        ?? new SpeechToTextOptions().WakeModel;
        if (!liveGenerativeAiEnabled || !wakeModel.StartsWith("chirp", StringComparison.OrdinalIgnoreCase))
            storytellingConversationOptions.WakePhrase = StoryPlatform.Application.Features.ReadingSessions.StorytellingWakeWord.PlainPhrase;
        services.AddSingleton(storytellingConversationOptions);

        // Gemini / Vertex AI options
        services.Configure<GeminiOptions>(configuration.GetSection(GeminiOptions.SectionName));
        services.Configure<ImageGenerationOptions>(configuration.GetSection(ImageGenerationOptions.SectionName));
        services.Configure<TtsServiceOptions>(configuration.GetSection(TtsServiceOptions.SectionName));
        services.Configure<MediaEvaluationOptions>(configuration.GetSection(MediaEvaluationOptions.SectionName));
        var geminiOptions = configuration.GetSection(GeminiOptions.SectionName).Get<GeminiOptions>() ?? new();
        var imageOptions = configuration.GetSection(ImageGenerationOptions.SectionName).Get<ImageGenerationOptions>() ?? new();
        var ttsOptions = configuration.GetSection(TtsServiceOptions.SectionName).Get<TtsServiceOptions>() ?? new();
        var evaluationOptions = configuration.GetSection(MediaEvaluationOptions.SectionName).Get<MediaEvaluationOptions>() ?? new();
        services.AddOptions<VertexOptions>()
            .Bind(configuration.GetSection(VertexOptions.SectionName))
            .Validate(
                options => !options.UseVertex ||
                           (!string.IsNullOrWhiteSpace(options.ProjectId) && !string.IsNullOrWhiteSpace(options.Location)),
                "AI:Vertex requires ProjectId and Location when UseVertex=true.")
            .ValidateOnStart();

        // Vertex AI token provider (singleton, shared across all Vertex-authenticated HttpClients)
        services.AddSingleton<VertexTokenProvider>();
        services.AddTransient<VertexAuthDelegatingHandler>();
        services.AddTransient<MediaCircuitOpenDelegatingHandler>();
        services.AddSingleton<MediaRequestRateLimiter>();
        services.AddTransient<MediaRateLimitDelegatingHandler>();

        // TextToSpeech client — uses Application Default Credentials by default, or an explicit
        // credentials file. When Vertex AI is enabled for media, the same service-account key
        // can be shared via VertexOptions.CredentialsPath.
        services.AddSingleton<Google.Cloud.TextToSpeech.V1Beta1.TextToSpeechClient>(sp =>
        {
            var ttsOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TtsServiceOptions>>().Value;
            var vertexOpts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<VertexOptions>>().Value;
            var builder = new Google.Cloud.TextToSpeech.V1Beta1.TextToSpeechClientBuilder();

            string? credPath = null;
            if (!string.IsNullOrWhiteSpace(ttsOpts.CredentialsFilePath) && File.Exists(ttsOpts.CredentialsFilePath))
                credPath = ttsOpts.CredentialsFilePath;
            else if (!string.IsNullOrWhiteSpace(vertexOpts.CredentialsPath) && File.Exists(vertexOpts.CredentialsPath))
                credPath = vertexOpts.CredentialsPath;

            if (credPath is not null)
                builder.GoogleCredential = Google.Apis.Auth.OAuth2.CredentialFactory.FromFile(credPath, "service_account");
            else if (!string.IsNullOrWhiteSpace(vertexOpts.CredentialsJson))
                builder.GoogleCredential = Google.Apis.Auth.OAuth2.CredentialFactory.FromJson(vertexOpts.CredentialsJson, "service_account");
            if (!string.IsNullOrWhiteSpace(vertexOpts.ProjectId))
                builder.QuotaProject = vertexOpts.ProjectId;
            return builder.Build();
        });

        // Gemini REST providers — registered via HttpClient factory.
        // When Vertex AI is enabled, the VertexAuthDelegatingHandler injects a fresh
        // OAuth2 Bearer token on every request; otherwise x-goog-api-key is used per-provider.
        // The image provider gate already applies quota cooldown and honors Retry-After.
        ConfigureMediaHttpClient(AiMediaOperations.Image,
            services.AddHttpClient<GeminiImageGenerationProvider>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            new MediaGenerationOptions { CircuitBreaker = mediaOptions.Images.CircuitBreaker }, 0,
            imageOptions.TransportRetryBaseDelayMs, breakOnRateLimit: false);
        ConfigureMediaHttpClient(AiMediaOperations.Speech,
            services.AddHttpClient<GeminiTtsProvider>(client => client.Timeout = TimeSpan.FromSeconds(Math.Clamp(ttsOptions.TimeoutSeconds, 1, 600))),
            new MediaGenerationOptions { CircuitBreaker = mediaOptions.Audio.CircuitBreaker }, 0, ttsOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.Speech,
            services.AddHttpClient("StorytellingReplyTts", client => client.Timeout = TimeSpan.FromSeconds(Math.Clamp(ttsOptions.TimeoutSeconds, 1, 600))),
            new MediaGenerationOptions { CircuitBreaker = mediaOptions.Audio.CircuitBreaker }, 0, ttsOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.ImageReview,
            services.AddHttpClient<GeminiMediaAlignmentEvaluator>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, evaluationOptions.TransportRetryCount, evaluationOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.ImageReview,
            services.AddHttpClient<GeminiPictureObjectLocator>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, evaluationOptions.TransportRetryCount, evaluationOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.ImageReview,
            services.AddHttpClient<GeminiMediaSafetyEvaluator>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, evaluationOptions.TransportRetryCount, evaluationOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.MediaPlanning,
            services.AddHttpClient<GeminiSemanticSceneSegmentationProvider>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.MediaPlanning,
            services.AddHttpClient<GeminiIllustrationBeatPlanner>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.MediaPlanning,
            services.AddHttpClient<GeminiNarrationDirector>(client => client.Timeout = TimeSpan.FromMinutes(1)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.Storytelling,
            services.AddHttpClient<GeminiStorytellingResponseAuthor>(client => client.Timeout = TimeSpan.FromMinutes(1)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.Storytelling,
            services.AddHttpClient<GeminiStorytellingFactAuthor>(client => client.Timeout = TimeSpan.FromMinutes(1)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);
        ConfigureMediaHttpClient(AiMediaOperations.MediaPlanning,
            services.AddHttpClient<GeminiMediaContextExtractor>(client => client.Timeout = TimeSpan.FromMinutes(2)),
            mediaOptions, geminiOptions.TransportRetryCount, geminiOptions.TransportRetryBaseDelayMs);

        // Application-layer interfaces → Infrastructure implementations
        services.AddSingleton<IImageGenerationProvider>(sp =>
        {
            var lanes = CreateImageLanes(sp);
            if (!imageOptions.UseSheets) return lanes;
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("MediaProviderTiming");
            var useVertex = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<VertexOptions>>().Value.UseVertex;
            var fast = useVertex && !string.IsNullOrWhiteSpace(imageOptions.FastModel)
                ? new GatedImageProvider(sp.GetRequiredService<GeminiImageGenerationProvider>().Fast(),
                    new MediaBranchProviderGate(WithRate(mediaOptions.Images, new RateLimitConfig { RequestsPerMinute = 60, BurstSize = 3 }), logger, "Image:fast"))
                : null;
            return new ImageSheetProvider(lanes, TimeSpan.FromMilliseconds(Math.Clamp(imageOptions.SheetGatherMilliseconds, 50, 3000)), fast, logger);
        });
        static MediaBranchOptions WithRate(MediaBranchOptions images, RateLimitConfig rate) => new()
        {
            Concurrency = images.Concurrency,
            ProviderTimeoutSeconds = images.ProviderTimeoutSeconds,
            QuotaRetryBaseDelaySeconds = images.QuotaRetryBaseDelaySeconds,
            QuotaRetryMaxDelaySeconds = images.QuotaRetryMaxDelaySeconds,
            MaxProviderWaitMinutes = images.MaxProviderWaitMinutes,
            CircuitBreaker = images.CircuitBreaker,
            RateLimit = rate
        };
        IImageGenerationProvider CreateImageLanes(IServiceProvider sp)
        {
            var provider = sp.GetRequiredService<GeminiImageGenerationProvider>();
            var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("MediaProviderTiming");
            var vertex = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<VertexOptions>>().Value;
            var locations = RegionalImageProvider.Locations(vertex.Location, vertex.UseVertex ? imageOptions.FallbackLocations : []);
            var priorityMode = vertex.UseVertex ? imageOptions.ResolvedPriorityMode() : "Off";
            if (priorityMode is "Always" or "OnThrottle")
            {
                var nonGlobal = locations.Where(l => !string.Equals(l, "global", StringComparison.OrdinalIgnoreCase)).ToArray();
                var standardLocations = priorityMode == "Always" && nonGlobal.Length > 0
                    ? nonGlobal
                    : locations;
                var pacer = new ImageRequestPacer(mediaOptions.Images, Math.Max(1, standardLocations.Count));
                IImageGenerationProvider GateStandard(IImageGenerationProvider inner, string modality) =>
                    new GatedImageProvider(inner, new MediaBranchProviderGate(mediaOptions.Images, logger, modality, imagePacer: pacer));
                var standardRegions = standardLocations.Select(location =>
                    (location, GateStandard(provider.At(location, usePriority: false), $"Image:{location}"))).ToArray();
                var priorityOptions = WithRate(mediaOptions.Images,
                    mediaOptions.Images.PriorityRateLimit ?? new RateLimitConfig { RequestsPerMinute = 60, BurstSize = 5 });
                var priorityGate = new MediaBranchProviderGate(priorityOptions, logger, "Image:global:priority", imagePacer: null);
                var priorityLane = ("global:priority", (IImageGenerationProvider)new GatedImageProvider(provider.At("global", usePriority: true), priorityGate));
                return new RegionalImageProvider(
                    standardRegions,
                    logger,
                    roundRobin: true,
                    pacer: pacer,
                    priorityLane: priorityLane,
                    priorityFirst: priorityMode == "Always",
                    priorityMaxCallsPerHour: imageOptions.PriorityMaxCallsPerHour);
            }

            var standardPacer = new ImageRequestPacer(mediaOptions.Images, locations.Count);
            IImageGenerationProvider Gate(IImageGenerationProvider inner, string modality) =>
                new GatedImageProvider(inner, new MediaBranchProviderGate(mediaOptions.Images, logger, modality, imagePacer: standardPacer));
            return locations.Count < 2
                ? Gate(provider, "Image")
                : new RegionalImageProvider(locations.Select((location, index) =>
                    (location, Gate(index == 0 ? provider : provider.At(location), $"Image:{location}"))).ToArray(),
                    logger, roundRobin: true, pacer: standardPacer);
        }
        services.AddSingleton<GoogleCloudTtsProvider>();
        ITtsProvider ResolveRawTtsProvider(IServiceProvider sp) =>
            ttsOptions.Provider.Trim().ToUpperInvariant() switch
            {
                "GEMINI" or "GEMINITTS" => sp.GetRequiredService<GeminiTtsProvider>(),
                "GOOGLECLOUD" or "GOOGLECLOUDTTS" => sp.GetRequiredService<GoogleCloudTtsProvider>(),
                _ => throw new InvalidOperationException(
                    $"Unsupported AI:TTS:Provider '{ttsOptions.Provider}'. Supported values: GeminiTTS, GoogleCloudTTS.")
            };

        ITtsProvider ResolveStorytellingReplyTtsProvider(IServiceProvider sp)
        {
            var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TtsServiceOptions>>().Value;
            var replyModel = opts.StorytellingReplyModel?.Trim();
            if (opts.Provider.Trim().ToUpperInvariant() is "GEMINI" or "GEMINITTS"
                && !string.IsNullOrWhiteSpace(replyModel)
                && !string.Equals(replyModel, opts.Model.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new GeminiTtsProvider(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient("StorytellingReplyTts"),
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GeminiOptions>>(),
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<VertexOptions>>(),
                    Microsoft.Extensions.Options.Options.Create(opts.WithModel(replyModel)),
                    sp.GetRequiredService<ILogger<GeminiTtsProvider>>(),
                    sp.GetService<IMediaOutboundPrivacyGuard>());
            }

            return ResolveRawTtsProvider(sp);
        }

        // Giọng Gemini và Chirp là AI tạo sinh; giọng Google Cloud thường (Standard, WaveNet, Neural2) thì không.
        static bool IsPlainCloudVoice(string voiceName) =>
            new[] { "Standard", "Wavenet", "Neural2" }.Any(kind => voiceName.Contains($"-{kind}-", StringComparison.OrdinalIgnoreCase));

        ITtsProvider ResolveLiveReplyVoice(IServiceProvider sp)
        {
            var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TtsServiceOptions>>().Value;
            var live = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorytellingIntentOptions>>().Value.LiveGenerativeAiEnabled;
            var cloud = opts.Provider.Trim().ToUpperInvariant() is "GOOGLECLOUD" or "GOOGLECLOUDTTS";
            if (live && !cloud)
                return ResolveStorytellingReplyTtsProvider(sp);
            var voice = cloud && (live || IsPlainCloudVoice(opts.VoiceName)) ? opts.VoiceName : opts.StorytellingPlainVoiceName;
            if (!live && !IsPlainCloudVoice(voice))
                throw new PermanentMediaGenerationException("LIVE_GENERATIVE_AI_DISABLED");
            return new GoogleCloudTtsProvider(
                sp.GetRequiredService<Google.Cloud.TextToSpeech.V1Beta1.TextToSpeechClient>(),
                Microsoft.Extensions.Options.Options.Create(opts.ForReply(voice)),
                sp.GetRequiredService<ILogger<GoogleCloudTtsProvider>>(),
                sp.GetService<IMediaOutboundPrivacyGuard>());
        }

        services.AddSingleton<IStorytellingSpeechSynthesizer>(sp =>
            new DirectStorytellingSpeechSynthesizer(() => ResolveLiveReplyVoice(sp)));
        services.AddSingleton<ITtsProvider>(sp =>
        {
            var inner = ResolveRawTtsProvider(sp);
            // Gemini không trả mốc từng chữ: bật thì nghe lại audio bằng STT để lấy mốc (giữ một giọng duy nhất).
            if (ttsOptions.AlignWordTimingsWithStt && inner is GeminiTtsProvider)
                inner = new SttAlignedTtsProvider(inner, sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TtsServiceOptions>>(),
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger<SttAlignedTtsProvider>());
            return new GatedTtsProvider(inner,
                new MediaBranchProviderGate(mediaOptions.Audio, sp.GetRequiredService<ILoggerFactory>().CreateLogger("MediaProviderTiming"), "Audio"));
        });
        services.AddOptions<SpeechToTextOptions>()
            .Bind(configuration.GetSection(SpeechToTextOptions.SectionName))
            .PostConfigure<Microsoft.Extensions.Options.IOptions<VertexOptions>>((stt, vertex) =>
            {
                if (string.IsNullOrWhiteSpace(stt.ProjectId)) stt.ProjectId = vertex.Value.ProjectId;
            })
            .PostConfigure<Microsoft.Extensions.Options.IOptions<StorytellingIntentOptions>>((stt, live) =>
            {
                // Google xếp các model chirp vào loại tạo sinh: chưa được phép thì nghe tên bằng model nhận giọng thường.
                if (live.Value.LiveGenerativeAiEnabled || !stt.WakeModel.StartsWith("chirp", StringComparison.OrdinalIgnoreCase)) return;
                stt.WakeModel = stt.Model;
                stt.WakeLocation = stt.Location;
            });
        services.AddTransient<SpeechToTextAuthHandler>();
        services.AddHttpClient<GoogleSpeechToTextRecognizer>(client => client.Timeout = TimeSpan.FromSeconds(60))
            .AddHttpMessageHandler<SpeechToTextAuthHandler>();
        services.AddScoped<ISpeechRecognizer>(sp => sp.GetRequiredService<GoogleSpeechToTextRecognizer>());
        services.AddScoped<IWakePhraseRecognizer>(sp => sp.GetRequiredService<GoogleSpeechToTextRecognizer>());
        services.AddHttpClient<GoogleSpeechWordAligner>(client => client.Timeout = TimeSpan.FromSeconds(60))
            .AddHttpMessageHandler<SpeechToTextAuthHandler>()
            .AddHttpMessageHandler(sp => CreateMediaUsageHandler(sp, AiMediaOperations.WordTiming));
        // Chỉ đăng ký khi bật căn mốc: không có thì không căn mốc lúc tạo audio và worker không bù mốc.
        if (ttsOptions.AlignWordTimingsWithStt)
            services.AddScoped<IAudioWordAligner>(sp => sp.GetRequiredService<GoogleSpeechWordAligner>());
        services.AddSingleton<IMediaAlignmentEvaluator>(sp => sp.GetRequiredService<GeminiMediaAlignmentEvaluator>());
        services.AddSingleton<IPictureObjectLocator>(sp => sp.GetRequiredService<GeminiPictureObjectLocator>());
        services.AddSingleton<IMediaSafetyEvaluator>(sp => sp.GetRequiredService<GeminiMediaSafetyEvaluator>());
        services.AddSingleton<ISemanticSceneSegmentationProvider>(sp => sp.GetRequiredService<GeminiSemanticSceneSegmentationProvider>());
        services.AddSingleton<IIllustrationBeatPlanner>(sp => sp.GetRequiredService<GeminiIllustrationBeatPlanner>());
        services.AddSingleton<INarrationDirector>(sp => sp.GetRequiredService<GeminiNarrationDirector>());
        services.AddSingleton<IStorytellingResponseAuthor>(sp => sp.GetRequiredService<GeminiStorytellingResponseAuthor>());
        services.AddSingleton<IStorytellingFactAuthor>(sp => sp.GetRequiredService<GeminiStorytellingFactAuthor>());
        services.AddSingleton<ParagraphSceneSegmentationProvider>();
        services.AddSingleton<IParagraphSceneSegmentationProvider>(sp => sp.GetRequiredService<ParagraphSceneSegmentationProvider>());
        services.AddSingleton<IMediaContextExtractor>(sp => sp.GetRequiredService<GeminiMediaContextExtractor>());
        services.AddSingleton<IAudioQualityGate, BinaryAudioQualityGate>();
        services.AddSingleton<StoryPlatform.Application.Features.MediaGeneration.Models.IMediaUploadValidator, CreatorMediaUploadValidator>();
        services.AddSingleton<IMediaGenerationJobFailureFinalizer, MediaGenerationJobFailureFinalizer>();
        services.AddHostedService<MediaGenerationWorker>();
        services.AddHostedService<ImageGenerationWorker>();
        services.AddHostedService<TtsGenerationWorker>();

        var storageOptions = new SupabaseStorageOptions();
        configuration.GetSection(SupabaseStorageOptions.SectionName).Bind(storageOptions);
        storageOptions.Url = configuration["SUPABASE_URL"] ?? storageOptions.Url;
        storageOptions.SecretKey = configuration["SUPABASE_SECRET_KEY"] ?? storageOptions.SecretKey;
        storageOptions.Bucket = configuration["SUPABASE_MEDIA_BUCKET"] ?? storageOptions.Bucket;
        services.AddSingleton(storageOptions);
        services.AddTransient<SupabaseStorageHttpClientHandler>();
        services.AddHttpClient<SupabaseMediaStorage>(client =>
                client.Timeout = TimeSpan.FromMinutes(2))
            .AddHttpMessageHandler<SupabaseStorageHttpClientHandler>();
        // MediaStorage:Provider picks the backend: "S3" in production on AWS, "Supabase" (default) otherwise.
        var mediaStorageProvider = configuration["MediaStorage:Provider"];
        if (string.Equals(mediaStorageProvider, "S3", StringComparison.OrdinalIgnoreCase))
        {
            var s3Options = new S3StorageOptions();
            configuration.GetSection(S3StorageOptions.SectionName).Bind(s3Options);
            services.AddSingleton(s3Options);
            services.AddSingleton<Amazon.S3.IAmazonS3>(_ =>
                new Amazon.S3.AmazonS3Client(Amazon.RegionEndpoint.GetBySystemName(s3Options.Region)));
            // Singleton: the CloudFront key is imported once and signed URLs are reused within their 10-minute window.
            services.AddSingleton<CloudFrontUrlSigner>();
            services.AddScoped<S3MediaStorage>();
            services.AddScoped<IMediaStorage>(provider => provider.GetRequiredService<S3MediaStorage>());
        }
        else
        {
            services.AddScoped<IMediaStorage>(provider => provider.GetRequiredService<SupabaseMediaStorage>());
        }

        services.Configure<SePayOptions>(configuration.GetSection(SePayOptions.SectionName));
        services.AddSingleton<ISePayQrUrlBuilder, SePayQrUrlBuilder>();
        services.AddSingleton<ISePayWebhookAuthenticator, SePayWebhookAuthenticator>();
        services.Configure<PaymentExpirySweepWorkerOptions>(
            configuration.GetSection(PaymentExpirySweepWorkerOptions.SectionName));
        services.AddHostedService<PaymentExpirySweepWorker>();
        services.Configure<SubscriptionCycleWorkerOptions>(
            configuration.GetSection(SubscriptionCycleWorkerOptions.SectionName));
        services.AddHostedService<SubscriptionCycleWorker>();
        services.Configure<NotificationRetentionWorkerOptions>(
            configuration.GetSection(NotificationRetentionWorkerOptions.SectionName));
        services.AddHostedService<NotificationRetentionWorker>();
        services.Configure<ModerationSweepWorkerOptions>(
            configuration.GetSection(ModerationSweepWorkerOptions.SectionName));
        services.AddHostedService<ModerationSweepWorker>();
        services.Configure<ChildAgeRefreshWorkerOptions>(
            configuration.GetSection(ChildAgeRefreshWorkerOptions.SectionName));
        services.AddHostedService<ChildAgeRefreshWorker>();
        services.Configure<EventResultSweepWorkerOptions>(
            configuration.GetSection(EventResultSweepWorkerOptions.SectionName));
        services.AddHostedService<EventResultSweepWorker>();
        services.Configure<StoryTrashExpirationWorkerOptions>(
            configuration.GetSection(StoryTrashExpirationWorkerOptions.SectionName));
        services.AddHostedService<StoryTrashExpirationWorker>();
        services.Configure<CoverPreviewWorkerOptions>(
            configuration.GetSection(CoverPreviewWorkerOptions.SectionName));
        services.AddSingleton<IAudioPreviewEncoder, Mp3PreviewEncoder>();
        services.AddHostedService<CoverPreviewWorker>();

        return services;
    }

    /// <summary>Chỉ dựng giọng khi cần đọc: máy thiếu quyền Google Cloud vẫn dùng được các câu đáp đã thu sẵn.</summary>
    private sealed class DirectStorytellingSpeechSynthesizer(Func<ITtsProvider> resolveProvider) : IStorytellingSpeechSynthesizer
    {
        private ITtsProvider? _provider;

        public async Task<StoryPlatform.Application.Features.MediaStorage.Models.GeneratedMedia> SynthesizeAsync(
            string text, CancellationToken ct = default) =>
            await (_provider ??= resolveProvider()).GenerateAsync(text, ct);
    }

    private static void ConfigureMediaHttpClient(
        string operation,
        IHttpClientBuilder client,
        MediaGenerationOptions options,
        int retryCount,
        int retryBaseDelayMilliseconds,
        bool breakOnRateLimit = true)
    {
        client.AddHttpMessageHandler<MediaCircuitOpenDelegatingHandler>();
        client.AddMediaResiliencePipeline(options, retryCount, retryBaseDelayMilliseconds, breakOnRateLimit);
        client.AddHttpMessageHandler<VertexAuthDelegatingHandler>();
        client.AddHttpMessageHandler<MediaRateLimitDelegatingHandler>();
        // Trong cùng: mỗi lần thử lại của tầng resilience là một lần Google tính tiền.
        client.AddHttpMessageHandler(sp => CreateMediaUsageHandler(sp, operation));
    }

    private static AiMediaUsageHandler CreateMediaUsageHandler(IServiceProvider services, string operation) =>
        new(operation, services.GetRequiredService<IAiMediaUsageRecorder>(),
            services.GetRequiredService<ILogger<AiMediaUsageHandler>>());
}
