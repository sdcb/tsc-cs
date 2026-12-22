[CmdletBinding()]
param(
    [ValidateSet('run', 'inventory')]
    [string]$Mode = 'run',
    [string]$Manifest = (Join-Path $PSScriptRoot '..\benchmarks\conformance\manifest.json'),
    [string]$Upstream = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [string]$LockFile = (Join-Path $PSScriptRoot '..\upstream.lock.json'),
    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [string]$Candidate = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64-aot\tsc-cs.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\conformance\latest'),
    [string]$Baseline = (Join-Path $PSScriptRoot '..\benchmarks\conformance\wave1-baseline.json'),
    [string]$Filter = '',
    [int]$TimeoutMs = 15000,
    [switch]$NoBuild,
    [switch]$FailOnFailure
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$Manifest = [IO.Path]::GetFullPath($Manifest)
$Upstream = [IO.Path]::GetFullPath($Upstream)
$LockFile = [IO.Path]::GetFullPath($LockFile)
$Oracle = [IO.Path]::GetFullPath($Oracle)
$Candidate = [IO.Path]::GetFullPath($Candidate)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($Baseline) {
    $Baseline = [IO.Path]::GetFullPath($Baseline)
}

if (-not (Test-Path -LiteralPath $Upstream -PathType Container)) {
    throw "Pinned typescript-go checkout not found: $Upstream. Run ./eng/bootstrap-oracle.ps1 first."
}

if (-not (Test-Path -LiteralPath $LockFile -PathType Leaf)) {
    throw "Upstream lock file not found: $LockFile"
}

$lock = Get-Content -LiteralPath $LockFile -Raw | ConvertFrom-Json
$expectedUpstream = [string]$lock.upstream.commit
$expectedTypeScript = [string]$lock.upstream.submodule.commit
$submodulePath = if ($lock.upstream.submodule.path) { [string]$lock.upstream.submodule.path } else { '_submodules/TypeScript' }
$typeScriptRoot = [IO.Path]::GetFullPath((Join-Path $Upstream $submodulePath))

function Get-RequiredGitHead([string]$Path, [string]$Label) {
    $output = & git -C $Path rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $output) {
        throw "Unable to read $Label commit from git checkout: $Path"
    }

    return ([string]($output | Select-Object -First 1)).Trim()
}

$actualUpstream = Get-RequiredGitHead $Upstream 'typescript-go'
if ($actualUpstream -ne $expectedUpstream) {
    throw "typescript-go checkout is $actualUpstream; upstream.lock.json requires $expectedUpstream."
}

if (-not (Test-Path -LiteralPath $typeScriptRoot -PathType Container)) {
    throw "Pinned TypeScript submodule checkout not found: $typeScriptRoot. Initialize the submodule first."
}

$actualTypeScript = Get-RequiredGitHead $typeScriptRoot 'TypeScript submodule'
if ($actualTypeScript -ne $expectedTypeScript) {
    throw "TypeScript submodule checkout is $actualTypeScript; upstream.lock.json requires $expectedTypeScript."
}

$toolProject = Join-Path $repoRoot 'tools\Conformance\TypeScriptCS.Conformance.csproj'
$toolExe = Join-Path $repoRoot 'tools\Conformance\bin\Release\net11.0\tscs-conformance.exe'
if (-not $NoBuild) {
    dotnet build $toolProject -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Conformance runner build failed.' }
}
elseif (-not (Test-Path -LiteralPath $toolExe -PathType Leaf)) {
    throw "Conformance runner executable not built: $toolExe"
}

$arguments = [System.Collections.Generic.List[string]]::new()
$arguments.Add($Mode)
$arguments.Add('--manifest')
$arguments.Add($Manifest)
$arguments.Add('--upstream')
$arguments.Add($Upstream)
$arguments.Add('--lock')
$arguments.Add($LockFile)
$arguments.Add('--output')
$arguments.Add($OutputDirectory)

if ($Mode -eq 'run') {
    if (-not (Test-Path -LiteralPath $Oracle -PathType Leaf)) {
        throw "Oracle executable not found: $Oracle. Run ./eng/bootstrap-oracle.ps1 first."
    }

    $defaultCandidate = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts\publish\win-x64-aot\tsc-cs.exe'))
    if (-not (Test-Path -LiteralPath $Candidate -PathType Leaf)) {
        if ($NoBuild -or $Candidate -ne $defaultCandidate) {
            throw "Candidate executable not found: $Candidate"
        }

        dotnet publish (Join-Path $repoRoot 'src\TypeScriptCS.Cli\TypeScriptCS.Cli.csproj') `
            -c Release -r win-x64 -p:PublishAot=true --self-contained true `
            -o (Join-Path $repoRoot 'artifacts\publish\win-x64-aot') --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Native AOT candidate publish failed.' }
    }

    $arguments.Add('--oracle')
    $arguments.Add($Oracle)
    $arguments.Add('--candidate')
    $arguments.Add($Candidate)
    $arguments.Add('--timeout-ms')
    $arguments.Add([string]$TimeoutMs)
    if ($Filter) {
        $arguments.Add('--filter')
        $arguments.Add($Filter)
    }
    if ($Baseline) {
        $arguments.Add('--baseline')
        $arguments.Add($Baseline)
    }
    else {
        $arguments.Add('--no-baseline')
    }
    if ($FailOnFailure) {
        $arguments.Add('--fail-on-failure')
    }
}

Push-Location $repoRoot
try {
    & $toolExe @arguments
    $exitCode = $LASTEXITCODE
}
finally {
    Pop-Location
}

exit $exitCode
