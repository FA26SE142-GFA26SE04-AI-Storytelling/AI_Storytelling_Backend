# StoryPlatform Core API — CDK Operational Runbook

Quick reference for operating the `StoryPlatformCoreStack` (account `028718096070`,
region `ap-southeast-1`, AWS CLI profile `storyplatform`). For full design rationale
see `docs/superpowers/specs/2026-09-19-aws-core-api-deployment-design.md` and
`docs/superpowers/plans/2026-09-19-aws-core-api-deployment.md` (Task 13).

## Two-phase deploy (why it exists)

**Before merging this branch to `dev`/`main`:** the two-phase `cdk deploy` sequence below must be
run manually at least once, through phase 2 (`includeEcsService=true`), before the merge lands.
`.github/workflows/deploy-core-api.yml` triggers on any push touching `infra/aws-cdk/**` but only
calls `aws ecs update-service`/`aws ecs wait services-stable` — it never runs `cdk deploy`. Until
phase 2 has been run by hand, there is no ECS cluster, no ECS service, and the CI role doesn't even
have `ecs:UpdateService` permission (that IAM grant only exists inside the `includeEcsService`
gate), so the first CI run after merge will fail with nothing to deploy to.

The ECS `FargateService` references an image tag (`storyplatform-core-api:latest`) in
the stack's own ECR repository. On a **brand-new** stack that repo is empty — no image
has ever been pushed — so the ECS Service is gated behind the `includeEcsService`
context flag (default `false` in `StoryPlatformCoreStack.cs`), the same two-phase
pattern the old App Runner setup used.

**First-time bootstrap, from `infra/aws-cdk/`:**

```bash
cdk bootstrap aws://028718096070/ap-southeast-1 --profile storyplatform

# Phase 1: VPC, RDS, ECR, Secrets, IAM, OIDC, ECS cluster/task definition — no running service yet
cdk deploy --profile storyplatform --require-approval broadening

# Push the first image, built for ARM64 (matches the task definition's RuntimePlatform)
aws ecr get-login-password --region ap-southeast-1 --profile storyplatform | \
  docker login --username AWS --password-stdin 028718096070.dkr.ecr.ap-southeast-1.amazonaws.com
docker buildx build --platform linux/arm64 --file Dockerfile --target core-api \
  --tag 028718096070.dkr.ecr.ap-southeast-1.amazonaws.com/storyplatform-core-api:latest \
  --push .

# Phase 2: add the ECS Service now that a real image exists
cdk deploy --profile storyplatform --context includeEcsService=true --require-approval broadening
```

After phase 2 succeeds, the flag is persisted in `cdk.json` (`"includeEcsService": true`)
so future `cdk deploy` runs (CI or manual) don't need the `--context` flag and won't
accidentally omit — and thereby delete — the running ECS Service.

## CI/CD deploy flow (as of 2026-09-22)

Every push to `dev` or `main` touching `src/Core/**`, `src/Shared/**`, `Dockerfile`, or the workflow
file itself runs `.github/workflows/deploy-core-api.yml`:

1. **`test` job** — `dotnet build`/`dotnet test` on `StoryPlatform.sln`, plus a separate
   `dotnet test` run against `infra/aws-cdk/test/StoryPlatform.Infra.Tests.csproj` (the CDK stack
   is not part of the main solution, so it needs its own step). A failing test stops the pipeline
   here; nothing is built or deployed.
2. **`build-and-push` job** (`needs: test`) — builds the image from the root `Dockerfile`
   (`--target core-api`) **for `linux/arm64`** via `docker buildx` (cross-compiled on the
   GitHub-hosted x86 runner, via `docker/setup-qemu-action`), pushes `:sha` and `:latest` to ECR,
   then explicitly calls `aws ecs update-service --force-new-deployment` (re-pulls `:latest` even
   though the task definition's image reference string doesn't change) and records the ID of the
   deployment it started. It then **follows that deployment ID until ECS settles it** (every 15 s, up to
   15 minutes): it must stay `PRIMARY` and reach `COMPLETED` with at least one running task; `FAILED`, a
   rollback or a replacement fails the job. Finally it checks that
   `https://api.taletale.site/health` returns 200 through the Cloudflare Tunnel. On failure it prints
   the latest ECS service events.

   `services-stable` on its own is not proof of a good deploy: it also returns after ECS has rolled a
   failed deployment back, or when the service has settled on zero running tasks, and it can return a few
   seconds before `rolloutState` becomes `COMPLETED` (the first run of the stricter check on 2026-10-31
   failed on exactly that, although the deploy was fine). Until 2026-10-31 the
   workflow stopped there, so every deploy between 2026-10-16 and 2026-10-31 reported success while
   production was down. The service's deployment circuit breaker (enabled, with rollback) stops a
   crash-looping deployment after a few failed tasks and returns to the previous task set; the
   verification step turns that rollback into a failed workflow run.

   Runs are serialized (`concurrency`), so two merges in quick succession deploy one after another.

ECS has no equivalent of App Runner's `AutoDeploymentsEnabled` — pushing a new `:latest` tag to
ECR does nothing by itself; the `update-service --force-new-deployment` call above is the only way
a deploy happens.

**Public entry point is a Cloudflare Tunnel, not a load balancer.** The task's security group has
no ingress rule, so the task's (changing) public IP cannot be reached directly; smoke-test through
the public hostname instead (`curl https://api.taletale.site/health`). See "Cloudflare Tunnel"
below for setup and troubleshooting.

**`/health` is liveness only** (since 2026-12-18): it runs no health check and makes no outbound call, so
it answers 200 `Healthy` whenever the process is up. The Google/Vertex reachability check
(`media_services`) runs only on `/healthz`, which returns 503 when that check is degraded.

**Database migrations are applied automatically** by the container itself at startup
(`Program.cs` calls `ApplicationDbContext.Database.Migrate()`), not by CI — GitHub-hosted runners
cannot reach RDS (`PRIVATE_ISOLATED` subnet), but the ECS task already can via a security-group
rule from its own security group (`ApiTaskSecurityGroup` in `StoryPlatformCoreStack.cs`) — there is
no VPC Connector in this setup. If a migration is bad, the container fails its `/health` check, but
unlike App Runner, ECS does **not** automatically revert to the last-known-good task definition —
it keeps retrying the new (bad) revision. Recovering requires a manual rollback:

```bash
aws ecs update-service --cluster storyplatform-core-api-cluster --service storyplatform-core-api-svc \
  --task-definition <previous-revision-arn> --region ap-southeast-1 --profile storyplatform
```

This does **not** mean the database is rolled back too: `Database.Migrate()`
applies pending migrations one at a time, each in its own transaction, so if migration 5 of 8
fails (or the container is killed once the health check's ~50s unhealthy window expires), the
first 4 are already committed. The previous task definition revision you manually roll back to
(per the command above) then runs against a schema partway through a change it was never built
for. Two consequences:

- Write migrations to be additive and backward-compatible with the *previous* revision
  (expand/contract pattern) — never drop or rename a column in the same migration that a currently
  running revision still reads.
- After any failed deploy, check `SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY
  "MigrationId";` against the real database to see exactly how far the migration got before
  writing a corrective migration — migrations are forward-only, so recovery is always a new
  migration, never a revert of one already applied to the shared environment.

## Seeding demo data on a new database

Pass `--context seedDatabaseOnStart=true` on the single `cdk deploy` that should load `Database/Seed/*.sql`. The API then
seeds at startup, in one transaction, **only if `user_accounts` is empty**. On that empty database it first deletes the
default rows created by migrations in the seeded tables, so the result matches `Database/Seed-Database.ps1`. A database
that already has any user (soft-deleted ones included) is never touched. Deploy again without the flag afterwards.

Check the outcome in the `/ecs/storyplatform-core-api` log group; the API starts normally in all three cases:

| `DatabaseSeed` log line | Meaning |
|---|---|
| `Seed data applied successfully from N file(s)` | Seeded |
| `the database already has users; seed skipped` | Nothing changed |
| `Failed to apply seed data` | Rolled back, nothing seeded; the exception follows |

## Full teardown-and-redeploy caveat

`cdk destroy` deletes the stack's resources, but the 2 Secrets Manager secrets (1 consolidated app
secret + the RDS-generated master credential) go into Secrets Manager's default
**30-day deletion recovery window** rather than being purged immediately. A subsequent
`cdk deploy` will fail with *"a secret with this name is already scheduled for
deletion"* unless they're force-deleted first:

```bash
aws secretsmanager delete-secret --secret-id storyplatform/core/app-secrets \
  --force-delete-without-recovery --region ap-southeast-1 --profile storyplatform

# The RDS-generated secret has a random suffix — find it first:
aws secretsmanager list-secrets --region ap-southeast-1 --profile storyplatform \
  --query "SecretList[?starts_with(Name, 'CoreDatabaseSecret')].Name"
# then, for each name returned:
aws secretsmanager delete-secret --secret-id <name-from-above> \
  --force-delete-without-recovery --region ap-southeast-1 --profile storyplatform
```

Also note: after a full `cdk destroy`, `cdk.json`'s persisted
`"includeEcsService": true` means the **next** `cdk deploy` will again try to
create the ECS Service against an empty ECR repo (same problem as the very first deploy).
For a from-scratch redeploy after a full destroy, repeat the two-phase sequence,
overriding the persisted flag for the first deploy only:

```bash
cdk deploy --profile storyplatform --context includeEcsService=false --require-approval broadening
# push an image (see above)
cdk deploy --profile storyplatform --require-approval broadening   # picks up the persisted true
```

## Alarm: no running API task

CloudWatch alarm `storyplatform-core-api-no-running-task` goes to ALARM when the service has had no
running task for 5 minutes (crash loop, failed deployment, or desired count 0 — so it also fires when
the stack is paused on purpose) and back to OK once a task runs again. It notifies the SNS topic
`storyplatform-core-api-alarms` (`ApiAlarmTopicArnOutput`) on both transitions.

E-mail subscriptions are managed outside CDK, so no address is committed and a `cdk deploy` never
drops them. To subscribe (AWS then sends a confirmation e-mail — click the link in it):

```bash
aws sns subscribe --topic-arn "$(aws cloudformation describe-stacks --stack-name StoryPlatformCoreStack   --query "Stacks[0].Outputs[?OutputKey=='ApiAlarmTopicArnOutput'].OutputValue" --output text   --region ap-southeast-1 --profile storyplatform)"   --protocol email --notification-endpoint <your-email> --region ap-southeast-1 --profile storyplatform
```

List or remove subscriptions with `aws sns list-subscriptions-by-topic` / `aws sns unsubscribe`.

## Request timing (find slow APIs)

The Core API writes one log entry per API request to `/ecs/storyplatform-core-api` (kept for 7 days):

```text
RequestTiming Method=GET Route=api/v1/child/reading/stories Status=200 DurationMs=143
```

`Route` is the route template, never the real path. Query strings, headers, bodies, IP addresses and user
or child ids are not logged. CORS preflights, health checks, SignalR hubs and Swagger are skipped.
`Status=499` means the client disconnected before a response started.

In CloudWatch Logs Insights (region ap-southeast-1), select that log group and run:

```text
filter @message like /RequestTiming Method=/
| parse @message "Method=* Route=* Status=* DurationMs=*" as method, route, status, ms
| stats count(*) as requests, pct(ms, 50) as p50, pct(ms, 95) as p95, max(ms) as slowest by method, route
| sort p95 desc
| limit 30
```

To find where the API spends the most time overall:

```text
filter @message like /RequestTiming Method=/
| parse @message "Method=* Route=* Status=* DurationMs=*" as method, route, status, ms
| stats sum(ms) as totalMs, count(*) as requests by method, route
| sort totalMs desc
| limit 30
```

When reading the numbers:

- Routes that call an AI provider directly are slow because of the provider.
- The first minutes after a deploy are slower than usual.
- p95 means little for a route with few requests.
- Network, Cloudflare and time queued before the pipeline are not included, so users may see longer times.

It is on by default. To turn it off, set `RequestTiming__Enabled=false` on the API container in the CDK stack
and run `cdk deploy`.

## Cloudflare Tunnel (public entry point)

`api.taletale.site` reaches the API through a remotely-managed Cloudflare Tunnel: the
`CloudflaredContainer` sidecar (image pinned in `StoryPlatformCoreStack.CloudflaredImage`, pulled
from Docker Hub) dials out to Cloudflare and forwards requests to `http://localhost:8080` in the same
task. There is no ALB, listener or target group, and no inbound rule on the task. The sidecar only
starts once `ApiContainer` is healthy, and during a rolling deploy the old and new tasks both hold a
connector on the same tunnel, so a deploy causes no downtime.

The sidecar connects over **HTTP/2** (TCP 7844), not QUIC: the task definition sets
`TUNNEL_TRANSPORT_PROTOCOL=http2` from `StoryPlatformCoreStack.CloudflaredTransportProtocol`. On
2026-12-03 every new connector failed to register over QUIC (`initial tunnel connection failed`) and
cloudflared exited instead of retrying over HTTP/2, so the task restarted in a loop and the API was
down. To switch back to QUIC (or to `auto`), change that constant and run `cdk deploy` — the Deploy
Core API workflow does not apply CDK changes.

The API reads the visitor IP from `CF-Connecting-IP` and only trusts it from loopback
(`ForwardedHeaders__*` env vars in the task definition), so the rate limiter counts real client IPs.

**One-time setup (before the first deploy that contains the sidecar):**

1. Cloudflare dashboard → Zero Trust → Networks → Tunnels → *Create a tunnel* → *Cloudflared*,
   name it e.g. `storyplatform-core-api`. Copy the tunnel token shown in the install command
   (the long value after `--token`); treat it as a secret.
2. In the tunnel, add a *Public hostname*: `api.taletale.site` → type `HTTP`, URL `localhost:8080`.
   If DNS still has the old `api` CNAME (pointing at the deleted ALB), delete it first so Cloudflare
   can create the tunnel's CNAME (`<tunnel-id>.cfargotunnel.com`, proxied).
3. Add the token as a new `CloudflareTunnelToken` key in `storyplatform/core/app-secrets`, using the
   same read-edit-write steps as in the next section. **Do this before `cdk deploy`**: if the key is
   missing, ECS cannot inject `TUNNEL_TOKEN` and the task fails to start (`ResourceInitializationError`).
   The key is deliberately not in the CDK-generated secret template — changing that template would
   make CloudFormation regenerate the whole secret (new `JwtSecretKey`, API keys reset to placeholders).
4. `cdk diff --profile storyplatform`, review, then `cdk deploy --profile storyplatform`.
5. Verify: the tunnel shows *Healthy* in the dashboard, `curl https://api.taletale.site/health`
   returns 200, and the `cloudflared/...` log streams in `/ecs/storyplatform-core-api` show
   "Registered tunnel connection".

**Troubleshooting:** Cloudflare error 1033 = no connector is online (task not running, or the
sidecar cannot authenticate — check the token and the `cloudflared` log stream). Error 502 = the
connector is up but `localhost:8080` did not answer (API container unhealthy or crashed).
Error 530 together with `Register tunnel error from server side ... context deadline exceeded` /
`initial tunnel connection failed` in the `cloudflared` stream, while `ApiContainer` starts fine and
ECS keeps restarting the task (`CloudflaredContainer` exit code 1): the connector cannot reach
Cloudflare's edge. Check https://www.cloudflarestatus.com, then try the other transport
(`http2` ↔ `quic`) via `CloudflaredTransportProtocol` and `cdk deploy`. If both fail, the outage is on
Cloudflare's side.
To rotate the token, refresh it in the dashboard, update the secret key, then force a new deployment.

## Setting the real Resend / SePay / Redis secret values post-deploy

`resend-api-key`, `sepay-api-key`, and `redis-connection-string` deploy as placeholder values
(`REPLACE_ME_POST_DEPLOY`) inside the single consolidated `storyplatform/core/app-secrets` JSON
secret. Read the current JSON, edit only the keys you need, and write the whole object back
(Secrets Manager has no partial-JSON-key update — `put-secret-value` always replaces the entire
secret value):

```bash
aws secretsmanager get-secret-value --secret-id storyplatform/core/app-secrets \
  --region ap-southeast-1 --profile storyplatform --query SecretString --output text > /tmp/app-secrets.json
# edit /tmp/app-secrets.json: set ResendApiKey, SePayApiKey, and/or RedisConnectionString
aws secretsmanager put-secret-value --secret-id storyplatform/core/app-secrets \
  --secret-string "file:///tmp/app-secrets.json" --region ap-southeast-1 --profile storyplatform
rm /tmp/app-secrets.json
```

`SePayApiKey` is the API Key chosen when creating the webhook in the SePay dashboard (auth type
"API Key"); the task receives it as `SePaySettings__WebhookApiKey`. While it is still the placeholder
the API rejects every webhook. The receiving bank account shown on the payment QR is not a secret:
pass it as CDK context `sepayBankAccountNumber`, `sepayBankCode`, `sepayAccountName` (persist in
`cdk.json`). SePay webhook URL: `https://<api-domain>/api/v1/Payment/webhook/sepay`.

`RedisConnectionString` must be in StackExchange.Redis's native connection-string format:
`<host>:<port>,password=<token>,ssl=True,abortConnect=False` (e.g.
`cute-cat-12345.upstash.io:6379,password=sometoken,ssl=True,abortConnect=False`), using the
host/port/token issued by the external provider (Upstash or Redis Cloud, spec §5.8) — created
outside AWS, the same way the Resend/SePay keys already are. StackExchange.Redis does **not**
accept `redis://`/`rediss://` URI-scheme connection strings — the provider's dashboard may display
one, but it must be converted to the format above before pasting it into the secret, otherwise
`ConfigurationOptions.Parse()` silently produces a broken configuration (wrong host, port 0,
`Ssl=False`, no password) and the cache never works.

Then force a new deployment so the running task picks up the new values (ECS injects secrets at
task start, not live):

```bash
aws ecs update-service --cluster storyplatform-core-api-cluster --service storyplatform-core-api-svc \
  --force-new-deployment --region ap-southeast-1 --profile storyplatform
```

## Connecting Core to the AI API on Cloud Run

The AI API (`taletale-ai-production`, see `infra/google-cloud/README.md`) keeps Cloud Run IAM on, so
Core needs three things: the canonical service URL, the shared internal key, and a Google ID token.
Core sends the ID token automatically when `AIService:IdTokenAudience` is set
(`AiServiceIdTokenHandler`); local and Docker Compose runs leave it empty and are unchanged.

1. **Google Cloud** (needs `gcloud` with access to project `gen-lang-client-0675088605`):
   - Read the canonical URL:
     `gcloud run services describe taletale-ai-production --region asia-southeast1 --format='value(status.url)'`.
   - Create a dedicated identity for Core (for example service account `taletale-core-invoker`) and
     grant it only `roles/run.invoker` on that one service. Do not add `allUsers`.
   - Produce a service-account key JSON for that identity. Core supports only this credential
     type: a workload identity federation config cannot mint the ID token Cloud Run needs with the
     current Google auth library. Handle the key as a secret; never commit it or paste it into chat.
2. **AWS secret**: add two keys to `storyplatform/core/app-secrets` with the read-edit-write
   procedure above (`put-secret-value` replaces the whole JSON):
   - `AiInternalApiKey`: must equal the value of the Secret Manager secret the AI API reads.
   - `AiGoogleCredentialsJson`: the credential JSON from step 1, as one string.
   Like `CloudflareTunnelToken`, these keys are deliberately not in the CDK secret template.
3. **Deploy**: `cdk deploy --profile storyplatform`. The canonical URL is persisted in `cdk.json`
   as `aiServiceBaseUrl`, so a plain deploy keeps the settings; pass
   `--context aiServiceBaseUrl=https://<canonical-url>` only to override it. The task fails to start if
   either secret key is missing, so do step 2 first.
4. **Verify**: Core `/health` is healthy, then run one AI story request and check the Core logs for
   a 200 from the AI API. A 401/403 from Cloud Run means the ID token or Invoker grant is wrong; a
   401 from the AI API itself means the internal key does not match.

To roll back, remove `aiServiceBaseUrl` from `cdk.json` (and any other persisted context, such as
`cdk.context.json` or `~/.cdk.json`) if it was saved there, then deploy without the
`--context aiServiceBaseUrl=...` argument. A persisted value is still applied when the argument is
omitted, so check `cdk diff` shows the four `AIService__*` settings being removed.

## Media storage (Supabase) and the media worker

Core stores generated images and audio in Supabase Storage and generates them itself on Vertex AI;
this does not go through the AI API on Cloud Run.
Both are off until the context below is set, and a media call then fails with
`SUPABASE_STORAGE_NOT_CONFIGURED`.

1. **Supabase**: use the production project's URL (`https://<project>.supabase.co`), a secret
   (service-role) key, and an existing private bucket (default name `story-media`).
2. **AWS secret**: add to `storyplatform/core/app-secrets` with the read-edit-write procedure above:
   - `SupabaseSecretKey`: the Supabase secret key.
   The task fails to start if a referenced key is missing, so add it before deploying.
   The media worker reuses `AiGoogleCredentialsJson` (the service account Core already uses to call
   the AI API), so grant that service account `roles/aiplatform.user` on the Google Cloud project:
   `gcloud projects add-iam-policy-binding <project> --member serviceAccount:<core-sa-email> --role roles/aiplatform.user`.
3. **Deploy storage**: `cdk deploy --context supabaseUrl=https://<project>.supabase.co --profile storyplatform`
   (add `--context supabaseMediaBucket=<name>` for a bucket other than `story-media`).
4. **Enable the worker** (optional, needs storage): add
   `--context mediaWorkerEnabled=true --context vertexProjectId=<project>`
   (`--context vertexLocation=<region>` for a location other than `global`; the current text and
   image models, `gemini-3.8-flash` and `gemini-3.1-flash-image`, are not published in
   `us-central1`).
   This also turns on the `us`/`eu` image fallback locations, the narration preview and the authoring of
   storytelling packages (creators approve them), and draws pictures through the Priority PayGo lane
   (faster, higher price per picture; remove `AI__ImageGeneration__PriorityMode` to go back to the standard
   lane). `appsettings*.json` files are not in the image, so new values must be added to
   `StoryPlatformCoreStack.cs`.
5. **Tale live AI** (child-facing): `taleLiveAi` in `cdk.json` lets Tale listen and answer with generative AI
   while a child reads. Before deploying with `true`, confirm all of these:
   - Gate 0 (the acceptance of the child-facing conversation) is signed off;
   - Google's written confirmation about its age terms, which forbid generative AI in apps directed at under-18s;
   - the Google Cloud project has caching off, request-response logging off and an exemption from abuse-monitoring
     logs, because this also sets `AI__StorytellingIntent__ZeroDataRetentionConfirmed=true`.
   To turn it off, set `taleLiveAi` to `false` and run `cdk deploy`. This turns off the whole
   conversation with Tale, including retelling the story to Tale: those API calls then return 403.
6. **Verify**: Core `/health` is healthy; upload or generate one media asset and check it appears in
   the bucket. Persist the context values in `cdk.json` once verified, otherwise the next plain deploy
   removes the settings.

To roll back, remove `supabaseUrl`, `supabaseMediaBucket`, `mediaWorkerEnabled` and the `vertex*` values from
`cdk.json` if
they were saved there, then deploy without those `--context` arguments.

## Media storage on S3 + CloudFront (replaces Supabase)

Media lives in a private S3 bucket (`MediaBucketNameOutput`, kept on stack deletion). The API reads and
writes it with its ECS task role through a free S3 gateway endpoint; browsers only get **CloudFront
signed URLs** (canned policy, RSA key pair). S3 presigned URLs are not used because, signed with the
task role's temporary credentials, they can expire before the 2-hour child media lifetime.

Context keys (persist in `cdk.json`):
- `mediaCdnPublicKey`: PEM public key of the signing key pair (not secret). Creates the CloudFront
  public key, key group and distribution (`MediaCdnDomainOutput`, `MediaCdnKeyPairIdOutput`).
- `mediaStorage`: `s3` switches Core to S3 (`MediaStorage__Provider=S3`); omitted or `supabase` keeps
  Supabase. `s3` requires `mediaCdnPublicKey` and the `MediaCdnPrivateKey` secret key.

Rollout (bucket first, switch last, so nothing is ever missing):

1. **Key pair** (once): `openssl genrsa -out media-cdn-private.pem 2048` and
   `openssl rsa -in media-cdn-private.pem -pubout -out media-cdn-public.pem`. Put the public PEM in
   `cdk.json` as `mediaCdnPublicKey`.
2. **Deploy infra**: `cdk deploy --profile storyplatform`. Core still uses Supabase.
3. **Secret**: add key `MediaCdnPrivateKey` (the private PEM; `\n`-escaped is fine) to
   `storyplatform/core/app-secrets` with the read-edit-write procedure above, then delete the local
   private key file.
4. **Copy objects** Supabase → S3 keeping the same object keys (the database stores relative keys, so
   no data change is needed). Copy with `Content-Type` preserved, then compare object count and total
   size of both sides.
5. **Switch**: add `"mediaStorage": "s3"` to `cdk.json`, `cdk deploy`. Re-run the copy once more right
   after the new task is healthy to pick up anything uploaded to Supabase during the switch.
6. **Verify**: open a story as a child, images/audio load from `*.cloudfront.net`; upload one media
   asset and check it appears in the bucket.

Roll back: remove `mediaStorage` from `cdk.json` and deploy (Core goes back to Supabase; objects
written to S3 meanwhile must be copied back). Rotate the signing key by adding the new public key,
switching `MediaCdnPrivateKey`, then removing the old key.
Deleted media can stay in CloudFront's edge cache until its TTL, but no new signed URL is issued for it.
