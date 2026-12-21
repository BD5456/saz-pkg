[CmdletBinding()]
param([string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'src\SazPkg\SazPkg.csproj'
[xml]$xml = Get-Content -LiteralPath $project -Raw
$version = [string]$xml.Project.PropertyGroup.Version
$runtimeVersion = [string]$xml.Project.PropertyGroup.RuntimeFrameworkVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Unexpected project version.' }
$output = [IO.Path]::GetFullPath((Join-Path $root ('dist\SAZ-PKG-' + $version + '-win-x64')))
if (-not $output.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Output escaped project.' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Push-Location $root
try {
    & $DotNet restore $project -r win-x64 --source 'https://api.nuget.org/v3/index.json' --disable-parallel
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    & $DotNet publish $project -c Release -r win-x64 --self-contained true --no-restore `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -o $output --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    foreach ($file in @('README.md','README.zh-CN.md','FORMAT.md','LICENSE','NOTICE','THIRD_PARTY_NOTICES.md','ACKNOWLEDGEMENTS.md','global.json','VALIDATION.md')) {
        Copy-Item -LiteralPath (Join-Path $root $file) -Destination (Join-Path $output $file) -Force
    }
    foreach ($dir in @('src\SazPkg','scripts','tests','licenses')) {
        New-Item -ItemType Directory -Path (Join-Path $output $dir) -Force | Out-Null
    }
    $sourceFiles = @('SazPkg.csproj','Archive.cs','Cipher.cs','SafeOutput.cs','Program.cs')
    foreach ($file in $sourceFiles) {
        Copy-Item -LiteralPath (Join-Path $root ('src\SazPkg\' + $file)) -Destination (Join-Path $output ('src\SazPkg\' + $file)) -Force
    }
    foreach ($file in @('reference_codec.py','test_tool.py')) {
        Copy-Item -LiteralPath (Join-Path $root ('tests\' + $file)) -Destination (Join-Path $output ('tests\' + $file)) -Force
    }
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $output 'scripts\build.ps1') -Force
    $packagesLine = (& $DotNet nuget locals global-packages --list | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0) { throw 'Could not locate NuGet runtime notices.' }
    $packageRoot = ($packagesLine -replace '^global-packages:\s*','').Trim()
    $runtime = Join-Path $packageRoot ('microsoft.netcore.app.runtime.win-x64\' + $runtimeVersion)
    Copy-Item -LiteralPath (Join-Path $runtime 'LICENSE.TXT') -Destination (Join-Path $output 'licenses\DOTNET-LICENSE.txt') -Force
    Copy-Item -LiteralPath (Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $output 'licenses\DOTNET-THIRD-PARTY-NOTICES.txt') -Force
    & (Join-Path $output 'SAZ-PKG.exe') --version
    if ($LASTEXITCODE -ne 0) { throw 'Published executable failed its startup check.' }
    Get-FileHash -LiteralPath (Join-Path $output 'SAZ-PKG.exe') -Algorithm SHA256 | Format-List
    Write-Output "Release folder: $output"
    Write-Output 'Run the integration suite and real-package acceptance checks before creating a release ZIP.'
} finally { Pop-Location }
