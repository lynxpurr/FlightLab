# Run the same model-free CT-06/07 regression locally and on Windows CI.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$launcher = Join-Path $root 'FlyBrain.cmd'
$reports = Join-Path $root 'reports\flybrain'

# Ignore unrelated concurrent runs and reject stale or repeated paths in this run's output.
$seen = @{}
if (Test-Path -LiteralPath $reports) {
    Get-ChildItem -LiteralPath $reports -Directory -Force |
        ForEach-Object { $seen[$_.FullName] = $true }
}
$baseline = $null
foreach ($afterCommit in $false, $true) {
    $flags = @()
    if ($afterCommit) { $flags = @('--after-commit') }
    & $launcher coast smoke --teacher native @flags | Write-Output -OutVariable log
    if ($LASTEXITCODE -ne 0) { throw "Coast teacher smoke failed ($LASTEXITCODE)" }

    $complete = @(foreach ($line in $log) {
        if ($line -cnotmatch '^Coast game records: (.+)$') { continue }
        $dir = $Matches[1]
        if ([IO.Path]::GetDirectoryName($dir) -ne $reports -or $seen.ContainsKey($dir)) {
            throw "Unexpected or repeated coast recording: $dir"
        }
        $seen[$dir] = $true
        $record = Get-Content -LiteralPath (Join-Path $dir 'summary.json') -Raw | ConvertFrom-Json
        $tag = $record.PSObject.Properties['AfterCommit']
        if ($afterCommit) {
            if ($null -eq $tag -or $tag.Value -isnot [bool] -or !$tag.Value) {
                throw "Missing post-commit schedule flag: $dir"
            }
        } elseif ($null -ne $tag) {
            throw "Unexpected schedule flag on original recording: $dir"
        }
        if ($record.End -cne 'Complete') { continue }
        if ($record.Policy -cne 'R' -or $record.Solver -cne 'Native' -or
            $record.Case -cne 'S5' -or !$record.Score.Passed) {
            throw "Expected a passing Native S5 teacher flight: $dir"
        }
        $flight = @($record.Seed, $record.Tick, $record.Windows, $record.StateHash, $record.WorldHash,
                    ($record.Score | ConvertTo-Json -Compress -Depth 20)) -join '|'
        if (!$afterCommit) {
            $baseline = $flight
        } elseif ($baseline -cne $flight) {
            throw "Teacher flight changed across coast schedules: $dir"
        }
        $dir
    })
    $markers = @($log -clike 'Coast completed:*')
    if ($complete.Count -ne 1 -or $markers.Count -ne 1 -or $markers[0] -cne "Coast completed: $($complete[0])") {
        throw 'Expected exactly one completed coast recording matching the smoke output'
    }

    & $launcher coast verify-game $complete[0]
    if ($LASTEXITCODE -ne 0) { throw "Coast teacher replay failed ($LASTEXITCODE)" }
}
Write-Output 'PASS coast teacher replay and matching flight under both schedules'
