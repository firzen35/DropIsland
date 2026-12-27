param(
    [string]$OutFile = "DropIsland.exe"
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc (.NET Framework 4.x is required)."
}

$src = Join-Path $scriptDir "DropIsland.cs"
$ico = Join-Path $scriptDir "assets\dropisland.ico"
$bh  = Join-Path $scriptDir "assets\blackhole.png"

if ([System.IO.Path]::IsPathRooted($OutFile)) {
    $outPath = $OutFile
} else {
    $outPath = Join-Path $scriptDir $OutFile
}

& $csc /nologo /target:winexe "/out:$outPath" `
    "/win32icon:$ico" `
    "/resource:$bh,DropIsland.blackhole.png" `
    "/resource:$ico,DropIsland.app.ico" `
    "$src"

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

$size = (Get-Item $outPath).Length
Write-Host ("Built successfully: {0} ({1:N0} bytes / {2:N2} MB)" -f $outPath, $size, ($size / 1MB))
