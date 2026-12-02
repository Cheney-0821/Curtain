#Requires -Version 5.1
param([Parameter(Mandatory, Position = 0)][scriptblock]$Command)

$localDirectory = Join-Path (Split-Path $PSScriptRoot -Parent) '.local'
$sdkDirectory = Join-Path $localDirectory 'dotnet'
if (!(Test-Path -LiteralPath (Join-Path $sdkDirectory 'dotnet.exe') -PathType Leaf)) {
    & $Command
    return
}

$tempDirectory = Join-Path $localDirectory 'tmp'
$cliDirectory = Join-Path $localDirectory 'cli'
$nugetDirectory = Join-Path $localDirectory 'nuget'
$directories = @{
    DOTNET_CLI_HOME = $cliDirectory
    NUGET_PACKAGES = Join-Path $nugetDirectory 'packages'
    NUGET_HTTP_CACHE_PATH = Join-Path $nugetDirectory 'http-cache'
    NUGET_PLUGINS_CACHE_PATH = Join-Path $nugetDirectory 'plugins-cache'
    NUGET_SCRATCH = Join-Path $nugetDirectory 'scratch'
    TEMP = $tempDirectory
    TMP = $tempDirectory
}
$buildEnvironment = $directories + @{
    CURTAIN_BUILD_ROOT = Split-Path $localDirectory -Parent
    DOTNET_ROOT = $sdkDirectory
    DOTNET_ROOT_X64 = $sdkDirectory
    PATH = "$sdkDirectory;$env:PATH"
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
}
$previousEnvironment = @{}
try {
    foreach ($directory in $directories.Values) {
        [void][IO.Directory]::CreateDirectory($directory)
    }
    foreach ($key in $buildEnvironment.Keys) {
        $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $buildEnvironment[$key], 'Process')
    }
    & $Command
} finally {
    foreach ($key in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key], 'Process')
    }
}
