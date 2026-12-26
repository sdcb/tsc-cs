[CmdletBinding()]
param(
    [ValidateSet('subset', 'expanded')]
    [string]$Suite = 'expanded',

    [switch]$SetupOnly,

    [switch]$SkipSetup,

    [switch]$NoSkipLibCheck,

    [switch]$FailOnMismatch,

    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),

    [string]$Candidate,

    [string]$OutputDirectory,

    [ValidateRange(1, 1800)]
    [int]$TimeoutSeconds = 300
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'process-tree-job.ps1')

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$challengeRoot = Join-Path $repoRoot 'artifacts\vscode-challenge'
$vscodeRoot = Join-Path $challengeRoot 'vscode'
$toolchainRoot = Join-Path $challengeRoot 'toolchain'

$defaultCandidate = Join-Path $repoRoot 'src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'
if ([string]::IsNullOrWhiteSpace($Candidate)) {
    $Candidate = $defaultCandidate
}

$vscodeRepoUrl = 'https://github.com/microsoft/vscode.git'
$vscodeTag = '1.151.1'
$vscodeCommit = '5333c1dd678257d8b3d71cbd683e0923ad2d3d0d'
$vscodeTree = '65972f23f64f43f0ae46115e326491030ebcf334'
$lockfileSha256 = '1BB99CB2777188F57C3EE110F7CE95C155C3B3B263AC5582D426ED3B11BFE5F1'
$workspaceSha256 = '8F6604C4FD677E4691FEBDB3B8C7E4803C7A2853B7F7360A6126491251317714'
$expectedOracleSha256 = '28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5'
$expectedCandidateVersion = 'Version 0.4.0'
$nodeVersion = '24.22.3'
$expectedNpmVersion = '11.19.1'
$nodeZipSha256 = 'E612AF99F626AB415EA225AF6BCE5C971FEB448CB5CAE250BB1C3FA50C5F7D9F'
$pnpmVersion = '12.26.0'
$electronTypesSha256 = 'D432FD5690A053C8E0D82F528974D0DB6DBE38EEB867FDF956ACB8E701B117B4'

$nodeDir = Join-Path $toolchainRoot "node-v$nodeVersion-win-x64"
$nodeExe = Join-Path $nodeDir 'node.exe'
$npmCmd = Join-Path $nodeDir 'npm.cmd'
$pnpmHome = Join-Path $toolchainRoot "pnpm-$pnpmVersion"
$pnpmEntry = Join-Path $pnpmHome 'node_modules\pnpm\bin\pnpm.mjs'
$pnpmStore = Join-Path $toolchainRoot 'pnpm-store'
$npmCache = Join-Path $toolchainRoot 'npm-cache'
$tempRoot = Join-Path $toolchainRoot 'temp'

# Keep package-manager state and temporary files inside the ignored challenge tree.
$env:PNPM_HOME = Join-Path $toolchainRoot 'pnpm-home'
$env:XDG_CACHE_HOME = Join-Path $toolchainRoot 'xdg-cache'
$env:XDG_DATA_HOME = Join-Path $toolchainRoot 'xdg-data'
$env:XDG_STATE_HOME = Join-Path $toolchainRoot 'xdg-state'
$env:npm_config_cache = $npmCache
$env:TMP = $tempRoot
$env:TEMP = $tempRoot
$env:NO_COLOR = '1'

function Write-Utf8NoBom([string]$Path, [string]$Text) {
    $parent = Split-Path -Parent $Path
    if ($parent) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}

function Write-JsonFile([string]$Path, $Value) {
    $json = $Value | ConvertTo-Json -Depth 16
    Write-Utf8NoBom $Path ($json + "`n")
}

function Get-FileSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Get-StringSha256([string]$Text) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($Text)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}

function Get-ToolIdentity([string]$Path) {
    $fullPath = [IO.Path]::GetFullPath($Path)
    $directory = Split-Path -Parent $fullPath
    $fileName = Split-Path -Leaf $fullPath
    $isManagedTscs = $fileName -ieq 'tscs.exe' -or $fileName -ieq 'tscs.dll'
    $candidateNames = if ($isManagedTscs) {
        @('tscs.exe', 'tscs.dll', 'TypeScriptCS.Core.dll', 'tscs.deps.json', 'tscs.runtimeconfig.json')
    }
    else {
        @($fileName)
    }

    $entries = @()
    foreach ($name in ($candidateNames | Sort-Object -Unique)) {
        $entryPath = Join-Path $directory $name
        if (-not (Test-Path -LiteralPath $entryPath -PathType Leaf)) { continue }
        $entryInfo = Get-Item -LiteralPath $entryPath
        $entries += [ordered]@{
            name = $name
            sizeBytes = [long]$entryInfo.Length
            sha256 = Get-FileSha256 $entryPath
        }
    }

    $orderedNames = [string[]]@($entries | ForEach-Object { $_.name })
    [Array]::Sort($orderedNames, [StringComparer]::Ordinal)
    $orderedEntries = @()
    $builder = New-Object System.Text.StringBuilder
    foreach ($name in $orderedNames) {
        $entry = $entries | Where-Object { $_.name -ceq $name } | Select-Object -First 1
        $orderedEntries += $entry
        [void]$builder.Append($entry.name)
        [void]$builder.Append([char]0)
        [void]$builder.Append(([long]$entry.sizeBytes).ToString([Globalization.CultureInfo]::InvariantCulture))
        [void]$builder.Append([char]0)
        [void]$builder.Append($entry.sha256)
        [void]$builder.Append("`n")
    }

    $info = Get-Item -LiteralPath $fullPath
    return [ordered]@{
        path = $fullPath
        bytes = [long]$info.Length
        sha256 = Get-FileSha256 $fullPath
        payloadDigest = Get-StringSha256 $builder.ToString()
        payload = $orderedEntries
    }
}

function Invoke-Git([string[]]$Arguments, [string]$WorkDirectory = $null) {
    $allArguments = @()
    if ($WorkDirectory) {
        $allArguments += @('-C', $WorkDirectory)
    }
    $allArguments += $Arguments
    $output = & git @allArguments
    $code = $LASTEXITCODE
    if ($code -ne 0) {
        throw "git $($Arguments -join ' ') failed with exit code $code`n$($output -join "`n")"
    }
    return @($output)
}

function Invoke-SetupCommand([string]$Label, [string]$Executable, [string[]]$Arguments, [string]$WorkDirectory) {
    Write-Host "==> $Label"
    Push-Location $WorkDirectory
    try {
        & $Executable @Arguments
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
    if ($code -ne 0) {
        throw "$Label failed with exit code $code"
    }
}

function Get-ProcessResult(
    [string]$Executable,
    [string[]]$Arguments,
    [string]$WorkDirectory,
    [int]$TimeoutSeconds
) {
    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = [IO.Path]::GetFullPath($Executable)
    foreach ($argument in $Arguments) {
        [void]$startInfo.ArgumentList.Add($argument)
    }
    $startInfo.WorkingDirectory = $WorkDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    $utf8 = [Text.UTF8Encoding]::new($false)
    $startInfo.StandardOutputEncoding = $utf8
    $startInfo.StandardErrorEncoding = $utf8

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    if (-not $process.Start()) {
        throw "Failed to start $Executable"
    }
    $job = [TypeScriptCS.Eng.ProcessTreeJob]::TryAttach($process)
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $timedOut = $false
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            $timedOut = $true
            try { $process.Kill($true) } catch { }
            $process.WaitForExit()
        }
        $stopwatch.Stop()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $exitCode = if ($timedOut) { -1 } else { $process.ExitCode }

        return [ordered]@{
            exitCode = $exitCode
            timedOut = $timedOut
            elapsedMs = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 3)
            stdout = $stdout
            stderr = $stderr
        }
    }
    finally {
        if ($null -ne $job) { $job.Dispose() }
        try {
            if (-not $process.HasExited) {
                try { $process.Kill($true) } catch { }
                try { $process.WaitForExit() } catch { }
            }
        }
        catch { }
        $process.Dispose()
    }
}

function Initialize-Setup {
    New-Item -ItemType Directory -Force -Path $challengeRoot, $toolchainRoot, $tempRoot, $npmCache | Out-Null

    if (-not (Test-Path -LiteralPath (Join-Path $vscodeRoot '.git'))) {
        if (Test-Path -LiteralPath $vscodeRoot) {
            throw "VSCode target exists but is not a Git checkout: $vscodeRoot"
        }
        Write-Host "==> Cloning $vscodeRepoUrl at tag $vscodeTag"
        $cloneOutput = & git clone --depth 1 --branch $vscodeTag --single-branch $vscodeRepoUrl $vscodeRoot 2>&1
        if ($LASTEXITCODE -ne 0) {
            throw "VSCode clone failed with exit code $LASTEXITCODE`n$($cloneOutput -join "`n")"
        }
    }

    $head = ((Invoke-Git @('rev-parse', 'HEAD') $vscodeRoot) -join "`n").Trim()
    $tagCommit = ((Invoke-Git @('rev-parse', "$vscodeTag^{commit}") $vscodeRoot) -join "`n").Trim()
    $tree = ((Invoke-Git @('rev-parse', 'HEAD^{tree}') $vscodeRoot) -join "`n").Trim()
    $exactTag = ((Invoke-Git @('describe', '--tags', '--exact-match', 'HEAD') $vscodeRoot) -join "`n").Trim()
    if ($head -ne $vscodeCommit -or $tagCommit -ne $vscodeCommit) {
        throw "VSCode checkout is $head (tag $tagCommit); expected $vscodeCommit."
    }
    if ($tree -ne $vscodeTree) {
        throw "VSCode tree is $tree; expected $vscodeTree."
    }
    if ($exactTag -ne $vscodeTag) {
        throw "VSCode exact tag is '$exactTag'; expected '$vscodeTag'."
    }
    $dirty = ((Invoke-Git @('status', '--porcelain') $vscodeRoot) -join "`n").Trim()
    if ($dirty) {
        throw "VSCode checkout has tracked changes:`n$dirty"
    }

    $lockPath = Join-Path $vscodeRoot 'pnpm-lock.yaml'
    $workspacePath = Join-Path $vscodeRoot 'pnpm-workspace.yaml'
    if ((Get-FileSha256 $lockPath) -ne $lockfileSha256) {
        throw "pnpm-lock.yaml SHA-256 mismatch."
    }
    if ((Get-FileSha256 $workspacePath) -ne $workspaceSha256) {
        throw "pnpm-workspace.yaml SHA-256 mismatch."
    }

    $nodeZip = Join-Path $toolchainRoot "node-v$nodeVersion-win-x64.zip"
    if (-not (Test-Path -LiteralPath $nodeZip)) {
        $nodeUrl = "https://nodejs.org/dist/v$nodeVersion/node-v$nodeVersion-win-x64.zip"
        Write-Host "==> Downloading Node $nodeVersion"
        Invoke-WebRequest -Uri $nodeUrl -OutFile $nodeZip
    }
    if ((Get-FileSha256 $nodeZip) -ne $nodeZipSha256) {
        throw "Node archive SHA-256 mismatch: $nodeZip"
    }
    if (-not (Test-Path -LiteralPath $nodeExe)) {
        Expand-Archive -LiteralPath $nodeZip -DestinationPath $toolchainRoot -Force
    }
    $actualNodeVersion = (& $nodeExe --version).Trim()
    $actualNpmVersion = (& $npmCmd --version).Trim()
    if ($actualNodeVersion -ne "v$nodeVersion") {
        throw "Node version is $actualNodeVersion; expected v$nodeVersion."
    }
    if ($actualNpmVersion -ne $expectedNpmVersion) {
        throw "npm version is $actualNpmVersion; expected $expectedNpmVersion."
    }

    if (-not (Test-Path -LiteralPath $pnpmEntry)) {
        Write-Host "==> Installing pnpm $pnpmVersion into artifacts"
        Invoke-SetupCommand "npm install pnpm@$pnpmVersion" $npmCmd @(
            '--prefix', $pnpmHome,
            'install', "pnpm@$pnpmVersion",
            '--no-save', '--ignore-scripts',
            '--cache', $npmCache,
            '--audit', 'false', '--fund', 'false', '--loglevel=error'
        ) $challengeRoot
    }
    $actualPnpmVersion = (& $nodeExe $pnpmEntry --version).Trim()
    if ($actualPnpmVersion -ne $pnpmVersion) {
        throw "pnpm version is $actualPnpmVersion; expected $pnpmVersion."
    }

    $previousCi = $env:CI
    $env:CI = 'true'
    try {
        Invoke-SetupCommand 'pnpm install (frozen lockfile, selected workspaces)' $nodeExe @(
            $pnpmEntry, 'install',
            '--frozen-lockfile', '--ignore-scripts',
            '--store-dir', $pnpmStore,
            '--side-effects-cache=false',
            '--filter', '.',
            '--filter', './extensions/search-result',
            '--filter', './extensions/references-view',
            '--filter', './extensions/debug-server-ready',
            '--filter', './extensions/configuration-editing',
            '--filter', './extensions/merge-conflict'
        ) $vscodeRoot
    }
    finally {
        if ($null -eq $previousCi) { Remove-Item Env:CI -ErrorAction SilentlyContinue } else { $env:CI = $previousCi }
    }

    $electronTypesPath = Join-Path $vscodeRoot '.build\typings\electron.d.ts'
    if (-not (Test-Path -LiteralPath $electronTypesPath) -or
        (Get-FileSha256 $electronTypesPath) -ne $electronTypesSha256) {
        Invoke-SetupCommand 'generate pinned Electron declarations' $nodeExe @('build\npm\electronTypes.ts') $vscodeRoot
    }
    if ((Get-FileSha256 $electronTypesPath) -ne $electronTypesSha256) {
        throw "Generated Electron declaration SHA-256 mismatch."
    }

    if ($Candidate -eq $defaultCandidate) {
        Write-Host '==> Building fresh Release CLI candidate'
        $dotnetVersion = (& dotnet --version).Trim()
        if ($dotnetVersion -ne '11.0.101') {
            throw "dotnet SDK is $dotnetVersion; expected 11.0.101."
        }
        Invoke-SetupCommand 'dotnet build tscs candidate' dotnet @(
            'build', 'src\TypeScriptCS.Cli\TypeScriptCS.Cli.csproj',
            '-c', 'Release', '--nologo'
        ) $repoRoot
    }
    elseif (-not (Test-Path -LiteralPath $Candidate)) {
        throw "Candidate is missing: $Candidate"
    }
    if (-not (Test-Path -LiteralPath $Oracle)) {
        throw "Pinned oracle is missing: $Oracle"
    }
}

function Assert-PinnedInputs {
    if (-not (Test-Path -LiteralPath (Join-Path $vscodeRoot '.git'))) {
        throw "VSCode checkout is missing; run with setup enabled."
    }
    $head = ((Invoke-Git @('rev-parse', 'HEAD') $vscodeRoot) -join "`n").Trim()
    $tree = ((Invoke-Git @('rev-parse', 'HEAD^{tree}') $vscodeRoot) -join "`n").Trim()
    if ($head -ne $vscodeCommit) { throw "VSCode HEAD is $head; expected $vscodeCommit." }
    if ($tree -ne $vscodeTree) { throw "VSCode tree is $tree; expected $vscodeTree." }
    $dirty = ((Invoke-Git @('status', '--porcelain') $vscodeRoot) -join "`n").Trim()
    if ($dirty) { throw "VSCode checkout has tracked changes:`n$dirty" }
    if ((Get-FileSha256 (Join-Path $vscodeRoot 'pnpm-lock.yaml')) -ne $lockfileSha256) {
        throw 'pnpm-lock.yaml SHA-256 mismatch.'
    }
    if ((Get-FileSha256 (Join-Path $vscodeRoot 'pnpm-workspace.yaml')) -ne $workspaceSha256) {
        throw 'pnpm-workspace.yaml SHA-256 mismatch.'
    }
    $electronTypesPath = Join-Path $vscodeRoot '.build\typings\electron.d.ts'
    if (-not (Test-Path -LiteralPath $electronTypesPath) -or
        (Get-FileSha256 $electronTypesPath) -ne $electronTypesSha256) {
        throw 'Pinned Electron declarations are missing or their SHA-256 differs.'
    }
    if (-not (Test-Path -LiteralPath $nodeExe) -or -not (Test-Path -LiteralPath $npmCmd) -or
        -not (Test-Path -LiteralPath $pnpmEntry)) {
        throw 'Pinned Node/npm/pnpm toolchain is incomplete; run with setup enabled.'
    }
    if (((& $nodeExe --version) | Out-String).Trim() -ne "v$nodeVersion") {
        throw 'Pinned Node version mismatch.'
    }
    if (((& $npmCmd --version) | Out-String).Trim() -ne $expectedNpmVersion) {
        throw 'Pinned npm version mismatch.'
    }
    if (((& $nodeExe $pnpmEntry --version) | Out-String).Trim() -ne $pnpmVersion) {
        throw 'Pinned pnpm version mismatch.'
    }
    if (-not (Test-Path -LiteralPath $Oracle)) { throw "Pinned oracle is missing: $Oracle" }
    if ((Get-FileSha256 $Oracle) -ne $expectedOracleSha256) { throw 'Pinned oracle SHA-256 mismatch.' }
    if (-not (Test-Path -LiteralPath $Candidate)) { throw "Candidate is missing: $Candidate" }
    if (((& $Oracle --version) | Out-String).Trim() -ne 'Version 7.1.0-dev') { throw 'Unexpected oracle version.' }
    if (((& $Candidate --version) | Out-String).Trim() -ne $expectedCandidateVersion) { throw 'Unexpected candidate version.' }
    foreach ($requiredPath in @(
        (Join-Path $vscodeRoot 'node_modules\.modules.yaml'),
        (Join-Path $vscodeRoot 'extensions\search-result\node_modules\@types\node'),
        (Join-Path $vscodeRoot '.build\typings\electron.d.ts')
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath)) {
            throw "Prepared dependency is missing: $requiredPath"
        }
    }
}

function Get-Targets([string]$SuiteName) {
    $targets = New-Object System.Collections.Generic.List[object]
    foreach ($spec in @(
        @{ id = 'search-result'; relative = 'extensions\search-result' },
        @{ id = 'references-view'; relative = 'extensions\references-view' },
        @{ id = 'debug-server-ready'; relative = 'extensions\debug-server-ready' },
        @{ id = 'configuration-editing'; relative = 'extensions\configuration-editing' },
        @{ id = 'merge-conflict'; relative = 'extensions\merge-conflict' }
    )) {
        $directory = [IO.Path]::GetFullPath((Join-Path $vscodeRoot $spec.relative))
        $targets.Add([ordered]@{
            id = $spec.id
            directory = $directory
            displayDirectory = [IO.Path]::GetRelativePath($vscodeRoot, $directory).Replace('\', '/')
            project = 'tsconfig.json'
        })
    }
    if ($SuiteName -eq 'expanded') {
        $clientDir = [IO.Path]::GetFullPath((Join-Path $vscodeRoot 'src'))
        $targets.Add([ordered]@{
            id = 'client'
            directory = $clientDir
            displayDirectory = 'src'
            project = 'tsconfig.json'
        })
    }
    return $targets.ToArray()
}

function ConvertTo-DiagnosticBaseline([string]$Text) {
    $headerRegex = [regex]::new('^(?<path>.+?)\((?<line>\d+),(?<col>\d+)\): (?<severity>error|warning) TS(?<code>\d+): (?<message>.*)$')
    $lines = @()
    if ($Text.Length -gt 0) {
        $lines = $Text -split "\r?\n"
        if ($lines.Count -gt 0 -and $lines[$lines.Count - 1] -eq '') {
            if ($lines.Count -eq 1) {
                $lines = @()
            }
            else {
                $lines = @($lines[0..($lines.Count - 2)])
            }
        }
    }

    $items = New-Object System.Collections.Generic.List[object]
    $codeCounts = @{}
    $current = $null

    foreach ($rawLine in $lines) {
        $match = $headerRegex.Match([string]$rawLine)
        if ($match.Success) {
            if ($null -ne $current) {
                $continuation = if ($current.continuations.Count -gt 0) { "`n" + ($current.continuations -join "`n") } else { '' }
                $current.canonical = $current.header + $continuation
                $items.Add($current)
                $code = [string]$current.code
                $codeCounts[$code] = 1 + [int]$codeCounts[$code]
            }
            $path = $match.Groups['path'].Value.Replace('\', '/')
            while ($path.StartsWith('./')) { $path = $path.Substring(2) }
            $line = [int]$match.Groups['line'].Value
            $column = [int]$match.Groups['col'].Value
            $severity = $match.Groups['severity'].Value
            $code = $match.Groups['code'].Value
            $message = $match.Groups['message'].Value
            $current = [pscustomobject]@{
                global = $false
                path = $path
                line = $line
                column = $column
                severity = $severity
                code = $code
                message = $message
                header = "$path($line,$column): $severity TS${code}: $message"
                canonical = ''
                continuations = New-Object System.Collections.Generic.List[string]
            }
        }
        elseif ($null -ne $current -and -not [string]::IsNullOrWhiteSpace([string]$rawLine)) {
            $current.continuations.Add(([string]$rawLine).TrimEnd())
        }
        elseif (-not [string]::IsNullOrWhiteSpace([string]$rawLine)) {
            $globalMatch = [regex]::Match([string]$rawLine, '^(?<severity>error|warning) TS(?<code>\d+): (?<message>.*)$')
            if ($globalMatch.Success) {
                $severity = $globalMatch.Groups['severity'].Value
                $code = $globalMatch.Groups['code'].Value
                $message = $globalMatch.Groups['message'].Value
                $canonical = [string]$rawLine
                $items.Add([pscustomobject]@{
                    global = $true
                    path = ''
                    line = 0
                    column = 0
                    severity = $severity
                    code = $code
                    message = $message
                    header = $canonical
                    canonical = $canonical
                    continuations = @()
                })
                $codeCounts[$code] = 1 + [int]$codeCounts[$code]
            }
            else {
                $items.Add([pscustomobject]@{
                    global = $true
                    path = ''
                    line = 0
                    column = 0
                    severity = 'output'
                    code = ''
                    message = [string]$rawLine
                    header = [string]$rawLine
                    canonical = [string]$rawLine
                    continuations = @()
                })
            }
        }
    }
    if ($null -ne $current) {
        $continuation = if ($current.continuations.Count -gt 0) { "`n" + ($current.continuations -join "`n") } else { '' }
        $current.canonical = $current.header + $continuation
        $items.Add($current)
        $code = [string]$current.code
        $codeCounts[$code] = 1 + [int]$codeCounts[$code]
    }

    $orderedCodeCounts = [ordered]@{}
    foreach ($key in @($codeCounts.Keys | Sort-Object { [int]$_ })) {
        $orderedCodeCounts[[string]$key] = [int]$codeCounts[$key]
    }
    return [ordered]@{
        items = $items.ToArray()
        canonical = @($items | ForEach-Object { $_.canonical })
        codeCounts = $orderedCodeCounts
        lineCount = $lines.Count
    }
}

function Get-MismatchForPrefix([string]$Path) {
    if ([string]::IsNullOrEmpty($Path)) { return 'global' }
    if ($Path -match '(^|/)node_modules/') { return 'library' }
    if ($Path -match '\.d\.[cm]?ts$') { return 'declaration' }
    return 'project'
}

function Compare-Baselines($OracleResult, $CandidateResult, $OracleDiagnostics, $CandidateDiagnostics) {
    $oracleCounts = [Collections.Generic.Dictionary[string, int]]::new([StringComparer]::Ordinal)
    $candidateCounts = [Collections.Generic.Dictionary[string, int]]::new([StringComparer]::Ordinal)
    $oracleItems = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $candidateItems = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)

    foreach ($item in $OracleDiagnostics.items) {
        $key = $item.canonical
        if (-not $oracleCounts.ContainsKey($key)) {
            $oracleCounts[$key] = 0
            $oracleItems[$key] = $item
        }
        $oracleCounts[$key]++
    }
    foreach ($item in $CandidateDiagnostics.items) {
        $key = $item.canonical
        if (-not $candidateCounts.ContainsKey($key)) {
            $candidateCounts[$key] = 0
            $candidateItems[$key] = $item
        }
        $candidateCounts[$key]++
    }

    $missing = New-Object System.Collections.Generic.List[object]
    $extra = New-Object System.Collections.Generic.List[object]
    $allKeys = @($oracleCounts.Keys + $candidateCounts.Keys | Sort-Object -Unique -CaseSensitive)
    foreach ($key in $allKeys) {
        $o = if ($oracleCounts.ContainsKey($key)) { $oracleCounts[$key] } else { 0 }
        $c = if ($candidateCounts.ContainsKey($key)) { $candidateCounts[$key] } else { 0 }
        for ($i = 0; $i -lt [Math]::Max($o, $c); $i++) {
            if ($i -ge $c) { $missing.Add($oracleItems[$key]) }
            elseif ($i -ge $o) { $extra.Add($candidateItems[$key]) }
        }
    }

    $orderedMatch = $OracleDiagnostics.canonical.Count -eq $CandidateDiagnostics.canonical.Count
    if ($orderedMatch) {
        for ($i = 0; $i -lt $OracleDiagnostics.canonical.Count; $i++) {
            if (-not [string]::Equals($OracleDiagnostics.canonical[$i], $CandidateDiagnostics.canonical[$i], [StringComparison]::Ordinal)) {
                $orderedMatch = $false
                break
            }
        }
    }

    $rawMatch = ($OracleResult.exitCode -eq $CandidateResult.exitCode -and
        -not $OracleResult.timedOut -and -not $CandidateResult.timedOut -and
        (Get-StringSha256 $OracleResult.stdout) -eq (Get-StringSha256 $CandidateResult.stdout) -and
        (Get-StringSha256 $OracleResult.stderr) -eq (Get-StringSha256 $CandidateResult.stderr))

    $clusters = @{}
    foreach ($pair in @(
        @{ kind = 'missing'; values = $missing },
        @{ kind = 'extra'; values = $extra }
    )) {
        foreach ($item in $pair.values) {
            $codeLabel = if ($item.code) { "TS$($item.code)" } else { 'unparsed' }
            $area = Get-MismatchForPrefix $item.path
            $clusterKey = "$($pair.kind)|$codeLabel|$area"
            if (-not $clusters.ContainsKey($clusterKey)) {
                $clusters[$clusterKey] = [ordered]@{
                    kind = $pair.kind
                    code = $codeLabel
                    area = $area
                    count = 0
                    firstPath = $item.path
                    example = $item.canonical
                }
            }
            $clusters[$clusterKey].count++
        }
    }
    $sortedClusters = @($clusters.Values | Sort-Object @{ Expression = 'count'; Descending = $true }, @{ Expression = 'kind'; Descending = $false }, @{ Expression = 'code'; Descending = $false })

    $fileCounts = @{}
    $codeMismatchCounts = @{}
    $missingItems = $missing.ToArray()
    $extraItems = $extra.ToArray()
    foreach ($item in $missingItems + $extraItems) {
        $fileKey = if ($item.path) { $item.path } else { '<global>' }
        $fileCounts[$fileKey] = 1 + [int]$fileCounts[$fileKey]
        $codeKey = if ($item.code) { "TS$($item.code)" } else { 'unparsed' }
        $codeMismatchCounts[$codeKey] = 1 + [int]$codeMismatchCounts[$codeKey]
    }
    $topFiles = @($fileCounts.GetEnumerator() | Sort-Object @{ Expression = 'Value'; Descending = $true }, @{ Expression = 'Name'; Descending = $false } | Select-Object -First 20 | ForEach-Object {
        [ordered]@{ path = $_.Name; count = [int]$_.Value }
    })
    $topCodes = @($codeMismatchCounts.GetEnumerator() | Sort-Object @{ Expression = 'Value'; Descending = $true }, @{ Expression = 'Name'; Descending = $false } | Select-Object -First 20 | ForEach-Object {
        [ordered]@{ code = $_.Name; count = [int]$_.Value }
    })

    return [ordered]@{
        rawExactMatch = $rawMatch
        diagnosticMultisetMatch = ($missing.Count -eq 0 -and $extra.Count -eq 0)
        orderedDiagnosticsMatch = ($orderedMatch -and $missing.Count -eq 0 -and $extra.Count -eq 0)
        oracleDiagnosticItems = $OracleDiagnostics.items.Count
        candidateDiagnosticItems = $CandidateDiagnostics.items.Count
        missingCount = $missing.Count
        extraCount = $extra.Count
        mismatchedItemCount = $missing.Count + $extra.Count
        topCodeClusters = @($sortedClusters | Select-Object -First 20)
        topMismatchFiles = $topFiles
        topMismatchCodes = $topCodes
        firstMissing = @($missing | Select-Object -First 25 | ForEach-Object { $_.canonical })
        firstExtra = @($extra | Select-Object -First 25 | ForEach-Object { $_.canonical })
    }
}

function Format-Command([string]$Executable, [string[]]$Arguments) {
    $quoted = @($Arguments | ForEach-Object {
        if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    })
    return "$Executable $($quoted -join ' ')"
}

function Get-RawSummary($Run, $Diagnostics, [string]$StdoutPath, [string]$StderrPath) {
    $stdoutLines = if ($Run.stdout.Length -eq 0) { 0 } else { @($Run.stdout -split "\r?\n" | Select-Object -SkipLast $(if ($Run.stdout.EndsWith("`n")) { 1 } else { 0 })).Count }
    $stderrLines = if ($Run.stderr.Length -eq 0) { 0 } else { @($Run.stderr -split "\r?\n" | Select-Object -SkipLast $(if ($Run.stderr.EndsWith("`n")) { 1 } else { 0 })).Count }
    return [ordered]@{
        exitCode = $Run.exitCode
        timedOut = $Run.timedOut
        elapsedMs = $Run.elapsedMs
        stdoutBytes = [Text.Encoding]::UTF8.GetByteCount($Run.stdout)
        stderrBytes = [Text.Encoding]::UTF8.GetByteCount($Run.stderr)
        stdoutLines = $stdoutLines
        stderrLines = $stderrLines
        stdoutSha256 = Get-StringSha256 $Run.stdout
        stderrSha256 = Get-StringSha256 $Run.stderr
        diagnosticItems = $Diagnostics.items.Count
        codeCounts = $Diagnostics.codeCounts
        stdoutFile = [IO.Path]::GetRelativePath($OutputDirectory, $StdoutPath).Replace('\', '/')
        stderrFile = [IO.Path]::GetRelativePath($OutputDirectory, $StderrPath).Replace('\', '/')
    }
}

try {
    if (-not $SkipSetup) {
        Initialize-Setup
    }
    Assert-PinnedInputs
    if ($SetupOnly) {
        Write-Host 'VSCode challenge setup is pinned, verified, and complete.'
        exit 0
    }

    $targets = Get-Targets $Suite
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
        $OutputDirectory = Join-Path $challengeRoot "runs\$Suite-$stamp"
    }
    $OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $OutputDirectory) {
        throw "Output directory already exists; refusing to overwrite: $OutputDirectory"
    }
    $oracleOutputDir = Join-Path $OutputDirectory 'oracle'
    $candidateOutputDir = Join-Path $OutputDirectory 'candidate'
    New-Item -ItemType Directory -Force -Path $oracleOutputDir, $candidateOutputDir | Out-Null

    $compilerArguments = @('--project', 'tsconfig.json', '--noEmit', '--pretty', 'false')
    if (-not $NoSkipLibCheck) {
        $compilerArguments += '--skipLibCheck'
    }

    $oracleRuns = @{}
    $candidateRuns = @{}
    $results = New-Object System.Collections.Generic.List[object]
    $initialOracleIdentity = Get-ToolIdentity $Oracle
    $initialCandidateIdentity = Get-ToolIdentity $Candidate

    Write-Host '==> Running oracle baseline first for all targets'
    foreach ($target in $targets) {
        Write-Host "    oracle: $($target.id)"
        $run = Get-ProcessResult $Oracle $compilerArguments $target.directory $TimeoutSeconds
        $stdoutPath = Join-Path $oracleOutputDir "$($target.id).stdout.txt"
        $stderrPath = Join-Path $oracleOutputDir "$($target.id).stderr.txt"
        Write-Utf8NoBom $stdoutPath $run.stdout
        Write-Utf8NoBom $stderrPath $run.stderr
        $oracleRuns[$target.id] = [ordered]@{ run = $run; diagnostics = ConvertTo-DiagnosticBaseline $run.stdout; stdoutPath = $stdoutPath; stderrPath = $stderrPath }
    }

    Write-Host '==> Running tscs candidate for all targets'
    foreach ($target in $targets) {
        Write-Host "    candidate: $($target.id)"
        $run = Get-ProcessResult $Candidate $compilerArguments $target.directory $TimeoutSeconds
        $stdoutPath = Join-Path $candidateOutputDir "$($target.id).stdout.txt"
        $stderrPath = Join-Path $candidateOutputDir "$($target.id).stderr.txt"
        Write-Utf8NoBom $stdoutPath $run.stdout
        Write-Utf8NoBom $stderrPath $run.stderr
        $candidateRuns[$target.id] = [ordered]@{ run = $run; diagnostics = ConvertTo-DiagnosticBaseline $run.stdout; stdoutPath = $stdoutPath; stderrPath = $stderrPath }
    }

    foreach ($target in $targets) {
        $oracleEntry = $oracleRuns[$target.id]
        $candidateEntry = $candidateRuns[$target.id]
        $comparison = Compare-Baselines $oracleEntry.run $candidateEntry.run $oracleEntry.diagnostics $candidateEntry.diagnostics
        $results.Add([ordered]@{
            id = $target.id
            displayDirectory = $target.displayDirectory
            workingDirectory = $target.directory
            project = $target.project
            commandArguments = $compilerArguments
            oracle = Get-RawSummary $oracleEntry.run $oracleEntry.diagnostics $oracleEntry.stdoutPath $oracleEntry.stderrPath
            candidate = Get-RawSummary $candidateEntry.run $candidateEntry.diagnostics $candidateEntry.stdoutPath $candidateEntry.stderrPath
            comparison = $comparison
        })
    }

    $totalOracle = [int](($results | Measure-Object { $_.oracle.diagnosticItems } -Sum).Sum)
    $totalCandidate = [int](($results | Measure-Object { $_.candidate.diagnosticItems } -Sum).Sum)
    $totalMissing = [int](($results | Measure-Object { $_.comparison.missingCount } -Sum).Sum)
    $totalExtra = [int](($results | Measure-Object { $_.comparison.extraCount } -Sum).Sum)
    $rawMatches = @($results | Where-Object { $_.comparison.rawExactMatch }).Count
    $diagnosticMatches = @($results | Where-Object { $_.comparison.diagnosticMultisetMatch }).Count

    $hostNode = $null
    $hostNpm = $null
    try { $hostNode = ((& node --version) | Out-String).Trim() } catch { }
    try { $hostNpm = ((& npm --version) | Out-String).Trim() } catch { }
    $dotnetVersion = ((& dotnet --version) | Out-String).Trim()
    $gitVersion = ((& git --version) | Out-String).Trim()
    $candidateIdentity = $initialCandidateIdentity
    $oracleAfterIdentity = Get-ToolIdentity $Oracle
    $candidateAfterIdentity = Get-ToolIdentity $Candidate
    $oraclePayloadUnchangedDuringRun = $initialOracleIdentity.payloadDigest -eq $oracleAfterIdentity.payloadDigest
    $candidatePayloadUnchangedDuringRun = $initialCandidateIdentity.payloadDigest -eq $candidateAfterIdentity.payloadDigest
    $binaryUnchangedDuringRun = $oraclePayloadUnchangedDuringRun -and $candidatePayloadUnchangedDuringRun
    $candidateIsManaged = (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $Candidate) 'tscs.dll') -PathType Leaf)
    if ((Split-Path -Leaf $Candidate) -ieq 'tscs.exe' -and
        $candidateIsManaged -and
        -not ($candidateIdentity.payload | Where-Object { $_.name -ieq 'TypeScriptCS.Core.dll' })) {
        throw 'Framework-dependent candidate payload is missing TypeScriptCS.Core.dll.'
    }
    $candidatePublish = if ($candidateIsManaged) {
        'Release net11.0 CoreCLR framework-dependent'
    }
    else {
        'Self-contained single-file executable (no managed payload DLLs; Native AOT when published by eng/verify.ps1)'
    }

    $manifest = [ordered]@{
        schemaVersion = 1
        exploratory = $true
        createdAt = [DateTimeOffset]::Now.ToString('O')
        vscode = [ordered]@{
            repository = $vscodeRepoUrl
            tag = $vscodeTag
            commit = $vscodeCommit
            tree = $vscodeTree
            checkoutDirectory = $vscodeRoot
            lockfile = 'pnpm-lock.yaml'
            lockfileSha256 = $lockfileSha256
            workspaceFile = 'pnpm-workspace.yaml'
            workspaceSha256 = $workspaceSha256
            electronTypesSha256 = $electronTypesSha256
        }
        toolchain = [ordered]@{
            vscode = [ordered]@{
                node = "v$nodeVersion"
                npm = $expectedNpmVersion
                pnpm = $pnpmVersion
                nodeArchiveSha256 = $nodeZipSha256
            }
            workstation = [ordered]@{
                node = $hostNode
                npm = $hostNpm
                dotnet = $dotnetVersion
                git = $gitVersion
            }
            candidateTargetFramework = 'net11.0'
            candidatePublish = $candidatePublish
        }
        binaries = [ordered]@{
            oracle = [ordered]@{
                path = [IO.Path]::GetFullPath($Oracle)
                version = 'Version 7.1.0-dev'
                bytes = $initialOracleIdentity.bytes
                sha256 = $initialOracleIdentity.sha256
                payloadDigest = $initialOracleIdentity.payloadDigest
                payload = $initialOracleIdentity.payload
                payloadUnchangedDuringRun = $oraclePayloadUnchangedDuringRun
            }
            candidate = [ordered]@{
                path = $candidateIdentity.path
                version = $expectedCandidateVersion
                bytes = $candidateIdentity.bytes
                sha256 = $candidateIdentity.sha256
                payloadDigest = $candidateIdentity.payloadDigest
                payload = $candidateIdentity.payload
                payloadUnchangedDuringRun = $candidatePayloadUnchangedDuringRun
            }
        }
        run = [ordered]@{
            suite = $Suite
            skipLibCheck = (-not $NoSkipLibCheck)
            compilerArguments = $compilerArguments
            timeoutSeconds = $TimeoutSeconds
            oracleCommandTemplate = Format-Command $Oracle $compilerArguments
            candidateCommandTemplate = Format-Command $Candidate $compilerArguments
            outputDirectory = $OutputDirectory
            binaryUnchangedDuringRun = $binaryUnchangedDuringRun
        }
        aggregate = [ordered]@{
            targetCount = $results.Count
            rawExactMatchCount = $rawMatches
            diagnosticMultisetMatchCount = $diagnosticMatches
            oracleDiagnosticItems = $totalOracle
            candidateDiagnosticItems = $totalCandidate
            missingCount = $totalMissing
            extraCount = $totalExtra
            mismatchedItemCount = $totalMissing + $totalExtra
        }
        results = $results.ToArray()
    }

    Write-JsonFile (Join-Path $OutputDirectory 'run.json') $manifest

    $report = New-Object System.Collections.Generic.List[string]
    $report.Add('# VSCode fixed-release check-only baseline')
    $report.Add('')
    $report.Add('Exploratory baseline only; this is not a frozen gate.')
    $report.Add('')
    $report.Add("- Repo: $vscodeRepoUrl")
    $report.Add("- Tag / commit: $vscodeTag / $vscodeCommit")
    $report.Add("- Tree: $vscodeTree")
    $report.Add("- Lockfile SHA-256: $lockfileSha256")
    $report.Add("- Candidate executable SHA-256: $($candidateIdentity.sha256)")
    $report.Add("- Candidate payload digest: $($candidateIdentity.payloadDigest)")
    $report.Add("- Toolchain: Node v$nodeVersion, npm $expectedNpmVersion, pnpm $pnpmVersion")
    $report.Add("- Suite: $Suite; skipLibCheck=$(-not $NoSkipLibCheck); arguments: ``$($compilerArguments -join ' ')``")
    $report.Add('')
    $report.Add('| Target | Oracle exit / diagnostics | Candidate exit / diagnostics | Missing / extra | Raw exact |')
    $report.Add('| --- | ---: | ---: | ---: | --- |')
    foreach ($result in $results) {
        $report.Add("| $($result.id) | $($result.oracle.exitCode) / $($result.oracle.diagnosticItems) | $($result.candidate.exitCode) / $($result.candidate.diagnosticItems) | $($result.comparison.missingCount) / $($result.comparison.extraCount) | $($result.comparison.rawExactMatch) |")
    }
    $report.Add('')
    foreach ($result in $results) {
        $report.Add("## $($result.id)")
        $report.Add('')
        $report.Add("- CWD: ``$($result.displayDirectory)``")
        $report.Add("- Oracle: exit $($result.oracle.exitCode), $($result.oracle.diagnosticItems) parsed items, stdout SHA-256 ``$($result.oracle.stdoutSha256)``")
        $report.Add("- Candidate: exit $($result.candidate.exitCode), $($result.candidate.diagnosticItems) parsed items, stdout SHA-256 ``$($result.candidate.stdoutSha256)``")
        if ($result.comparison.topCodeClusters.Count -gt 0) {
            $report.Add('- Mismatch clusters: ' + (($result.comparison.topCodeClusters | Select-Object -First 8 | ForEach-Object { "$($_.kind) $($_.code) $($_.area) ×$($_.count)" }) -join '; '))
            $report.Add('- First missing: ' + $(if ($result.comparison.firstMissing.Count -gt 0) { '`' + (($result.comparison.firstMissing[0] -replace "`r?`n", ' ↵ ')) + '`' } else { 'none' }))
            $report.Add('- First extra: ' + $(if ($result.comparison.firstExtra.Count -gt 0) { '`' + (($result.comparison.firstExtra[0] -replace "`r?`n", ' ↵ ')) + '`' } else { 'none' }))
        }
        else {
            $report.Add('- Exact diagnostic multiset match.')
        }
        $report.Add('')
    }
    Write-Utf8NoBom (Join-Path $OutputDirectory 'report.md') (($report -join "`n") + "`n")

    Write-Host "Run artifacts: $OutputDirectory"
    Write-Host "Targets: $($results.Count); raw exact: $rawMatches; diagnostic multiset exact: $diagnosticMatches; missing: $totalMissing; extra: $totalExtra"
    foreach ($result in $results) {
        Write-Host "  $($result.id): oracle=$($result.oracle.exitCode)/$($result.oracle.diagnosticItems) candidate=$($result.candidate.exitCode)/$($result.candidate.diagnosticItems) missing=$($result.comparison.missingCount) extra=$($result.comparison.extraCount)"
    }

    if (-not $binaryUnchangedDuringRun) {
        Write-Host "Binary payload changed during run: oracle=$oraclePayloadUnchangedDuringRun candidate=$candidatePayloadUnchangedDuringRun."
        exit 1
    }

    if ($FailOnMismatch -and $rawMatches -ne $results.Count) {
        exit 1
    }
    exit 0
}
catch {
    Write-Error "$($_)$([Environment]::NewLine)$($_.ScriptStackTrace)"
    exit 2
}

