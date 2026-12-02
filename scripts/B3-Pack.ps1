param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(?:-beta\.\d+(?:\.\d+)*)?$')]
    [string]$Version,
    [switch]$PublishOnly,
    [switch]$TestSettings,
    [string]$ArtifactRoot
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$packSdk = Join-Path $repo '.local/dotnet'
if ((Test-Path -LiteralPath (Join-Path $packSdk 'dotnet.exe')) -and $env:CURTAIN_BUILD_ROOT -ne $repo) {
    $packScript = $PSCommandPath
    $packArguments = $PSBoundParameters
    & (Join-Path $PSScriptRoot 'With-BuildEnvironment.ps1') { & $packScript @packArguments }
    return
}
$project = Join-Path $repo 'src/Curtain.App/Curtain.App.csproj'
$versionMapPath = Join-Path $repo 'release/diagnostic-version-map.json'
$versionMap = Get-Content -LiteralPath $versionMapPath -Raw | ConvertFrom-Json
$mapping = @($versionMap.PSObject.Properties | Where-Object { $_.Value -eq $Version })
if ($mapping.Count -ne 1) { throw 'Version must have exactly one registered FileVersion mapping.' }
if (@($versionMap.PSObject.Properties.Value | Group-Object | Where-Object Count -gt 1).Count) {
    throw 'Duplicate product versions in diagnostic version map.'
}
$fileVersion = $mapping[0].Name
if ($fileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$' -or
    @($fileVersion.Split('.') | Where-Object { [int]$_ -gt 65535 }).Count) { throw 'Invalid numeric FileVersion.' }
$assemblyVersion = '0.2.0.0'
$artifactRootPath = if ([string]::IsNullOrWhiteSpace($ArtifactRoot)) {
    Join-Path $repo 'artifacts/B3'
} else {
    [System.IO.Path]::GetFullPath($ArtifactRoot)
}
$publishName = if ($PublishOnly) { "publish-check-$Version" } else { "publish-$Version" }
$publish = Join-Path $artifactRootPath $publishName
$releaseFeed = Join-Path $artifactRootPath 'r2-feed-beta'
$installerArchive = Join-Path $artifactRootPath "installer-$Version"

New-Item -ItemType Directory -Force -Path $artifactRootPath | Out-Null
foreach ($target in @($publish) + $(if ($PublishOnly) { @() } else { @($releaseFeed, $installerArchive) })) {
    if (Test-Path -LiteralPath $target) {
        if ((Get-ChildItem -LiteralPath $target -Force -ErrorAction SilentlyContinue | Measure-Object).Count -gt 0) {
            throw "Refusing to overwrite non-empty release output: $target"
        }
    }
}

# A successful build does not prove that a WinUI 3 Publish folder can start.
# The -PublishOnly switch lets us test the actual shipping binaries first.
New-Item -ItemType Directory -Force -Path $publish | Out-Null

dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish `
  -p:CurtainTestSettings=$($TestSettings.ToString().ToLowerInvariant()) -p:Platform=x64 -p:Version=$Version -p:AssemblyVersion=$assemblyVersion -p:FileVersion=$fileVersion `
  -p:InformationalVersion=$Version -p:CurtainDistributionKind=PortableOrUnpacked -p:WindowsAppSDKSelfContained=true `
  -p:EnableMsixTooling=true -p:PublishReadyToRun=false `
  -p:PublishSingleFile=false -p:PublishTrimmed=false `
  -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
$publishedExe = Join-Path $publish 'Curtain.App.exe'
if (-not (Test-Path $publishedExe)) { throw 'Curtain.App.exe missing after publish' }
foreach ($binary in @($publishedExe, (Join-Path $publish 'Curtain.App.dll'))) {
    $info = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($binary)
    if ($info.FileVersion -ne $fileVersion -or $info.ProductVersion.Split('+')[0] -ne $Version) {
        throw "Published version metadata mismatch: $binary"
    }
}
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $publish 'Curtain.App.dll')).Version.ToString() -ne $assemblyVersion) {
    throw 'Published AssemblyVersion mismatch.'
}
Copy-Item -LiteralPath $versionMapPath -Destination (Join-Path $publish 'diagnostic-version-map.json')
Get-ChildItem -LiteralPath $publish -Filter '*.pdb' -File -Recurse | Remove-Item -Force

# Keep the notices beside every published build and inside the Velopack packages.
$projectLicense = Join-Path $repo 'LICENSE'
$licenseSource = Join-Path $repo 'licenses/third-party'
$noticesSource = Join-Path $repo 'docs/THIRD-PARTY-NOTICES.md'
if (-not (Test-Path $projectLicense)) { throw 'Project LICENSE is missing' }
if (-not (Test-Path $licenseSource)) { throw 'Third-party license files are missing' }
if (-not (Test-Path $noticesSource)) { throw 'THIRD-PARTY-NOTICES.md is missing' }
$licenseDestination = Join-Path $publish 'licenses'
if (Test-Path $licenseDestination) {
    Remove-Item -LiteralPath $licenseDestination -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $licenseDestination | Out-Null
Copy-Item -LiteralPath $licenseSource -Destination $licenseDestination -Recurse -Force
Copy-Item -LiteralPath $noticesSource -Destination (Join-Path $publish 'THIRD-PARTY-NOTICES.md') -Force
Copy-Item -LiteralPath $projectLicense -Destination (Join-Path $publish 'LICENSE') -Force
Write-Host "Artifact root: $artifactRootPath"
Write-Host "Publish output: $publish"
Write-Host 'Project LICENSE, third-party license files and notices copied into publish output.'

if ($PublishOnly) {
    Write-Host 'Publish-only complete. Start the published EXE manually and confirm the main UI opens before packing.'
    return
}

# Only package the publish folder after the direct-publish startup check passes.
New-Item -ItemType Directory -Force -Path $releaseFeed,$installerArchive | Out-Null

dotnet tool restore
if ($LASTEXITCODE -ne 0) { throw 'dotnet tool restore failed' }

dotnet tool run vpk -- pack --packId CurtainPrivacy `
  --packVersion $Version --packTitle Curtain --packDir $publish `
  --mainExe Curtain.App.exe --runtime win-x64 --channel win `
  --icon (Join-Path $repo "src/Curtain.App/Assets/Curtain.ico") `
  --outputDir $releaseFeed
if ($LASTEXITCODE -ne 0) { throw 'vpk pack failed' }

$payload = Join-Path $releaseFeed 'CurtainPrivacy-win-Setup.exe'
$setup = Join-Path $installerArchive "CurtainPrivacy-$Version-Setup.exe"
& (Join-Path $PSScriptRoot 'Build-CurtainSetup.ps1') -PayloadPath $payload -OutputPath $setup -Version $Version -FileVersion $fileVersion
Write-Host "Release feed: $releaseFeed"
Write-Host "Installer archive: $installerArchive"
Write-Host 'This public source candidate does not provide an upload script. Release is handled by the project maintainer using a separate release process.'
