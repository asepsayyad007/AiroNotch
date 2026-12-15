param([ValidateSet('Debug','Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'dist'

Write-Host "Building AiroSharePlay ($Configuration)..."
dotnet build (Join-Path $root 'AiroSharePlay.sln') -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$cargoBin = Join-Path $env:USERPROFILE '.cargo\bin'
if ((Test-Path $cargoBin) -and -not ($env:PATH -split ';' | Where-Object { $_ -eq $cargoBin })) {
    $env:PATH = "$cargoBin;$env:PATH"
}
$rustManifest = Join-Path $root 'src\engines\rust\Cargo.toml'
Write-Host "Building native Rust AirDrop engine..."
$cargoArgs = @('build', '--manifest-path', $rustManifest, '--release', '--locked')
if ($env:GITHUB_ACTIONS -ne 'true' -and (Test-Path (Join-Path $env:USERPROFILE '.cargo\registry\cache'))) {
    $cargoArgs += '--offline'
}
& cargo @cargoArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$rustExe = Join-Path $root 'src\engines\rust\target\release\airoshareplay-airdrop.exe'
$quickShareExe = Join-Path $root 'src\engines\rust\target\release\airoshareplay-quickshare.exe'
if (-not (Test-Path $rustExe)) { throw "Missing compiled Rust binary: $rustExe" }
if (-not (Test-Path $quickShareExe)) { throw "Missing compiled Rust binary: $quickShareExe" }

$appOut = Join-Path $root "src\AiroSharePlay.App\bin\$Configuration\net8.0-windows10.0.19041.0"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item -Path (Join-Path $appOut '*') -Destination $out -Recurse -Force

$svcOut = Join-Path $root "src\AiroSharePlay.Service\bin\$Configuration\net8.0-windows"
if (Test-Path (Join-Path $svcOut 'AiroSharePlayService.exe')) {
    Copy-Item -Path (Join-Path $svcOut 'AiroSharePlayService.*') -Destination $out -Force
}

foreach ($eng in @('airplay', 'airdrop', 'scripts')) {
    $srcEng = Join-Path $root "src\engines\$eng"
    if (Test-Path $srcEng) {
        $dstEng = Join-Path $out "engines\$eng"
        New-Item -ItemType Directory -Force $dstEng | Out-Null
        Copy-Item -Path (Join-Path $srcEng '*') -Destination $dstEng -Recurse -Force
        Remove-Item -Path (Join-Path $dstEng '__pycache__') -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Copy-Item -LiteralPath $rustExe -Destination (Join-Path $out 'engines\airdrop\airoshareplay-airdrop.exe') -Force
New-Item -ItemType Directory -Force (Join-Path $out 'engines\quickshare') | Out-Null
Copy-Item -LiteralPath $quickShareExe -Destination (Join-Path $out 'engines\quickshare\airoshareplay-quickshare.exe') -Force

$rtDir = Join-Path $root 'runtime'
foreach ($sub in @('python', 'pydeps', 'awdl', 'driver', 'radio', 'tap')) {
    $srcSub = Join-Path $rtDir $sub
    if (Test-Path $srcSub) {
        $dstSub = Join-Path $out $sub
        New-Item -ItemType Directory -Force $dstSub | Out-Null
        Copy-Item -Path (Join-Path $srcSub '*') -Destination $dstSub -Recurse -Force
        Remove-Item -Path (Join-Path $dstSub '__pycache__') -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$scSrc = Join-Path $root 'shortcuts'
if (Test-Path $scSrc) {
    $scDst = Join-Path $out 'shortcuts'
    New-Item -ItemType Directory -Force $scDst | Out-Null
    Copy-Item -Path (Join-Path $scSrc '*.shortcut') -Destination $scDst -Force -ErrorAction SilentlyContinue
}

Write-Host "Build staged in $out"
