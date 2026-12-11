[CmdletBinding()]
param([switch]$Live)

# Kiểm tra kết nối bước đoán ý (Gemini trên Vertex AI) bằng một câu tổng hợp cố định.
# Không đọc truyện, hồ sơ, micro hay DB. Không in token hay cấu hình bí mật.
$ErrorActionPreference = 'Stop'
[System.Net.ServicePointManager]::Expect100Continue = $false
$repo = Split-Path -Parent $PSScriptRoot
$apiDir = Join-Path $repo 'src/Core/StoryPlatform.Api'
[xml]$project = Get-Content -Raw -LiteralPath (Join-Path $apiDir 'StoryPlatform.Api.csproj')
$secretsId = $project.SelectSingleNode('/Project/PropertyGroup/UserSecretsId').InnerText
$secretsPath = Join-Path $env:APPDATA "Microsoft/UserSecrets/$secretsId/secrets.json"
$secrets = if (Test-Path -LiteralPath $secretsPath) { Get-Content -Raw -LiteralPath $secretsPath | ConvertFrom-Json }
$appsettings = Get-Content -Raw -LiteralPath (Join-Path $apiDir 'appsettings.json') | ConvertFrom-Json

function Get-Setting([string]$key, $fromAppsettings) {
    $value = [Environment]::GetEnvironmentVariable($key.Replace(':', '__'))
    if (-not $value -and $secrets) { $value = $secrets.$key }
    if (-not $value) { $value = $fromAppsettings }
    return $value
}

$model = Get-Setting 'AI:StorytellingIntent:Model' $appsettings.AI.StorytellingIntent.Model
$projectId = Get-Setting 'AI:Vertex:ProjectId' $appsettings.AI.Vertex.ProjectId
$location = Get-Setting 'AI:Vertex:Location' $appsettings.AI.Vertex.Location
if (-not $location) { $location = 'global' }
if ([string]::IsNullOrWhiteSpace($model)) { throw 'Missing Core setting AI:StorytellingIntent:Model.' }
if ([string]::IsNullOrWhiteSpace($projectId)) { throw 'Missing Core setting AI:Vertex:ProjectId.' }

$fixture = @{
    utterance = 'Den tin hieu co nghia la gi?'
    candidates = @(
        @{ id = 'c1'; kind = 'vocab'; labels = @('den tin hieu') },
        @{ id = 'c2'; kind = 'recap'; labels = @('tom tat doan vua nghe') }
    )
} | ConvertTo-Json -Depth 5 -Compress
$request = @{
    systemInstruction = @{ parts = @(@{ text = 'Classify the synthetic Vietnamese question. Return WORD_MEANING for a matching vocab candidate, otherwise return NONE with a null candidateId.' }) }
    contents = @(@{ role = 'user'; parts = @(@{ text = $fixture }) })
    generationConfig = @{
        temperature = 0
        maxOutputTokens = 64
        responseMimeType = 'application/json'
        responseSchema = @{
            type = 'OBJECT'
            properties = @{
                intent = @{ type = 'STRING'; enum = @('WORD_MEANING', 'EXPLAIN', 'CHARACTER_INFO', 'RECAP', 'NONE') }
                candidateId = @{ type = 'STRING'; nullable = $true }
            }
            required = @('intent', 'candidateId')
            propertyOrdering = @('intent', 'candidateId')
        }
    }
}
function Get-NullableSetting([string]$key, $fromAppsettings) {
    $envVal = [Environment]::GetEnvironmentVariable($key.Replace(':', '__'))
    if ($null -ne $envVal -and "$envVal" -ne '') { return $envVal }
    if ($secrets -and ($secrets.PSObject.Properties.Name -contains $key)) {
        $secVal = $secrets.$key
        if ($null -ne $secVal -and "$secVal" -ne '') { return $secVal }
    }
    if ($null -ne $fromAppsettings -and "$fromAppsettings" -ne '') { return $fromAppsettings }
    return $null
}

$thinkingBudget = Get-NullableSetting 'AI:StorytellingIntent:ThinkingBudget' $appsettings.AI.StorytellingIntent.ThinkingBudget
$thinking = Get-Setting 'AI:StorytellingIntent:ThinkingLevel' $appsettings.AI.StorytellingIntent.ThinkingLevel
if ($null -ne $thinkingBudget) { $request.generationConfig.thinkingConfig = @{ thinkingBudget = [int]$thinkingBudget } }
elseif ($thinking) { $request.generationConfig.thinkingConfig = @{ thinkingLevel = $thinking } }
$body = $request | ConvertTo-Json -Depth 12 -Compress
$hostName = if ($location -eq 'global') { 'aiplatform.googleapis.com' } else { "$location-aiplatform.googleapis.com" }
$uri = "https://$hostName/v1/projects/$projectId/locations/$location/publishers/google/models/${model}:generateContent"

if (-not $Live) {
    Write-Output "Synthetic payload ready for $model ($location). No request was sent. Use -Live to send one test request."
    return
}

$token = (& gcloud auth application-default print-access-token 2>$null)
if ([string]::IsNullOrWhiteSpace($token)) { throw 'No Application Default Credentials. Run: gcloud auth application-default login' }

$watch = [Diagnostics.Stopwatch]::StartNew()
try {
    $response = Invoke-RestMethod -Method Post -Uri $uri -UseBasicParsing -MaximumRedirection 0 -TimeoutSec 20 `
        -ContentType 'application/json; charset=utf-8' -Headers @{ Authorization = "Bearer $token" } `
        -Body ([Text.Encoding]::UTF8.GetBytes($body))
}
catch {
    if ($_.Exception.Response) { throw "Vertex AI request failed with HTTP $([int]$_.Exception.Response.StatusCode)." }
    throw 'Vertex AI request failed before an HTTP response was returned.'
}
$watch.Stop()

$candidates = @($response.candidates)
if ($candidates.Count -ne 1 -or $candidates[0].finishReason -ne 'STOP') { throw 'Vertex AI did not return a completed classification.' }
$text = (@($candidates[0].content.parts) | Where-Object { -not $_.thought } | ForEach-Object { $_.text }) -join ''
$pick = $text | ConvertFrom-Json
if ($pick.intent -ne 'WORD_MEANING' -or $pick.candidateId -ne 'c1') { throw "Unexpected classification: $($pick.intent) / $($pick.candidateId)." }
Write-Output "OK: WORD_MEANING / c1 in $($watch.ElapsedMilliseconds) ms (budget 1500 ms)."
