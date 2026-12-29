param(
    [string]$Version = "1.0.3.4",
    [int]$VersionCode = 8,
    [string]$Configuration = "Release",
    [switch]$GeneratePlayStoreAab
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$DotnetCmd = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
if (-not (Test-Path $DotnetCmd)) {
    $DotnetCmd = "dotnet"
}

$Workloads = & $DotnetCmd workload list | Out-String
if ($Workloads -notmatch "\bandroid\b") {
    throw "O workload .NET 'android' não está instalado. Execute: dotnet workload install android"
}

$AndroidProj = Join-Path $RepoRoot "src\FoxyNotes.Android\FoxyNotes.Android.csproj"
$DistDir = Join-Path $RepoRoot "artifacts\android\dist"
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

$SigningArgs = @()
if ($env:FOXYNOTES_ANDROID_KEYSTORE -and (Test-Path $env:FOXYNOTES_ANDROID_KEYSTORE)) {
    $SigningArgs = @(
        "-p:AndroidKeyStore=true",
        "-p:AndroidSigningKeyStore=$env:FOXYNOTES_ANDROID_KEYSTORE",
        "-p:AndroidSigningKeyAlias=$env:FOXYNOTES_ANDROID_KEY_ALIAS",
        "-p:AndroidSigningKeyPass=$env:FOXYNOTES_ANDROID_KEY_PASS",
        "-p:AndroidSigningStorePass=$env:FOXYNOTES_ANDROID_STORE_PASS"
    )
}

Write-Host "==> Compilando APK Android ($Version | code $VersionCode)..."
& $DotnetCmd publish $AndroidProj -c $Configuration -p:AndroidPackageFormat=apk -p:ApplicationDisplayVersion=$Version -p:ApplicationVersion=$VersionCode -o $DistDir @SigningArgs
if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar APK Android." }

if ($GeneratePlayStoreAab) {
    Write-Host "==> Compilando AAB para Google Play ($Version | code $VersionCode)..."
    & $DotnetCmd publish $AndroidProj -c $Configuration -p:AndroidPackageFormat=aab -p:ApplicationDisplayVersion=$Version -p:ApplicationVersion=$VersionCode -o $DistDir @SigningArgs
    if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar AAB Google Play." }
}

Get-ChildItem -Path $DistDir -File | Where-Object { $_.Extension -in ".apk", ".aab" } | ForEach-Object {
    $Hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$($_.FullName).sha256" -Value "$Hash *$($_.Name)" -NoNewline
}

Write-Host "==> Concluído. Artefatos Android em: $DistDir"
