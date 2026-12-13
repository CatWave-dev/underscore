# Runs Hauler on a mixed folder a few times and prints, twice a second: the model's time left, a plain MB/s
# estimate, and what the truth turned out to be. For tuning the estimate.
#   -Dest "X:\some\hauler-bench" (another drive)   -Runs 3   -Order small-first | large-first
param([string]$Dest = '', [int]$Runs = 3, [int]$Small = 40000, [int]$Medium = 150, [int]$Large = 4, [switch]$Keep)

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'app\Hauler.exe'
$work = Join-Path $root 'bench-tmp'
if (-not $Dest) { $Dest = Join-Path $work 'dst' }
if ($Dest -notmatch 'hauler') { 'the destination path must contain "hauler" (it gets wiped)'; exit 1 }
function Wipe([string]$dir) { if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -Confirm:$false } }

$src = Join-Path $work 'mixed'
if (-not (Test-Path $src)) {
    'making test data...'
    $rnd = New-Object Random 7
    $buf = New-Object byte[] (16MB)
    $rnd.NextBytes($buf)
    for ($i = 0; $i -lt $Small; $i++) {
        $d = Join-Path $src ('small\d{0:000}' -f ($i % 200))
        if ($i -lt 200) { [IO.Directory]::CreateDirectory($d) | Out-Null }
        $fs = [IO.File]::Create((Join-Path $d "f$i.dat")); $fs.Write($buf, 0, 1500 + (($i * 7919) % 30000)); $fs.Close()
    }
    foreach ($set in @(@('medium', $Medium, 2), @('large', $Large, 125))) {
        $d = Join-Path $src $set[0]
        [IO.Directory]::CreateDirectory($d) | Out-Null
        for ($i = 0; $i -lt $set[1]; $i++) {
            $fs = [IO.File]::Create((Join-Path $d "$($set[0])$i.bin"))
            for ($w = 0; $w -lt $set[2]; $w++) { $fs.Write($buf, 0, $buf.Length) }
            $fs.Close()
        }
    }
}
foreach ($run in 1..$Runs) {
    Wipe $Dest
    [IO.Directory]::CreateDirectory($Dest) | Out-Null
    $out = Join-Path $work "trace-$run.txt"
    Remove-Item $out -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe -ArgumentList @('--run', 'copy', "`"$src`"", "`"$Dest`"", "`"$out`"") -Wait | Out-Null
    ''
    "== run $run"
    Get-Content $out -Encoding UTF8
}
Wipe $Dest
if (-not $Keep) { Wipe $work }
exit 0
