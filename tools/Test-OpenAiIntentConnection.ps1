[CmdletBinding()]
param([switch]$Live)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repo 'src/Core/StoryPlatform.Api/StoryPlatform.Api.csproj'
[xml]$project = Get-Content -Raw -LiteralPath $projectPath
$secretsId = $project.SelectSingleNode('/Project/PropertyGroup/UserSecretsId').InnerText
$secretsDir = Join-Path $env:APPDATA "Microsoft/UserSecrets/$secretsId"
$secretsPath = Join-Path $secretsDir 'secrets.json'
$settings = if (Test-Path -LiteralPath $secretsPath) {
    Get-Content -Raw -LiteralPath $secretsPath | ConvertFrom-Json
}

$model = $env:AI__OpenAI__IntentModel
if (-not $model) { $model = $settings.'AI:OpenAI:IntentModel' }
$reasoningEffort = $env:AI__OpenAI__ReasoningEffort
if (-not $reasoningEffort) { $reasoningEffort = $settings.'AI:OpenAI:ReasoningEffort' }
if ([string]::IsNullOrWhiteSpace($model)) { throw 'Missing Core setting AI:OpenAI:IntentModel.' }

# Fixed synthetic input. This tool has no access to stories, profiles, microphones, or the database.
$fixture = @{
    utterance = 'Den tin hieu co nghia la gi?'
    candidates = @(
        @{ id = 'c1'; kind = 'vocab'; labels = @('den tin hieu') },
        @{ id = 'c2'; kind = 'recap'; labels = @('tom tat doan vua nghe') }
    )
} | ConvertTo-Json -Depth 5 -Compress
$request = @{
    model = $model
    store = $false
    max_completion_tokens = 64
    messages = @(
        @{ role = 'system'; content = 'Classify the synthetic Vietnamese question. Return WORD_MEANING for a matching vocab candidate, otherwise return NONE with a null candidateId.' },
        @{ role = 'user'; content = $fixture }
    )
    response_format = @{
        type = 'json_schema'
        json_schema = @{
            name = 'intent_pick'
            strict = $true
            schema = @{
                type = 'object'
                properties = @{
                    intent = @{ type = 'string'; enum = @('WORD_MEANING', 'EXPLAIN', 'CHARACTER_INFO', 'RECAP', 'NONE') }
                    candidateId = @{ type = @('string', 'null') }
                }
                required = @('intent', 'candidateId')
                additionalProperties = $false
            }
        }
    }
}
if ($reasoningEffort) { $request.reasoning_effort = $reasoningEffort }
$body = $request | ConvertTo-Json -Depth 12 -Compress

if (-not $Live) {
    Write-Output "Synthetic payload ready for $model. No request was sent. Use -Live to send one test request."
    return
}

$apiKey = $env:AI__OpenAI__ApiKey
if (-not $apiKey) { $apiKey = $settings.'AI:OpenAI:ApiKey' }
if ([string]::IsNullOrWhiteSpace($apiKey)) { throw 'Missing Core setting AI:OpenAI:ApiKey.' }

try {
    $response = Invoke-RestMethod -Method Post -Uri 'https://api.openai.com/v1/chat/completions' `
        -UseBasicParsing -MaximumRedirection 0 -TimeoutSec 20 -ContentType 'application/json' `
        -Headers @{ Authorization = "Bearer $apiKey" } -Body $body
}
catch {
    if ($_.Exception.Response) { throw "OpenAI request failed with HTTP $([int]$_.Exception.Response.StatusCode)." }
    throw 'OpenAI request failed before an HTTP response was returned.'
}

$choices = @($response.choices)
if ($choices.Count -ne 1 -or $choices[0].finish_reason -ne 'stop' -or $choices[0].message.refusal) {
    throw 'OpenAI did not return a completed classification.'
}
try {
    $pick = $choices[0].message.content | ConvertFrom-Json
}
catch {
    throw 'OpenAI returned a classification that is not valid JSON.'
}
if ($pick.intent -ne 'WORD_MEANING' -or $pick.candidateId -ne 'c1') {
    throw "Unexpected classification: $($pick.intent) / $($pick.candidateId)."
}
Write-Output "OK: $model returned WORD_MEANING / c1."
