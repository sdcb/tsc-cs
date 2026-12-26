param(
    [string]$ReferenceRoot = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\tools')
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$lock = Get-Content -LiteralPath (Join-Path $repoRoot 'upstream.lock.json') -Raw | ConvertFrom-Json
$commit = $lock.upstream.commit
$ReferenceRoot = [IO.Path]::GetFullPath($ReferenceRoot)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)

if (-not (Test-Path -LiteralPath (Join-Path $ReferenceRoot '.git'))) {
    New-Item -ItemType Directory -Force -Path $ReferenceRoot | Out-Null
    git init $ReferenceRoot
    if ($LASTEXITCODE -ne 0) { throw 'git init failed' }
    git -C $ReferenceRoot remote add origin $lock.upstream.repository
}

$current = git -C $ReferenceRoot rev-parse HEAD 2>$null
if ($LASTEXITCODE -ne 0 -or $current -ne $commit) {
    git -C $ReferenceRoot fetch --depth 1 origin $commit
    if ($LASTEXITCODE -ne 0) { throw "Unable to fetch oracle commit $commit" }
    git -C $ReferenceRoot checkout --detach FETCH_HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Unable to check out the pinned oracle commit' }
}

git -C $ReferenceRoot submodule update --init --depth 1
if ($LASTEXITCODE -ne 0) { throw 'Unable to initialize the upstream TypeScript submodule' }

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$oldToolchain = $env:GOTOOLCHAIN
try {
    $env:GOTOOLCHAIN = $lock.oracle.goToolchain
    Push-Location $ReferenceRoot
    try {
        go build -trimpath '-ldflags=-s -w' -o (Join-Path $OutputDirectory 'tsgo.exe') ./cmd/tsgo
        if ($LASTEXITCODE -ne 0) { throw 'Failed to build the pinned Go oracle' }
    }
    finally {
        Pop-Location
    }
}
finally {
    $env:GOTOOLCHAIN = $oldToolchain
}

$oracle = Join-Path $OutputDirectory 'tsgo.exe'
$hash = (Get-FileHash -LiteralPath $oracle -Algorithm SHA256).Hash
$expectedHash = ([string]$lock.oracle.observedSha256).ToUpperInvariant()
$size = (Get-Item -LiteralPath $oracle).Length
if ($hash -ne $expectedHash) {
    throw "Built oracle SHA-256 $hash does not match upstream.lock.json $expectedHash."
}
if ($lock.oracle.observedSizeBytes -and $size -ne [long]$lock.oracle.observedSizeBytes) {
    throw "Built oracle size $size does not match upstream.lock.json $($lock.oracle.observedSizeBytes)."
}
$expectedVersion = "Version $($lock.upstream.reportedVersion)"
$version = ((& $oracle --version) | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $version -ne $expectedVersion) {
    throw "Built oracle version '$version' (exit $LASTEXITCODE) does not match '$expectedVersion'."
}
Write-Output "Oracle: $oracle"
Write-Output "SHA256: $hash"
Write-Output $version
