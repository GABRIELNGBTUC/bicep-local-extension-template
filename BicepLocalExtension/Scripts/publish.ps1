param(
    [Parameter(Mandatory=$false)]
    [string] $ExtensionName = 'my-ext',
    [Parameter(Mandatory=$false)]
    [string] $Target,
    [Parameter(Mandatory=$true)]
    [string] $ProjectNamespace,
    [Parameter(Mandatory=$false)]
    [string] $Version
)

# Fail fast: stop if dotnet publish or bicep returns a non-zero exit code (PowerShell 7.3+)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

# Ensure we are running from the project root directory (one level up from the Scripts folder)
Push-Location (Join-Path $PSScriptRoot '..')
try {

$publishTarget = if ([string]::IsNullOrWhiteSpace($Target)) { "./bin/$($ExtensionName)" } else { $Target }

# Stamp the assembly with the extension version when one is provided
$versionArgs = @()
if (-not [string]::IsNullOrWhiteSpace($Version)) { $versionArgs += "-p:Version=$Version" }

dotnet publish --configuration release -r osx-arm64 . @versionArgs
dotnet publish --configuration release -r linux-x64 . @versionArgs
dotnet publish --configuration release -r win-x64 . @versionArgs

bicep publish-extension --bin-osx-arm64 ./bin/release/net11.0/osx-arm64/publish/$($ProjectNamespace) --bin-linux-x64 ./bin/release/net11.0/linux-x64/publish/$($ProjectNamespace) --bin-win-x64 ./bin/release/net11.0/win-x64/publish/$($ProjectNamespace).exe --target $publishTarget --force
}
finally {
    Pop-Location
}
