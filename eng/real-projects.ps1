[CmdletBinding()]
param(
    [ValidateSet('freeze', 'verify', 'run')]
    [string]$Mode = 'verify',
    [string]$ProjectRoot = 'C:\Users\sdfly\scratch\tsc-cs-real-projects',
    [string]$Oracle = 'C:\Users\sdfly\scratch\tsc-cs-tools-scripttest\tsgo.exe',
    [string]$Candidate = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64-aot\tsc-cs.exe'),
    [ValidateSet('check', 'emit')]
    [string]$Variant = 'check',
    [string[]]$Filter = @(),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\real-projects\latest'),
    [string]$Upstream = (Join-Path $PSScriptRoot '..\..\..\..\scratch\tsc-cs-upstream\typescript-go'),
    [switch]$Force,
    [switch]$FailOnDifference,
    [int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
if (Test-Path variable:PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$frozenRoot = Join-Path $repoRoot 'benchmarks\real-projects\20261223'
$manifestPath = Join-Path $frozenRoot 'manifest.json'
$projectArtifactsRoot = Join-Path $repoRoot 'artifacts\real-projects'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Get-FileSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Get-StringSha256([string]$Text) {
    $bytes = $utf8NoBom.GetBytes($Text)
    $hash = [Security.Cryptography.SHA256]::HashData($bytes)
    return [Convert]::ToHexString($hash)
}

function Write-Utf8Lf([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text.Replace("`r`n", "`n"), $utf8NoBom)
}

function Get-TreeDigest([object[]]$Entries) {
    $builder = New-Object System.Text.StringBuilder
    foreach ($entry in ($Entries | Sort-Object { $_.path })) {
        [void]$builder.Append($entry.path)
        [void]$builder.Append([char]0)
        [void]$builder.Append($entry.sha256)
        [void]$builder.Append("`n")
    }

    return Get-StringSha256 $builder.ToString()
}

function Get-FrozenProjectSpecs {
    return @(
        [ordered]@{
            id = 'ts-pattern'
            repoUrl = 'https://github.com/gvergnaud/ts-pattern.git'
            tag = 'v5.9.2'
            commit = 'f11be73acb18e1d653d4f252e7d75981d873a2e6'
            checkoutDirectory = 'ts-pattern'
            rationale = 'Small, strict, type-level exhaustive pattern-matching library; runtime and types are self-contained.'
            configs = [ordered]@{
                check = 'configs/ts-pattern/check.tsconfig.json'
                emit = 'configs/ts-pattern/emit.tsconfig.json'
            }
        }
        [ordered]@{
            id = 'type-fest'
            repoUrl = 'https://github.com/sindresorhus/type-fest.git'
            tag = 'v5.9.0'
            commit = '3919b6481ab4c7a1316a6fed9da20b58e470e6a4'
            checkoutDirectory = 'type-fest'
            rationale = 'Medium declaration-only utility-type library exercising mapped, conditional, template-literal, and recursive types.'
            configs = [ordered]@{
                check = 'configs/type-fest/check.tsconfig.json'
            }
        }
        [ordered]@{
            id = 'zod'
            repoUrl = 'https://github.com/colinhacks/zod.git'
            tag = 'v3.25.76'
            commit = '463f03eb8183dcdcdf735b180f2bf40883e66220'
            checkoutDirectory = 'zod'
            rationale = 'Medium-large real schema library; v3+v4 non-test source under NodeNext with strict exact optional property checks.'
            configs = [ordered]@{
                check = 'configs/zod/check.tsconfig.json'
                emit = 'configs/zod/emit.tsconfig.json'
            }
        }
        [ordered]@{
            id = 'fp-ts'
            repoUrl = 'https://github.com/gcanti/fp-ts.git'
            tag = '2.16.9'
            commit = '669cd3ed7cb5726024331a7a1cf35125669feb30'
            checkoutDirectory = 'fp-ts'
            rationale = 'Largest source subset here: 123-module algebraic functional-programming library with heavy higher-kinded generics.'
            configs = [ordered]@{
                check = 'configs/fp-ts/check.tsconfig.json'
                emit = 'configs/fp-ts/emit.tsconfig.json'
            }
        }
    )
}

function Get-SelectedSourcePaths([string]$CheckoutRoot, [string]$ProjectId) {
    $paths = New-Object System.Collections.Generic.List[string]
    $paths.Add('package.json')

    switch ($ProjectId) {
        'ts-pattern' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
        }
        'type-fest' {
            $paths.Add('index.d.ts')
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'source') -Recurse -Filter '*.d.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
        }
        'zod' {
            foreach ($subdir in @('packages\zod\src\v3', 'packages\zod\src\v4')) {
                Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $subdir) -Recurse -Filter '*.ts' | ForEach-Object {
                    $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                    if ($relative -notmatch '(^|/)tests/' -and
                        $relative -notmatch '(^|/)benchmarks/' -and
                        $relative -notmatch '\.test\.ts$') {
                        $paths.Add($relative)
                    }
                }
            }
        }
        'fp-ts' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
        }
        default {
            throw "Unknown frozen project '$ProjectId'."
        }
    }

    return @($paths | Sort-Object -Unique)
}

function Write-FreezeManifest {
    if ((Test-Path -LiteralPath $manifestPath) -and -not $Force) {
        throw "Frozen manifest already exists at $manifestPath. Use -Force only before validation begins."
    }

    $sourcesRoot = Join-Path $frozenRoot 'sources'
    New-Item -ItemType Directory -Force -Path $sourcesRoot | Out-Null
    $projects = New-Object System.Collections.Generic.List[object]

    foreach ($spec in Get-FrozenProjectSpecs) {
        $checkout = Join-Path $ProjectRoot $spec.checkoutDirectory
        if (-not (Test-Path -LiteralPath (Join-Path $checkout '.git'))) {
            throw "Frozen checkout is missing: $checkout"
        }

        $head = (& git -C $checkout rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $head -ne $spec.commit) {
            throw "Checkout $checkout is $head; expected $($spec.commit)."
        }

        $dirty = & git -C $checkout status --porcelain
        if ($LASTEXITCODE -ne 0 -or $dirty) {
            throw "Checkout $checkout is not clean."
        }

        $fileEntries = New-Object System.Collections.Generic.List[object]
        $totalBytes = 0L
        foreach ($relative in Get-SelectedSourcePaths $checkout $spec.id) {
            $full = Join-Path $checkout $relative
            if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
                throw "Selected source file is missing: $full"
            }

            $bytes = (Get-Item -LiteralPath $full).Length
            $totalBytes += $bytes
            $fileEntries.Add([ordered]@{
                path = $relative
                bytes = $bytes
                sha256 = Get-FileSha256 $full
            })
        }

        $sourceManifestRelative = "sources/$($spec.id).json"
        $sourceManifestPath = Join-Path $frozenRoot $sourceManifestRelative
        $sourceManifest = [ordered]@{
            schemaVersion = 1
            projectId = $spec.id
            commit = $spec.commit
            fileCount = $fileEntries.Count
            totalBytes = $totalBytes
            treeDigest = Get-TreeDigest $fileEntries.ToArray()
            files = $fileEntries.ToArray()
        }
        Write-Utf8Lf `
            -Path $sourceManifestPath `
            -Text ($sourceManifest | ConvertTo-Json -Depth 10)

        $configs = [ordered]@{}
        foreach ($configName in $spec.configs.Keys) {
            $configRelative = $spec.configs[$configName]
            $configFull = Join-Path $frozenRoot $configRelative
            if (-not (Test-Path -LiteralPath $configFull -PathType Leaf)) {
                throw "Frozen config is missing: $configFull"
            }

            $configs[$configName] = [ordered]@{
                path = $configRelative
                sha256 = Get-FileSha256 $configFull
            }
        }

        $projects.Add([ordered]@{
            id = $spec.id
            repoUrl = $spec.repoUrl
            tag = $spec.tag
            commit = $spec.commit
            checkoutDirectory = $spec.checkoutDirectory
            rationale = $spec.rationale
            materializedDirectory = "artifacts/real-projects/$($spec.id)"
            sourceManifest = $sourceManifestRelative
            sourceManifestSha256 = Get-FileSha256 $sourceManifestPath
            fileCount = $fileEntries.Count
            totalBytes = $totalBytes
            treeDigest = $sourceManifest.treeDigest
            configs = $configs
        })
    }

    $typescriptGoCommit = ''
    $typescriptSubmoduleCommit = ''
    if (Test-Path -LiteralPath (Join-Path $Upstream '.git')) {
        $typescriptGoCommit = (& git -C $Upstream rev-parse HEAD).Trim()
        $tsRoot = Join-Path $Upstream '_submodules\TypeScript'
        if (Test-Path -LiteralPath (Join-Path $tsRoot '.git')) {
            $typescriptSubmoduleCommit = (& git -C $tsRoot rev-parse HEAD).Trim()
        }
    }

    $manifest = [ordered]@{
        schemaVersion = 1
        name = 'ten-hour-real-projects-20261223'
        frozenAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
        toolchain = [ordered]@{
            dotnetSdk = (& dotnet --version | Select-Object -First 1).Trim()
            dotnetRuntime = (& dotnet --list-runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App 11\.' } | Select-Object -Last 1).Trim()
            typescriptGoCommit = $typescriptGoCommit
            typescriptSubmoduleCommit = $typescriptSubmoduleCommit
            goOracleToolchain = 'go1.26.3 (from upstream.lock.json)'
        }
        projects = $projects.ToArray()
    }

    Write-Utf8Lf `
        -Path $manifestPath `
        -Text ($manifest | ConvertTo-Json -Depth 12)
    Write-Output "Frozen manifest written: $manifestPath"
}

function Read-FrozenManifest {
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
        throw "Frozen manifest not found: $manifestPath"
    }

    return Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -Depth 20
}

function Assert-FrozenManifestIntegrity($Manifest) {
    foreach ($project in $Manifest.projects) {
        $checkout = Join-Path $ProjectRoot $project.checkoutDirectory
        if (-not (Test-Path -LiteralPath (Join-Path $checkout '.git'))) {
            throw "Frozen checkout missing: $checkout"
        }

        $head = (& git -C $checkout rev-parse HEAD).Trim()
        if ($LASTEXITCODE -ne 0 -or $head -ne $project.commit) {
            throw "$($project.id): checkout commit $head does not match frozen $($project.commit)."
        }

        $dirty = & git -C $checkout status --porcelain
        if ($LASTEXITCODE -ne 0 -or $dirty) {
            throw "$($project.id): checkout has local changes."
        }

        foreach ($configProperty in $project.configs.PSObject.Properties) {
            $configFull = Join-Path $frozenRoot $configProperty.Value.path
            if (-not (Test-Path -LiteralPath $configFull -PathType Leaf)) {
                throw "$($project.id): frozen config missing: $configFull"
            }

            $actualHash = Get-FileSha256 $configFull
            if ($actualHash -ne $configProperty.Value.sha256) {
                throw "$($project.id): config hash mismatch for $($configProperty.Name)."
            }
        }

        $sourceManifestFull = Join-Path $frozenRoot $project.sourceManifest
        if (-not (Test-Path -LiteralPath $sourceManifestFull -PathType Leaf)) {
            throw "$($project.id): source manifest missing: $sourceManifestFull"
        }

        if ((Get-FileSha256 $sourceManifestFull) -ne $project.sourceManifestSha256) {
            throw "$($project.id): source manifest hash mismatch."
        }

        $sourceManifest = Get-Content -LiteralPath $sourceManifestFull -Raw | ConvertFrom-Json -Depth 10
        if ($sourceManifest.fileCount -ne $project.fileCount -or
            $sourceManifest.totalBytes -ne $project.totalBytes -or
            $sourceManifest.treeDigest -ne $project.treeDigest) {
            throw "$($project.id): source manifest summary mismatch."
        }

        $bytes = 0L
        foreach ($entry in $sourceManifest.files) {
            $full = Join-Path $checkout $entry.path
            if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
                throw "$($project.id): source file missing: $($entry.path)"
            }

            $length = (Get-Item -LiteralPath $full).Length
            if ($length -ne $entry.bytes) {
                throw "$($project.id): size mismatch for $($entry.path)."
            }

            if ((Get-FileSha256 $full) -ne $entry.sha256) {
                throw "$($project.id): hash mismatch for $($entry.path)."
            }

            $bytes += $length
        }

        if ($bytes -ne $project.totalBytes) {
            throw "$($project.id): total source bytes mismatch."
        }

        Write-Output "[VERIFIED] $($project.id) commit=$($project.commit) files=$($project.fileCount) bytes=$($project.totalBytes)"
    }
}

function Remove-ArtifactDirectory([string]$Target) {
    $fullTarget = [IO.Path]::GetFullPath($Target)
    $fullRoot = [IO.Path]::GetFullPath($projectArtifactsRoot)
    $prefix = $fullRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $fullTarget.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove directory outside real-project artifacts: $fullTarget"
    }

    if (Test-Path -LiteralPath $fullTarget) {
        Remove-Item -LiteralPath $fullTarget -Recurse -Force
    }
}

function Materialize-FrozenProject($Project, [string]$VariantName) {
    if (-not $Project.configs.PSObject.Properties.Name.Contains($VariantName)) {
        return $null
    }

    $check = Join-Path $ProjectRoot $Project.checkoutDirectory
    $targetRoot = Join-Path $projectArtifactsRoot $Project.id
    Remove-ArtifactDirectory $targetRoot
    $work = Join-Path $targetRoot 'work'
    New-Item -ItemType Directory -Force -Path $work | Out-Null

    $sourceManifest = Get-Content -LiteralPath (Join-Path $frozenRoot $Project.sourceManifest) -Raw | ConvertFrom-Json -Depth 10
    foreach ($entry in $sourceManifest.files) {
        $sourceFile = Join-Path $check $entry.path
        $targetFile = Join-Path $work $entry.path
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $targetFile) | Out-Null
        Copy-Item -LiteralPath $sourceFile -Destination $targetFile -Force
        if ((Get-FileSha256 $targetFile) -ne $entry.sha256) {
            throw "$($Project.id): materialized hash mismatch for $($entry.path)."
        }
    }

    $configRelative = $Project.configs.$VariantName.path
    $configSource = Join-Path $frozenRoot $configRelative
    $configTarget = Join-Path $work 'tsconfig.json'
    Copy-Item -LiteralPath $configSource -Destination $configTarget -Force
    if ((Get-FileSha256 $configTarget) -ne $Project.configs.$VariantName.sha256) {
        throw "$($Project.id): materialized config hash mismatch."
    }

    return $work
}

function Parse-Diagnostics([string]$Text) {
    $pattern = '^(?<path>.+?)\((?<line>\d+),(?<col>\d+)\): (?<severity>error|warning) TS(?<code>\d+): (?<message>.*)$'
    $regex = [regex]::new($pattern)
    $blocks = New-Object System.Collections.Generic.List[object]
    $globalLines = New-Object System.Collections.Generic.List[string]

    foreach ($rawLine in ($Text -split "`r?`n")) {
        if ([string]::IsNullOrWhiteSpace($rawLine)) {
            continue
        }

        $match = $regex.Match($rawLine)
        if ($match.Success) {
            $path = $match.Groups['path'].Value.Replace('\', '/')
            while ($path.StartsWith('./')) {
                $path = $path.Substring(2)
            }

            $block = [ordered]@{
                path = $path
                line = [int]$match.Groups['line'].Value
                col = [int]$match.Groups['col'].Value
                severity = $match.Groups['severity'].Value
                code = [int]$match.Groups['code'].Value
                message = $match.Groups['message'].Value
                continuations = New-Object System.Collections.Generic.List[string]
            }
            $blocks.Add($block)
        }
        elseif ($blocks.Count -gt 0) {
            $blocks[$blocks.Count - 1].continuations.Add($rawLine.TrimEnd())
        }
        else {
            $globalLines.Add($rawLine.TrimEnd())
        }
    }

    $canonical = New-Object System.Collections.Generic.List[string]
    $codeCounts = [ordered]@{}
    foreach ($block in $blocks) {
        $key = "$($block.path)($($block.line),$($block.col)): $($block.severity) TS$($block.code): $($block.message)"
        if ($block.continuations.Count -gt 0) {
            $key += "`n" + ($block.continuations -join "`n")
        }

        $canonical.Add($key)
        $codeKey = [string]$block.code
        if (-not $codeCounts.Contains($codeKey)) {
            $codeCounts[$codeKey] = 0
        }

        $codeCounts[$codeKey] = [int]$codeCounts[$codeKey] + 1
    }

    return [ordered]@{
        blocks = $blocks.ToArray()
        globalLines = $globalLines.ToArray()
        canonical = @($canonical | Sort-Object -CaseSensitive)
        codeCounts = $codeCounts
    }
}

function Compare-DiagnosticSets($OracleDiagnostics, $CandidateDiagnostics) {
    $oracleCounts = @{}
    foreach ($line in $OracleDiagnostics.canonical) {
        if (-not $oracleCounts.ContainsKey($line)) { $oracleCounts[$line] = 0 }
        $oracleCounts[$line]++
    }

    $candidateCounts = @{}
    foreach ($line in $CandidateDiagnostics.canonical) {
        if (-not $candidateCounts.ContainsKey($line)) { $candidateCounts[$line] = 0 }
        $candidateCounts[$line]++
    }

    $missing = New-Object System.Collections.Generic.List[string]
    $extra = New-Object System.Collections.Generic.List[string]
    $allKeys = @($oracleCounts.Keys + $candidateCounts.Keys | Sort-Object -Unique -CaseSensitive)
    foreach ($key in $allKeys) {
        $o = if ($oracleCounts.ContainsKey($key)) { [int]$oracleCounts[$key] } else { 0 }
        $c = if ($candidateCounts.ContainsKey($key)) { [int]$candidateCounts[$key] } else { 0 }
        for ($i = 0; $i -lt [Math]::Max($o, $c); $i++) {
            if ($i -ge $c) { $missing.Add($key) }
            elseif ($i -ge $o) { $extra.Add($key) }
        }
    }

    return [ordered]@{
        match = ($missing.Count -eq 0 -and $extra.Count -eq 0 -and
                 (@($OracleDiagnostics.globalLines).Count -eq @($CandidateDiagnostics.globalLines).Count))
        missingCount = $missing.Count
        extraCount = $extra.Count
        missing = @($missing | Select-Object -First 25)
        extra = @($extra | Select-Object -First 25)
    }
}

function Invoke-Compiler([string]$Executable, [string]$WorkDirectory, [string]$VariantName, [int]$TimeoutSeconds) {
    $emitDirectory = Join-Path $WorkDirectory 'out'
    if ($VariantName -eq 'emit') {
        Remove-ArtifactDirectory $emitDirectory
    }

    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = [IO.Path]::GetFullPath($Executable)
    $startInfo.ArgumentList.Add('--project')
    $startInfo.ArgumentList.Add($WorkDirectory)
    $startInfo.ArgumentList.Add('--pretty')
    $startInfo.ArgumentList.Add('false')
    $startInfo.WorkingDirectory = $WorkDirectory
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    [void]$process.Start()
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $peakWorkingSet = 0L
    $timedOut = $false
    while (-not $process.HasExited) {
        try {
            $process.Refresh()
            if ($process.WorkingSet64 -gt $peakWorkingSet) {
                $peakWorkingSet = $process.WorkingSet64
            }
        }
        catch {
        }

        if ($stopwatch.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
            $timedOut = $true
            try { $process.Kill($true) } catch { }
            break
        }

        Start-Sleep -Milliseconds 20
    }

    $process.WaitForExit()
    $stopwatch.Stop()
    $stdout = $stdoutTask.GetAwaiter().GetResult()
    $stderr = $stderrTask.GetAwaiter().GetResult()
    $artifacts = New-Object System.Collections.Generic.List[object]
    if ($VariantName -eq 'emit' -and (Test-Path -LiteralPath $emitDirectory)) {
        foreach ($file in (Get-ChildItem -LiteralPath $emitDirectory -Recurse -File | Sort-Object FullName)) {
            $artifacts.Add([ordered]@{
                path = [IO.Path]::GetRelativePath($emitDirectory, $file.FullName).Replace('\', '/')
                bytes = $file.Length
                sha256 = Get-FileSha256 $file.FullName
            })
        }
    }

    return [ordered]@{
        exitCode = $process.ExitCode
        timedOut = $timedOut
        elapsedMs = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 3)
        cpuMs = [Math]::Round($process.TotalProcessorTime.TotalMilliseconds, 3)
        peakWorkingSetBytes = $peakWorkingSet
        stdout = $stdout
        stderr = $stderr
        stdoutSha256 = Get-StringSha256 $stdout
        stderrSha256 = Get-StringSha256 $stderr
        artifacts = $artifacts.ToArray()
    }
}

function Copy-EmittedTree([string]$WorkDirectory, [string]$Destination) {
    $emitDirectory = Join-Path $WorkDirectory 'out'
    if (-not (Test-Path -LiteralPath $emitDirectory)) {
        return
    }

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Get-ChildItem -LiteralPath $emitDirectory -Recurse -File | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($emitDirectory, $_.FullName)
        $target = Join-Path $Destination $relative
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $target -Force
    }
}

function Compare-Artifacts([object[]]$OracleArtifacts, [object[]]$CandidateArtifacts) {
    $oracleMap = @{}
    foreach ($a in $OracleArtifacts) { $oracleMap[$a.path] = $a.sha256 }
    $candidateMap = @{}
    foreach ($a in $CandidateArtifacts) { $candidateMap[$a.path] = $a.sha256 }
    $missing = New-Object System.Collections.Generic.List[string]
    $extra = New-Object System.Collections.Generic.List[string]
    $changed = New-Object System.Collections.Generic.List[string]
    foreach ($key in ($oracleMap.Keys | Sort-Object -CaseSensitive)) {
        if (-not $candidateMap.ContainsKey($key)) { $missing.Add($key) }
        elseif ($candidateMap[$key] -ne $oracleMap[$key]) { $changed.Add($key) }
    }
    foreach ($key in ($candidateMap.Keys | Sort-Object -CaseSensitive)) {
        if (-not $oracleMap.ContainsKey($key)) { $extra.Add($key) }
    }

    return [ordered]@{
        match = ($missing.Count -eq 0 -and $extra.Count -eq 0 -and $changed.Count -eq 0)
        oracleFileCount = @($OracleArtifacts).Count
        candidateFileCount = @($CandidateArtifacts).Count
        missing = $missing.ToArray()
        extra = $extra.ToArray()
        changed = $changed.ToArray()
    }
}

function Run-FrozenProjects {
    Assert-FrozenManifestIntegrity (Read-FrozenManifest)
    if (-not (Test-Path -LiteralPath $Oracle -PathType Leaf)) { throw "Oracle not found: $Oracle" }
    if (-not (Test-Path -LiteralPath $Candidate -PathType Leaf)) { throw "Candidate not found: $Candidate" }

    $manifest = Read-FrozenManifest
    $outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
    if (-not $outputRoot.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Output directory must stay inside the repository for this harness: $outputRoot"
    }

    New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null
    $results = New-Object System.Collections.Generic.List[object]
    foreach ($project in $manifest.projects) {
        if ($Filter.Count -gt 0 -and $project.id -notin $Filter) {
            continue
        }

        if (-not $project.configs.PSObject.Properties.Name.Contains($Variant)) {
            Write-Output "[SKIP] $($project.id) $Variant (not applicable to declaration-only project)"
            $results.Add([ordered]@{ id = $project.id; variant = $Variant; status = 'skip'; reason = 'variant-not-defined' })
            continue
        }

        $work = Materialize-FrozenProject $project $Variant
        $projectOutput = Join-Path $outputRoot $project.id
        New-Item -ItemType Directory -Force -Path $projectOutput | Out-Null

        Write-Output "[RUN ] $($project.id) $Variant oracle..."
        $oracleRun = Invoke-Compiler $Oracle $work $Variant $TimeoutSeconds
        Copy-EmittedTree $work (Join-Path $projectOutput 'oracle-out')
        if ($Variant -eq 'emit') {
            Remove-ArtifactDirectory (Join-Path $work 'out')
        }

        Write-Output "[RUN ] $($project.id) $Variant candidate..."
        $candidateRun = Invoke-Compiler $Candidate $work $Variant $TimeoutSeconds
        Copy-EmittedTree $work (Join-Path $projectOutput 'candidate-out')

        [IO.File]::WriteAllText((Join-Path $projectOutput 'oracle.stdout.txt'), $oracleRun.stdout, $utf8NoBom)
        [IO.File]::WriteAllText((Join-Path $projectOutput 'oracle.stderr.txt'), $oracleRun.stderr, $utf8NoBom)
        [IO.File]::WriteAllText((Join-Path $projectOutput 'candidate.stdout.txt'), $candidateRun.stdout, $utf8NoBom)
        [IO.File]::WriteAllText((Join-Path $projectOutput 'candidate.stderr.txt'), $candidateRun.stderr, $utf8NoBom)

        $oracleDiagnostics = Parse-Diagnostics $oracleRun.stdout
        $candidateDiagnostics = Parse-Diagnostics $candidateRun.stdout
        $diagnosticComparison = Compare-DiagnosticSets $oracleDiagnostics $candidateDiagnostics
        $artifactComparison = if ($Variant -eq 'emit') {
            Compare-Artifacts $oracleRun.artifacts $candidateRun.artifacts
        } else {
            [ordered]@{ match = $true; oracleFileCount = 0; candidateFileCount = 0; missing = @(); extra = @(); changed = @() }
        }

        $pass = (-not $oracleRun.timedOut) -and (-not $candidateRun.timedOut) -and
                ($oracleRun.exitCode -eq $candidateRun.exitCode) -and
                $diagnosticComparison.match -and $artifactComparison.match
        $result = [ordered]@{
            id = $project.id
            variant = $Variant
            status = if ($pass) { 'pass' } else { 'fail' }
            immutableInputs = [ordered]@{
                commit = $project.commit
                treeDigest = $project.treeDigest
                fileCount = $project.fileCount
                totalBytes = $project.totalBytes
                configSha256 = $project.configs.$Variant.sha256
            }
            oracle = [ordered]@{
                exitCode = $oracleRun.exitCode
                timedOut = $oracleRun.timedOut
                elapsedMs = $oracleRun.elapsedMs
                cpuMs = $oracleRun.cpuMs
                peakWorkingSetBytes = $oracleRun.peakWorkingSetBytes
                stdoutSha256 = $oracleRun.stdoutSha256
                stderrSha256 = $oracleRun.stderrSha256
                diagnosticCount = @($oracleDiagnostics.blocks).Count
                codeCounts = $oracleDiagnostics.codeCounts
                artifacts = $oracleRun.artifacts
            }
            candidate = [ordered]@{
                exitCode = $candidateRun.exitCode
                timedOut = $candidateRun.timedOut
                elapsedMs = $candidateRun.elapsedMs
                cpuMs = $candidateRun.cpuMs
                peakWorkingSetBytes = $candidateRun.peakWorkingSetBytes
                stdoutSha256 = $candidateRun.stdoutSha256
                stderrSha256 = $candidateRun.stderrSha256
                diagnosticCount = @($candidateDiagnostics.blocks).Count
                codeCounts = $candidateDiagnostics.codeCounts
                artifacts = $candidateRun.artifacts
            }
            comparison = [ordered]@{
                exitCodeMatch = ($oracleRun.exitCode -eq $candidateRun.exitCode)
                oracleTimedOut = $oracleRun.timedOut
                candidateTimedOut = $candidateRun.timedOut
                diagnostics = $diagnosticComparison
                artifacts = $artifactComparison
            }
            rawOutputs = $projectOutput
        }

        Write-Utf8Lf `
            -Path (Join-Path $projectOutput 'result.json') `
            -Text ($result | ConvertTo-Json -Depth 14)
        $results.Add($result)

        $marker = if ($pass) { 'PASS' } else { 'FAIL' }
        Write-Output ("[{0}] {1} {2}: oracleExit={3} candidateExit={4} timeout={5}/{6} diagnostics={7}/{8} missing={9} extra={10} artifacts={11}/{12}" -f
            $marker, $project.id, $Variant, $oracleRun.exitCode, $candidateRun.exitCode,
            $oracleRun.timedOut, $candidateRun.timedOut,
            @($oracleDiagnostics.blocks).Count, @($candidateDiagnostics.blocks).Count,
            $diagnosticComparison.missingCount, $diagnosticComparison.extraCount,
            $artifactComparison.oracleFileCount, $artifactComparison.candidateFileCount)
    }

    $candidateInfo = Get-Item -LiteralPath $Candidate
    $summary = [ordered]@{
        schemaVersion = 1
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
        candidate = [ordered]@{
            path = [IO.Path]::GetFullPath($Candidate)
            bytes = $candidateInfo.Length
            sha256 = Get-FileSha256 $Candidate
        }
        oracle = [ordered]@{
            path = [IO.Path]::GetFullPath($Oracle)
            bytes = (Get-Item -LiteralPath $Oracle).Length
            sha256 = Get-FileSha256 $Oracle
        }
        variant = $Variant
        projects = $results.ToArray()
    }
    Write-Utf8Lf `
        -Path (Join-Path $outputRoot 'summary.json') `
        -Text ($summary | ConvertTo-Json -Depth 14)
    Write-Output "Summary: $(Join-Path $outputRoot 'summary.json')"

    if ($FailOnDifference -and @($results | Where-Object { $_.status -eq 'fail' }).Count -gt 0) {
        exit 1
    }
}

switch ($Mode) {
    'freeze' { Write-FreezeManifest }
    'verify' { Assert-FrozenManifestIntegrity (Read-FrozenManifest) }
    'run' { Run-FrozenProjects }
}
