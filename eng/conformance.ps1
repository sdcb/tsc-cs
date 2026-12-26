[CmdletBinding()]
param(
    [ValidateSet('run', 'inventory', 'selfcheck')]
    [string]$Mode = 'run',
    [string]$Manifest = (Join-Path $PSScriptRoot '..\benchmarks\conformance\manifest.json'),
    [string]$Upstream = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [string]$LockFile = (Join-Path $PSScriptRoot '..\upstream.lock.json'),
    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [string]$Candidate = (Join-Path $PSScriptRoot '..\src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\conformance\latest'),
    [string]$Baseline = (Join-Path $PSScriptRoot '..\benchmarks\conformance\wave1-baseline.json'),
    [string]$GateBaseline = (Join-Path $PSScriptRoot '..\benchmarks\conformance\wave6-baseline.json'),
    [string]$Filter = '',
    [int]$TimeoutMs = 15000,
    [switch]$NoBuild,
    [switch]$FailOnFailure,
    [switch]$Gate
)

# Exit codes: 0 success/gate pass; 1 gate violation or -FailOnFailure; 2 usage, setup, build, or baseline error; 3 unexpected runner failure.
$ErrorActionPreference = 'Stop'
if (Test-Path variable:PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$toolProject = Join-Path $repoRoot 'tools\Conformance\TypeScriptCS.Conformance.csproj'
$toolExe = Join-Path $repoRoot 'tools\Conformance\bin\Release\net11.0\tscs-conformance.exe'
$exitCode = 0

function Get-RequiredGitHead([string]$Path, [string]$Label) {
    $output = & git -C $Path rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $output) {
        throw "Unable to read $Label commit from git checkout: $Path"
    }

    return ([string]($output | Select-Object -First 1)).Trim()
}

function Assert-GitClean([string]$Path, [string]$Label) {
    if (-not (Test-Path -LiteralPath (Join-Path $Path '.git'))) {
        throw "$Label is not a Git checkout: $Path"
    }

    $status = & git -C $Path status --porcelain --untracked-files=normal 2>$null
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to inspect $Label worktree status: $Path"
    }

    if ($status) {
        throw "$Label worktree is dirty; pinned-input evidence requires a clean tree: $Path"
    }
}

try {
    if ($Mode -ne 'run' -and $Gate) {
        throw '-Gate is only valid with -Mode run.'
    }

    if ($PSBoundParameters.ContainsKey('GateBaseline') -and -not $Gate) {
        throw '-GateBaseline requires -Gate.'
    }

    if (-not $NoBuild) {
        dotnet build $toolProject -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Conformance runner build failed.' }
    }
    elseif (-not (Test-Path -LiteralPath $toolExe -PathType Leaf)) {
        throw "Conformance runner executable not built: $toolExe"
    }

    if ($Mode -eq 'selfcheck') {
        Push-Location $repoRoot
        try {
            & $toolExe selfcheck
            $exitCode = $LASTEXITCODE
        }
        finally {
            Pop-Location
        }
    }
    else {
        $Manifest = [IO.Path]::GetFullPath($Manifest)
        $Upstream = [IO.Path]::GetFullPath($Upstream)
        $LockFile = [IO.Path]::GetFullPath($LockFile)
        $Oracle = [IO.Path]::GetFullPath($Oracle)
        $Candidate = [IO.Path]::GetFullPath($Candidate)
        $OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
        if ($Baseline) {
            $Baseline = [IO.Path]::GetFullPath($Baseline)
        }
        if ($Gate) {
            $GateBaseline = [IO.Path]::GetFullPath($GateBaseline)
        }

        if (-not (Test-Path -LiteralPath $Upstream -PathType Container)) {
            throw "Pinned typescript-go checkout not found: $Upstream. Run ./eng/bootstrap-oracle.ps1 first."
        }

        if (-not (Test-Path -LiteralPath $LockFile -PathType Leaf)) {
            throw "Upstream lock file not found: $LockFile"
        }

        Assert-GitClean $repoRoot 'Repository'

        $lock = Get-Content -LiteralPath $LockFile -Raw | ConvertFrom-Json
        $expectedUpstream = [string]$lock.upstream.commit
        $expectedTypeScript = [string]$lock.upstream.submodule.commit
        $submodulePath = if ($lock.upstream.submodule.path) { [string]$lock.upstream.submodule.path } else { '_submodules/TypeScript' }
        $typeScriptRoot = [IO.Path]::GetFullPath((Join-Path $Upstream $submodulePath))

        $actualUpstream = Get-RequiredGitHead $Upstream 'typescript-go'
        if ($actualUpstream -ne $expectedUpstream) {
            throw "typescript-go checkout is $actualUpstream; upstream.lock.json requires $expectedUpstream."
        }
        Assert-GitClean $Upstream 'typescript-go'

        if (-not (Test-Path -LiteralPath $typeScriptRoot -PathType Container)) {
            throw "Pinned TypeScript submodule checkout not found: $typeScriptRoot. Initialize the submodule first."
        }

        $actualTypeScript = Get-RequiredGitHead $typeScriptRoot 'TypeScript submodule'
        if ($actualTypeScript -ne $expectedTypeScript) {
            throw "TypeScript submodule checkout is $actualTypeScript; upstream.lock.json requires $expectedTypeScript."
        }
        Assert-GitClean $typeScriptRoot 'TypeScript submodule'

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

            $defaultCandidate = [IO.Path]::GetFullPath((Join-Path $repoRoot 'src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'))
            if ($Candidate -eq $defaultCandidate) {
                if ($NoBuild) {
                    if (-not (Test-Path -LiteralPath $Candidate -PathType Leaf)) {
                        throw "Candidate executable not found: $Candidate. Build the Release CLI or omit -NoBuild."
                    }
                }
                else {
                    dotnet build (Join-Path $repoRoot 'src\TypeScriptCS.Cli\TypeScriptCS.Cli.csproj') -c Release --nologo
                    if ($LASTEXITCODE -ne 0) { throw 'Release CLI candidate build failed.' }
                }
            }
            elseif (-not (Test-Path -LiteralPath $Candidate -PathType Leaf)) {
                throw "Candidate executable not found: $Candidate"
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
            if ($Gate) {
                if (-not (Test-Path -LiteralPath $GateBaseline -PathType Leaf)) {
                    throw "Pinned gate baseline not found: $GateBaseline"
                }

                $arguments.Add('--gate')
                $arguments.Add('--gate-baseline')
                $arguments.Add($GateBaseline)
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
    }
}
catch {
    [Console]::Error.WriteLine("error: $($_.Exception.Message)")
    $exitCode = 2
}

if ($exitCode -notin 0, 1, 2, 3) {
    [Console]::Error.WriteLine("error: conformance runner exited unexpectedly with code $exitCode.")
    $exitCode = 3
}

exit $exitCode
