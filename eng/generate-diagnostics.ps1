param(
    [string]$ReferenceRoot = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [string]$Output = (Join-Path $PSScriptRoot '..\src\TypeScriptCS.Core\Diagnostics\DiagnosticMessages.Generated.cs')
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$ReferenceRoot = [IO.Path]::GetFullPath($ReferenceRoot)
$lock = Get-Content -LiteralPath (Join-Path $repoRoot 'upstream.lock.json') -Raw | ConvertFrom-Json

function Assert-PinnedCheckout([string]$Path, [string]$ExpectedCommit, [string]$Label) {
    if (-not (Test-Path -LiteralPath (Join-Path $Path '.git'))) {
        throw "$Label checkout is not a Git repository: $Path"
    }
    $head = ((& git -C $Path rev-parse HEAD 2>$null) | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or ([string]$head).Trim() -ne $ExpectedCommit) {
        throw "$Label checkout is $head; upstream.lock.json requires $ExpectedCommit."
    }
    $status = & git -C $Path status --porcelain --untracked-files=normal 2>$null
    if ($LASTEXITCODE -ne 0 -or $status) {
        throw "$Label worktree is dirty; diagnostic evidence requires clean pinned inputs."
    }
}

$repoHead = & git -C $repoRoot rev-parse HEAD 2>$null
if ($LASTEXITCODE -ne 0 -or -not $repoHead) {
    throw 'Unable to read repository Git HEAD.'
}
$repoStatus = & git -C $repoRoot status --porcelain --untracked-files=normal 2>$null
if ($LASTEXITCODE -ne 0 -or $repoStatus) {
    throw 'Repository worktree is dirty; diagnostic evidence requires a clean tree.'
}
Assert-PinnedCheckout $ReferenceRoot ([string]$lock.upstream.commit) 'typescript-go'
$submodulePath = if ($lock.upstream.submodule.path) { [string]$lock.upstream.submodule.path } else { '_submodules/TypeScript' }
$submoduleRoot = [IO.Path]::GetFullPath((Join-Path $ReferenceRoot $submodulePath))
Assert-PinnedCheckout $submoduleRoot ([string]$lock.upstream.submodule.commit) 'TypeScript submodule'

$input = Join-Path $submoduleRoot 'src\compiler\diagnosticMessages.json'
if (-not (Test-Path -LiteralPath $input)) {
    throw "Pinned diagnostic catalog not found: $input. Run eng/bootstrap-oracle.ps1 first."
}

dotnet run --project (Join-Path $repoRoot 'tools\Generators\Diagnostics\TypeScriptCS.Generators.Diagnostics.csproj') -c Release -- $input ([IO.Path]::GetFullPath($Output))
if ($LASTEXITCODE -ne 0) { throw 'Diagnostic catalog generation failed' }
