param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Version = "1.0.3.4",
    [string]$Configuration = "Release",
    [string]$BaseUpdateUrl = "https://github.com/ademirj93/FoxyNotes/releases/latest/download",
    [string]$UpdateManifestUrl = "",
    [string]$GoogleClientId = "",
    [string]$GoogleClientSecret = "",
    [switch]$DirectAssetUrls,
    [switch]$SingleFile,
    [switch]$OfflineCacheOnly,
    [switch]$SkipRestore
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$DotnetCmd = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
if (-not (Test-Path $DotnetCmd)) {
    $DotnetCmd = "dotnet"
}

$DesktopProject = Join-Path $RepoRoot "src\FoxyNotes.Desktop\FoxyNotes.Desktop.csproj"
$ArtifactRoot = Join-Path $RepoRoot "artifacts\windows\$RuntimeIdentifier"
$PublishDir = Join-Path $ArtifactRoot "publish"
if (Test-Path $PublishDir) {
    Remove-Item -Path $PublishDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

Write-Host "==> Publicando FoxyNotes.Desktop ($Configuration | $RuntimeIdentifier | self-contained)..."

if (-not $SkipRestore) {
    $RestoreArgs = @("restore", $DesktopProject, "-r", $RuntimeIdentifier)
    if ($OfflineCacheOnly) {
        $RestoreArgs += @("--source", (Join-Path $env:USERPROFILE ".nuget\packages"))
    }
    & $DotnetCmd @RestoreArgs
    if ($LASTEXITCODE -ne 0) { throw "Falha no restore para $RuntimeIdentifier." }
}

$FourPartVersion = if ($Version -match '^\d+\.\d+\.\d+\.\d+$') { $Version } else { "$Version.0" }

$PublishArgs = @(
    "publish", $DesktopProject,
    "-c", $Configuration,
    "-r", $RuntimeIdentifier,
    "--no-restore",
    "-m:1",
    "--disable-build-servers",
    "--self-contained", "true",
    "-p:Version=$Version",
    "-p:AssemblyVersion=$FourPartVersion",
    "-p:FileVersion=$FourPartVersion",
    "-p:InformationalVersion=$Version",
    "-p:PublishReadyToRun=false",
    "-o", $PublishDir
)

if ($SingleFile) {
    $PublishArgs += @("-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true")
}

if ($GoogleClientId) {
    $PublishArgs += "-p:FoxyNotesGoogleClientId=$GoogleClientId"
}

if ($GoogleClientSecret) {
    $PublishArgs += "-p:FoxyNotesGoogleClientSecret=$GoogleClientSecret"
}

& $DotnetCmd @PublishArgs
if ($LASTEXITCODE -ne 0) { throw "Falha no publish para $RuntimeIdentifier." }

$ExePath = Join-Path $PublishDir "FoxyNotes.Desktop.exe"
if (-not (Test-Path $ExePath)) {
    throw "Executável publicado não encontrado em $ExePath"
}

if ($UpdateManifestUrl -or $GoogleClientId -or $GoogleClientSecret) {
    $PkgConfig = @{
        updateManifestUrl = $UpdateManifestUrl
        oauth = @{
            googleClientId = $GoogleClientId
            googleClientSecret = $GoogleClientSecret
        }
    } | ConvertTo-Json -Depth 4
    Set-Content -Path (Join-Path $PublishDir "foxynotes.config.json") -Value $PkgConfig -Encoding UTF8
}

# Assinatura Authenticode opcional via signtool.exe quando FOXYNOTES_CERT_THUMBPRINT ou PFX estiver configurado
if ($env:FOXYNOTES_CERT_THUMBPRINT) {
    $SignTool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($SignTool) {
        Write-Host "==> Assinando executável com certificado ($env:FOXYNOTES_CERT_THUMBPRINT)..."
        & $SignTool.Source sign /sha1 $env:FOXYNOTES_CERT_THUMBPRINT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $ExePath
        if ($LASTEXITCODE -ne 0) { throw "Falha ao assinar executável." }
    }
}

# Localiza ISCC.exe (PATH ou instalações padrão do Inno Setup 7 / 6)
$IsccPath = $null
$IsccCmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if ($IsccCmd) {
    $IsccPath = $IsccCmd.Source
}
else {
    $CandidatePaths = @(
        (Join-Path ${env:ProgramFiles} "Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles} "Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe")
    )
    $IsccPath = $CandidatePaths | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}

$IssArch = if ($RuntimeIdentifier -eq "win-arm64") { "arm64" } else { "x64compatible" }
$InstallerTargetDir = Join-Path $ArtifactRoot "dist"
if (Test-Path $InstallerTargetDir) {
    Remove-Item -Path $InstallerTargetDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $InstallerTargetDir | Out-Null

if ($IsccPath) {
    $IssScript = Join-Path $PSScriptRoot "FoxyNotes.iss"
    Write-Host "==> Gerando instalador Windows via Inno Setup ($IsccPath)..."
    & $IsccPath "/DMyAppVersion=$Version" "/DPublishDir=$PublishDir" "/DOutputDir=$InstallerTargetDir" "/DMyArchMode=$IssArch" "/DMyRidLabel=$RuntimeIdentifier" $IssScript
    if ($LASTEXITCODE -ne 0) { throw "Falha no Inno Setup." }
}
else {
    Write-Host "==> Inno Setup (ISCC.exe) não encontrado; copiando executável publicado/portátil para $InstallerTargetDir."
    $PortableExe = Join-Path $InstallerTargetDir "FoxyNotes-Portable-$Version-$RuntimeIdentifier.exe"
    Copy-Item -Path $ExePath -Destination $PortableExe -Force
}

# Gera arquivos SHA-256 individuais e manifesto de atualização JSON
Get-ChildItem -Path $InstallerTargetDir -File | Where-Object { $_.Extension -in ".exe", ".msi", ".msix" } | ForEach-Object {
    $Hash = (Get-FileHash -Path $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$($_.FullName).sha256" -Value "$Hash *$($_.Name)" -NoNewline
}

$UpdateServerProj = Join-Path $RepoRoot "tools\FoxyNotes.UpdateServer\FoxyNotes.UpdateServer.csproj"
& $DotnetCmd build $UpdateServerProj --no-restore -m:1 --disable-build-servers -v:minimal
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar FoxyNotes.UpdateServer." }

$GenerateArgs = @("generate", "--dir", $InstallerTargetDir, "--version", $Version, "--base-url", $BaseUpdateUrl, "--notes", "Versao $Version para Windows ($RuntimeIdentifier).")
if ($DirectAssetUrls -or ($BaseUpdateUrl -match "github\.com/.+/releases")) {
    $GenerateArgs += "--direct-urls"
}
& $DotnetCmd run --no-build --project $UpdateServerProj -- @GenerateArgs
if ($LASTEXITCODE -ne 0) { throw "Falha ao gerar manifest.json de atualização." }

Write-Host "==> Concluído. Artefatos gerados em: $InstallerTargetDir"
