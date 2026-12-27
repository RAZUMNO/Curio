#Requires -Version 7
# Makes a release of Curio (MU spec §8): builds, signs and publishes it, on the owner's PC and in GitHub Actions alike.
# docs/releasing.md says how to use it.
#
#   scripts/release.ps1 -Version 0.1.0 [-Phase All|Build|Sign|Publish] [-KeyFile <pem>] [-From <folder>] [-Trial]
#
# Build    checks the repository, publishes the app, runs CI's checks on it and packs it into artifacts/release/<version>.
# Sign     signs the list of versions and lets the app of that very package check the signature with its built-in keys.
# Publish  uploads the four files as a draft test version and then publishes it.
# -From    packs a folder that is there already (a trial on Linux). What it makes is never uploaded.
# -Trial   builds a commit that is not origin's main (the Windows checklist, before a merge). Never signed or uploaded.
#
# The private key comes from CURIO_UPDATE_KEY or -KeyFile. It is never an argument, never printed, never written.
param(
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('All', 'Build', 'Sign', 'Publish')][string]$Phase = 'All',
    [string]$KeyFile,
    [string]$From,
    [switch]$Trial
)

Set-StrictMode -Version 3
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

# The repository the installed app asks (ReleaseFeed.Repository).
$repository = 'RAZUMNO/Curio'
$root = Split-Path $PSScriptRoot
$folder = "artifacts/release/$Version"
# What Build made and from what, so that Sign and Publish notice when something changed in between.
$recordFile = "$folder.json"
$publishFolder = 'artifacts/publish/win-x64'
$notes = "docs/releases/$Version.md"
$package = "CurioApp-$Version-full.nupkg"
$built = @('Curio-Setup.exe', $package, 'releases.win.json')
$signature = 'releases.win.json.sig'

function Stop-Release([string]$message) { throw $message }

function Assert-Exit([string]$what) {
    if ($LASTEXITCODE -ne 0) { Stop-Release "$what failed" }
}

function Get-Sha256([string]$file) { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() }

# A path as the caller wrote it, before the script changes folder. The message does not repeat it: what was given by
# mistake could be the key itself.
function Resolve-Given([string]$path, [string]$what, [string]$type) {
    try {
        $full = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($path)
        if (Test-Path -LiteralPath $full -PathType $type) { return $full }
    }
    catch { }
    Stop-Release "there is no $what where $($what -eq 'key file' ? '-KeyFile' : '-From') says"
}

function Assert-Version {
    $number = '(0|[1-9][0-9]{0,4})'
    if ($Version -cnotmatch "^$number\.$number\.$number\z" -or ($Matches[1..3] | Where-Object { [int]$_ -gt 65535 })) {
        Stop-Release "'$Version' is not a version: it has three numbers, such as 0.1.0"
    }
}

function Assert-Clean {
    $changes = @(git status --porcelain)
    Assert-Exit 'git status'
    if ($changes.Count -ne 0) { Stop-Release "the working copy has uncommitted changes:`n$($changes -join "`n")" }
}

function Assert-Main([string]$commit) {
    $main = @(git ls-remote origin refs/heads/main)
    Assert-Exit 'asking origin for its main'
    if ($main.Count -ne 1 -or ($main[0] -split "`t")[0] -cne $commit) {
        Stop-Release 'this commit is not origin''s main: a release is made of main as it is now, so update main and build again'
    }
}

# The checks ask origin, the upload goes to $repository: they must be one. The address is not repeated, as it can hold a
# password.
function Assert-Origin {
    $address = git config --get remote.origin.url
    Assert-Exit 'reading the address of origin'
    $hosts = '(https://([^/@]*@)?github\.com/|git@github\.com:|ssh://git@github\.com(:22)?/)'
    if ($address -notmatch "^$hosts$([regex]::Escape($repository))(\.git)?/?\z") {
        Stop-Release "origin is not github.com/$repository, where the release would be uploaded"
    }
}

function Assert-Newer {
    $tags = @(git ls-remote --tags --refs origin 'v*')
    Assert-Exit 'asking origin for its tags'
    foreach ($line in $tags) {
        if ($line -cmatch 'refs/tags/v([0-9]+\.[0-9]+\.[0-9]+)$' -and [version]$Matches[1] -ge [version]$Version) {
            Stop-Release "$Version is not newer than v$($Matches[1]), which origin has already"
        }
    }
}

function Assert-Notes {
    if (-not (Test-Path -LiteralPath $notes -PathType Leaf)) { Stop-Release "$notes is missing: a few sentences on what is new" }
}

# The programs must be the ones their manifest names, and the manifest that of today's build scripts. The app carries the
# manifest and refuses other programs, so a wrong folder would make a Curio without videos.
function Assert-Ffmpeg {
    $manifestFile = 'artifacts/ffmpeg/ffmpeg-manifest.json'
    foreach ($file in $manifestFile, 'artifacts/ffmpeg/ffmpeg.exe', 'artifacts/ffmpeg/ffprobe.exe') {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            Stop-Release "$file is missing: artifacts/ffmpeg holds the unpacked ffmpeg-win64 build of a CI run on main (docs/releasing.md)"
        }
    }
    $manifest = Get-Content -LiteralPath $manifestFile -Raw | ConvertFrom-Json
    foreach ($program in @{ Name = 'ffmpeg.exe'; Sha256 = $manifest.FfmpegSha256 }, @{ Name = 'ffprobe.exe'; Sha256 = $manifest.FfprobeSha256 }) {
        if ((Get-Sha256 "artifacts/ffmpeg/$($program.Name)") -ne $program.Sha256) {
            Stop-Release "artifacts/ffmpeg/$($program.Name) is not the file its manifest names"
        }
    }
    # As scripts/ffmpeg/build.sh does it: the hash of sha256sum's lines for the two scripts.
    $sums = -join ('versions.sh', 'build.sh' | ForEach-Object { "$(Get-Sha256 "scripts/ffmpeg/$_")  $_`n" })
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($sums)))
    if ($hash -ne $manifest.ConfigHash) {
        Stop-Release 'artifacts/ffmpeg was not made from today''s scripts/ffmpeg: take the build of a CI run on main'
    }
}

# Without a key built in, no installed Curio accepts anything. Every P-256 public key begins with these letters.
function Assert-KeysBuiltIn {
    if ((Get-Content -LiteralPath 'src/Curio.Online/Updates/ReleaseKeys.cs' -Raw) -cnotmatch '"MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE[A-Za-z0-9+/]+=*"') {
        Stop-Release 'no public key is built in (src/Curio.Online/Updates/ReleaseKeys.cs), so nothing can be signed'
    }
}

function Assert-KeyGiven {
    if (-not $KeyFile -and [string]::IsNullOrWhiteSpace($key)) { Stop-Release 'no key: give -KeyFile or set CURIO_UPDATE_KEY' }
}

# The list names one whole package: the one beside it, of this version.
function Assert-Package {
    $assets = @((Get-Content -LiteralPath "$folder/releases.win.json" -Raw | ConvertFrom-Json).Assets)
    $full = @($assets | Where-Object { $_.Type -ceq 'Full' })
    if ($full.Count -ne 1 -or $full[0].PackageId -cne 'CurioApp' -or $full[0].Version -cne $Version -or $full[0].FileName -cne $package `
            -or $full[0].Size -ne (Get-Item -LiteralPath "$folder/$package").Length `
            -or $full[0].SHA256 -ne (Get-Sha256 "$folder/$package")) {
        Stop-Release "releases.win.json does not name exactly one whole package, $package with its size and hash"
    }
}

function Read-Record {
    if (-not (Test-Path -LiteralPath $recordFile -PathType Leaf)) { Stop-Release "$Version is not built: run -Phase Build first" }
    Get-Content -LiteralPath $recordFile -Raw | ConvertFrom-Json -AsHashtable
}

function Write-Record($record) { $record | ConvertTo-Json | Set-Content -LiteralPath $recordFile }

function Assert-Files($record, [string[]]$names) {
    foreach ($name in $names) {
        $file = "$folder/$name"
        if (-not $record.files.ContainsKey($name) -or -not (Test-Path -LiteralPath $file -PathType Leaf) `
                -or (Get-Sha256 $file) -ne $record.files[$name]) {
            Stop-Release "$file is missing or changed since it was built or signed: build again"
        }
    }
}

# A PC that was off for a while sees only the newest release, and knows only the keys of its own version: the signature
# must fit one of the keys of every version that was released. The tags say which those are.
function Assert-ReleasedKeys {
    $tags = @(git ls-remote --tags --refs origin 'v*')
    Assert-Exit 'asking origin for its tags'
    if ($tags.Count -eq 0) { return }
    # Fetched, as the checkout of GitHub Actions is shallow; under names of their own, so that no local tag is touched.
    git fetch --quiet --no-tags origin '+refs/tags/v*:refs/release-check/v*'
    Assert-Exit 'fetching the tags of origin'

    $list = [IO.File]::ReadAllBytes((Convert-Path -LiteralPath "$folder/releases.win.json"))
    $signed = [Convert]::FromBase64String((Get-Content -LiteralPath "$folder/$signature" -Raw))
    foreach ($line in $tags) {
        $released = ($line -split "`t")[1] -replace '^refs/tags/', ''
        $source = git show "refs/release-check/${released}:src/Curio.Online/Updates/ReleaseKeys.cs"
        Assert-Exit "reading the keys of $released (src/Curio.Online/Updates/ReleaseKeys.cs at that tag)"
        $code = @($source) -notmatch '^\s*//' -join "`n"
        $fits = $false
        foreach ($match in [regex]::Matches($code, '"(MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE[A-Za-z0-9+/]+=*)"')) {
            $public = [Security.Cryptography.ECDsa]::Create()
            try {
                $read = 0
                $public.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($match.Groups[1].Value), [ref]$read)
                if ($public.VerifyData($list, $signed, [Security.Cryptography.HashAlgorithmName]::SHA256)) { $fits = $true }
            }
            finally { $public.Dispose() }
        }
        if (-not $fits) {
            Stop-Release "the signature fits no key of $released, so an installed Curio of that version would never get this release. See ""Changing the keys"" in docs/releasing.md"
        }
    }
}

# The app that will be installed, taken out of the very package, checks the list with the keys built into it.
function Test-Signature {
    $unpacked = Join-Path ([IO.Path]::GetTempPath()) "curio-release-$([guid]::NewGuid().ToString('N'))"
    try {
        [IO.Compression.ZipFile]::ExtractToDirectory((Convert-Path -LiteralPath "$folder/$package"), $unpacked)
        $app = Join-Path $unpacked 'lib' 'app' 'Curio.exe'
        if (-not $IsWindows) { chmod +x $app }
        $out = (& $app --self-test-update-list (Convert-Path -LiteralPath "$folder/releases.win.json") `
            (Convert-Path -LiteralPath "$folder/$signature") 2>&1 | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $out -cne "list=ok version=$Version") {
            Stop-Release "the app does not accept the signed list: is the key one of those in ReleaseKeys.cs? See ""Changing the keys"" in docs/releasing.md. It said: $out"
        }
    }
    finally {
        Remove-Item -LiteralPath $unpacked -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Git's own bash: on Windows, `bash` alone may be that of the Linux subsystem.
function Find-Bash {
    if (-not $IsWindows) { return 'bash' }
    $bash = Join-Path (git --exec-path) '../../../bin/bash.exe'
    if (-not (Test-Path -LiteralPath $bash)) { Stop-Release 'Git''s bash is missing: install Git for Windows' }
    $bash
}

function Invoke-Build {
    Assert-Version
    if (-not $From) {
        $props = ([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).SelectSingleNode('//Version').InnerText
        if ($props -cne $Version) { Stop-Release "Directory.Build.props says $props, not $Version" }
        Assert-Clean
        Assert-Newer
        Assert-Notes
        Assert-Ffmpeg
        $commit = git rev-parse HEAD
        Assert-Exit 'git rev-parse'
        if (-not $Trial) { Assert-Main $commit }
    }

    # Empty, so that the list holds one package and nothing of an earlier try is taken along.
    foreach ($old in $recordFile, $folder) {
        if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force }
    }

    $app = $From
    if (-not $From) {
        if (Test-Path -LiteralPath $publishFolder) { Remove-Item -LiteralPath $publishFolder -Recurse -Force }
        dotnet publish src/Curio.App/Curio.App.csproj -c Release -r win-x64 -o $publishFolder | Out-Host
        Assert-Exit 'dotnet publish'
        $bash = Find-Bash
        & $bash scripts/check-publish-size.sh $publishFolder 130 | Out-Host
        Assert-Exit 'the size check'
        & $bash scripts/check-publish-notices.sh $publishFolder | Out-Host
        Assert-Exit 'the licence check'
        & (Join-Path $PSScriptRoot 'self-tests.ps1') -App $publishFolder | Out-Host
        $app = $publishFolder
    }

    dotnet tool restore | Out-Host
    Assert-Exit 'dotnet tool restore'
    $packed = dotnet vpk '[win]' pack -r win-x64 --packId CurioApp --packTitle Curio --packVersion $Version --mainExe Curio.exe `
        --packAuthors RAZUMNO --icon src/Curio.App/Assets/curio.ico --shortcuts StartMenuRoot --delta None --noPortable `
        --packDir $app --outputDir $folder 2>&1 | ForEach-Object { Write-Host "$_"; "$_" }
    # vpk can log an error, leave the package half made and still end with 0.
    if ($LASTEXITCODE -ne 0 -or @($packed) -cmatch '\[[0-9:]+ (ERR|FTL)\]') { Stop-Release 'vpk pack failed: see its lines above' }
    Move-Item -LiteralPath "$folder/CurioApp-win-Setup.exe" -Destination "$folder/Curio-Setup.exe"
    Assert-Package

    $files = @{}
    foreach ($name in $built) { $files[$name] = Get-Sha256 "$folder/$name" }
    Write-Record @{
        version = $Version; commit = "$($From ? '' : $commit)"; trial = [bool]($From -or $Trial); unmerged = [bool]$Trial; files = $files
    }
    Write-Host "Built $Version into $folder"
    if ($Trial) { Write-Host 'A trial: it is neither signed nor uploaded.' }
}

function Invoke-Sign {
    Assert-Version
    Assert-KeysBuiltIn
    Assert-KeyGiven
    $record = Read-Record
    if ($record.version -cne $Version) { Stop-Release "$recordFile is not of $Version" }
    if ($record.unmerged) { Stop-Release "$folder was built with -Trial: it is never signed" }
    Assert-Files $record $built
    Assert-Package

    # Built without the key in the environment: only the tool itself gets it.
    $tool = 'artifacts/tools/release'
    dotnet build tools/Curio.Release/Curio.Release.csproj -c Release -o $tool | Out-Host
    Assert-Exit 'building the key tool'
    if (Test-Path -LiteralPath "$folder/$signature") { Remove-Item -LiteralPath "$folder/$signature" }
    $arguments = @("$tool/Curio.Release.dll", 'sign', "$folder/releases.win.json")
    try {
        if ($KeyFile) { $arguments += '--key', $KeyFile } else { $env:CURIO_UPDATE_KEY = $key }
        dotnet @arguments | Out-Host
        Assert-Exit 'signing'
    }
    finally {
        $env:CURIO_UPDATE_KEY = $null
    }

    try {
        Test-Signature
        Assert-ReleasedKeys
    }
    catch {
        Remove-Item -LiteralPath "$folder/$signature"
        throw
    }
    $record.files[$signature] = Get-Sha256 "$folder/$signature"
    Write-Record $record
    Write-Host "Signed $folder/releases.win.json"
}

function Invoke-Publish {
    Assert-Version
    $record = Read-Record
    if ($record.trial) { Stop-Release "$folder is a trial made with -From or -Trial: it is never uploaded" }
    Assert-Origin
    Assert-Clean
    $commit = git rev-parse HEAD
    Assert-Exit 'git rev-parse'
    if ($record.version -cne $Version -or $record.commit -cne $commit) {
        Stop-Release "$folder was built from another commit than this one: build again"
    }
    Assert-Main $commit
    Assert-Newer
    Assert-Notes
    $names = $built + $signature
    Assert-Files $record $names
    Assert-Package
    Test-Signature

    $tag = "v$Version"
    $files = @($names | ForEach-Object { Convert-Path -LiteralPath "$folder/$_" })
    $byHand = @"
The four files are in $(Convert-Path -LiteralPath $folder):
  $($names -join "`n  ")
To publish them by hand, open
  https://github.com/$repository/releases/new?tag=$tag&target=$commit&prerelease=1
attach all four, paste the text of $notes, keep "Set as a pre-release" ticked, and publish only when all four are there.
"@
    if (-not (Get-Command gh -ErrorAction Ignore)) { Stop-Release "nothing was uploaded: the GitHub CLI (gh) is not installed.`n$byHand" }

    $seen = gh release view $tag --repo $repository --json isDraft 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) {
        Stop-Release "there is a release $tag already. If it is a draft left over from a try, delete it at https://github.com/$repository/releases and run this again"
    }
    # Any other failure (no network, not signed in) says nothing about whether there is one.
    if ($seen -notmatch 'release not found') {
        Stop-Release "nothing was uploaded: gh could not say whether there is a release $tag already. It said: $($seen.Trim())`n$byHand"
    }

    # A draft first: an installed Curio must never see a release without its files.
    gh release create $tag @files --repo $repository --target $commit --title "Curio $Version" --notes-file $notes --draft --prerelease | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Stop-Release "nothing was published: gh could not make the draft (signed in with rights to ${repository}? gh auth login). A draft it left can be deleted at https://github.com/$repository/releases.`n$byHand"
    }

    $draft = gh release view $tag --repo $repository --json isDraft,assets
    Assert-Exit 'looking at the draft'
    $draft = $draft | ConvertFrom-Json
    $releases = "https://github.com/$repository/releases"
    if (-not $draft.isDraft) { Stop-Release "the draft $tag is no draft any more, though this run did not publish it: look at it at $releases" }
    $assets = @($draft.assets)
    $stays = "so it stays a draft: delete it at $releases and run this again"
    if ($assets.Count -ne $names.Count) { Stop-Release "the draft $tag does not hold exactly the $($names.Count) files, $stays" }
    foreach ($name in $names) {
        $size = (Get-Item -LiteralPath "$folder/$name").Length
        $asset = @($assets | Where-Object { $_.name -ceq $name -and $_.size -eq $size })
        # Not every gh and GitHub name a digest; where one does, it must be that of the file here.
        $digest = if ($asset.Count -eq 1) { $asset[0].PSObject.Properties['digest'] }
        if ($asset.Count -ne 1 -or ($digest -and $digest.Value -and $digest.Value -ne "sha256:$($record.files[$name])")) {
            Stop-Release "the draft $tag does not hold $name as it is here, $stays"
        }
    }

    gh release edit $tag --repo $repository --draft=false | Out-Host
    Assert-Exit "publishing the draft $tag"
    Write-Host "Published $tag as a test version: https://github.com/$repository/releases/tag/$tag"
}

# Taken out of the environment at once, so that no build, test or packing program inherits it.
$key = $env:CURIO_UPDATE_KEY
$env:CURIO_UPDATE_KEY = $null
$code = 0
$pushed = $false
try {
    if ($Trial -and $Phase -ne 'Build') { Stop-Release '-Trial goes with -Phase Build' }
    if ($From) {
        if ($Phase -eq 'Publish') { Stop-Release 'a trial made with -From is never uploaded' }
        $From = Resolve-Given $From 'folder' Container
    }
    if ($KeyFile) { $KeyFile = Resolve-Given $KeyFile 'key file' Leaf }
    # Only now: -From and -KeyFile may be relative to where the script was called.
    Push-Location -LiteralPath $root
    $pushed = $true

    switch ($Phase) {
        'Build' { Invoke-Build }
        'Sign' { Invoke-Sign }
        'Publish' { Invoke-Publish }
        'All' {
            # Said now, not after ten minutes of building.
            Assert-KeysBuiltIn
            Assert-KeyGiven
            Invoke-Build
            Invoke-Sign
            if ($From) { Write-Host 'A trial: nothing is uploaded.' } else { Invoke-Publish }
        }
    }
}
catch {
    [Console]::Error.WriteLine("release: $($_.Exception.Message)")
    $code = 1
}
finally {
    if ($pushed) { Pop-Location }
    $env:CURIO_UPDATE_KEY = $key
}
exit $code
