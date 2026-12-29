param(
    [Parameter(Mandatory = $true)]
    [string]$InputHlsl,
    [Parameter(Mandatory = $true)]
    [string]$OutputBin
)

$ErrorActionPreference = 'Stop'

$inFile = (Resolve-Path $InputHlsl).Path
$outDir = Split-Path -Parent $OutputBin
if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir -Force | Out-Null
}

# Up-to-date check for fast incremental builds
if ((Test-Path $OutputBin) -and ((Get-Item $OutputBin).LastWriteTimeUtc -ge (Get-Item $inFile).LastWriteTimeUtc) -and ((Get-Item $OutputBin).Length -gt 0)) {
    exit 0
}

# Locate Windows SDK fxc.exe and d2d1effecthelpers.hlsli
$kitsRoots = @(
    $env:WindowsSdkDir,
    "${env:ProgramFiles(x86)}\Windows Kits\10",
    "${env:ProgramFiles}\Windows Kits\10"
) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path $_) } | Select-Object -Unique

$fxcPath = $null
$includeUm = $null

foreach ($kit in $kitsRoots) {
    $binRoot = Join-Path $kit 'bin'
    if (-not $fxcPath -and (Test-Path $binRoot)) {
        $fxcCandidate = Get-ChildItem -Path $binRoot -Filter 'fxc.exe' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\fxc\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if (-not $fxcCandidate) {
            $fxcCandidate = Get-ChildItem -Path $binRoot -Filter 'fxc.exe' -Recurse -ErrorAction SilentlyContinue |
                Sort-Object FullName -Descending |
                Select-Object -First 1
        }
        if ($fxcCandidate) {
            $fxcPath = $fxcCandidate.FullName
        }
    }

    $incRoot = Join-Path $kit 'Include'
    if (-not $includeUm -and (Test-Path $incRoot)) {
        $hdrCandidate = Get-ChildItem -Path $incRoot -Filter 'd2d1effecthelpers.hlsli' -Recurse -ErrorAction SilentlyContinue |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($hdrCandidate) {
            $includeUm = $hdrCandidate.DirectoryName
        }
    }
}

if (-not $fxcPath) {
    $cmd = Get-Command fxc.exe -ErrorAction SilentlyContinue
    if ($cmd) { $fxcPath = $cmd.Source }
}

if (-not $fxcPath) {
    throw "Unable to locate fxc.exe in Windows Kits 10 or PATH."
}
if (-not $includeUm) {
    throw "Unable to locate d2d1effecthelpers.hlsli in Windows Kits 10 Include directories."
}

$fxlibPath = [System.IO.Path]::ChangeExtension($OutputBin, '.fxlib')

# Pass 1: Compile D2D1 export shader function library
& $fxcPath $inFile /nologo /T lib_4_0_ps_only /D D2D_FUNCTION /D D2D_ENTRY=main /Fl $fxlibPath /I $includeUm
if ($LASTEXITCODE -ne 0) {
    throw "fxc pass 1 (lib_4_0_ps_only) failed with exit code $LASTEXITCODE."
}

# Pass 2: Compile full ps_4_0 shader and embed the linked export library in private data
& $fxcPath $inFile /nologo /T ps_4_0 /D D2D_FULL_SHADER /D D2D_ENTRY=main /E main /setprivate $fxlibPath /Fo $OutputBin /I $includeUm
if ($LASTEXITCODE -ne 0) {
    throw "fxc pass 2 (ps_4_0) failed with exit code $LASTEXITCODE."
}

Remove-Item -Path $fxlibPath -Force -ErrorAction SilentlyContinue
