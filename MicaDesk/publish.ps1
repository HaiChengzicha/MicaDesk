param(
    [switch]$Standalone
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $PSScriptRoot 'MicaDesk.csproj'
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = 'dotnet' }

Get-Process MicaDesk -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

if ($Standalone) {
    $outDir = Join-Path $PSScriptRoot 'publish-standalone'
    if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
    & $dotnet publish $projPath -c Release -r win-x64 `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=none -p:DebugSymbols=false `
        -o $outDir --nologo

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $exe = Get-Item (Join-Path $outDir 'MicaDesk.exe')
    Write-Output ("STANDALONE_OK Path=" + $exe.FullName + " SizeMB=" + [math]::Round($exe.Length / 1MB, 2))
}
else {
    $tmpDir = Join-Path $repoRoot '.publish_tmp'
    if (Test-Path $tmpDir) { Remove-Item $tmpDir -Recurse -Force }
    & $dotnet publish $projPath -c Release -r win-x64 `
        --self-contained false `
        -p:PublishSingleFile=true `
        -p:DebugType=none -p:DebugSymbols=false `
        -o $tmpDir --nologo

    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $targetExe = Join-Path $repoRoot 'MicaDesk.exe'
    Copy-Item (Join-Path $tmpDir 'MicaDesk.exe') $targetExe -Force
    Remove-Item $tmpDir -Recurse -Force

    $exe = Get-Item $targetExe
    Write-Output ("LIGHTWEIGHT_OK Path=" + $exe.FullName + " SizeMB=" + [math]::Round($exe.Length / 1MB, 2))
}
