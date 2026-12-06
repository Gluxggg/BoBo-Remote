param(
    [string] $BoBoExe = '.\dist\BoBo远程-Windows-x64\BoBo远程.exe',
    [string] $Presets = 'lan-clean,wifi-random-5pct,wifi-burst-loss,isp-peak-jitter,asymmetric-uplink-spike',
    [int] $DurationSec = 4,
    [int] $Width = 1280,
    [int] $Height = 720,
    [int] $Fps = 60,
    [int] $BitrateKbps = 12000,
    [string] $ReportMd = '',
    [string] $ReportJson = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$exeFull = if ([System.IO.Path]::IsPathRooted($BoBoExe)) { $BoBoExe } else { Join-Path $repoRoot $BoBoExe }
if (-not (Test-Path -LiteralPath $exeFull)) { throw "BoBo executable not found: $exeFull" }

$tmpDir = Join-Path $env:TEMP ('bobo-netem-e2e-run-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
try {
    $netemBin = Join-Path $tmpDir 'bobo-netem.exe'
    Write-Host '=== Building tools/bobo-netem ==='
    Push-Location (Join-Path $repoRoot 'tools\bobo-netem')
    try {
        $env:CGO_ENABLED = '0'
        go build -o $netemBin .
        if ($LASTEXITCODE -ne 0) { throw "go build bobo-netem failed ($LASTEXITCODE)" }
    } finally {
        Pop-Location
    }

    $runExe = Join-Path $tmpDir 'BoBoRemote-e2e.exe'
    Copy-Item -LiteralPath $exeFull -Destination $runExe -Force
    Unblock-File -LiteralPath $runExe -ErrorAction SilentlyContinue

    $argList = @(
        '--netem-e2e',
        "`"--netem-exe=$netemBin`"",
        "`"--presets=$Presets`"",
        "--duration-sec=$DurationSec",
        "--width=$Width",
        "--height=$Height",
        "--fps=$Fps",
        "--bitrate-kbps=$BitrateKbps"
    )
    if (-not [string]::IsNullOrWhiteSpace($ReportMd)) {
        $mdFull = if ([System.IO.Path]::IsPathRooted($ReportMd)) { $ReportMd } else { Join-Path $repoRoot $ReportMd }
        $argList += "`"--report-md=$mdFull`""
    }
    if (-not [string]::IsNullOrWhiteSpace($ReportJson)) {
        $jsFull = if ([System.IO.Path]::IsPathRooted($ReportJson)) { $ReportJson } else { Join-Path $repoRoot $ReportJson }
        $argList += "`"--report-json=$jsFull`""
    }

    Write-Host "=== Running real Host -> bobo-netem -> Client E2E ($Presets, ${DurationSec}s/scenario) ==="
    $proc = Start-Process -FilePath $runExe -ArgumentList $argList -Wait -PassThru
    $ec = $proc.ExitCode
    $logFile = Join-Path $env:TEMP 'bobo-netem-e2e.log'
    if (Test-Path -LiteralPath $logFile) {
        Get-Content -LiteralPath $logFile -Encoding UTF8 | ForEach-Object { Write-Host $_ }
    }
    Write-Host ("REAL_NETEM_E2E_EXIT=" + $ec)
    exit $ec
} finally {
    Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
