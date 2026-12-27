#Requires -Version 7
# Runs the self-tests of a published Windows app: its native paths, before any window (src/Curio.App/SelfTests.cs). CI and
# scripts/release.ps1 run the same ones. The expected lines are the values the JIT tests pin (SelfTestTests,
# SelfTestsTests).
# Usage: scripts/self-tests.ps1 -App <publish folder>
param([Parameter(Mandatory)][string]$App)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$exe = Join-Path (Convert-Path -LiteralPath $App) 'Curio.exe'
$temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$updates = 'tests/fixtures/updates'

# `2>&1` keeps the one-line failure reason.
function Test-App([string]$expected, [string[]]$arguments) {
    $out = (& $exe @arguments 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw "self-test $($arguments[0]) failed: $out" }
    if ($out -cne $expected) { throw "self-test $($arguments[0]) printed: $out (expected $expected)" }
}

Push-Location -LiteralPath (Split-Path $PSScriptRoot)
$ffmpeg = $env:CURIO_FFMPEG_DIR
try {
    Test-App 'pixel=f8ac24e2effb97abc010297b8678a3cf8e281925db39981278228e3a5b026e67 phash=70e0a3de8319bcb5 t256=4x3 blocked=ok' `
        '--self-test-media', 'tests/fixtures/aot-sample.png'

    # Emptied so that only the published exes and the embedded manifest can satisfy it (ts-ahp.36).
    $env:CURIO_FFMPEG_DIR = $null
    Test-App 'duration=1000 frame=64x48' '--self-test-video', 'tests/fixtures/video'

    Test-App 'webp=ok' '--self-test-thumbs'

    # Recycles one file that the self-test creates itself in the temp folder (ts-aek: COM under NativeAOT).
    Test-App 'recycled=ok' '--self-test-recycle', $temp

    # SQLite calls back into the app for every row (the in_set function of tag search).
    Test-App 'tag search ok: 334 of 1000' '--self-test-tag-search'

    # The signature of an update, checked with the sample's own key. Nothing is installed.
    Test-App 'list=ok version=0.1.0' '--self-test-update-list', "$updates/releases.win.json", "$updates/releases.win.json.sig", "$updates/test-key.pub"

    # The format matrix (spec §7.5) prints one line per format; its exit code is the check.
    & $exe '--self-test-formats' tests/fixtures/formats | Out-String | Write-Output
    if ($LASTEXITCODE -ne 0) { throw 'self-test --self-test-formats failed' }
}
finally {
    $env:CURIO_FFMPEG_DIR = $ffmpeg
    Pop-Location
}
