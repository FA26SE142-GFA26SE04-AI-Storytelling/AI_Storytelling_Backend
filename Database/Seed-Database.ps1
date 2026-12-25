<#
.SYNOPSIS
    Kiem tra va nap du lieu mau cho toan bo schema PostgreSQL cua StoryPlatform.

.DESCRIPTION
    Script doc cac file Database/Seed/*.sql theo thu tu ten file, kiem tra moi
    bang can seed trong EF Core model snapshot deu co dung mot file seed, ghep tat ca
    lenh vao mot transaction va thuc thi bang psql.

    Database dich phai duoc cap nhat bang cac EF Core migration hien co truoc
    khi chay seed; script chi nap du lieu va khong tao bang.

    Moi lan chay, script TRUNCATE toan bo cac bang co file seed (RESTART IDENTITY)
    truoc khi INSERT, nen database duoc dua ve dung du lieu mau ban dau. Moi du lieu
    tao them trong luc test se bi xoa. Bang __EFMigrationsHistory va cac bang do
    AuthoringGuideCatalogSeeder nap khong bi dong toi. Bang data_protection_keys
    chua khoa do ung dung tu sinh luc chay, khong seed va khong truncate.
    Seed read_aloud_recordings va story_reflections dung duong dan ghi am GIA (khong co file
    that trong storage), nen link nghe cac ban ghi seed se loi khi mo.

    Moi file seed phai co ten "<thu-tu-2-3-chu-so>_<ten-bang>.sql" va cac so
    phai lien tuc tu 01 den dung tong so bang can seed trong EF Core model snapshot.
    Sau khi nap, identity sequence duoc reset tu chinh danh sach bang da seed,
    khong can duy tri mot danh sach bang viet tay.

.PARAMETER PgHost
    Dia chi PostgreSQL. Mac dinh: localhost.

.PARAMETER Port
    Cong PostgreSQL. Mac dinh: 5432.

.PARAMETER Database
    Ten database. Mac dinh: AIStorytellingDB.

.PARAMETER Username
    Tai khoan PostgreSQL. Mac dinh: postgres.

.PARAMETER Password
    Mat khau PostgreSQL. Neu bo trong, dung gia tri PGPASSWORD hien tai.

.PARAMETER ValidateOnly
    Chi kiem tra coverage/ten/thu tu file seed so voi EF model snapshot;
    khong tim psql, khong ket noi va khong thay doi database.

.EXAMPLE
    ./Seed-Database.ps1 -ValidateOnly

.EXAMPLE
    ./Seed-Database.ps1

.EXAMPLE
    ./Seed-Database.ps1 -PgHost "localhost" -Port 5432 -Database "AIStorytellingDB" -Username "postgres" -Password "your_password"
#>

[CmdletBinding()]
param(
    [string]$PgHost = "localhost",
    [ValidateRange(1, 65535)]
    [int]$Port = 5432,
    [string]$Database = "AIStorytellingDB",
    [string]$Username = "postgres",
    [string]$Password = $env:PGPASSWORD,
    [switch]$ValidateOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Find-Psql {
    $command = Get-Command psql.exe -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    $postgresRoot = "C:\Program Files\PostgreSQL"
    if (-not (Test-Path -LiteralPath $postgresRoot -PathType Container)) {
        return $null
    }

    $candidates = @(Get-ChildItem -LiteralPath $postgresRoot -Directory -ErrorAction SilentlyContinue |
        Sort-Object {
            $versionText = $_.Name -replace '[^0-9.]', ''
            if ($versionText -match '^\d+$') { $versionText += '.0' }
            $parsedVersion = [version]'0.0'
            if ([version]::TryParse($versionText, [ref]$parsedVersion)) { $parsedVersion }
            else { [version]'0.0' }
        } -Descending)

    foreach ($directory in $candidates) {
        $candidate = Join-Path $directory.FullName "bin\psql.exe"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    return $null
}

function Get-SeedTableName {
    param(
        [Parameter(Mandatory)]
        [System.IO.FileInfo]$SeedFile
    )

    $content = [System.IO.File]::ReadAllText($SeedFile.FullName)
    $insertPattern = '(?im)^\s*INSERT\s+INTO\s+(?:"(?<quoted>[a-z][a-z0-9_]*)"|(?<plain>[a-z][a-z0-9_]*))'
    $matches = [regex]::Matches($content, $insertPattern)
    if ($matches.Count -eq 0) {
        throw "File seed '$($SeedFile.Name)' khong co lenh INSERT INTO hop le."
    }

    $targets = @($matches | ForEach-Object {
        if ($_.Groups['quoted'].Success) {
            $_.Groups['quoted'].Value
        }
        else {
            $_.Groups['plain'].Value
        }
    } | Sort-Object -Unique)

    if ($targets.Count -ne 1) {
        throw "File seed '$($SeedFile.Name)' ghi vao nhieu bang: $($targets -join ', '). Hay tach moi bang thanh mot file."
    }

    return $targets[0]
}

function Get-SeedManifest {
    param(
        [Parameter(Mandatory)]
        [string]$SeedDirectory
    )

    if (-not (Test-Path -LiteralPath $SeedDirectory -PathType Container)) {
        throw "Khong tim thay thu muc seed: $SeedDirectory"
    }

    $seedFiles = @(Get-ChildItem -LiteralPath $SeedDirectory -Filter "*.sql" -File |
        Sort-Object { if ($_.Name -match '^(\d+)_') { [int]$Matches[1] } else { [int]::MaxValue } }, Name)
    if ($seedFiles.Count -eq 0) {
        throw "Khong tim thay file .sql nao trong thu muc: $SeedDirectory"
    }

    $manifest = @()
    foreach ($seedFile in $seedFiles) {
        if ($seedFile.Name -notmatch '^(?<order>\d{2,3})_(?<table>[a-z][a-z0-9_]*)\.sql$') {
            throw "Ten file seed '$($seedFile.Name)' khong dung mau '<STT-2-3-chu-so>_<ten_bang>.sql'."
        }

        $expectedOrder = $manifest.Count + 1
        if ([int]$Matches['order'] -ne $expectedOrder) {
            throw "Thu tu file seed khong lien tuc: mong doi $($expectedOrder.ToString('00')) nhung gap '$($seedFile.Name)'."
        }

        $tableFromFileName = $Matches['table']
        $tableFromSql = Get-SeedTableName -SeedFile $seedFile
        if ($tableFromFileName -ne $tableFromSql) {
            throw "File '$($seedFile.Name)' khai bao bang '$tableFromFileName' nhung INSERT vao '$tableFromSql'."
        }

        $manifest += [PSCustomObject]@{
            File = $seedFile
            TableName = $tableFromSql
        }
    }

    $duplicateTables = @($manifest | Group-Object TableName | Where-Object Count -gt 1)
    if ($duplicateTables.Count -gt 0) {
        $details = $duplicateTables | ForEach-Object { "$($_.Name) ($($_.Count) files)" }
        throw "Moi bang chi duoc co mot file seed. Bi trung: $($details -join ', ')."
    }

    return $manifest
}

function Assert-EfModelSeedCoverage {
    param(
        [Parameter(Mandatory)]
        [object[]]$Manifest,
        [Parameter(Mandatory)]
        [string]$SnapshotPath
    )

    if (-not (Test-Path -LiteralPath $SnapshotPath -PathType Leaf)) {
        throw "Khong tim thay EF model snapshot de kiem tra coverage: $SnapshotPath"
    }

    # Cac bang nay duoc AuthoringGuideCatalogSeeder (JSON nhung), PermissionCatalogSeeder, SystemSettingSeeder nap luc ung dung khoi dong,
    # khong qua file seed SQL. Giu dong bo voi SeedDataAlignmentTests.seededByCode.
    $seededByCode = @('authoring_guide_catalog_versions', 'authoring_guide_catalogs',
        'authoring_guide_items', 'authoring_guide_placeholders',
        'roles', 'permissions', 'role_permissions',
        'system_settings', 'system_setting_histories')
    # Khoa Data Protection do ung dung tu sinh; khong dua khoa vao file seed SQL.
    # Giu dong bo voi SeedDataAlignmentTests.generatedAtRuntime.
    $generatedAtRuntime = @('data_protection_keys', 'moderation_finding_suggestions')

    $snapshot = [System.IO.File]::ReadAllText($SnapshotPath)
    $mappedTables = @([regex]::Matches($snapshot, '\.ToTable\("(?<table>[a-z][a-z0-9_]*)"') |
        ForEach-Object { $_.Groups['table'].Value } |
        Where-Object { $_ -notin $seededByCode -and $_ -notin $generatedAtRuntime } |
        Sort-Object -Unique)

    if ($mappedTables.Count -eq 0) {
        throw "Khong doc duoc ten bang nao tu EF model snapshot: $SnapshotPath"
    }

    $seedTables = @($Manifest | ForEach-Object TableName | Sort-Object -Unique)
    $missingSeedTables = @($mappedTables | Where-Object { $_ -notin $seedTables })
    $unknownSeedTables = @($seedTables | Where-Object { $_ -notin $mappedTables })

    if ($missingSeedTables.Count -gt 0 -or $unknownSeedTables.Count -gt 0) {
        $problems = @()
        if ($missingSeedTables.Count -gt 0) {
            $problems += "Thieu file seed: $($missingSeedTables -join ', ')"
        }
        if ($unknownSeedTables.Count -gt 0) {
            $problems += "File seed khong con trong EF model: $($unknownSeedTables -join ', ')"
        }

        throw "Seed data khong khop EF model snapshot. $($problems -join '. ')."
    }
}

function Assert-SeedForeignKeyOrder {
    param(
        [Parameter(Mandatory)]
        [object[]]$Manifest,
        [Parameter(Mandatory)]
        [string]$MigrationsDirectory
    )

    $migrationFile = Get-ChildItem -LiteralPath $MigrationsDirectory -Filter "*_Init.cs" -File |
        Where-Object Name -NotLike "*.Designer.cs" |
        Sort-Object Name -Descending |
        Select-Object -First 1
    if (-not $migrationFile) {
        throw "Khong tim thay Init migration de kiem tra thu tu khoa ngoai trong: $MigrationsDirectory"
    }

    $tableOrder = @{}
    for ($index = 0; $index -lt $Manifest.Count; $index++) {
        $tableOrder[$Manifest[$index].TableName] = $index
    }

    $foreignKeys = @()
    $currentTable = $null
    $waitingForTableName = $false
    foreach ($line in [System.IO.File]::ReadLines($migrationFile.FullName)) {
        if ($line -match 'migrationBuilder\.CreateTable\(') {
            $waitingForTableName = $true
            $currentTable = $null
            continue
        }

        if ($waitingForTableName -and $line -match 'name:\s*"(?<table>[a-z][a-z0-9_]*)"') {
            $currentTable = $Matches['table']
            $waitingForTableName = $false
            continue
        }

        if ($currentTable -and $line -match 'principalTable:\s*"(?<parent>[a-z][a-z0-9_]*)"') {
            $foreignKeys += [PSCustomObject]@{
                Child = $currentTable
                Parent = $Matches['parent']
            }
        }
    }

    # Hai bang nay tham chieu vong nhau. Request duoc insert voi HandoffJobId=NULL,
    # job duoc insert sau, roi file job UPDATE HandoffJobId trong cung transaction.
    $deferredForeignKeys = @('story_generation_requests->story_generation_jobs')
    $violations = @($foreignKeys | Where-Object {
        $edge = "$($_.Child)->$($_.Parent)"
        $tableOrder.ContainsKey($_.Child) -and
        $tableOrder.ContainsKey($_.Parent) -and
        $tableOrder[$_.Parent] -gt $tableOrder[$_.Child] -and
        $edge -notin $deferredForeignKeys
    } | Sort-Object Child, Parent -Unique)

    if ($violations.Count -gt 0) {
        $details = $violations | ForEach-Object { "$($_.Child) phai sau $($_.Parent)" }
        throw "Thu tu file seed vi pham khoa ngoai: $($details -join '; ')."
    }
}

$seedDirectory = Join-Path $PSScriptRoot "Seed"
$migrationsDirectory = Join-Path $PSScriptRoot "..\src\Core\StoryPlatform.Infrastructure\Migrations"
$snapshotPath = Join-Path $migrationsDirectory "ApplicationDbContextModelSnapshot.cs"
$manifest = @(Get-SeedManifest -SeedDirectory $seedDirectory)
Assert-EfModelSeedCoverage -Manifest $manifest -SnapshotPath $snapshotPath
Assert-SeedForeignKeyOrder -Manifest $manifest -MigrationsDirectory $migrationsDirectory

if ($ValidateOnly) {
    Write-Host "Seed validation thanh cong: $($manifest.Count) file cho $($manifest.Count) bang EF Core." -ForegroundColor Green
    return
}

$psqlPath = Find-Psql
if (-not $psqlPath) {
    throw "Khong tim thay psql.exe. Hay them thu muc PostgreSQL bin vao PATH hoac cai dat PostgreSQL."
}

Write-Host "Dung psql tai: $psqlPath" -ForegroundColor Cyan

$seedTableLiterals = ($manifest | ForEach-Object { "'$($_.TableName)'" }) -join ', '
# Ten bang da duoc Get-SeedManifest kiem tra theo mau [a-z][a-z0-9_]*, nen bao bang "" la an toan.
$seedTableIdentifiers = ($manifest | ForEach-Object { '"' + $_.TableName + '"' }) -join ', '

$sqlHeaderTemplate = @'
\set ON_ERROR_STOP on
BEGIN;

-- Fail fast neu database chua duoc migrate dung EF model hien tai.
DO $seed_preflight$
DECLARE
    table_name text;
    missing_tables text[] := ARRAY[]::text[];
    seed_tables text[] := ARRAY[__SEED_TABLES__];
BEGIN
    FOREACH table_name IN ARRAY seed_tables LOOP
        IF to_regclass(format('%I.%I', current_schema(), table_name)) IS NULL THEN
            missing_tables := array_append(missing_tables, table_name);
        END IF;
    END LOOP;

    IF cardinality(missing_tables) > 0 THEN
        RAISE EXCEPTION 'Database schema is missing seeded tables: %. Apply pending EF Core migrations to this database, then rerun seed.', array_to_string(missing_tables, ', ');
    END IF;
END
$seed_preflight$;

-- Xoa du lieu cu cua moi bang seed de nap lai tu dau (cung transaction, loi thi rollback).
-- An NOTICE "truncate cascades to table ..." (bang khong seed nhung co FK toi bang seed cung bi xoa); loi/canh bao van hien.
SET LOCAL client_min_messages = warning;
TRUNCATE TABLE __SEED_TABLE_IDENTIFIERS__ RESTART IDENTITY CASCADE;

'@
$sqlHeader = $sqlHeaderTemplate.Replace('__SEED_TABLES__', $seedTableLiterals).Replace('__SEED_TABLE_IDENTIFIERS__', $seedTableIdentifiers)

$sqlFooterTemplate = @'

-- Reset identity sequences tu chinh cac bang co file seed.
DO $seed_sequences$
DECLARE
    seed_table_name text;
    sequence_name text;
    schema_name text := current_schema();
    maximum_id bigint;
    seed_tables text[] := ARRAY[__SEED_TABLES__];
BEGIN
    FOREACH seed_table_name IN ARRAY seed_tables LOOP
        -- Shared-PK dependent tables use StoryVersionId and have no identity sequence.
        IF NOT EXISTS (SELECT 1 FROM information_schema.columns c
            WHERE c.table_schema = schema_name AND c.table_name = seed_table_name AND c.column_name = 'Id') THEN
            CONTINUE;
        END IF;
        sequence_name := pg_get_serial_sequence(format('%I.%I', schema_name, seed_table_name), 'Id');
        IF sequence_name IS NOT NULL THEN
            EXECUTE format('SELECT MAX("Id") FROM %I.%I', schema_name, seed_table_name) INTO maximum_id;
            IF maximum_id IS NULL THEN
                PERFORM setval(sequence_name, 1, false);
            ELSE
                PERFORM setval(sequence_name, maximum_id, true);
            END IF;
        END IF;
    END LOOP;
END
$seed_sequences$;

COMMIT;
'@
$sqlFooter = $sqlFooterTemplate.Replace('__SEED_TABLES__', $seedTableLiterals)

# Doc UTF-8 nguyen ban de PowerShell khong noi suy cac ky tu '$' trong BCrypt hash.
$seedSql = ($manifest | ForEach-Object {
    [System.IO.File]::ReadAllText($_.File.FullName)
}) -join "`r`n`r`n"

$sql = $sqlHeader + $seedSql + $sqlFooter
$tempFile = Join-Path ([System.IO.Path]::GetTempPath()) ("story-platform-seed-{0}.sql" -f [guid]::NewGuid().ToString('N'))
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($tempFile, $sql, $utf8NoBom)

$hadPgPassword = Test-Path Env:PGPASSWORD
$previousPgPassword = $env:PGPASSWORD
if (-not [string]::IsNullOrEmpty($Password)) {
    $env:PGPASSWORD = $Password
}

# File SQL tam duoc ghi bang UTF-8; psql tren Windows mac dinh dung WIN1252 nen phai ep client encoding = UTF8.
$hadPgClientEncoding = Test-Path Env:PGCLIENTENCODING
$previousPgClientEncoding = $env:PGCLIENTENCODING
$env:PGCLIENTENCODING = 'UTF8'

try {
    Write-Host "Ket noi PostgreSQL: Host=$PgHost Port=$Port Database=$Database Username=$Username" -ForegroundColor Cyan
    $psqlArguments = @(
        '-X',
        "--host=$PgHost",
        "--port=$Port",
        "--username=$Username",
        "--dbname=$Database",
        '--set=ON_ERROR_STOP=1',
        "--file=$tempFile"
    )

    & $psqlPath @psqlArguments
    if ($LASTEXITCODE -ne 0) {
        throw "psql tra ve loi (exit code $LASTEXITCODE). Transaction seed da duoc rollback."
    }

    Write-Host "Da xoa du lieu cu va nap lai du lieu mau thanh cong cho $($manifest.Count) bang." -ForegroundColor Green
}
finally {
    if ($hadPgPassword) {
        $env:PGPASSWORD = $previousPgPassword
    }
    else {
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    }

    if ($hadPgClientEncoding) {
        $env:PGCLIENTENCODING = $previousPgClientEncoding
    }
    else {
        Remove-Item Env:\PGCLIENTENCODING -ErrorAction SilentlyContinue
    }

    if (Test-Path -LiteralPath $tempFile -PathType Leaf) {
        Remove-Item -LiteralPath $tempFile -Force
    }
}
