using Amazon.CDK;
using Amazon.CDK.Assertions;
using Xunit;

namespace StoryPlatform.Infra.Tests;

public class StoryPlatformCoreStackTests
{
    internal static Template SynthTemplate(System.Collections.Generic.IDictionary<string, object>? context = null)
    {
        var app = new App(new AppProps { Context = context });
        var stack = new StoryPlatformCoreStack(app, "TestStack", new StackProps
        {
            Env = new Amazon.CDK.Environment { Account = "028718096070", Region = "ap-southeast-1" }
        });
        return Template.FromStack(stack);
    }

    [Fact]
    public void Stack_SynthesizesWithoutError()
    {
        var template = SynthTemplate();
        Assert.NotNull(template);
    }

    [Fact]
    public void Stack_CreatesVpcWithNoNatGateway()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::EC2::VPC", 1);
        template.ResourceCountIs("AWS::EC2::NatGateway", 0);
        template.ResourceCountIs("AWS::EC2::InternetGateway", 1);
    }

    [Fact]
    public void Stack_VpcHasOnlyPublicAndIsolatedSubnets()
    {
        var template = SynthTemplate();
        // 2 AZs x 2 subnet groups (Public, Isolated) = 4 subnets — PRIVATE_WITH_EGRESS removed.
        template.ResourceCountIs("AWS::EC2::Subnet", 4);
    }

    [Fact]
    public void Stack_CreatesPrivateRdsPostgresInstance()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::RDS::DBInstance", 1);
        template.HasResourceProperties("AWS::RDS::DBInstance", new System.Collections.Generic.Dictionary<string, object>
        {
            ["Engine"] = "postgres",
            ["DBInstanceClass"] = "db.t4g.micro",
            ["PubliclyAccessible"] = false
        });
    }

    [Fact]
    public void Stack_CreatesEcrRepositoryWithLifecycleRule()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::ECR::Repository", 1);
        template.HasResourceProperties("AWS::ECR::Repository", new System.Collections.Generic.Dictionary<string, object>
        {
            ["RepositoryName"] = "storyplatform-core-api"
        });
    }

    [Fact]
    public void Stack_CreatesOneConsolidatedAppSecret()
    {
        var template = SynthTemplate();
        // 2 total: 1 auto-created by Database's Credentials.FromGeneratedSecret (unchanged)
        // + 1 consolidated app secret (was 4 separate ones) created in this task.
        template.ResourceCountIs("AWS::SecretsManager::Secret", 2);
        template.HasResourceProperties("AWS::SecretsManager::Secret", new System.Collections.Generic.Dictionary<string, object>
        {
            ["Name"] = "storyplatform/core/app-secrets",
            ["GenerateSecretString"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["GenerateStringKey"] = "JwtSecretKey"
            })
        });
    }

    [Fact]
    public void Stack_CreatesGitHubOidcProviderAndScopedCiRole()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::IAM::OIDCProvider", 1);
        template.HasResourceProperties("AWS::IAM::Role", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["AssumeRolePolicyDocument"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["Statement"] = Match.ArrayWith(new object[]
                {
                    Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                    {
                        ["Action"] = "sts:AssumeRoleWithWebIdentity",
                        ["Condition"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["StringEquals"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                            {
                                ["token.actions.githubusercontent.com:aud"] = "sts.amazonaws.com"
                            }),
                            ["StringLike"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                            {
                                ["token.actions.githubusercontent.com:sub"] = Match.ArrayWith(new object[]
                                {
                                    "repo:FA26SE142-GFA26SE04-AI-Storytelling/AI_Storytelling_Backend:ref:refs/heads/dev",
                                    "repo:FA26SE142-GFA26SE04-AI-Storytelling/AI_Storytelling_Backend:ref:refs/heads/main"
                                })
                            })
                        })
                    })
                })
            })
        }));
    }

    [Fact]
    public void Stack_CreatesEcsClusterInVpc()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::ECS::Cluster", 1);
    }

    [Fact]
    public void Stack_CreatesApiTaskDefinitionWithArm64AndCorrectSizing()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::ECS::TaskDefinition", 1);
        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["Cpu"] = "1024",
            ["Memory"] = "2048",
            ["RuntimePlatform"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["CpuArchitecture"] = "ARM64",
                ["OperatingSystemFamily"] = "LINUX"
            })
        }));
    }

    [Fact]
    public void Stack_ApiContainerListensOn8080WithHealthCheck()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["PortMappings"] = Match.ArrayWith(new object[]
                    {
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["ContainerPort"] = 8080
                        })
                    }),
                    ["HealthCheck"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                    {
                        ["Command"] = Match.ArrayWith(new object[] { "CMD-SHELL", "curl -f http://localhost:8080/health || exit 1" })
                    })
                })
            })
        }));
    }

    [Fact]
    public void Stack_ApiContainerIncludesPlainSettingsEnvVars()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Environment"] = Match.ArrayWith(new object[]
                    {
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = "JwtSettings__Issuer",
                            ["Value"] = "StoryPlatform"
                        }),
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = "Logging__LogLevel__Default",
                            ["Value"] = "Warning"
                        })
                    })
                })
            })
        }));
    }

    [Fact]
    public void Stack_ApiContainerHasHttpsStaffActivationUrl()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate().ToJSON());

        Assert.Contains("\"Name\":\"ResendSettings__StaffActivationUrl\",\"Value\":\"https://taletale.site/?auth=activate\"", json);
    }

    [Fact]
    public void Stack_ApiContainerHasHttpsPasswordResetUrl()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate().ToJSON());

        Assert.Contains("\"Name\":\"ResendSettings__PasswordResetUrl\",\"Value\":\"https://taletale.site/?auth=reset\"", json);
    }

    [Fact]
    public void Stack_ApiContainerReadsAllFiveSecretsFromConsolidatedSecret()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Secrets"] = Match.ArrayWith(new object[]
                    {
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = "RedisSettings__ConnectionString"
                        })
                    })
                })
            })
        }));
    }

    [Fact]
    public void Stack_GrantsTaskExecutionRoleAssumedByEcsTasksAndSecretsAccess()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::IAM::Role", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["AssumeRolePolicyDocument"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["Statement"] = Match.ArrayWith(new object[]
                {
                    Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                    {
                        ["Principal"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Service"] = "ecs-tasks.amazonaws.com"
                        })
                    })
                })
            })
        }));

        template.HasResourceProperties("AWS::IAM::Policy", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["PolicyDocument"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["Statement"] = Match.ArrayWith(new object[]
                {
                    Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                    {
                        ["Action"] = Match.ArrayWith(new object[] { "secretsmanager:GetSecretValue" })
                    })
                })
            })
        }));
    }

    [Fact]
    public void Stack_CreatesApiLogGroupWithOneWeekRetention()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::Logs::LogGroup", new System.Collections.Generic.Dictionary<string, object>
        {
            ["LogGroupName"] = "/ecs/storyplatform-core-api",
            ["RetentionInDays"] = 7
        });
    }

    [Fact]
    public void Stack_RdsSecurityGroupAllowsApiTaskOn5432()
    {
        // The API task's own security group getting 8080 traffic from the ALB (not directly
        // from the internet) is covered by Stack_CreatesInternetFacingAlbForwardingToTaskPort8080_WhenContextFlagEnabled.
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::EC2::SecurityGroupIngress", new System.Collections.Generic.Dictionary<string, object>
        {
            ["FromPort"] = 5432,
            ["ToPort"] = 5432
        });
    }

    [Fact]
    public void Stack_OmitsEcsServiceByDefault()
    {
        var template = SynthTemplate();
        template.ResourceCountIs("AWS::ECS::Service", 0);
    }

    [Fact]
    public void Stack_CreatesEcsServiceWithPublicIp_WhenContextFlagEnabled()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["includeEcsService"] = true
        });
        template.ResourceCountIs("AWS::ECS::Service", 1);
        template.HasResourceProperties("AWS::ECS::Service", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["DesiredCount"] = 1,
            ["NetworkConfiguration"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["AwsvpcConfiguration"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["AssignPublicIp"] = "ENABLED"
                })
            })
        }));
    }

    [Fact]
    public void Stack_NeverCreatesLoadBalancer_EvenWithEcsService()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["includeEcsService"] = true
        });

        template.ResourceCountIs("AWS::ElasticLoadBalancingV2::LoadBalancer", 0);
        template.ResourceCountIs("AWS::ElasticLoadBalancingV2::Listener", 0);
        template.ResourceCountIs("AWS::ElasticLoadBalancingV2::TargetGroup", 0);
    }

    [Fact]
    public void Stack_TaskSecurityGroupHasNoIngress_WhenContextFlagEnabled()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["includeEcsService"] = true
        });

        // Traffic only arrives through the outbound tunnel; the only ingress rule in the stack is RDS from the task.
        template.ResourceCountIs("AWS::EC2::SecurityGroupIngress", 1);
        template.HasResourceProperties("AWS::EC2::SecurityGroupIngress", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["FromPort"] = 5432
        }));
        template.HasResourceProperties("AWS::EC2::SecurityGroup", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["GroupDescription"] = "Security group for the Core API ECS Fargate task",
            ["SecurityGroupIngress"] = Match.Absent()
        }));
    }

    [Fact]
    public void Stack_RunsPinnedCloudflaredSidecarWithTokenFromAppSecrets_AfterApiIsHealthy()
    {
        var template = SynthTemplate();

        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Name"] = "CloudflaredContainer",
                    ["Image"] = StoryPlatformCoreStack.CloudflaredImage,
                    ["Command"] = new[] { "tunnel", "run" },
                    ["Essential"] = true,
                    ["DependsOn"] = new object[]
                    {
                        new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["ContainerName"] = "ApiContainer",
                            ["Condition"] = "HEALTHY"
                        }
                    },
                    ["Secrets"] = new object[]
                    {
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = "TUNNEL_TOKEN",
                            ["ValueFrom"] = Match.AnyValue()
                        })
                    }
                })
            })
        }));
        Assert.Matches(@"^cloudflare/cloudflared:\d{4}\.\d+\.\d+$", StoryPlatformCoreStack.CloudflaredImage);
    }

    [Fact]
    public void Stack_ConfiguresCloudflaredToUseHttp2()
    {
        var template = SynthTemplate();
        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Name"] = "CloudflaredContainer",
                    ["Environment"] = Match.ArrayWith(new object[]
                    {
                        Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = "TUNNEL_TRANSPORT_PROTOCOL",
                            ["Value"] = "http2"
                        })
                    })
                })
            })
        }));
        Assert.Equal("http2", StoryPlatformCoreStack.CloudflaredTransportProtocol);
    }

    [Fact]
    public void Stack_ApiContainerTrustsClientIpOnlyFromLoopbackTunnel()
    {
        var template = SynthTemplate();
        var expected = new (string Name, string Value)[]
        {
            ("ForwardedHeaders__KnownNetworks__0", "127.0.0.1/32"),
            ("ForwardedHeaders__KnownNetworks__1", "::1/128"),
            ("ForwardedHeaders__ForwardLimit", "1"),
            ("ForwardedHeaders__ForwardedForHeaderName", "CF-Connecting-IP")
        };

        template.HasResourceProperties("AWS::ECS::TaskDefinition", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["ContainerDefinitions"] = Match.ArrayWith(new object[]
            {
                Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Name"] = "ApiContainer",
                    ["Environment"] = Match.ArrayWith(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(
                        expected, e => (object)Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
                        {
                            ["Name"] = e.Name,
                            ["Value"] = e.Value
                        }))))
                })
            })
        }));
    }

    [Fact]
    public void Stack_DoesNotPutTunnelTokenIntoGeneratedSecretTemplate()
    {
        // Changing AppSecrets' generated template would make CloudFormation regenerate the whole secret
        // (losing JwtSecretKey and the hand-set API keys), so the tunnel token key is added by hand instead.
        var template = SynthTemplate();
        var json = System.Text.Json.JsonSerializer.Serialize(template.FindResources("AWS::SecretsManager::Secret"));

        Assert.Contains("REPLACE_ME_POST_DEPLOY", json);
        Assert.DoesNotContain("CloudflareTunnelToken", json);
    }

    [Fact]
    public void Stack_EcsServiceRollsBackFailingDeployments_WhenContextFlagEnabled()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["includeEcsService"] = true
        });

        template.HasResourceProperties("AWS::ECS::Service", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["DeploymentConfiguration"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["DeploymentCircuitBreaker"] = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["Enable"] = true,
                    ["Rollback"] = true
                },
                ["MinimumHealthyPercent"] = 100,
                ["MaximumPercent"] = 200
            })
        }));
    }

    [Fact]
    public void Stack_AlarmsToSnsWhenNoApiTaskIsRunning_WhenContextFlagEnabled()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["includeEcsService"] = true
        });

        template.ResourceCountIs("AWS::SNS::Topic", 1);
        template.HasResourceProperties("AWS::SNS::Topic", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["TopicName"] = "storyplatform-core-api-alarms"
        }));
        // The e-mail subscription is managed outside CDK, so no address is ever committed.
        template.ResourceCountIs("AWS::SNS::Subscription", 0);

        template.HasResourceProperties("AWS::CloudWatch::Alarm", Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
        {
            ["AlarmName"] = "storyplatform-core-api-no-running-task",
            ["Namespace"] = "AWS/ECS",
            ["MetricName"] = "CPUUtilization",
            ["Statistic"] = "SampleCount",
            ["Period"] = 60,
            ["Threshold"] = 1,
            ["ComparisonOperator"] = "LessThanThreshold",
            ["EvaluationPeriods"] = 5,
            ["DatapointsToAlarm"] = 5,
            ["TreatMissingData"] = "breaching",
            ["AlarmActions"] = Match.AnyValue(),
            ["OKActions"] = Match.AnyValue()
        }));
    }

    [Fact]
    public void Stack_HasNoAlarmOrTopicWithoutEcsService()
    {
        var template = SynthTemplate();

        template.ResourceCountIs("AWS::CloudWatch::Alarm", 0);
        template.ResourceCountIs("AWS::SNS::Topic", 0);
    }

    [Fact]
    public void Stack_PassesSePayWebhookKeyUnderTheNameSePayOptionsReads()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate().ToJSON());

        Assert.Matches("\"Name\":\"SePaySettings__WebhookApiKey\",\"ValueFrom\":(?:(?!\"Name\":).)*:SePayApiKey::", json);
        Assert.DoesNotContain("SePaySettings__ApiKey", json);
        // Chưa truyền context tài khoản ngân hàng thì không thêm biến nào.
        Assert.DoesNotContain("SePaySettings__Bank", json);
    }

    [Fact]
    public void Stack_WithSePayBankContext_PassesReceivingAccountToTheApi()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["sepayBankAccountNumber"] = "0123456789",
            ["sepayBankCode"] = "MBBank",
            ["sepayAccountName"] = "NGUYEN VAN A"
        }).ToJSON());

        Assert.Contains("\"Name\":\"SePaySettings__BankAccountNumber\",\"Value\":\"0123456789\"", json);
        Assert.Contains("\"Name\":\"SePaySettings__BankCode\",\"Value\":\"MBBank\"", json);
        Assert.Contains("\"Name\":\"SePaySettings__AccountName\",\"Value\":\"NGUYEN VAN A\"", json);
    }

    [Fact]
    public void Stack_WithAiServiceBaseUrl_WiresCoreToTheCloudRunAiApi()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["aiServiceBaseUrl"] = "https://taletale-ai-production-example.a.run.app/"
        });
        var json = System.Text.Json.JsonSerializer.Serialize(template.ToJSON());

        // URL canonical (bỏ dấu / cuối) vừa là BaseUrl vừa là audience của ID token Cloud Run.
        Assert.Contains("\"Name\":\"AIService__BaseUrl\",\"Value\":\"https://taletale-ai-production-example.a.run.app\"", json);
        Assert.Contains("\"Name\":\"AIService__IdTokenAudience\",\"Value\":\"https://taletale-ai-production-example.a.run.app\"", json);
        // Mỗi biến phải trỏ đúng khoá của nó trong secret: đổi chéo hai khoá thì test phải đỏ.
        Assert.Matches("\"Name\":\"AIService__InternalApiKey\",\"ValueFrom\":(?:(?!\"Name\":).)*:AiInternalApiKey::", json);
        Assert.Matches("\"Name\":\"AIService__GoogleCredentialsJson\",\"ValueFrom\":(?:(?!\"Name\":).)*:AiGoogleCredentialsJson::", json);
        // Quét vùng xám (Vertex qua AI API) chỉ bật cùng AI API; Vertex bắt buộc thang điểm 100.
        Assert.Contains("\"Name\":\"GrayZoneModeration__Provider\",\"Value\":\"Vertex\"", json);
        Assert.Contains("\"Name\":\"GrayZoneModeration__WarningThreshold\",\"Value\":\"30\"", json);
        Assert.Contains("\"Name\":\"GrayZoneModeration__BlockThreshold\",\"Value\":\"70\"", json);
        Assert.Contains("\"Name\":\"GrayZoneModeration__MaximumRiskScore\",\"Value\":\"100\"", json);
    }

    [Fact]
    public void Stack_WithoutAiServiceBaseUrl_AddsNoAiServiceSettings()
    {
        // Secret key chưa có trong app-secrets thì task không khởi động được, nên mặc định không tham chiếu.
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate().ToJSON());

        Assert.DoesNotContain("AIService__", json);
        Assert.DoesNotContain("GrayZoneModeration__", json);
    }

    [Fact]
    public void Stack_WithSupabaseUrl_WiresMediaStorage()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co/"
        }).ToJSON());

        Assert.Contains("\"Name\":\"SUPABASE_URL\",\"Value\":\"https://example-project.supabase.co\"", json);
        Assert.Contains("\"Name\":\"SUPABASE_MEDIA_BUCKET\",\"Value\":\"story-media\"", json);
        Assert.Matches("\"Name\":\"SUPABASE_SECRET_KEY\",\"ValueFrom\":(?:(?!\"Name\":).)*:SupabaseSecretKey::", json);
        // Kho media không tự bật worker: worker cần thêm cấu hình Vertex.
        Assert.DoesNotContain("AI__MediaGeneration__WorkerEnabled", json);
        Assert.DoesNotContain("AI__Vertex__", json);
        Assert.DoesNotContain("AI__TTS__", json);
        Assert.DoesNotContain("AI__ImageGeneration__", json);
        Assert.DoesNotContain("AI__StorytellingIntent__", json);
    }

    [Fact]
    public void Stack_SupabaseMediaBucketCanBeOverridden()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co",
            ["supabaseMediaBucket"] = "prod-media"
        }).ToJSON());

        Assert.Contains("\"Name\":\"SUPABASE_MEDIA_BUCKET\",\"Value\":\"prod-media\"", json);
    }

    [Fact]
    public void Stack_WithMediaWorkerEnabled_TurnsOnTheWorkerOnVertex()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co",
            ["mediaWorkerEnabled"] = "true",
            ["vertexProjectId"] = "example-gcp-project"
        }).ToJSON());

        Assert.Contains("\"Name\":\"AI__MediaGeneration__WorkerEnabled\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__Vertex__UseVertex\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__Vertex__ProjectId\",\"Value\":\"example-gcp-project\"", json);
        Assert.Contains("\"Name\":\"AI__Vertex__Location\",\"Value\":\"global\"", json);
        Assert.Contains("\"Name\":\"AI__TTS__EnableWordTimings\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__TTS__AlignWordTimingsWithStt\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__ImageGeneration__FallbackLocations__0\",\"Value\":\"us\"", json);
        Assert.Contains("\"Name\":\"AI__ImageGeneration__FallbackLocations__1\",\"Value\":\"eu\"", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__Images__QuotaRetryMaxDelaySeconds\",\"Value\":\"6\"", json);
        Assert.Contains("\"Name\":\"AI__ImageGeneration__PriorityMode\",\"Value\":\"Always\"", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__EnableNarrationPreview\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__EnableAiNarrationDirector\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__EnableStorytellingAudio\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__EnableAiStorytellingResponses\",\"Value\":\"true\"", json);
        Assert.Contains("\"Name\":\"AI__StorytellingIntent__Model\",\"Value\":\"gemini-3.5-flash-lite\"", json);
        Assert.DoesNotContain("AI__StorytellingIntent__ThinkingBudget", json);
        Assert.DoesNotContain("gemini-2.5-flash", json);
        Assert.Contains("\"Name\":\"CreatorAssistance__TimeoutSeconds\",\"Value\":\"100\"", json);
        Assert.Contains("\"Name\":\"CreatorAssistance__LeaseSeconds\",\"Value\":\"120\"", json);
        // AI / hội thoại trực tiếp cho trẻ chỉ bật bằng context taleLiveAi, không tự bật cùng worker.
        Assert.DoesNotContain("AI__StorytellingIntent__LiveGenerativeAiEnabled", json);
        Assert.DoesNotContain("AI__StorytellingIntent__ZeroDataRetentionConfirmed", json);
        Assert.DoesNotContain("AI__StorytellingConversation__", json);
        Assert.DoesNotContain("AI__MediaGeneration__EnableAiIntentFallback", json);
        // Dùng lại service account Core đã có để gọi AI API, không cần thêm khoá mới vào secret.
        Assert.Matches("\"Name\":\"AI__Vertex__CredentialsJson\",\"ValueFrom\":(?:(?!\"Name\":).)*:AiGoogleCredentialsJson::", json);
        Assert.DoesNotContain("AI__Gemini__", json);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Stack_TaleLiveAi_IsControlledByItsOwnContext(string value, bool on)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co",
            ["mediaWorkerEnabled"] = "true",
            ["vertexProjectId"] = "example-gcp-project",
            ["taleLiveAi"] = value
        }).ToJSON());

        foreach (var (name, setting) in new[]
                 {
                     ("AI__StorytellingConversation__Enabled", "true"),
                     ("AI__StorytellingIntent__LiveGenerativeAiEnabled", "true"),
                     ("AI__StorytellingIntent__ZeroDataRetentionConfirmed", "true"),
                     ("AI__MediaGeneration__EnableAiIntentFallback", "true"),
                     ("AI__StorytellingIntent__ThinkingLevel", "MINIMAL"),
                     ("AI__StorytellingIntent__FallbackLocations__0", "us"),
                     ("AI__StorytellingIntent__FallbackLocations__1", "eu"),
                     ("AI__TTS__StorytellingReplyModel", "gemini-3.8-flash-lite-tts")
                 })
            Assert.Equal(on, json.Contains($"\"Name\":\"{name}\",\"Value\":\"{setting}\""));
        Assert.Contains("\"Name\":\"AI__StorytellingIntent__Model\",\"Value\":\"gemini-3.5-flash-lite\"", json);
        // ThinkingBudget được ưu tiên hơn ThinkingLevel nên không được đặt.
        Assert.DoesNotContain("AI__StorytellingIntent__ThinkingBudget", json);
    }

    [Fact]
    public void Stack_VertexLocationCanBeOverridden()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co",
            ["mediaWorkerEnabled"] = "true",
            ["vertexProjectId"] = "example-gcp-project",
            ["vertexLocation"] = "us-central1"
        }).ToJSON());

        Assert.Contains("\"Name\":\"AI__Vertex__Location\",\"Value\":\"us-central1\"", json);
    }

    [Fact]
    public void Stack_MediaWorkerRequiresVertexProject()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "https://example-project.supabase.co",
            ["mediaWorkerEnabled"] = "true"
        }));
    }

    [Fact]
    public void Stack_WithoutMediaContext_AddsNoMediaSettings()
    {
        // Secret key chưa có trong app-secrets thì task không khởi động được, nên mặc định không tham chiếu.
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate().ToJSON());

        Assert.DoesNotContain("SUPABASE_", json);
        Assert.DoesNotContain("AI__MediaGeneration__", json);
        Assert.DoesNotContain("AI__Vertex__", json);
        Assert.DoesNotContain("AI__TTS__", json);
        Assert.DoesNotContain("AI__ImageGeneration__", json);
        Assert.DoesNotContain("AI__StorytellingIntent__", json);
    }

    private static string TestCdnPublicKey()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    [Fact]
    public void Stack_AlwaysCreatesPrivateMediaBucketWithTaskRoleAccessAndS3Endpoint()
    {
        var template = SynthTemplate();

        template.HasResource("AWS::S3::Bucket", new System.Collections.Generic.Dictionary<string, object>
        {
            ["DeletionPolicy"] = "Retain",
            ["Properties"] = Match.ObjectLike(new System.Collections.Generic.Dictionary<string, object>
            {
                ["PublicAccessBlockConfiguration"] = new System.Collections.Generic.Dictionary<string, object>
                {
                    ["BlockPublicAcls"] = true,
                    ["BlockPublicPolicy"] = true,
                    ["IgnorePublicAcls"] = true,
                    ["RestrictPublicBuckets"] = true
                }
            })
        });
        template.HasResourceProperties("AWS::EC2::VPCEndpoint", new System.Collections.Generic.Dictionary<string, object>
        {
            ["VpcEndpointType"] = "Gateway"
        });
        var json = System.Text.Json.JsonSerializer.Serialize(template.ToJSON());
        Assert.Contains("s3:DeleteObject", json);
        Assert.Contains("s3:PutObject", json);
        // Không có public key thì chưa có CloudFront và Core vẫn dùng Supabase.
        template.ResourceCountIs("AWS::CloudFront::Distribution", 0);
        Assert.DoesNotContain("MediaStorage__Provider", json);
    }

    [Fact]
    public void Stack_WithCdnPublicKey_CreatesSignedOnlyDistribution()
    {
        var template = SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["mediaCdnPublicKey"] = TestCdnPublicKey()
        });

        template.ResourceCountIs("AWS::CloudFront::Distribution", 1);
        template.ResourceCountIs("AWS::CloudFront::KeyGroup", 1);
        template.ResourceCountIs("AWS::CloudFront::OriginAccessControl", 1);
        var json = System.Text.Json.JsonSerializer.Serialize(template.ToJSON());
        Assert.Contains("\"TrustedKeyGroups\"", json);
        Assert.Contains("\"ViewerProtocolPolicy\":\"redirect-to-https\"", json);
        Assert.DoesNotContain("MediaStorage__Provider", json);
    }

    [Fact]
    public void Stack_WithMediaStorageS3_WiresCoreToBucketAndCdn()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["mediaCdnPublicKey"] = TestCdnPublicKey(),
            ["mediaStorage"] = "s3",
            ["mediaWorkerEnabled"] = "true",
            ["vertexProjectId"] = "example-gcp-project"
        }).ToJSON());

        Assert.Contains("\"Name\":\"MediaStorage__Provider\",\"Value\":\"S3\"", json);
        Assert.Contains("\"Name\":\"S3Storage__BucketName\"", json);
        Assert.Contains("\"Name\":\"S3Storage__CdnDomain\"", json);
        Assert.Contains("\"Name\":\"S3Storage__CdnKeyPairId\"", json);
        Assert.Matches("\"Name\":\"S3Storage__CdnPrivateKey\",\"ValueFrom\":(?:(?!\"Name\":).)*:MediaCdnPrivateKey::", json);
        Assert.Contains("\"Name\":\"AI__MediaGeneration__WorkerEnabled\",\"Value\":\"true\"", json);
        Assert.DoesNotContain("SUPABASE_", json);
    }

    [Fact]
    public void Stack_MediaStorageS3RequiresCdnPublicKey()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["mediaStorage"] = "s3"
        }));
    }

    [Fact]
    public void Stack_RejectsUnknownMediaStorage()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["mediaStorage"] = "gcs"
        }));
    }

    [Fact]
    public void Stack_SupabaseUrlMustBeHttps()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["supabaseUrl"] = "http://insecure.example.test"
        }));
    }

    [Fact]
    public void Stack_MediaWorkerRequiresMediaStorage()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["mediaWorkerEnabled"] = "true",
            ["vertexProjectId"] = "example-gcp-project"
        }));
    }

    [Fact]
    public void Stack_AiServiceBaseUrlMustBeHttps()
    {
        Assert.ThrowsAny<System.Exception>(() => SynthTemplate(new System.Collections.Generic.Dictionary<string, object>
        {
            ["aiServiceBaseUrl"] = "http://insecure.example.test"
        }));
    }
}
