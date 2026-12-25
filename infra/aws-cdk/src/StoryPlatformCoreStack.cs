using Amazon.CDK;
using Amazon.CDK.AWS.CloudFront;
using Amazon.CDK.AWS.CloudFront.Origins;
using Distribution = Amazon.CDK.AWS.CloudFront.Distribution;
using Amazon.CDK.AWS.CloudWatch;
using Amazon.CDK.AWS.CloudWatch.Actions;
using Amazon.CDK.AWS.EC2;
using Amazon.CDK.AWS.ECR;
using Amazon.CDK.AWS.ECS;
using Amazon.CDK.AWS.IAM;
using Amazon.CDK.AWS.Logs;
using Amazon.CDK.AWS.RDS;
using Amazon.CDK.AWS.S3;
using Amazon.CDK.AWS.SecretsManager;
using Amazon.CDK.AWS.SNS;
using Constructs;

namespace StoryPlatform.Infra;

public sealed class StoryPlatformCoreStack : Stack
{
    // Cloudflare Tunnel connector, pinned to a release that is at least a few weeks old (multi-arch, includes arm64).
    public const string CloudflaredImage = "cloudflare/cloudflared:2026.9.3";
    public const string CloudflaredTransportProtocol = "http2";

    public IVpc Vpc { get; }
    public DatabaseInstance Database { get; }
    public Repository EcrRepository { get; }
    public Amazon.CDK.AWS.SecretsManager.Secret AppSecrets { get; }
    public Cluster Cluster { get; }
    public Role TaskExecutionRole { get; }
    public LogGroup ApiLogGroup { get; }
    public FargateTaskDefinition ApiTaskDefinition { get; }
    public SecurityGroup ApiTaskSecurityGroup { get; }
    public FargateService? ApiService { get; private set; }
    public Role CiRole { get; }
    public Bucket MediaBucket { get; }
    public Distribution? MediaDistribution { get; }

    public StoryPlatformCoreStack(Construct scope, string id, IStackProps? props = null)
        : base(scope, id, props)
    {
        // One-time bootstrap flag: when true, the container runs Database/Seed/*.sql once at
        // startup (see DatabaseSeedExtensions in StoryPlatform.Api). Only pass
        // --context seedDatabaseOnStart=true for the single deploy that should seed; unlike
        // includeEcsService this isn't meant to be persisted in cdk.json, since leaving it true
        // would re-seed on every deploy.
        var seedDatabaseOnStartContext = Node.TryGetContext("seedDatabaseOnStart");
        var seedDatabaseOnStart = seedDatabaseOnStartContext switch
        {
            bool b => b,
            string s => bool.Parse(s),
            _ => false
        };

        // One-time bootstrap flag for the 2026-09-22 migration-squash fix (see
        // DatabaseMigrationHistoryFixExtensions in StoryPlatform.Api). Same not-persisted
        // pattern as seedDatabaseOnStart: pass --context fixMigrationHistoryOnStart=true only
        // for the single deploy that needs it, then leave it off.
        var fixMigrationHistoryOnStartContext = Node.TryGetContext("fixMigrationHistoryOnStart");
        var fixMigrationHistoryOnStart = fixMigrationHistoryOnStartContext switch
        {
            bool b => b,
            string s => bool.Parse(s),
            _ => false
        };

        Vpc = new Vpc(this, "CoreVpc", new VpcProps
        {
            MaxAzs = 2,
            NatGateways = 0,
            SubnetConfiguration = new[]
            {
                new SubnetConfiguration
                {
                    Name = "Isolated",
                    SubnetType = SubnetType.PRIVATE_ISOLATED,
                    CidrMask = 24
                },
                new SubnetConfiguration
                {
                    Name = "Public",
                    SubnetType = SubnetType.PUBLIC,
                    CidrMask = 24
                }
            }
        });

        Database = new DatabaseInstance(this, "CoreDatabase", new DatabaseInstanceProps
        {
            Engine = DatabaseInstanceEngine.Postgres(new PostgresInstanceEngineProps
            {
                Version = PostgresEngineVersion.Of("16.9", "16")
            }),
            InstanceType = Amazon.CDK.AWS.EC2.InstanceType.Of(InstanceClass.BURSTABLE4_GRAVITON, InstanceSize.MICRO),
            Vpc = Vpc,
            VpcSubnets = new SubnetSelection { SubnetType = SubnetType.PRIVATE_ISOLATED },
            Credentials = Credentials.FromGeneratedSecret("storyplatform_admin"),
            DatabaseName = "storyplatform",
            MultiAz = false,
            AllocatedStorage = 20,
            PubliclyAccessible = false,
            RemovalPolicy = RemovalPolicy.DESTROY,
            DeletionProtection = false
        });

        EcrRepository = new Repository(this, "CoreApiRepository", new RepositoryProps
        {
            RepositoryName = "storyplatform-core-api",
            RemovalPolicy = RemovalPolicy.DESTROY,
            EmptyOnDelete = true,
            LifecycleRules = new[]
            {
                new Amazon.CDK.AWS.ECR.LifecycleRule
                {
                    MaxImageCount = 10,
                    Description = "Keep only the last 10 images"
                }
            }
        });

        var dbUsername = Database.Secret!.SecretValueFromJson("username").UnsafeUnwrap();
        var dbPassword = Database.Secret!.SecretValueFromJson("password").UnsafeUnwrap();
        var connectionString =
            $"Host={Database.DbInstanceEndpointAddress};Port={Database.DbInstanceEndpointPort};" +
            $"Database=storyplatform;Username={dbUsername};Password={dbPassword}";

        // Consolidated into 1 secret (was 4 separate ones) to cut Secrets Manager cost from
        // ~$1.60/month to ~$0.40/month — Secrets Manager bills per secret, not per JSON key.
        // GenerateStringKey lets Secrets Manager generate JwtSecretKey server-side (it never
        // appears in the synthesized CloudFormation template) and merge it into this JSON
        // template, so DbConnectionString stays composed from RDS's own generated credentials
        // exactly as before; only Resend/SePay/Redis need a manual
        // `aws secretsmanager put-secret-value` after deploy. RDS's generated password is
        // excluded from quote/backslash characters by Secrets Manager's own default
        // ExcludeCharacters, so embedding it in this hand-built JSON string is safe without
        // extra escaping.
        var appSecretsTemplate =
            "{" +
            $"\"DbConnectionString\":\"{connectionString}\"," +
            "\"ResendApiKey\":\"REPLACE_ME_POST_DEPLOY\"," +
            "\"SePayApiKey\":\"REPLACE_ME_POST_DEPLOY\"," +
            "\"RedisConnectionString\":\"REPLACE_ME_POST_DEPLOY\"" +
            "}";

        AppSecrets = new Amazon.CDK.AWS.SecretsManager.Secret(this, "AppSecrets", new SecretProps
        {
            SecretName = "storyplatform/core/app-secrets",
            GenerateSecretString = new SecretStringGenerator
            {
                SecretStringTemplate = appSecretsTemplate,
                GenerateStringKey = "JwtSecretKey",
                ExcludePunctuation = true,
                PasswordLength = 64
            },
            RemovalPolicy = RemovalPolicy.DESTROY
        });

        Cluster = new Cluster(this, "CoreApiCluster", new ClusterProps
        {
            Vpc = Vpc,
            ClusterName = "storyplatform-core-api-cluster"
        });

        TaskExecutionRole = new Role(this, "ApiTaskExecutionRole", new RoleProps
        {
            AssumedBy = new ServicePrincipal("ecs-tasks.amazonaws.com"),
            ManagedPolicies = new IManagedPolicy[]
            {
                ManagedPolicy.FromAwsManagedPolicyName("service-role/AmazonECSTaskExecutionRolePolicy")
            }
        });
        AppSecrets.GrantRead(TaskExecutionRole);

        ApiLogGroup = new LogGroup(this, "ApiLogGroup", new LogGroupProps
        {
            LogGroupName = "/ecs/storyplatform-core-api",
            Retention = RetentionDays.ONE_WEEK,
            RemovalPolicy = RemovalPolicy.DESTROY
        });

        ApiTaskDefinition = new FargateTaskDefinition(this, "ApiTaskDefinition", new FargateTaskDefinitionProps
        {
            // 1 vCPU / 2 GB: 0.25 vCPU hit 100% while the media worker ran, and cutting a 4K picture sheet
            // takes about 100 MB on top of the API itself.
            Cpu = 1024,
            MemoryLimitMiB = 2048,
            RuntimePlatform = new RuntimePlatform
            {
                CpuArchitecture = CpuArchitecture.ARM64,
                OperatingSystemFamily = OperatingSystemFamily.LINUX
            },
            ExecutionRole = TaskExecutionRole
        });

        var apiEnvironment = new System.Collections.Generic.Dictionary<string, string>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["Swagger__Enabled"] = "true",
            ["JwtSettings__Issuer"] = "StoryPlatform",
            ["JwtSettings__Audience"] = "StoryPlatformClient",
            ["JwtSettings__ExpiryMinutes"] = "15",
            ["JwtSettings__RefreshTokenExpiryDays"] = "7",
            ["JwtSettings__ChildTokenExpiryMinutes"] = "240",
            // DF06: only the production web may call the API from a browser.
            ["Cors__AllowedOrigins__0"] = "https://www.taletale.site",
            ["Cors__AllowedOrigins__1"] = "https://taletale.site",
            // Link kích hoạt trong email mời staff; thiếu thì SendStaffInviteEmailAsync ném lỗi.
            ["ResendSettings__StaffActivationUrl"] = "https://taletale.site/?auth=activate",
            // Nút "Đặt lại mật khẩu" trong email; thiếu thì email chỉ có mã để nhập tay.
            ["ResendSettings__PasswordResetUrl"] = "https://taletale.site/?auth=reset",
            ["Logging__LogLevel__Default"] = "Warning",
            // Nhật ký gọi AI: chỉ có model, thời gian, số token và mã lỗi.
            ["Logging__LogLevel__StoryPlatform.Infrastructure.AI"] = "Information",
            // Cloudflare ngắt ở 125 giây; Core còn cần tối đa 10 giây để lưu kết quả sau khi AI trả lời.
            ["CreatorAssistance__TimeoutSeconds"] = "100",
            ["CreatorAssistance__LeaseSeconds"] = "120",
            ["SeedData__RunOnStartup"] = seedDatabaseOnStart ? "true" : "false",
            ["FixMigrationHistory__RunOnStartup"] = fixMigrationHistoryOnStart ? "true" : "false",
            // The only hop in front of the API is the cloudflared sidecar below, which calls it over loopback and
            // forwards Cloudflare's CF-Connecting-IP (the visitor IP). See AddLoadBalancerForwardedHeaders.
            ["ForwardedHeaders__KnownNetworks__0"] = "127.0.0.1/32",
            ["ForwardedHeaders__KnownNetworks__1"] = "::1/128",
            ["ForwardedHeaders__ForwardLimit"] = "1",
            ["ForwardedHeaders__ForwardedForHeaderName"] = "CF-Connecting-IP"
        };

        var apiSecrets = new System.Collections.Generic.Dictionary<string, Amazon.CDK.AWS.ECS.Secret>
        {
            ["ConnectionStrings__DefaultConnection"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "DbConnectionString"),
            ["JwtSettings__SecretKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "JwtSecretKey"),
            ["ResendSettings__ApiKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "ResendApiKey"),
            // SePayOptions đọc WebhookApiKey: khoá SePay gửi kèm header Authorization của webhook.
            ["SePaySettings__WebhookApiKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "SePayApiKey"),
            ["RedisSettings__ConnectionString"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "RedisConnectionString")
        };

        // Tài khoản nhận tiền in trên mã QR SePay (không phải bí mật). Truyền bằng --context
        // sepayBankAccountNumber / sepayBankCode / sepayAccountName (lưu trong cdk.json); thiếu thì QR không
        // có số tài khoản.
        foreach (var (contextKey, settingName) in new[]
                 {
                     ("sepayBankAccountNumber", "SePaySettings__BankAccountNumber"),
                     ("sepayBankCode", "SePaySettings__BankCode"),
                     ("sepayAccountName", "SePaySettings__AccountName")
                 })
        {
            var value = (Node.TryGetContext(contextKey) as string)?.Trim();
            if (!string.IsNullOrEmpty(value))
            {
                apiEnvironment[settingName] = value;
            }
        }

        // Core -> AI API trên Cloud Run (infra/google-cloud/README.md): cần URL canonical, khoá nội bộ và ID token
        // Google (Cloud Run IAM). Chỉ bật khi truyền --context aiServiceBaseUrl=https://... (lưu trong cdk.json sau
        // khi đã kiểm chứng). Trước đó phải thêm hai key AiInternalApiKey và AiGoogleCredentialsJson vào
        // storyplatform/core/app-secrets bằng put-secret-value (RUNBOOK); thiếu key thì task không khởi động được.
        // Như CloudflareTunnelToken, hai key này cố ý không nằm trong template sinh secret.
        var aiServiceBaseUrl = (Node.TryGetContext("aiServiceBaseUrl") as string)?.Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(aiServiceBaseUrl))
        {
            if (!aiServiceBaseUrl.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase))
            {
                throw new System.ArgumentException("aiServiceBaseUrl must be an https:// URL.");
            }

            apiEnvironment["AIService__BaseUrl"] = aiServiceBaseUrl;
            apiEnvironment["AIService__IdTokenAudience"] = aiServiceBaseUrl;
            apiSecrets["AIService__InternalApiKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "AiInternalApiKey");
            apiSecrets["AIService__GoogleCredentialsJson"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "AiGoogleCredentialsJson");

            // Quét vùng xám bằng AI (Vertex qua AI API): thiếu Provider thì bước quét bị bỏ qua và màn kiểm duyệt
            // luôn báo "Chưa có kết quả quét AI". Điểm >= 30 vào hàng chờ kiểm duyệt vùng xám, >= 70 bị chặn.
            apiEnvironment["GrayZoneModeration__Provider"] = "Vertex";
            apiEnvironment["GrayZoneModeration__WarningThreshold"] = "30";
            apiEnvironment["GrayZoneModeration__BlockThreshold"] = "70";
            apiEnvironment["GrayZoneModeration__MaximumRiskScore"] = "100";
        }

        // Kho media (ảnh, âm thanh) trên Supabase Storage. Chỉ bật khi truyền --context supabaseUrl=https://...;
        // trước đó phải thêm key SupabaseSecretKey vào storyplatform/core/app-secrets (RUNBOOK). Không có context
        // thì Core không tham chiếu key nào và mọi thao tác media trả SUPABASE_STORAGE_NOT_CONFIGURED như cũ.
        var supabaseUrl = (Node.TryGetContext("supabaseUrl") as string)?.Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(supabaseUrl))
        {
            if (!supabaseUrl.StartsWith("https://", System.StringComparison.OrdinalIgnoreCase))
            {
                throw new System.ArgumentException("supabaseUrl must be an https:// URL.");
            }

            var bucket = (Node.TryGetContext("supabaseMediaBucket") as string)?.Trim();
            apiEnvironment["SUPABASE_URL"] = supabaseUrl;
            apiEnvironment["SUPABASE_MEDIA_BUCKET"] = string.IsNullOrEmpty(bucket) ? "story-media" : bucket;
            apiSecrets["SUPABASE_SECRET_KEY"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "SupabaseSecretKey");
        }

        // Kho media trên S3 (thay Supabase). Bucket private, chỉ API (task role) đọc/ghi; trình duyệt tải qua
        // CloudFront bằng signed URL (OAC, key group). Bucket luôn được tạo để copy dữ liệu trước khi chuyển;
        // CloudFront chỉ tạo khi có --context mediaCdnPublicKey (PEM public key, không bí mật). Core chỉ dùng S3
        // khi --context mediaStorage=s3; private key nằm ở key MediaCdnPrivateKey của app-secrets (RUNBOOK).
        MediaBucket = new Bucket(this, "MediaBucket", new BucketProps
        {
            BlockPublicAccess = BlockPublicAccess.BLOCK_ALL,
            Encryption = BucketEncryption.S3_MANAGED,
            EnforceSSL = true,
            ObjectOwnership = ObjectOwnership.BUCKET_OWNER_ENFORCED,
            // Dữ liệu thật (ảnh, giọng đọc của trẻ): không xoá theo stack.
            RemovalPolicy = RemovalPolicy.RETAIN,
            LifecycleRules = new[]
            {
                new Amazon.CDK.AWS.S3.LifecycleRule { AbortIncompleteMultipartUploadAfter = Duration.Days(7) }
            }
        });
        MediaBucket.GrantReadWrite(ApiTaskDefinition.TaskRole);
        MediaBucket.GrantDelete(ApiTaskDefinition.TaskRole);
        // Gateway endpoint miễn phí: lưu lượng task <-> S3 đi trong mạng AWS thay vì qua public IP.
        Vpc.AddGatewayEndpoint("S3GatewayEndpoint", new GatewayVpcEndpointOptions
        {
            Service = GatewayVpcEndpointAwsService.S3,
            Subnets = new[] { new SubnetSelection { SubnetType = SubnetType.PUBLIC } }
        });
        new CfnOutput(this, "MediaBucketNameOutput", new CfnOutputProps
        {
            Value = MediaBucket.BucketName,
            Description = "Private S3 bucket holding story media"
        });

        var mediaCdnPublicKey = (Node.TryGetContext("mediaCdnPublicKey") as string)?.Trim();
        PublicKey? mediaCdnKey = null;
        if (!string.IsNullOrEmpty(mediaCdnPublicKey))
        {
            mediaCdnKey = new PublicKey(this, "MediaCdnPublicKey", new PublicKeyProps
            {
                EncodedKey = mediaCdnPublicKey,
                Comment = "Verifies CloudFront signed URLs issued by the Core API for story media"
            });
            var mediaKeyGroup = new KeyGroup(this, "MediaCdnKeyGroup", new KeyGroupProps { Items = new IPublicKey[] { mediaCdnKey } });
            MediaDistribution = new Distribution(this, "MediaDistribution", new DistributionProps
            {
                Comment = "StoryPlatform story media (signed URLs only)",
                PriceClass = PriceClass.PRICE_CLASS_200,
                DefaultBehavior = new BehaviorOptions
                {
                    Origin = S3BucketOrigin.WithOriginAccessControl(MediaBucket),
                    ViewerProtocolPolicy = ViewerProtocolPolicy.REDIRECT_TO_HTTPS,
                    AllowedMethods = AllowedMethods.ALLOW_GET_HEAD,
                    // Không đưa query string (Expires/Signature) vào cache key: mọi link ký của cùng file dùng chung cache.
                    CachePolicy = CachePolicy.CACHING_OPTIMIZED,
                    ResponseHeadersPolicy = ResponseHeadersPolicy.CORS_ALLOW_ALL_ORIGINS,
                    TrustedKeyGroups = new IKeyGroup[] { mediaKeyGroup }
                }
            });
            new CfnOutput(this, "MediaCdnDomainOutput", new CfnOutputProps { Value = MediaDistribution.DistributionDomainName });
            new CfnOutput(this, "MediaCdnKeyPairIdOutput", new CfnOutputProps { Value = mediaCdnKey.PublicKeyId });
        }

        var mediaStorage = (Node.TryGetContext("mediaStorage") as string)?.Trim().ToLowerInvariant();
        var useS3MediaStorage = mediaStorage == "s3";
        if (useS3MediaStorage)
        {
            if (MediaDistribution is null || mediaCdnKey is null)
            {
                throw new System.ArgumentException("mediaStorage=s3 requires mediaCdnPublicKey.");
            }

            apiEnvironment["MediaStorage__Provider"] = "S3";
            apiEnvironment["S3Storage__BucketName"] = MediaBucket.BucketName;
            apiEnvironment["S3Storage__Region"] = Region;
            apiEnvironment["S3Storage__CdnDomain"] = MediaDistribution.DistributionDomainName;
            apiEnvironment["S3Storage__CdnKeyPairId"] = mediaCdnKey.PublicKeyId;
            apiSecrets["S3Storage__CdnPrivateKey"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "MediaCdnPrivateKey");
        }
        else if (!string.IsNullOrEmpty(mediaStorage) && mediaStorage != "supabase")
        {
            throw new System.ArgumentException("mediaStorage must be 'supabase' or 's3'.");
        }

        // Worker sinh ảnh và âm thanh gọi thẳng Vertex AI (không qua AI API trên Cloud Run). Bật bằng
        // --context mediaWorkerEnabled=true kèm vertexProjectId. Credential là service account trong key
        // AiGoogleCredentialsJson của app-secrets (cùng danh tính Core dùng để gọi AI API), nên service account đó
        // phải có roles/aiplatform.user. Worker cần kho media để lưu kết quả (supabaseUrl hoặc mediaStorage=s3).
        var mediaWorkerEnabled = Node.TryGetContext("mediaWorkerEnabled") switch
        {
            bool b => b,
            string text => bool.Parse(text),
            _ => false
        };
        if (mediaWorkerEnabled)
        {
            if (string.IsNullOrEmpty(supabaseUrl) && !useS3MediaStorage)
            {
                throw new System.ArgumentException("mediaWorkerEnabled requires supabaseUrl or mediaStorage=s3.");
            }

            var vertexProjectId = (Node.TryGetContext("vertexProjectId") as string)?.Trim();
            if (string.IsNullOrEmpty(vertexProjectId))
            {
                throw new System.ArgumentException("mediaWorkerEnabled requires vertexProjectId.");
            }

            var vertexLocation = (Node.TryGetContext("vertexLocation") as string)?.Trim();
            apiEnvironment["AI__MediaGeneration__WorkerEnabled"] = "true";
            apiEnvironment["AI__Vertex__UseVertex"] = "true";
            apiEnvironment["AI__Vertex__ProjectId"] = vertexProjectId;
            // appsettings.json không có trong image (gitignore), nên bật word timings cho TTS qua env.
            apiEnvironment["AI__TTS__EnableWordTimings"] = "true";
            // Gemini TTS không trả mốc từng chữ, nên dùng STT nghe lại audio để lấy mốc.
            apiEnvironment["AI__TTS__AlignWordTimingsWithStt"] = "true";
            // Hết lượt vẽ ở khu vực chính thì thử lần lượt các khu vực này (nội dung cảnh được xử lý tại đó).
            apiEnvironment["AI__ImageGeneration__FallbackLocations__0"] = "us";
            apiEnvironment["AI__ImageGeneration__FallbackLocations__1"] = "eu";
            // Làn ưu tiên của Vertex: vẽ nhanh và ít bị 429 hơn, giá mỗi ảnh cao hơn.
            apiEnvironment["AI__ImageGeneration__PriorityMode"] = "Always";
            // Lượt bị từ chối không tính tiền, nên thử lại sớm.
            apiEnvironment["AI__MediaGeneration__Images__QuotaRetryMaxDelaySeconds"] = "6";
            // Công cụ soạn cho người tạo: nghe thử diễn cảm và gói hội thoại (người tạo phải duyệt trước khi dùng).
            apiEnvironment["AI__MediaGeneration__EnableNarrationPreview"] = "true";
            apiEnvironment["AI__MediaGeneration__EnableAiNarrationDirector"] = "true";
            apiEnvironment["AI__MediaGeneration__EnableStorytellingAudio"] = "true";
            apiEnvironment["AI__MediaGeneration__EnableAiStorytellingResponses"] = "true";
            // Tale nghe, hiểu và trả lời bằng AI ngay lúc trẻ đọc; bật bằng --context taleLiveAi=true. Chỉ bật khi:
            // 1. có xác nhận về điều khoản Google (cấm AI tạo sinh trong ứng dụng hướng tới người dưới 18 tuổi);
            // 2. project Google Cloud đã tắt caching và được miễn ghi log chống lạm dụng (ZeroDataRetentionConfirmed).
            var taleLiveAi = Node.TryGetContext("taleLiveAi") switch
            {
                bool b => b,
                string text => bool.Parse(text),
                _ => false
            };
            if (taleLiveAi)
            {
                apiEnvironment["AI__StorytellingConversation__Enabled"] = "true";
                apiEnvironment["AI__StorytellingIntent__LiveGenerativeAiEnabled"] = "true";
                apiEnvironment["AI__StorytellingIntent__ZeroDataRetentionConfirmed"] = "true";
                apiEnvironment["AI__MediaGeneration__EnableAiIntentFallback"] = "true";
                // Không đặt ThinkingBudget: nó được ưu tiên hơn ThinkingLevel.
                apiEnvironment["AI__StorytellingIntent__Model"] = "gemini-3.5-flash-lite";
                apiEnvironment["AI__StorytellingIntent__ThinkingLevel"] = "MINIMAL";
                apiEnvironment["AI__StorytellingIntent__FallbackLocations__0"] = "us";
                apiEnvironment["AI__StorytellingIntent__FallbackLocations__1"] = "eu";
                apiEnvironment["AI__TTS__StorytellingReplyModel"] = "gemini-3.8-flash-lite-tts";
            }
            else
            {
                // Chỉ dùng cho bước gợi ý dữ kiện của người tạo.
                // gemini-2.5-flash ngừng trên Vertex từ 2026-10-20.
                apiEnvironment["AI__StorytellingIntent__Model"] = "gemini-3.5-flash-lite";
            }
            // Mặc định "global": các model đang dùng (gemini-3.8-flash, gemini-3.1-flash-image) không có ở
            // us-central1 và trả 404 tại đó.
            apiEnvironment["AI__Vertex__Location"] = string.IsNullOrEmpty(vertexLocation) ? "global" : vertexLocation;
            apiSecrets["AI__Vertex__CredentialsJson"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "AiGoogleCredentialsJson");
        }

        var apiContainer = ApiTaskDefinition.AddContainer("ApiContainer", new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromEcrRepository(EcrRepository, "latest"),
            Logging = LogDriver.AwsLogs(new AwsLogDriverProps { StreamPrefix = "api", LogGroup = ApiLogGroup }),
            Environment = apiEnvironment,
            Secrets = apiSecrets,
            // Root Dockerfile's runtime stage already installs curl (confirmed by inspection),
            // so this works without any Dockerfile change.
            HealthCheck = new Amazon.CDK.AWS.ECS.HealthCheck
            {
                Command = new[] { "CMD-SHELL", "curl -f http://localhost:8080/health || exit 1" },
                Interval = Duration.Seconds(30),
                Timeout = Duration.Seconds(5),
                Retries = 3,
                StartPeriod = Duration.Seconds(30)
            }
        });
        apiContainer.AddPortMappings(new PortMapping { ContainerPort = 8080, Protocol = Amazon.CDK.AWS.ECS.Protocol.TCP });

        // Public entry point: a remotely-managed Cloudflare Tunnel whose public hostname (api.taletale.site) routes
        // to http://localhost:8080. cloudflared dials out to Cloudflare, so the task needs no inbound rule and no
        // load balancer, and its changing public IP no longer matters. During a rolling deploy both tasks keep a
        // connector on the same tunnel, so traffic moves over without downtime. The token is the
        // "CloudflareTunnelToken" key of AppSecrets, added by hand like the other REPLACE_ME keys (it is deliberately
        // not in the generated template: changing that template would regenerate the whole secret).
        var tunnelContainer = ApiTaskDefinition.AddContainer("CloudflaredContainer", new ContainerDefinitionOptions
        {
            Image = ContainerImage.FromRegistry(CloudflaredImage),
            // The image's entrypoint is "cloudflared --no-autoupdate"; "tunnel run" reads TUNNEL_TOKEN.
            Command = new[] { "tunnel", "run" },
            // Use HTTP/2 over TCP to avoid tunnel registration failures over QUIC/UDP.
            Environment = new System.Collections.Generic.Dictionary<string, string>
            {
                ["TUNNEL_TRANSPORT_PROTOCOL"] = CloudflaredTransportProtocol
            },
            Logging = LogDriver.AwsLogs(new AwsLogDriverProps { StreamPrefix = "cloudflared", LogGroup = ApiLogGroup }),
            Secrets = new System.Collections.Generic.Dictionary<string, Amazon.CDK.AWS.ECS.Secret>
            {
                ["TUNNEL_TOKEN"] = Amazon.CDK.AWS.ECS.Secret.FromSecretsManager(AppSecrets, "CloudflareTunnelToken")
            },
            Essential = true
        });
        // Register the connector only once the API is healthy; ECS also stops containers in reverse dependency
        // order, so on shutdown cloudflared drains first and the API keeps serving in-flight requests.
        tunnelContainer.AddContainerDependencies(new ContainerDependency
        {
            Container = apiContainer,
            Condition = ContainerDependencyCondition.HEALTHY
        });

        ApiTaskSecurityGroup = new SecurityGroup(this, "ApiTaskSecurityGroup", new SecurityGroupProps
        {
            Vpc = Vpc,
            Description = "Security group for the Core API ECS Fargate task",
            AllowAllOutbound = true
        });
        // No ingress rule at all: traffic arrives through the outbound Cloudflare Tunnel connection, so nothing on
        // the internet (or in the VPC) can reach the task's port 8080 directly. The public IP is only for outbound
        // calls (Cloudflare, ECR/Docker Hub, AI providers), since the VPC has no NAT gateway.

        Database.Connections.AllowFrom(ApiTaskSecurityGroup, Port.Tcp(5432), "Allow ECS API task to reach RDS");

        // Note: deliberately using the L1 CfnOIDCProvider (not the L2 OpenIdConnectProvider) so the
        // synthesized template contains a native AWS::IAM::OIDCProvider resource. In aws-cdk-lib 2.170.0
        // (the version pinned by this project), the L2 construct provisions the provider via a
        // Lambda-backed custom resource (Custom::AWSCDKOpenIdConnectProvider) instead of the native
        // CloudFormation resource type, which the test for this task asserts on directly.
        // ThumbprintList is intentionally omitted: it is optional on AWS::IAM::OIDCProvider, and when
        // omitted, IAM automatically retrieves and uses the correct thumbprint from the provider's TLS
        // certificate chain — avoiding a hardcoded value that could be malformed or go stale.
        var githubOidcProvider = new CfnOIDCProvider(this, "GitHubOidcProvider", new CfnOIDCProviderProps
        {
            Url = "https://token.actions.githubusercontent.com",
            ClientIdList = new[] { "sts.amazonaws.com" }
        });

        const string githubRepoOwner = "FA26SE142-GFA26SE04-AI-Storytelling"; // confirmed via `git remote -v` (origin)
        const string githubRepoName = "AI_Storytelling_Backend";
        const string githubRepo = $"{githubRepoOwner}/{githubRepoName}";

        CiRole = new Role(this, "GitHubActionsCiRole", new RoleProps
        {
            RoleName = "storyplatform-core-api-ci",
            AssumedBy = new WebIdentityPrincipal(githubOidcProvider.Ref, new System.Collections.Generic.Dictionary<string, object>
            {
                ["StringEquals"] = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["token.actions.githubusercontent.com:aud"] = "sts.amazonaws.com"
                },
                ["StringLike"] = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["token.actions.githubusercontent.com:sub"] = new[]
                    {
                        $"repo:{githubRepo}:ref:refs/heads/dev",
                        $"repo:{githubRepo}:ref:refs/heads/main",
                        // GitHub emits an immutable-ID-qualified subject (owner@ownerId/repo@repoId)
                        // instead of the plain owner/repo form once an org or repo has been renamed;
                        // match both so CI keeps working (confirmed via CloudTrail on the live AccessDenied).
                        $"repo:{githubRepoOwner}@*/{githubRepoName}@*:ref:refs/heads/dev",
                        $"repo:{githubRepoOwner}@*/{githubRepoName}@*:ref:refs/heads/main"
                    }
                }
            })
        });

        EcrRepository.GrantPullPush(CiRole);

        new CfnOutput(this, "CiRoleArnOutput", new CfnOutputProps
        {
            Value = CiRole.RoleArn,
            Description = "Paste this ARN into the GitHub Actions workflow's role-to-assume input"
        });

        var includeEcsServiceContext = Node.TryGetContext("includeEcsService");
        var includeEcsService = includeEcsServiceContext switch
        {
            bool b => b,
            string s => bool.Parse(s),
            _ => false
        };

        if (includeEcsService)
        {
            ApiService = new FargateService(this, "ApiService", new FargateServiceProps
            {
                Cluster = Cluster,
                TaskDefinition = ApiTaskDefinition,
                ServiceName = "storyplatform-core-api-svc",
                DesiredCount = 1,
                AssignPublicIp = true,
                VpcSubnets = new SubnetSelection { SubnetType = SubnetType.PUBLIC },
                SecurityGroups = new[] { ApiTaskSecurityGroup },
                // Pin explicitly rather than rely on aws-cdk-lib's own default (documented as 50%
                // for a non-daemon service, which varies by CDK version). At DesiredCount = 1, a
                // 50% floor rounds down to 0 healthy tasks required, which would let ECS stop the
                // old (healthy) task before the new one passes its health check. 100/200 keeps the
                // previous task running until the new one is healthy (see design spec §9).
                MinHealthyPercent = 100,
                MaxHealthyPercent = 200,
                // A deployment whose tasks keep failing (e.g. a crash at startup) is stopped and rolled back to
                // the last working task set instead of restarting forever. The deploy workflow then fails,
                // because it checks that its own deployment - not the rollback - completed.
                CircuitBreaker = new DeploymentCircuitBreaker { Enable = true, Rollback = true }
            });

            // Alarm when the API has no running task for 5 minutes. ECS publishes CPUUtilization once a
            // minute per running service, so a SampleCount below 1 - or no data at all, which is what zero
            // tasks produce - means nothing is serving. Uses the free AWS/ECS metric, no Container Insights.
            // The e-mail subscription is added outside CDK (see RUNBOOK) so no address lives in the repo.
            var alarmTopic = new Topic(this, "ApiAlarmTopic", new TopicProps
            {
                TopicName = "storyplatform-core-api-alarms",
                DisplayName = "StoryPlatform Core API alarms"
            });
            var noRunningTaskAlarm = new Alarm(this, "ApiNoRunningTaskAlarm", new AlarmProps
            {
                AlarmName = "storyplatform-core-api-no-running-task",
                AlarmDescription = "Core API has had no running ECS task for 5 minutes (crash loop, failed deploy, or desired count 0).",
                Metric = ApiService.MetricCpuUtilization(new MetricOptions
                {
                    Period = Duration.Minutes(1),
                    Statistic = "SampleCount"
                }),
                Threshold = 1,
                ComparisonOperator = ComparisonOperator.LESS_THAN_THRESHOLD,
                EvaluationPeriods = 5,
                DatapointsToAlarm = 5,
                TreatMissingData = TreatMissingData.BREACHING
            });
            noRunningTaskAlarm.AddAlarmAction(new SnsAction(alarmTopic));
            noRunningTaskAlarm.AddOkAction(new SnsAction(alarmTopic));

            new CfnOutput(this, "ApiAlarmTopicArnOutput", new CfnOutputProps
            {
                Value = alarmTopic.TopicArn,
                Description = "Subscribe an e-mail to this topic (aws sns subscribe) to receive API alarms"
            });

            new CfnOutput(this, "EcsClusterNameOutput", new CfnOutputProps
            {
                Value = Cluster.ClusterName,
                Description = "Paste this into deploy-core-api.yml's ECS_CLUSTER env var"
            });

            new CfnOutput(this, "EcsServiceNameOutput", new CfnOutputProps
            {
                Value = ApiService.ServiceName,
                Description = "Paste this into deploy-core-api.yml's ECS_SERVICE env var"
            });

            CiRole.AddToPolicy(new PolicyStatement(new PolicyStatementProps
            {
                Effect = Effect.ALLOW,
                Actions = new[] { "ecs:UpdateService", "ecs:DescribeServices" },
                Resources = new[] { ApiService.ServiceArn }
            }));
        }
    }
}
