#requires -Version 7.0
<#
.SYNOPSIS
Reproducible, black-box benchmark runner for tscs and local Rust/Go TypeScript compilers.

.DESCRIPTION
Runs the selected tscs candidate, tsgo, tsc-rs 0.9.0, and tsrs 7.1.0 binaries through an
interleaved multi-tool schedule, with explicit N/A mode reporting, quiet-machine
waiting, same-binary noise-control pairs, emit/check output gates, and a JSON +
Markdown bundle. Competitor binaries are only executed and hashed; no competitor
source is read or copied.

.EXAMPLE
pwsh -NoProfile -File eng/competitor-bench.ps1 -SelfTest

.EXAMPLE
pwsh -NoProfile -File eng/competitor-bench.ps1 -Workloads smoke-emit,smoke-check -Warmups 3 -Samples 5 -FailIfBusy
#>
[CmdletBinding()]
param(
    [string[]]$Workloads = @('smoke-emit', 'smoke-check'),
    [string]$CatalogPath = (Join-Path $PSScriptRoot '..\tools\Bench\workloads.json'),
    [string]$HarnessFixtureRoot = (Join-Path $PSScriptRoot '..\artifacts\benchmarks\latest'),
    [string]$Tscs = (Join-Path $PSScriptRoot '..\src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'),
    [string]$Tsgo = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [string]$TscRs = (Join-Path $PSScriptRoot '..\artifacts\competitors\ts-rust-0.9.0\tsc-rs-0.9.0-win32-x64\tsc.exe'),
    [string]$Tsrs = (Join-Path $PSScriptRoot '..\artifacts\competitors\tsrs-7.1.0\package\tsrs.exe'),
    [string]$OutputDirectory = '',
    [string]$Label = '',
    [ValidateRange(0, 1000)]
    [int]$Warmups = 3,
    [ValidateRange(1, 1000)]
    [int]$Samples = 5,
    [ValidateRange(1, 3600)]
    [int]$TimeoutSeconds = 120,
    [ValidateRange(0, 100)]
    [int]$NoiseControlPairs = 2,
    [ValidateRange(0, 60000)]
    [int]$QuietWaitMilliseconds = 1500,
    [ValidateRange(0, 100)]
    [double]$QuietCpuPercent = 15,
    [ValidateRange(10, 5000)]
    [int]$QuietProbeMilliseconds = 250,
    [ValidateRange(1, 20)]
    [int]$QuietConsecutiveWindows = 2,
    [ValidateRange(0, 3600)]
    [double]$QuietTimeoutSeconds = 30,
    [switch]$FailIfBusy,
    [switch]$SkipQuietGate,
    [switch]$Preliminary,
    [switch]$KeepWork,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'process-tree-job.ps1')
$ProgressPreference = 'SilentlyContinue'
if (Test-Path variable:PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$script:RunnerVersion = '1.0.0'
$script:Utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$script:EnvironmentOverrides = [ordered]@{
    DOTNET_gcServer = '0'
    COMPlus_gcServer = '0'
    NO_COLOR = '1'
}
$script:ToolDefinitions = @(
    [ordered]@{ id = 'tscs'; label = 'tscs AOT'; identity = 'tscs-aot'; pathParam = 'Tscs' },
    [ordered]@{ id = 'tsgo'; label = 'tsgo'; identity = 'tsgo'; pathParam = 'Tsgo' },
    [ordered]@{ id = 'tsc-rs'; label = 'tsc-rs 0.9.0'; identity = 'tsc-rs-0.9.0'; pathParam = 'TscRs' },
    [ordered]@{ id = 'tsrs'; label = 'tsrs 7.1.0'; identity = 'tsrs-7.1.0'; pathParam = 'Tsrs' }
)
$script:Modes = @(
    [ordered]@{ name = 'default'; flag = $null; arguments = @() },
    [ordered]@{ name = 'fast'; flag = '--fast'; arguments = @('--fast') },
    [ordered]@{ name = 'singleThreaded'; flag = '--singleThreaded'; arguments = @('--singleThreaded') }
)
$script:DeclaredModes = @{
    'tscs' = @('default')
    'tsgo' = @('default', 'singleThreaded')
    'tsc-rs' = @('default', 'fast', 'singleThreaded')
    'tsrs' = @('default', 'fast', 'singleThreaded')
}

if (-not ('BenchNative' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class BenchNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    public static long GetPeakWorkingSetBytes(IntPtr processHandle)
    {
        var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        if (!GetProcessMemoryInfo(processHandle, ref counters, counters.Size))
        {
            return 0;
        }

        return checked((long)counters.PeakWorkingSetSize);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    private static ulong ToUInt64(FileTime value) => ((ulong)value.High << 32) | value.Low;

    public static double GetSystemCpuPercent(int sampleMilliseconds)
    {
        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1))
        {
            return -1;
        }

        System.Threading.Thread.Sleep(sampleMilliseconds);

        if (!GetSystemTimes(out var idle2, out var kernel2, out var user2))
        {
            return -1;
        }

        ulong idle = ToUInt64(idle2) - ToUInt64(idle1);
        ulong kernel = ToUInt64(kernel2) - ToUInt64(kernel1);
        ulong user = ToUInt64(user2) - ToUInt64(user1);
        ulong total = kernel + user;
        if (total == 0)
        {
            return 0;
        }

        double busy = total > idle ? (double)(total - idle) / total : 0;
        return Math.Max(0, Math.Min(100, busy * 100));
    }
}
'@
}

function Get-StringSha256 {
    param([string]$Text)
    $bytes = $script:Utf8NoBom.GetBytes($Text)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}

function Get-FileSha256 {
    param([string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Write-Utf8Lf {
    param([string]$Path, [string]$Text)
    [IO.File]::WriteAllText($Path, $Text.Replace("`r`n", "`n"), $script:Utf8NoBom)
}

function Assert-PathUnderRoot {
    param([string]$Path, [string]$Root, [string]$Label = 'path')
    $full = [IO.Path]::GetFullPath($Path)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd([char[]]@('\', '/'))
    if ($full -eq $rootFull) {
        return $full
    }

    $prefix = $rootFull + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Label '$full' escapes allowed root '$rootFull'."
    }

    return $full
}

function Remove-DirectorySafely {
    param([string]$Path, [string]$AllowedRoot)
    $full = [IO.Path]::GetFullPath($Path)
    $rootFull = [IO.Path]::GetFullPath($AllowedRoot).TrimEnd([char[]]@('\', '/'))
    if ($full -eq $rootFull) {
        throw "Refusing to delete the allowed root itself: $full"
    }

    $checked = Assert-PathUnderRoot -Path $full -Root $rootFull -Label 'cleanup target'
    if (Test-Path -LiteralPath $checked) {
        Remove-Item -LiteralPath $checked -Recurse -Force
    }
}

function Get-TreeDigestFromEntries {
    param([object[]]$Entries)
    if ($null -eq $Entries -or $Entries.Count -eq 0) {
        return Get-StringSha256 ''
    }

    $sorted = @($Entries | Sort-Object { ([string]$_.path).ToLowerInvariant() })
    $builder = [System.Text.StringBuilder]::new()
    foreach ($entry in $sorted) {
        [void]$builder.Append([string]$entry.path)
        [void]$builder.Append([char]0)
        [void]$builder.Append([string]$entry.sha256)
        [void]$builder.Append([char]10)
    }

    return Get-StringSha256 $builder.ToString()
}

function Copy-FixtureTree {
    param([string]$SourceDir, [string]$DestinationDir)
    $source = [IO.Path]::GetFullPath($SourceDir)
    $dest = [IO.Path]::GetFullPath($DestinationDir)
    $configPath = Join-Path $source 'tsconfig.json'
    $srcPath = Join-Path $source 'src'
    if (-not (Test-Path -LiteralPath $configPath -PathType Leaf)) {
        throw "Fixture tsconfig.json not found: $configPath"
    }

    if (-not (Test-Path -LiteralPath $srcPath -PathType Container)) {
        throw "Fixture src directory not found: $srcPath"
    }

    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item -LiteralPath $configPath -Destination (Join-Path $dest 'tsconfig.json') -Force
    $packagePath = Join-Path $source 'package.json'
    if (Test-Path -LiteralPath $packagePath -PathType Leaf) {
        Copy-Item -LiteralPath $packagePath -Destination (Join-Path $dest 'package.json') -Force
    }

    Copy-Item -LiteralPath $srcPath -Destination (Join-Path $dest 'src') -Recurse -Force
}

function Get-FixtureInfo {
    param([string]$SourceDir)
    $source = [IO.Path]::GetFullPath($SourceDir)
    $entries = New-Object System.Collections.Generic.List[object]
    foreach ($name in @('tsconfig.json', 'package.json')) {
        $path = Join-Path $source $name
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $file = Get-Item -LiteralPath $path
            $entries.Add([ordered]@{ path = $name; bytes = [int64]$file.Length; sha256 = Get-FileSha256 $path })
        }
    }

    $src = Join-Path $source 'src'
    if (-not (Test-Path -LiteralPath $src -PathType Container)) {
        throw "Fixture src directory not found: $src"
    }

    foreach ($file in (Get-ChildItem -LiteralPath $src -Recurse -File | Sort-Object FullName)) {
        $relative = [IO.Path]::GetRelativePath($source, $file.FullName).Replace('\', '/')
        $entries.Add([ordered]@{ path = $relative; bytes = [int64]$file.Length; sha256 = Get-FileSha256 $file.FullName })
    }

    $sorted = @($entries | Sort-Object { ([string]$_.path).ToLowerInvariant() })
    $totalBytes = 0L
    foreach ($entry in $sorted) { $totalBytes += [int64]$entry.bytes }
    $configPath = Join-Path $source 'tsconfig.json'
    return [ordered]@{
        source = $source
        configSha256 = if (Test-Path -LiteralPath $configPath -PathType Leaf) { Get-FileSha256 $configPath } else { $null }
        fileCount = $sorted.Count
        totalBytes = $totalBytes
        treeDigest = Get-TreeDigestFromEntries $sorted
        files = $sorted
    }
}

function Initialize-WorkDirectory {
    param([string]$WorkDir, [string]$AllowedRoot, [string]$FixtureSource)
    $full = Assert-PathUnderRoot -Path $WorkDir -Root $AllowedRoot -Label 'work directory'
    if (Test-Path -LiteralPath $full) {
        Remove-DirectorySafely -Path $full -AllowedRoot $AllowedRoot
    }

    New-Item -ItemType Directory -Force -Path $full | Out-Null
    if (-not [string]::IsNullOrWhiteSpace($FixtureSource)) {
        Copy-FixtureTree -SourceDir $FixtureSource -DestinationDir $full
    }

    return $full
}

function Get-ArtifactSnapshot {
    param([string]$OutDir)
    $entries = New-Object System.Collections.Generic.List[object]
    if (Test-Path -LiteralPath $OutDir -PathType Container) {
        foreach ($file in (Get-ChildItem -LiteralPath $OutDir -Recurse -File -ErrorAction SilentlyContinue)) {
            $relative = [IO.Path]::GetRelativePath($OutDir, $file.FullName).Replace('\', '/')
            $entries.Add([ordered]@{
                path = $relative
                bytes = [int64]$file.Length
                sha256 = Get-FileSha256 $file.FullName
            })
        }
    }

    $sorted = @($entries | Sort-Object { ([string]$_.path).ToLowerInvariant() })
    $totalBytes = 0L
    foreach ($entry in $sorted) { $totalBytes += [int64]$entry.bytes }
    return [ordered]@{
        files = $sorted
        fileCount = $sorted.Count
        totalBytes = $totalBytes
        treeDigest = Get-TreeDigestFromEntries $sorted
    }
}

function Normalize-OutputText {
    param([string]$Text, [string]$WorkDir)
    if ($null -eq $Text) { return '' }
    $normalized = $Text.Replace("`r`n", "`n").Replace("`r", "`n")
    $normalized = $normalized.Replace($WorkDir, '<workspace>', [StringComparison]::OrdinalIgnoreCase)
    $normalized = $normalized.Replace($WorkDir.Replace('\', '/'), '<workspace>', [StringComparison]::OrdinalIgnoreCase)
    return $normalized
}

function Get-FirstNonEmptyLine {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    foreach ($line in ($Text -split '\r?\n')) {
        $trimmed = $line.Trim()
        if ($trimmed.Length -gt 0) {
            if ($trimmed.Length -gt 240) { return $trimmed.Substring(0, 240) + '...' }
            return $trimmed
        }
    }

    return ''
}

function Get-OutputSummary {
    param(
        [string]$Stdout,
        [string]$Stderr,
        [int]$ExitCode,
        [bool]$TimedOut,
        [object]$Artifacts
    )
    $combined = if ($Stdout.Length -gt 0 -and $Stderr.Length -gt 0) { $Stdout + "`n" + $Stderr } elseif ($Stdout.Length -gt 0) { $Stdout } else { $Stderr }
    $diagnosticCodes = [ordered]@{}
    $diagnosticPreview = New-Object System.Collections.Generic.List[string]
    $diagnosticLineCount = 0
    foreach ($line in ($combined -split '\r?\n')) {
        $match = [regex]::Match($line, '(error|warning)\s+TS(\d+):')
        if (-not $match.Success) { continue }
        $diagnosticLineCount++
        $code = $match.Groups[2].Value
        if (-not $diagnosticCodes.Contains($code)) { $diagnosticCodes[$code] = 0 }
        $diagnosticCodes[$code] = [int]$diagnosticCodes[$code] + 1
        if ($diagnosticPreview.Count -lt 8) {
            $trimmed = $line.Trim()
            if ($trimmed.Length -gt 240) { $trimmed = $trimmed.Substring(0, 240) + '...' }
            $diagnosticPreview.Add($trimmed)
        }
    }

    $stdoutSha = Get-StringSha256 $Stdout
    $stderrSha = Get-StringSha256 $Stderr
    $stdoutPreview = if ($Stdout.Length -gt 1000) { $Stdout.Substring(0, 1000) + '...' } else { $Stdout }
    $stderrPreview = if ($Stderr.Length -gt 1000) { $Stderr.Substring(0, 1000) + '...' } else { $Stderr }
    $outputDigest = Get-StringSha256 ("{0}`n{1}`n{2}`n{3}" -f $ExitCode, $stdoutSha, $stderrSha, [string]$Artifacts.treeDigest)
    return [ordered]@{
        exitCode = $ExitCode
        timedOut = $TimedOut
        stdoutSha256 = $stdoutSha
        stderrSha256 = $stderrSha
        stdoutFirstLine = Get-FirstNonEmptyLine $Stdout
        stderrFirstLine = Get-FirstNonEmptyLine $Stderr
        stdoutPreview = $stdoutPreview
        stderrPreview = $stderrPreview
        stdoutChars = $Stdout.Length
        stderrChars = $Stderr.Length
        diagnosticLineCount = $diagnosticLineCount
        diagnosticCodes = $diagnosticCodes
        diagnosticPreview = $diagnosticPreview.ToArray()
        emittedFileCount = [int]$Artifacts.fileCount
        emittedTotalBytes = [int64]$Artifacts.totalBytes
        emittedTreeDigest = [string]$Artifacts.treeDigest
        emittedFiles = @($Artifacts.files)
        outputDigest = $outputDigest
    }
}

function Invoke-ProcessCapture {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [int]$TimeoutSeconds,
        [bool]$CollectMetrics = $true
    )
    $startInfo = [Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = [IO.Path]::GetFullPath($FilePath)
    $startInfo.WorkingDirectory = [IO.Path]::GetFullPath($WorkingDirectory)
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true
    if ($null -ne $Arguments) {
        foreach ($argument in $Arguments) { $startInfo.ArgumentList.Add([string]$argument) }
    }

    foreach ($key in $script:EnvironmentOverrides.Keys) {
        $startInfo.Environment[$key] = [string]$script:EnvironmentOverrides[$key]
    }

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    try {
        [void]$process.Start()
    }
    catch {
        $stopwatch.Stop()
        $process.Dispose()
        return [ordered]@{
            started = $false
            error = $_.Exception.Message
            exitCode = -1
            timedOut = $false
            wallMs = 0.0
            cpuMs = 0.0
            peakWorkingSetBytes = 0L
            stdout = ''
            stderr = ''
        }
    }

    $job = [TypeScriptCS.Eng.ProcessTreeJob]::TryAttach($process)
    try {
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $timedOut = $false
        $timeoutMs = [Math]::Max(1, [int]($TimeoutSeconds * 1000))
        if (-not $process.WaitForExit($timeoutMs)) {
            $timedOut = $true
            try { $process.Kill($true) } catch { try { $process.Kill() } catch { } }
            try { $process.WaitForExit() } catch { }
        }

        $stopwatch.Stop()
        $cpuMs = 0.0
        $peakBytes = 0L
        if ($CollectMetrics) {
            try { $cpuMs = $process.TotalProcessorTime.TotalMilliseconds } catch { }
            try {
                if ($IsWindows) {
                    $peakBytes = [BenchNative]::GetPeakWorkingSetBytes($process.Handle)
                }
            }
            catch { }
            if ($peakBytes -le 0) {
                try {
                    $process.Refresh()
                    $peakBytes = $process.PeakWorkingSet64
                }
                catch { }
            }
        }

        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        $exitCode = $process.ExitCode
        return [ordered]@{
            started = $true
            error = $null
            exitCode = $exitCode
            timedOut = $timedOut
            wallMs = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 3)
            cpuMs = [Math]::Round($cpuMs, 3)
            peakWorkingSetBytes = [int64]$peakBytes
            stdout = $stdout
            stderr = $stderr
        }
    }
    finally {
        if ($null -ne $job) { $job.Dispose() }
        try {
            if (-not $process.HasExited) {
                try { $process.Kill($true) } catch { try { $process.Kill() } catch { } }
                try { $process.WaitForExit() } catch { }
            }
        }
        catch { }
        $process.Dispose()
    }
}

function Invoke-ToolRun {
    param(
        [string]$ExePath,
        [string[]]$WorkloadArguments,
        [string[]]$ModeArguments,
        [string]$WorkDir,
        [int]$TimeoutSeconds,
        [bool]$CollectMetrics = $true
    )
    $outDir = Assert-PathUnderRoot -Path (Join-Path $WorkDir 'out') -Root $WorkDir -Label 'output directory'
    if (Test-Path -LiteralPath $outDir) {
        Remove-DirectorySafely -Path $outDir -AllowedRoot $WorkDir
    }

    $allArguments = New-Object System.Collections.Generic.List[string]
    if ($null -ne $WorkloadArguments) {
        foreach ($argument in $WorkloadArguments) { $allArguments.Add([string]$argument) }
    }

    if ($null -ne $ModeArguments) {
        foreach ($argument in $ModeArguments) { $allArguments.Add([string]$argument) }
    }

    $capture = Invoke-ProcessCapture -FilePath $ExePath -Arguments $allArguments.ToArray() -WorkingDirectory $WorkDir -TimeoutSeconds $TimeoutSeconds -CollectMetrics $CollectMetrics
    if (-not $capture.started) {
        throw "Failed to start '$ExePath': $($capture.error)"
    }

    $stdout = Normalize-OutputText -Text $capture.stdout -WorkDir $WorkDir
    $stderr = Normalize-OutputText -Text $capture.stderr -WorkDir $WorkDir
    $artifacts = Get-ArtifactSnapshot $outDir
    $output = Get-OutputSummary -Stdout $stdout -Stderr $stderr -ExitCode $capture.exitCode -TimedOut $capture.timedOut -Artifacts $artifacts
    return [ordered]@{
        exitCode = $capture.exitCode
        timedOut = $capture.timedOut
        wallMs = $capture.wallMs
        cpuMs = $capture.cpuMs
        peakWorkingSetBytes = [int64]$capture.peakWorkingSetBytes
        stdout = $stdout
        stderr = $stderr
        output = $output
    }
}

function Test-UnknownOptionOutput {
    param([string]$Stdout, [string]$Stderr)
    $combined = [string]$Stdout + "`n" + [string]$Stderr
    return ($combined -match '(?im)(Unknown compiler option|TS5023)')
}

function Test-OutputGate {
    param(
        [string]$WorkloadKind,
        [int]$ExpectedExitCode,
        [object]$ObservationOutput,
        [AllowNull()]
        [object]$ReferenceOutput
    )
    $checks = [ordered]@{}
    $failures = New-Object System.Collections.Generic.List[string]
    $observation = $ObservationOutput

    $checks.timedOut = -not [bool]$observation.timedOut
    if (-not $checks.timedOut) { $failures.Add('process timed out') }

    $checks.expectedExitCode = ([int]$observation.exitCode -eq $ExpectedExitCode)
    if (-not $checks.expectedExitCode) {
        $failures.Add("expected exit code $ExpectedExitCode, got $($observation.exitCode)")
    }

    switch ($WorkloadKind) {
        'emit' {
            $checks.emittedFilesPresent = ([int]$observation.emittedFileCount -gt 0)
            if (-not $checks.emittedFilesPresent) { $failures.Add('expected emitted files, found none') }
            if ($null -ne $ReferenceOutput) {
                $checks.referenceExitCode = ([int]$observation.exitCode -eq [int]$ReferenceOutput.exitCode)
                if (-not $checks.referenceExitCode) { $failures.Add('exit code differs from reference tscs/default') }
                $checks.emittedFileCountMatchesReference = ([int]$observation.emittedFileCount -eq [int]$ReferenceOutput.emittedFileCount)
                if (-not $checks.emittedFileCountMatchesReference) {
                    $failures.Add("emitted file count $($observation.emittedFileCount) differs from reference $($ReferenceOutput.emittedFileCount)")
                }

                $checks.emittedTreeMatchesReference = ([string]$observation.emittedTreeDigest -eq [string]$ReferenceOutput.emittedTreeDigest)
                if (-not $checks.emittedTreeMatchesReference) { $failures.Add('emitted tree digest differs from reference tscs/default') }
                $checks.stdoutMatchesReference = ([string]$observation.stdoutSha256 -eq [string]$ReferenceOutput.stdoutSha256)
                if (-not $checks.stdoutMatchesReference) { $failures.Add('stdout digest differs from reference tscs/default') }
                $checks.stderrMatchesReference = ([string]$observation.stderrSha256 -eq [string]$ReferenceOutput.stderrSha256)
                if (-not $checks.stderrMatchesReference) { $failures.Add('stderr digest differs from reference tscs/default') }
            }
        }
        'check' {
            $checks.noEmittedFiles = ([int]$observation.emittedFileCount -eq 0)
            if (-not $checks.noEmittedFiles) { $failures.Add("expected no emitted files, found $($observation.emittedFileCount)") }
            if ($null -ne $ReferenceOutput) {
                $checks.referenceExitCode = ([int]$observation.exitCode -eq [int]$ReferenceOutput.exitCode)
                if (-not $checks.referenceExitCode) { $failures.Add('exit code differs from reference tscs/default') }
                $checks.stdoutMatchesReference = ([string]$observation.stdoutSha256 -eq [string]$ReferenceOutput.stdoutSha256)
                if (-not $checks.stdoutMatchesReference) { $failures.Add('stdout digest differs from reference tscs/default') }
                $checks.stderrMatchesReference = ([string]$observation.stderrSha256 -eq [string]$ReferenceOutput.stderrSha256)
                if (-not $checks.stderrMatchesReference) { $failures.Add('stderr digest differs from reference tscs/default') }
            }
        }
        'version' {
            $checks.versionOutput = ([string]$observation.stdoutFirstLine -match '^(?i)Version\s+\S+')
            if (-not $checks.versionOutput) { $failures.Add('expected a non-empty Version ... line') }
        }
        default { throw "Unknown workload kind '$WorkloadKind'." }
    }

    return [ordered]@{
        passed = ($failures.Count -eq 0)
        checks = $checks
        failures = $failures.ToArray()
    }
}

function Get-MetricSummary {
    param([double[]]$Values, [int]$Digits = 3)
    $count = @($Values).Count
    if ($count -eq 0) {
        return [ordered]@{ samples = 0; median = $null; min = $null; max = $null; mean = $null }
    }

    [double[]]$sorted = @($Values)
    [Array]::Sort($sorted)
    $middle = [int][Math]::Floor($count / 2.0)
    if (($count % 2) -eq 0) {
        $median = ($sorted[$middle - 1] + $sorted[$middle]) / 2.0
    }
    else {
        $median = $sorted[$middle]
    }

    $sum = 0.0
    foreach ($value in $sorted) { $sum += $value }
    return [ordered]@{
        samples = $count
        median = [Math]::Round($median, $Digits)
        min = [Math]::Round($sorted[0], $Digits)
        max = [Math]::Round($sorted[$count - 1], $Digits)
        mean = [Math]::Round($sum / $count, $Digits)
    }
}

function Get-InterleavedOrder {
    param([string[]]$Items, [int]$RoundIndex)
    $count = @($Items).Count
    if ($count -eq 0) { return @() }
    $shift = (($RoundIndex % $count) + $count) % $count
    $order = New-Object System.Collections.Generic.List[string]
    for ($index = 0; $index -lt $count; $index++) {
        $order.Add([string]$Items[($index + $shift) % $count])
    }

    if (([Math]::Floor($RoundIndex / $count) % 2) -eq 1) { $order.Reverse() }
    return $order.ToArray()
}

function Wait-QuietWindow {
    if ($SkipQuietGate) {
        return [ordered]@{
            enabled = $false
            met = $false
            reason = 'skipped by -SkipQuietGate'
            waitedMs = 0.0
            probes = @()
            observedCpuPercent = $null
            maxProbeCpuPercent = $null
        }
    }

    $stopwatch = [Diagnostics.Stopwatch]::StartNew()
    if ($QuietWaitMilliseconds -gt 0) { Start-Sleep -Milliseconds $QuietWaitMilliseconds }
    $probes = New-Object System.Collections.Generic.List[double]
    $consecutive = 0
    $met = $false
    $reason = $null
    while ($true) {
        $cpu = [BenchNative]::GetSystemCpuPercent($QuietProbeMilliseconds)
        if ($cpu -lt 0) {
            $reason = 'system CPU probe unavailable'
            break
        }

        $rounded = [Math]::Round($cpu, 2)
        $probes.Add($rounded)
        if ($cpu -le $QuietCpuPercent) {
            $consecutive++
            if ($consecutive -ge $QuietConsecutiveWindows) {
                $met = $true
                break
            }
        }
        else {
            $consecutive = 0
        }

        if ($QuietTimeoutSeconds -le 0 -or $stopwatch.Elapsed.TotalSeconds -ge $QuietTimeoutSeconds) {
            $reason = 'quiet window timeout'
            break
        }

        Start-Sleep -Milliseconds 100
    }

    $stopwatch.Stop()
    $observed = $null
    $maxProbe = $null
    if ($probes.Count -gt 0) {
        $sum = 0.0
        $max = $probes[0]
        foreach ($probe in $probes) {
            $sum += $probe
            if ($probe -gt $max) { $max = $probe }
        }

        $observed = [Math]::Round($sum / $probes.Count, 2)
        $maxProbe = [Math]::Round($max, 2)
    }

    return [ordered]@{
        enabled = $true
        met = $met
        reason = $reason
        waitedMs = [Math]::Round($stopwatch.Elapsed.TotalMilliseconds, 1)
        waitBeforeProbeMs = $QuietWaitMilliseconds
        thresholdCpuPercent = $QuietCpuPercent
        probeMilliseconds = $QuietProbeMilliseconds
        requiredConsecutiveWindows = $QuietConsecutiveWindows
        timeoutSeconds = $QuietTimeoutSeconds
        observedCpuPercent = $observed
        maxProbeCpuPercent = $maxProbe
        probes = $probes.ToArray()
    }
}

function Resolve-ToolPath {
    param([string]$Path, [string]$ParamName)
    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "-$ParamName requires a file path."
    }

    $full = [IO.Path]::GetFullPath($Path)
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        throw "Tool '$ParamName' not found at '$full'. Pass -$ParamName <absolute-path>."
    }

    return $full
}

function Convert-WorkloadEntry {
    param([object]$Raw)
    $source = if ($Raw.PSObject.Properties.Name.Contains('source')) { [string]$Raw.source } else { 'fixture' }
    $fixture = if ($Raw.PSObject.Properties.Name.Contains('fixture')) { [string]$Raw.fixture } else { $null }
    $harnessWorkload = if ($Raw.PSObject.Properties.Name.Contains('harnessWorkload')) { [string]$Raw.harnessWorkload } else { $null }
    $expectedExitCode = if ($Raw.PSObject.Properties.Name.Contains('expectedExitCode')) { [int]$Raw.expectedExitCode } else { 0 }
    $argumentList = New-Object System.Collections.Generic.List[string]
    foreach ($argument in @($Raw.arguments)) { $argumentList.Add([string]$argument) }
    return [ordered]@{
        id = [string]$Raw.id
        kind = [string]$Raw.kind
        gate = [string]$Raw.gate
        source = $source
        fixture = $fixture
        harnessWorkload = $harnessWorkload
        arguments = $argumentList.ToArray()
        expectedExitCode = $expectedExitCode
    }
}

function Resolve-WorkloadSource {
    param([object]$Entry, [string]$RepoRoot, [string]$HarnessRoot)
    if ($Entry.source -eq 'fixture') {
        $source = [IO.Path]::GetFullPath((Join-Path $RepoRoot $Entry.fixture))
        if (-not (Test-Path -LiteralPath (Join-Path $source 'tsconfig.json') -PathType Leaf)) {
            throw "Workload '$($Entry.id)' fixture tsconfig.json not found: $source"
        }

        if (-not (Test-Path -LiteralPath (Join-Path $source 'src') -PathType Container)) {
            throw "Workload '$($Entry.id)' fixture src directory not found: $source"
        }

        return [ordered]@{ sourcePath = $source; fixtureAvailable = $true }
    }

    if ($Entry.source -eq 'harness') {
        $root = [IO.Path]::GetFullPath($HarnessRoot)
        $candidate = Join-Path $root (Join-Path $Entry.harnessWorkload 'oracle')
        if (-not (Test-Path -LiteralPath (Join-Path $candidate 'tsconfig.json') -PathType Leaf)) {
            $fallback = Join-Path $root $Entry.harnessWorkload
            if (Test-Path -LiteralPath (Join-Path $fallback 'tsconfig.json') -PathType Leaf) {
                $candidate = $fallback
            }
            else {
                throw "Harness workload '$($Entry.id)' not found under '$root'. Expected '<workload>/oracle/tsconfig.json' or '<workload>/tsconfig.json'. Run eng/benchmark.ps1 or pass -HarnessFixtureRoot."
            }
        }

        return [ordered]@{ sourcePath = $candidate; fixtureAvailable = $true }
    }

    return [ordered]@{ sourcePath = $null; fixtureAvailable = $false }
}

function Get-GitMetadata {
    param([string]$Root)
    $metadata = [ordered]@{ head = $null; branch = $null; dirty = $null }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $headLines = @(& git -C $Root rev-parse HEAD 2>$null)
        if ($LASTEXITCODE -eq 0 -and $headLines.Count -gt 0) { $metadata.head = ([string]$headLines[0]).Trim() }
        $branchLines = @(& git -C $Root rev-parse --abbrev-ref HEAD 2>$null)
        if ($LASTEXITCODE -eq 0 -and $branchLines.Count -gt 0) { $metadata.branch = ([string]$branchLines[0]).Trim() }
        $statusLines = @(& git -C $Root status --porcelain 2>$null)
        if ($LASTEXITCODE -eq 0) { $metadata.dirty = ($statusLines.Count -gt 0) }
    }
    catch { }
    finally { $ErrorActionPreference = $previous }
    return $metadata
}

function Quote-ProcessArgument {
    param([string]$Value)
    if ($Value -match '[\s"]') {
        return '"' + $Value.Replace('"', '\"') + '"'
    }

    return $Value
}

function Invoke-CapabilityProbes {
    param(
        [object[]]$ToolStates,
        [string]$FixtureSource,
        [string]$WorkRoot,
        [int]$TimeoutSeconds
    )
    $stateById = @{}
    foreach ($tool in $ToolStates) { $stateById[$tool.id] = $tool }
    $probeArgs = @('--project', '.', '--pretty', 'false')
    $records = New-Object System.Collections.Generic.List[object]
    foreach ($definition in $script:ToolDefinitions) {
        $tool = $stateById[$definition.id]
        foreach ($mode in $script:Modes) {
            $declaredNames = @($script:DeclaredModes[$definition.id])
            $declared = $declaredNames -contains $mode.name
            $workDir = Join-Path $WorkRoot ("_probe\" + $definition.id + '-' + $mode.name)
            $allowedRoot = [IO.Path]::GetFullPath($WorkRoot)
            $initialized = Initialize-WorkDirectory -WorkDir $workDir -AllowedRoot $allowedRoot -FixtureSource $FixtureSource
            $run = Invoke-ToolRun -ExePath $tool.absolutePath -WorkloadArguments $probeArgs -ModeArguments @($mode.arguments) -WorkDir $initialized -TimeoutSeconds $TimeoutSeconds -CollectMetrics $false
            $evidence = [ordered]@{
                exitCode = $run.exitCode
                timedOut = $run.timedOut
                stdoutFirstLine = $run.output.stdoutFirstLine
                stderrFirstLine = $run.output.stderrFirstLine
                stdoutSha256 = $run.output.stdoutSha256
                stderrSha256 = $run.output.stderrSha256
                emittedFileCount = $run.output.emittedFileCount
                emittedTreeDigest = $run.output.emittedTreeDigest
                diagnosticLineCount = $run.output.diagnosticLineCount
            }
            $entry = [ordered]@{
                tool = $definition.id
                mode = $mode.name
                combo = "$($definition.id)/$($mode.name)"
                flag = $mode.flag
                declaredSupported = $declared
                status = 'pending'
                reason = $null
                evidence = $evidence
            }

            if (-not $run.timedOut -and $run.exitCode -eq 0) {
                if ($declared) {
                    $entry.status = 'pending-gate'
                }
                else {
                    $entry.status = 'error'
                    $entry.reason = "matrix drift: declared N/A but binary accepted $($mode.flag) (exit 0)"
                }
            }
            elseif ($run.timedOut) {
                $entry.status = 'error'
                $entry.reason = "capability probe timed out after $TimeoutSeconds seconds"
            }
            else {
                $firstLine = if ($run.output.stderrFirstLine) { $run.output.stderrFirstLine } elseif ($run.output.stdoutFirstLine) { $run.output.stdoutFirstLine } else { '(no output)' }
                if ((-not $declared) -and (Test-UnknownOptionOutput -Stdout $run.stdout -Stderr $run.stderr)) {
                    $entry.status = 'n/a'
                    $entry.reason = "unsupported: $($mode.flag) rejected by binary (exit $($run.exitCode): $firstLine)"
                }
                elseif ($declared) {
                    $entry.status = 'error'
                    $entry.reason = "declared supported but probe failed (exit $($run.exitCode): $firstLine)"
                }
                else {
                    $entry.status = 'error'
                    $entry.reason = "declared N/A but probe failed unexpectedly (exit $($run.exitCode): $firstLine)"
                }
            }

            $records.Add([ordered]@{
                entry = $entry
                observation = $run
            })
        }
    }

    $referenceRecord = $null
    foreach ($record in $records) {
        if ($record.entry.tool -eq 'tscs' -and $record.entry.mode -eq 'default') {
            $referenceRecord = $record
            break
        }
    }

    if ($null -eq $referenceRecord -or $referenceRecord.entry.status -ne 'pending-gate') {
        foreach ($record in $records) {
            if ($record.entry.status -eq 'pending-gate') {
                $record.entry.status = 'error'
                $record.entry.reason = 'reference combo tscs/default probe did not succeed'
            }
        }
    }
    else {
        foreach ($record in $records) {
            if ($record.entry.status -ne 'pending-gate') { continue }
            $referenceOutput = if ($record.entry.tool -eq 'tscs' -and $record.entry.mode -eq 'default') { $null } else { $referenceRecord.observation.output }
            $gate = Test-OutputGate -WorkloadKind 'emit' -ExpectedExitCode 0 -ObservationOutput $record.observation.output -ReferenceOutput $referenceOutput
            if ($gate.passed) {
                $record.entry.status = 'supported'
            }
            else {
                $record.entry.status = 'gate-failed'
                $record.entry.reason = 'capability probe output gate failed: ' + ($gate.failures -join '; ')
            }
        }
    }

    $matrix = New-Object System.Collections.Generic.List[object]
    foreach ($record in $records) { $matrix.Add($record.entry) }
    return $matrix.ToArray()
}

function Format-MdCell {
    param([AllowNull()][object]$Value)
    if ($null -eq $Value) { return '' }
    $text = [string]$Value
    $text = $text.Replace('|', '\|').Replace("`r", ' ').Replace("`n", ' ')
    if ($text.Length -gt 180) { $text = $text.Substring(0, 180) + '...' }
    return $text
}

function Format-Number {
    param([AllowNull()][object]$Value, [string]$Format = '0.###')
    if ($null -eq $Value) { return 'N/A' }
    return ([double]$Value).ToString($Format, [Globalization.CultureInfo]::InvariantCulture)
}

function Invoke-WorkloadBenchmark {
    param(
        [object]$Entry,
        [object]$SourceInfo,
        [object[]]$ActiveCombos,
        [object[]]$ModeMatrix,
        [string]$WorkRoot,
        [string]$AllowedRoot
    )
    $safeId = ($Entry.id -replace '[^A-Za-z0-9_.-]', '_')
    $workloadRoot = Join-Path $WorkRoot ("workload-" + $safeId)
    New-Item -ItemType Directory -Force -Path $workloadRoot | Out-Null
    $executionSourcePath = $SourceInfo.sourcePath
    $snapshotInputInfo = $null
    if ($SourceInfo.fixtureAvailable) {
        $snapshotPath = Initialize-WorkDirectory -WorkDir (Join-Path $workloadRoot 'input-snapshot') -AllowedRoot $AllowedRoot -FixtureSource $SourceInfo.sourcePath
        $executionSourcePath = $snapshotPath
        $snapshotInputInfo = Get-FixtureInfo $snapshotPath
    }
    $failures = New-Object System.Collections.Generic.List[object]
    $roundLogs = New-Object System.Collections.Generic.List[object]
    $referenceObject = $null
    $referenceOutput = $null
    $referenceRuns = 0

    if ($Entry.kind -ne 'version') {
        $referenceCombo = $ActiveCombos | Where-Object { $_.key -eq 'tscs/default' } | Select-Object -First 1
        if ($null -eq $referenceCombo) {
            throw "Workload '$($Entry.id)': reference combo tscs/default is not supported."
        }

        $referenceDir = Initialize-WorkDirectory -WorkDir (Join-Path $workloadRoot 'reference\tscs-default') -AllowedRoot $AllowedRoot -FixtureSource $executionSourcePath
        $referenceRun = Invoke-ToolRun -ExePath $referenceCombo.exePath -WorkloadArguments @($Entry.arguments) -ModeArguments @($referenceCombo.modeArgs) -WorkDir $referenceDir -TimeoutSeconds $TimeoutSeconds -CollectMetrics $false
        $referenceGate = Test-OutputGate -WorkloadKind $Entry.kind -ExpectedExitCode $Entry.expectedExitCode -ObservationOutput $referenceRun.output -ReferenceOutput $null
        $referenceRuns = 1
        $referenceObject = [ordered]@{
            combo = 'tscs/default'
            gate = $referenceGate
            output = $referenceRun.output
            exitCode = $referenceRun.exitCode
            timedOut = $referenceRun.timedOut
        }
        if ($referenceGate.passed) {
            $referenceOutput = $referenceRun.output
        }
        else {
            foreach ($failure in $referenceGate.failures) {
                $failures.Add([ordered]@{ workload = $Entry.id; tool = 'tscs'; mode = 'default'; phase = 'reference'; round = $null; sampleIndex = $null; failure = $failure })
            }
        }
    }

    $comboWorkDirs = @{}
    $activeComboByKey = @{}
    foreach ($combo in $ActiveCombos) {
        $comboDirName = ($combo.key -replace '/', '-')
        $comboDir = Initialize-WorkDirectory -WorkDir (Join-Path $workloadRoot ("runs\" + $comboDirName)) -AllowedRoot $AllowedRoot -FixtureSource $executionSourcePath
        $comboWorkDirs[$combo.key] = $comboDir
        $activeComboByKey[$combo.key] = $combo
    }

    $states = @{}
    foreach ($matrixEntry in $ModeMatrix) {
        $states[$matrixEntry.combo] = @{
            samples = New-Object System.Collections.Generic.List[object]
            comboFailures = New-Object System.Collections.Generic.List[object]
            warmupFailures = New-Object System.Collections.Generic.List[object]
            warmupCount = 0
            lastOutput = $null
            lastExitCode = $null
        }
    }

    $canRun = ($Entry.kind -eq 'version') -or ($null -ne $referenceOutput)

    $noisePairs = New-Object System.Collections.Generic.List[object]
    $noiseEnabled = ($Entry.kind -ne 'version') -and ($NoiseControlPairs -gt 0)
    $noiseSummary = $null
    if ($noiseEnabled -and $canRun) {
        $noiseCombo = $ActiveCombos | Where-Object { $_.key -eq 'tsgo/default' } | Select-Object -First 1
        if ($null -eq $noiseCombo) {
            $noiseEnabled = $false
        }
        else {
            $noiseDir = Initialize-WorkDirectory -WorkDir (Join-Path $workloadRoot 'noise-control\tsgo-default') -AllowedRoot $AllowedRoot -FixtureSource $executionSourcePath
            for ($pairIndex = 0; $pairIndex -lt $NoiseControlPairs; $pairIndex++) {
                $quiet = Wait-QuietWindow
                $runA = Invoke-ToolRun -ExePath $noiseCombo.exePath -WorkloadArguments @($Entry.arguments) -ModeArguments @($noiseCombo.modeArgs) -WorkDir $noiseDir -TimeoutSeconds $TimeoutSeconds -CollectMetrics $true
                $runB = Invoke-ToolRun -ExePath $noiseCombo.exePath -WorkloadArguments @($Entry.arguments) -ModeArguments @($noiseCombo.modeArgs) -WorkDir $noiseDir -TimeoutSeconds $TimeoutSeconds -CollectMetrics $true
                $gateA = Test-OutputGate -WorkloadKind $Entry.kind -ExpectedExitCode $Entry.expectedExitCode -ObservationOutput $runA.output -ReferenceOutput $referenceOutput
                $gateB = Test-OutputGate -WorkloadKind $Entry.kind -ExpectedExitCode $Entry.expectedExitCode -ObservationOutput $runB.output -ReferenceOutput $referenceOutput
                foreach ($pairGate in @($gateA, $gateB)) {
                    if ($pairGate.passed) { continue }
                    foreach ($failure in $pairGate.failures) {
                        $failures.Add([ordered]@{ workload = $Entry.id; tool = 'tsgo'; mode = 'default'; phase = 'noise-control'; round = $pairIndex; sampleIndex = $null; failure = $failure })
                    }
                }

                $absoluteDifference = [Math]::Abs([double]$runA.wallMs - [double]$runB.wallMs)
                $relativeDifference = $absoluteDifference / [Math]::Max([Math]::Max([double]$runA.wallMs, [double]$runB.wallMs), 0.001)
                $noisePairs.Add([ordered]@{
                    pair = $pairIndex
                    quiet = $quiet
                    a = [ordered]@{ wallMs = $runA.wallMs; cpuMs = $runA.cpuMs; peakWorkingSetBytes = $runA.peakWorkingSetBytes; exitCode = $runA.exitCode; gatePassed = $gateA.passed }
                    b = [ordered]@{ wallMs = $runB.wallMs; cpuMs = $runB.cpuMs; peakWorkingSetBytes = $runB.peakWorkingSetBytes; exitCode = $runB.exitCode; gatePassed = $gateB.passed }
                    absoluteDifferenceMs = [Math]::Round($absoluteDifference, 3)
                    relativeDifference = [Math]::Round($relativeDifference, 6)
                })
            }

            $relativeValues = [double[]]@($noisePairs | ForEach-Object { [double]$_.relativeDifference })
            $absoluteValues = [double[]]@($noisePairs | ForEach-Object { [double]$_.absoluteDifferenceMs })
            [double[]]$sortedRelative = @($relativeValues)
            [double[]]$sortedAbsolute = @($absoluteValues)
            [Array]::Sort($sortedRelative)
            [Array]::Sort($sortedAbsolute)
            $relativeStats = Get-MetricSummary -Values $relativeValues -Digits 6
            $absoluteStats = Get-MetricSummary -Values $absoluteValues -Digits 3
            $p95Index = [Math]::Max(0, [Math]::Min($sortedRelative.Count - 1, [int][Math]::Ceiling($sortedRelative.Count * 0.95) - 1))
            $noiseSummary = [ordered]@{
                tool = 'tsgo'
                mode = 'default'
                pairs = $noisePairs.Count
                runs = $noisePairs.Count * 2
                medianRelativeDifference = $relativeStats.median
                p95RelativeDifference = [Math]::Round($sortedRelative[$p95Index], 6)
                maxRelativeDifference = $relativeStats.max
                medianAbsoluteDifferenceMs = $absoluteStats.median
                maxAbsoluteDifferenceMs = $absoluteStats.max
                gatePassed = (@($noisePairs | Where-Object { -not ($_.a.gatePassed -and $_.b.gatePassed) }).Count -eq 0)
            }
        }
    }

    if ($canRun) {
        $activeKeys = [string[]]@($ActiveCombos | ForEach-Object { [string]$_.key })
        $totalRounds = $Warmups + $Samples
        for ($roundIndex = 0; $roundIndex -lt $totalRounds; $roundIndex++) {
            $phase = if ($roundIndex -lt $Warmups) { 'warmup' } else { 'measured' }
            $sampleIndex = if ($phase -eq 'measured') { $roundIndex - $Warmups } else { $null }
            $quiet = Wait-QuietWindow
            $order = @(Get-InterleavedOrder -Items $activeKeys -RoundIndex $roundIndex)
            $position = 0
            foreach ($comboKey in $order) {
                $combo = $activeComboByKey[$comboKey]
                $state = $states[$comboKey]
                $run = Invoke-ToolRun -ExePath $combo.exePath -WorkloadArguments @($Entry.arguments) -ModeArguments @($combo.modeArgs) -WorkDir $comboWorkDirs[$comboKey] -TimeoutSeconds $TimeoutSeconds -CollectMetrics $true
                $gate = Test-OutputGate -WorkloadKind $Entry.kind -ExpectedExitCode $Entry.expectedExitCode -ObservationOutput $run.output -ReferenceOutput $referenceOutput
                $state.lastOutput = $run.output
                $state.lastExitCode = $run.exitCode
                if (-not $gate.passed) {
                    $failureRecord = [ordered]@{
                        workload = $Entry.id
                        tool = $combo.tool
                        mode = $combo.mode
                        phase = $phase
                        round = $roundIndex
                        sampleIndex = $sampleIndex
                        position = $position
                        failures = @($gate.failures)
                    }
                    $failures.Add($failureRecord)
                    if ($phase -eq 'warmup') { $state.warmupFailures.Add($failureRecord) } else { $state.comboFailures.Add($failureRecord) }
                }

                if ($phase -eq 'warmup') {
                    $state.warmupCount++
                }
                else {
                    $state.samples.Add([ordered]@{
                        round = $roundIndex
                        sampleIndex = $sampleIndex
                        position = $position
                        wallMs = $run.wallMs
                        cpuMs = $run.cpuMs
                        peakWorkingSetBytes = [int64]$run.peakWorkingSetBytes
                        exitCode = $run.exitCode
                        timedOut = $run.timedOut
                        gatePassed = $gate.passed
                        stdoutSha256 = $run.output.stdoutSha256
                        stderrSha256 = $run.output.stderrSha256
                        diagnosticLineCount = $run.output.diagnosticLineCount
                        emittedFileCount = $run.output.emittedFileCount
                        emittedTreeDigest = $run.output.emittedTreeDigest
                    })
                }

                $position++
            }

            $roundLogs.Add([ordered]@{
                round = $roundIndex
                phase = $phase
                sampleIndex = $sampleIndex
                quiet = $quiet
                order = @($order)
            })
        }
    }

    $results = New-Object System.Collections.Generic.List[object]
    foreach ($matrixEntry in $ModeMatrix) {
        $state = $states[$matrixEntry.combo]
        if ($matrixEntry.status -eq 'n/a') {
            $results.Add([ordered]@{
                tool = $matrixEntry.tool
                mode = $matrixEntry.mode
                combo = $matrixEntry.combo
                status = 'n/a'
                reason = $matrixEntry.reason
                gate = $null
                warmups = $null
                samples = @()
                summary = $null
                output = $null
            })
            continue
        }

        if ($matrixEntry.status -ne 'supported') {
            $results.Add([ordered]@{
                tool = $matrixEntry.tool
                mode = $matrixEntry.mode
                combo = $matrixEntry.combo
                status = 'error'
                reason = $matrixEntry.reason
                gate = $null
                warmups = $null
                samples = @()
                summary = $null
                output = $null
            })
            continue
        }

        if (-not $canRun) {
            $results.Add([ordered]@{
                tool = $matrixEntry.tool
                mode = $matrixEntry.mode
                combo = $matrixEntry.combo
                status = 'error'
                reason = 'reference output gate failed; combo was not run'
                gate = $null
                warmups = $null
                samples = @()
                summary = $null
                output = $null
            })
            continue
        }

        $samples = $state.samples.ToArray()
        $wallValues = [double[]]@()
        $cpuValues = [double[]]@()
        $rssValues = [double[]]@()
        foreach ($sample in $samples) {
            $wallValues += [double]$sample.wallMs
            $cpuValues += [double]$sample.cpuMs
            $rssValues += [double]$sample.peakWorkingSetBytes
        }

        $gatePassed = ($state.comboFailures.Count -eq 0) -and ($state.warmupFailures.Count -eq 0) -and ($samples.Count -gt 0)
        $status = if ($gatePassed) { 'ok' } else { 'gate-failed' }
        $results.Add([ordered]@{
            tool = $matrixEntry.tool
            mode = $matrixEntry.mode
            combo = $matrixEntry.combo
            status = $status
            reason = $null
            gate = [ordered]@{ passed = $gatePassed; failures = $state.comboFailures.ToArray() }
            warmups = [ordered]@{ count = $state.warmupCount; passed = ($state.warmupFailures.Count -eq 0); failures = $state.warmupFailures.ToArray() }
            samples = $samples
            summary = [ordered]@{
                sampleCount = $samples.Count
                wallMs = Get-MetricSummary -Values $wallValues -Digits 3
                cpuMs = Get-MetricSummary -Values $cpuValues -Digits 3
                peakWorkingSetBytes = Get-MetricSummary -Values $rssValues -Digits 0
            }
            output = $state.lastOutput
        })
    }

    $resultArray = $results.ToArray()
    $supportedResultProblems = @($resultArray | Where-Object { $_.status -eq 'gate-failed' -or $_.status -eq 'error' }).Count
    $referencePassed = if ($Entry.kind -eq 'version') { $true } else { $null -ne $referenceOutput }
    $inputInfo = $snapshotInputInfo
    $sourceUnchangedDuringRun = $true
    if ($SourceInfo.fixtureAvailable) {
        $sourceAfterRun = Get-FixtureInfo $SourceInfo.sourcePath
        $sourceUnchangedDuringRun = $inputInfo.treeDigest -eq $sourceAfterRun.treeDigest
        if (-not $sourceUnchangedDuringRun) {
            $failures.Add([ordered]@{ workload = $Entry.id; tool = $null; mode = $null; phase = 'provenance'; round = $null; sampleIndex = $null; failure = 'source fixture tree changed during run; measured inputs were the immutable snapshot' })
        }
    }
    $workloadPassed = ($failures.Count -eq 0) -and $referencePassed -and ($supportedResultProblems -eq 0)
    $noiseControl = [ordered]@{
        enabled = $noiseEnabled
        reason = if (-not $noiseEnabled -and $Entry.kind -eq 'version') { 'version workload' } elseif (-not $noiseEnabled -and $NoiseControlPairs -eq 0) { 'disabled by -NoiseControlPairs 0' } elseif (-not $noiseEnabled) { 'reference or tsgo/default unavailable' } else { $null }
        pairs = $noisePairs.ToArray()
        summary = $noiseSummary
    }

    return [ordered]@{
        id = $Entry.id
        kind = $Entry.kind
        status = if ($workloadPassed) { 'pass' } else { 'fail' }
        arguments = @($Entry.arguments)
        expectedExitCode = $Entry.expectedExitCode
        input = $inputInfo
        inputSourceUnchangedDuringRun = $sourceUnchangedDuringRun
        reference = $referenceObject
        noiseControl = $noiseControl
        rounds = $roundLogs.ToArray()
        gate = [ordered]@{ passed = $workloadPassed; failures = $failures.ToArray() }
        results = $resultArray
    }
}

function Build-MarkdownReport {
    param([object]$Bundle)
    $md = New-Object System.Text.StringBuilder
    function Add-Line([string]$Line = '') { [void]$md.AppendLine($Line) }
    $titleStatus = if ($Bundle.preliminary) { 'PRELIMINARY' } else { 'measured' }
    $labelPart = if ($Bundle.label) { " — $($Bundle.label)" } else { '' }
    Add-Line "# tscs competitor benchmark — $($Bundle.bundleId) ($titleStatus$labelPart)"
    Add-Line
    if ($Bundle.preliminary) {
        Add-Line ("> **PRELIMINARY — not final performance numbers.** " + ($Bundle.preliminaryReasons -join '; '))
    }
    else {
        Add-Line '> Quiet-controlled measurement bundle with output gates. Review settings and noise control before quoting numbers.'
    }
    Add-Line
    Add-Line "- Generated (UTC): $($Bundle.generatedAtUtc)"
    Add-Line "- Repository: $($Bundle.repository.branch) @ $($Bundle.repository.head) (dirty=$($Bundle.repository.dirty))"
    Add-Line "- Runner: $($Bundle.runner.path) (SHA-256 $($Bundle.runner.sha256), v$($Bundle.runner.version))"
    Add-Line "- Machine: $($Bundle.machine.machineName), $($Bundle.machine.osDescription), logical CPUs $($Bundle.machine.logicalProcessorCount), PowerShell $($Bundle.machine.powershellVersion), .NET $($Bundle.machine.dotnetVersion)"
    Add-Line "- Settings: warmups=$($Bundle.settings.warmups), samples=$($Bundle.settings.samples), noise-control pairs=$($Bundle.settings.noiseControlPairs), timeout=$($Bundle.settings.timeoutSeconds)s, quiet wait=$($Bundle.settings.quiet.waitBeforeProbeMilliseconds)ms, CPU threshold=$($Bundle.settings.quiet.thresholdCpuPercent)%, probe=$($Bundle.settings.quiet.probeMilliseconds)ms x $($Bundle.settings.quiet.requiredConsecutiveWindows)"
    $gateWord = if ($Bundle.gate.passed) { 'PASS' } else { 'FAIL' }
    Add-Line "- Output gate: **$gateWord** (capability probes $($Bundle.gate.counts.capabilityProbes), references $($Bundle.gate.counts.referenceRuns), warmups $($Bundle.gate.counts.warmupRuns), measured $($Bundle.gate.counts.measuredRuns), noise-control $($Bundle.gate.counts.noiseControlRuns); failures $($Bundle.gate.failures.Count))"
    Add-Line "- Reproduce: ``$($Bundle.invocation.reproduceCommand)``"
    Add-Line
    Add-Line '## Tools'
    Add-Line
    Add-Line '| Tool | Reported version | Absolute path | Bytes | SHA-256 | Unchanged |'
    Add-Line '| --- | --- | --- | ---: | --- | --- |'
    foreach ($tool in $Bundle.tools) {
        Add-Line ("| {0} | {1} | {2} | {3} | {4} | {5} |" -f (Format-MdCell $tool.label), (Format-MdCell $tool.version), (Format-MdCell $tool.absolutePath), $tool.bytes, $tool.sha256, $tool.binaryUnchangedDuringRun)
    }
    Add-Line
    Add-Line '## Mode support matrix (black-box probe)'
    Add-Line
    Add-Line '| Tool | default | --fast | --singleThreaded |'
    Add-Line '| --- | --- | --- | --- |'
    foreach ($tool in $Bundle.tools) {
        $cells = @()
        foreach ($modeName in @('default', 'fast', 'singleThreaded')) {
            $entry = $Bundle.modeMatrix | Where-Object { $_.tool -eq $tool.id -and $_.mode -eq $modeName } | Select-Object -First 1
            if ($entry.status -eq 'supported') { $cells += 'supported' } elseif ($entry.status -eq 'n/a') { $cells += '**N/A**' } else { $cells += "error: $($entry.status)" }
        }
        Add-Line ("| {0} | {1} | {2} | {3} |" -f (Format-MdCell $tool.label), $cells[0], $cells[1], $cells[2])
    }
    Add-Line
    $naEntries = @($Bundle.modeMatrix | Where-Object { $_.status -eq 'n/a' })
    if ($naEntries.Count -gt 0) {
        Add-Line 'N/A evidence (not run as fake timings):'
        Add-Line
        foreach ($entry in $naEntries) {
            Add-Line "- **$($entry.tool) $($entry.flag)**: $($entry.reason)"
        }
        Add-Line
    }
    foreach ($workload in $Bundle.workloads) {
        $gateWord = if ($workload.status -eq 'pass') { 'PASS' } else { 'FAIL' }
        Add-Line "## Workload: $($workload.id) ($($workload.kind)) — gate $gateWord"
        Add-Line
        Add-Line "Arguments: ``$($workload.arguments -join ' ')``"
        if ($null -ne $workload.input) {
            Add-Line "Input: $($workload.input.source) (files=$($workload.input.fileCount), bytes=$($workload.input.totalBytes), tree=$($workload.input.treeDigest), config=$($workload.input.configSha256))"
        }
        if ($null -ne $workload.reference) {
            $ref = $workload.reference
            Add-Line ('Reference `tscs/default`: exit={0}, emittedFiles={1}, emittedTree={2}, stdout={3}, stderr={4}' -f $ref.exitCode, $ref.output.emittedFileCount, $ref.output.emittedTreeDigest, $ref.output.stdoutSha256, $ref.output.stderrSha256)
        }
        if ($workload.noiseControl.enabled -and $null -ne $workload.noiseControl.summary) {
            $ns = $workload.noiseControl.summary
            Add-Line "Noise control (tsgo/default pairs): $($ns.pairs) pairs, median rel=$($ns.medianRelativeDifference), p95 rel=$($ns.p95RelativeDifference), max rel=$($ns.maxRelativeDifference), median abs=$($ns.medianAbsoluteDifferenceMs)ms, max abs=$($ns.maxAbsoluteDifferenceMs)ms, gate=$($ns.gatePassed)"
        }
        elseif ($workload.noiseControl.enabled) {
            Add-Line 'Noise control: no pairs completed.'
        }
        else {
            Add-Line "Noise control: disabled ($($workload.noiseControl.reason))."
        }
        Add-Line
        Add-Line '| Tool | Mode | Status | n | Wall med ms | Wall min ms | Wall max ms | CPU med ms | CPU min ms | CPU max ms | RSS med MiB | RSS min MiB | RSS max MiB | Gate | Output digest | Notes |'
        Add-Line '| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- | --- |'
        foreach ($result in $workload.results) {
            if ($result.status -eq 'n/a') {
                Add-Line ("| {0} | {1} | **N/A** | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | {2} |" -f (Format-MdCell $result.tool), (Format-MdCell $result.mode), (Format-MdCell $result.reason))
                continue
            }

            if ($result.status -eq 'error') {
                Add-Line ("| {0} | {1} | error | 0 | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | N/A | {2} |" -f (Format-MdCell $result.tool), (Format-MdCell $result.mode), (Format-MdCell $result.reason))
                continue
            }

            $summary = $result.summary
            $wall = $summary.wallMs
            $cpu = $summary.cpuMs
            $rss = $summary.peakWorkingSetBytes
            $digest = if ($null -ne $result.output) {
                if ($workload.kind -eq 'check' -or $workload.kind -eq 'version') { $result.output.stdoutSha256.Substring(0, [Math]::Min(12, $result.output.stdoutSha256.Length)) }
                else { $result.output.emittedTreeDigest.Substring(0, [Math]::Min(12, $result.output.emittedTreeDigest.Length)) }
            }
            else { 'N/A' }
            $gateText = if ($result.gate.passed) { 'PASS' } else { 'FAIL' }
            $rssMedian = if ($null -ne $rss.median) { $rss.median / 1048576.0 } else { $null }
            $rssMin = if ($null -ne $rss.min) { $rss.min / 1048576.0 } else { $null }
            $rssMax = if ($null -ne $rss.max) { $rss.max / 1048576.0 } else { $null }
            Add-Line ("| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} | {11} | {12} | {13} | {14} | |" -f (Format-MdCell $result.tool), (Format-MdCell $result.mode), $result.status, $summary.sampleCount, (Format-Number $wall.median), (Format-Number $wall.min), (Format-Number $wall.max), (Format-Number $cpu.median), (Format-Number $cpu.min), (Format-Number $cpu.max), (Format-Number $rssMedian '0.00'), (Format-Number $rssMin '0.00'), (Format-Number $rssMax '0.00'), $gateText, $digest)
        }
        Add-Line
        Add-Line 'Round schedule (each round runs every supported tool/mode once in the recorded rotated/reversed order):'
        Add-Line
        foreach ($round in $workload.rounds) {
            $quietText = if ($round.quiet.enabled) { "quiet=$($round.quiet.met) cpu=$($round.quiet.observedCpuPercent)% waited=$($round.quiet.waitedMs)ms" } else { "quiet=skipped" }
            Add-Line "- round $($round.round) $($round.phase): $quietText; order=$($round.order -join ' -> ')"
        }
        Add-Line
    }
    Add-Line '## Gate failures and noise warnings'
    Add-Line
    if ($Bundle.gate.failures.Count -eq 0) {
        Add-Line 'None.'
    }
    else {
        foreach ($failure in $Bundle.gate.failures) {
            $detail = if ($failure.PSObject.Properties.Name.Contains('failures')) { $failure.failures -join '; ' } elseif ($failure.PSObject.Properties.Name.Contains('failure')) { $failure.failure } else { ($failure | ConvertTo-Json -Compress -Depth 6) }
            Add-Line "- workload=$($failure.workload) tool=$($failure.tool) mode=$($failure.mode) phase=$($failure.phase) round=$($failure.round) sample=$($failure.sampleIndex): $detail"
        }
    }
    $quietMisses = @($Bundle.settings.quiet.misses)
    if ($quietMisses.Count -gt 0) {
        Add-Line
        Add-Line 'Quiet-window misses (bundle marked preliminary unless `-FailIfBusy` failed the gate):'
        Add-Line
        foreach ($miss in $quietMisses) {
            Add-Line "- workload=$($miss.workload) round=$($miss.round) phase=$($miss.phase): $($miss.reason), observed CPU=$($miss.observedCpuPercent)%"
        }
    }
    Add-Line
    Add-Line '## Reproduce'
    Add-Line
    Add-Line '```powershell'
    Add-Line $Bundle.invocation.reproduceCommand
    Add-Line '```'
    Add-Line
    Add-Line 'Bundle files: `bundle.json` (full raw samples, summaries, evidence) and `report.md`.'
    return $md.ToString()
}

function Invoke-SelfTest {
    $checks = 0
    $sha = Get-StringSha256 'abc'
    if ($sha -ne 'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD') { throw 'Self-test failed: SHA-256 vector mismatch.' }
    $checks++

    $metrics = Get-MetricSummary -Values ([double[]]@(4, 1, 3, 2)) -Digits 3
    if ($metrics.samples -ne 4 -or $metrics.median -ne 2.5 -or $metrics.min -ne 1 -or $metrics.max -ne 4) { throw 'Self-test failed: even metric summary mismatch.' }
    $odd = Get-MetricSummary -Values ([double[]]@(10, 30, 20)) -Digits 3
    if ($odd.samples -ne 3 -or $odd.median -ne 20 -or $odd.min -ne 10 -or $odd.max -ne 30) { throw 'Self-test failed: odd metric summary mismatch.' }
    $empty = Get-MetricSummary -Values ([double[]]@()) -Digits 3
    if ($empty.samples -ne 0 -or $null -ne $empty.median) { throw 'Self-test failed: empty metric summary mismatch.' }
    $checks++

    $items = [string[]]@('a', 'b', 'c', 'd')
    for ($round = 0; $round -lt 4; $round++) {
        $order = @(Get-InterleavedOrder -Items $items -RoundIndex $round)
        if ($order.Count -ne 4) { throw "Self-test failed: interleaved round $round has count $($order.Count)." }
        foreach ($item in $items) { if ($order -notcontains $item) { throw "Self-test failed: interleaved round $round is missing $item." } }
        if (@($order | Select-Object -Unique).Count -ne 4) { throw "Self-test failed: interleaved round $round contains duplicates." }
    }
    if ((@(Get-InterleavedOrder -Items $items -RoundIndex 0) -join ',') -eq (@(Get-InterleavedOrder -Items $items -RoundIndex 1) -join ',')) { throw 'Self-test failed: interleaved order did not change between rounds.' }
    $checks++

    if (-not (Test-UnknownOptionOutput -Stdout '' -Stderr "Unknown compiler option '--fast'.")) { throw 'Self-test failed: unknown-option stderr detection.' }
    if (-not (Test-UnknownOptionOutput -Stdout "error TS5023: Unknown compiler option '--fast'." -Stderr '')) { throw 'Self-test failed: unknown-option stdout detection.' }
    if (Test-UnknownOptionOutput -Stdout '' -Stderr '') { throw 'Self-test failed: empty output treated as unknown-option rejection.' }
    $checks++

    $emitRef = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'A'; stderrSha256 = 'B'; emittedFileCount = 2; emittedTreeDigest = 'T'; stdoutFirstLine = '' }
    $emitSame = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'A'; stderrSha256 = 'B'; emittedFileCount = 2; emittedTreeDigest = 'T'; stdoutFirstLine = '' }
    $emitDiff = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'A'; stderrSha256 = 'B'; emittedFileCount = 2; emittedTreeDigest = 'X'; stdoutFirstLine = '' }
    if (-not (Test-OutputGate -WorkloadKind 'emit' -ExpectedExitCode 0 -ObservationOutput $emitSame -ReferenceOutput $emitRef).passed) { throw 'Self-test failed: matching emit gate rejected.' }
    if ((Test-OutputGate -WorkloadKind 'emit' -ExpectedExitCode 0 -ObservationOutput $emitDiff -ReferenceOutput $emitRef).passed) { throw 'Self-test failed: differing emit gate accepted.' }
    $checkRef = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'C'; stderrSha256 = 'D'; emittedFileCount = 0; emittedTreeDigest = 'E'; stdoutFirstLine = '' }
    $checkDiff = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'Z'; stderrSha256 = 'D'; emittedFileCount = 0; emittedTreeDigest = 'E'; stdoutFirstLine = '' }
    if (-not (Test-OutputGate -WorkloadKind 'check' -ExpectedExitCode 0 -ObservationOutput $checkRef -ReferenceOutput $checkRef).passed) { throw 'Self-test failed: matching check gate rejected.' }
    if ((Test-OutputGate -WorkloadKind 'check' -ExpectedExitCode 0 -ObservationOutput $checkDiff -ReferenceOutput $checkRef).passed) { throw 'Self-test failed: differing check gate accepted.' }
    $versionObs = [ordered]@{ exitCode = 0; timedOut = $false; stdoutSha256 = 'F'; stderrSha256 = 'G'; emittedFileCount = 0; emittedTreeDigest = 'E'; stdoutFirstLine = 'Version 1.2.3' }
    if (-not (Test-OutputGate -WorkloadKind 'version' -ExpectedExitCode 0 -ObservationOutput $versionObs -ReferenceOutput $null).passed) { throw 'Self-test failed: version gate rejected.' }
    $checks++

    $jsonRoundTrip = ([ordered]@{ schemaVersion = 1; values = @(1, 2, 3) } | ConvertTo-Json -Depth 5 | ConvertFrom-Json)
    if ($jsonRoundTrip.schemaVersion -ne 1 -or @($jsonRoundTrip.values).Count -ne 3) { throw 'Self-test failed: JSON round-trip mismatch.' }
    $checks++

    Write-Output "SELF-TEST PASS ($checks checks)"
}

function Invoke-Benchmark {
    $repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
    $catalogFull = [IO.Path]::GetFullPath($CatalogPath)
    if (-not (Test-Path -LiteralPath $catalogFull -PathType Leaf)) {
        throw "Workload catalog not found: $catalogFull"
    }

    $catalogSha256 = Get-FileSha256 $catalogFull
    $catalogDocument = Get-Content -Raw -LiteralPath $catalogFull | ConvertFrom-Json
    $catalogEntries = New-Object System.Collections.Generic.List[object]
    $catalogById = @{}
    foreach ($rawEntry in @($catalogDocument.workloads)) {
        $entry = Convert-WorkloadEntry -Raw $rawEntry
        $catalogEntries.Add($entry)
        $catalogById[$entry.id] = $entry
    }

    $requestedNames = New-Object System.Collections.Generic.List[string]
    foreach ($item in @($Workloads)) {
        if ($null -eq $item) { continue }
        foreach ($part in ([string]$item -split ',')) {
            $name = $part.Trim()
            if ($name.Length -gt 0 -and -not $requestedNames.Contains($name)) { $requestedNames.Add($name) }
        }
    }

    if ($requestedNames.Count -eq 0) {
        throw 'At least one workload is required.'
    }

    if ($requestedNames.Contains('all')) {
        $requestedNames.Clear()
        foreach ($entry in $catalogEntries) { $requestedNames.Add($entry.id) }
    }

    $selectedEntries = New-Object System.Collections.Generic.List[object]
    foreach ($name in $requestedNames) {
        if (-not $catalogById.ContainsKey($name)) {
            $available = (@($catalogEntries | ForEach-Object { $_.id }) -join ', ')
            throw "Unknown workload '$name'. Available: $available"
        }

        $selectedEntries.Add($catalogById[$name])
    }

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
        $bundleDir = Join-Path $repoRoot "artifacts\competitors\results\competitors-$stamp"
        $suffix = 1
        while (Test-Path -LiteralPath $bundleDir) {
            $bundleDir = Join-Path $repoRoot "artifacts\competitors\results\competitors-$stamp-$suffix"
            $suffix++
        }
    }
    elseif ([IO.Path]::IsPathRooted($OutputDirectory)) {
        $bundleDir = [IO.Path]::GetFullPath($OutputDirectory)
    }
    else {
        $bundleDir = [IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDirectory))
    }

    if (Test-Path -LiteralPath $bundleDir) {
        $existing = @(Get-ChildItem -LiteralPath $bundleDir -Force -ErrorAction SilentlyContinue)
        if ($existing.Count -gt 0) {
            throw "Output directory already exists and is not empty: $bundleDir"
        }
    }

    New-Item -ItemType Directory -Force -Path $bundleDir | Out-Null
    $bundleDir = [IO.Path]::GetFullPath($bundleDir)
    $bundleId = Split-Path -Leaf $bundleDir
    $workRoot = Join-Path $bundleDir 'work'
    New-Item -ItemType Directory -Force -Path $workRoot | Out-Null
    $workRoot = [IO.Path]::GetFullPath($workRoot)

    $toolInputs = [ordered]@{
        'tscs' = $Tscs
        'tsgo' = $Tsgo
        'tsc-rs' = $TscRs
        'tsrs' = $Tsrs
    }
    $toolStates = New-Object System.Collections.Generic.List[object]
    $toolStateById = @{}
    foreach ($definition in $script:ToolDefinitions) {
        $fullPath = Resolve-ToolPath -Path $toolInputs[$definition.id] -ParamName $definition.pathParam
        $fileInfo = Get-Item -LiteralPath $fullPath
        $shaBefore = Get-FileSha256 $fullPath
        $versionRun = Invoke-ProcessCapture -FilePath $fullPath -Arguments @('--version') -WorkingDirectory $repoRoot -TimeoutSeconds 15 -CollectMetrics $false
        if (-not $versionRun.started -or $versionRun.exitCode -ne 0) {
            $detail = if ($versionRun.stderr) { $versionRun.stderr.Trim() } else { $versionRun.stdout.Trim() }
            throw "Tool '$($definition.id)' --version failed (exit $($versionRun.exitCode)): $detail"
        }

        $versionText = Get-FirstNonEmptyLine ($versionRun.stdout + "`n" + $versionRun.stderr)
        if ([string]::IsNullOrWhiteSpace($versionText)) {
            throw "Tool '$($definition.id)' --version produced no version text."
        }

        $state = [ordered]@{
            id = $definition.id
            label = $definition.label
            identity = $definition.identity
            absolutePath = $fullPath
            bytes = [int64]$fileInfo.Length
            sha256 = $shaBefore
            sha256AfterRun = $null
            binaryUnchangedDuringRun = $null
            version = $versionText
            versionExitCode = $versionRun.exitCode
        }
        $toolStates.Add($state)
        $toolStateById[$definition.id] = $state
    }

    $smokeFixture = Join-Path $repoRoot 'benchmarks\fixtures\smoke'
    if (-not (Test-Path -LiteralPath (Join-Path $smokeFixture 'tsconfig.json') -PathType Leaf)) {
        throw "Smoke fixture not found: $smokeFixture"
    }

    $modeMatrix = Invoke-CapabilityProbes -ToolStates $toolStates.ToArray() -FixtureSource $smokeFixture -WorkRoot $workRoot -TimeoutSeconds $TimeoutSeconds
    $activeCombos = New-Object System.Collections.Generic.List[object]
    foreach ($matrixEntry in $modeMatrix) {
        if ($matrixEntry.status -ne 'supported') { continue }
        $modeDefinition = $script:Modes | Where-Object { $_.name -eq $matrixEntry.mode } | Select-Object -First 1
        $activeCombos.Add([ordered]@{
            tool = $matrixEntry.tool
            mode = $matrixEntry.mode
            key = $matrixEntry.combo
            exePath = [string]$toolStateById[$matrixEntry.tool].absolutePath
            modeArgs = @($modeDefinition.arguments)
        })
    }

    $hasReference = @($activeCombos | Where-Object { $_.key -eq 'tscs/default' }).Count -gt 0
    if (-not $hasReference) {
        throw 'Reference combo tscs/default is not available after capability probing; cannot run output gates.'
    }

    $workloadsList = New-Object System.Collections.Generic.List[object]
    foreach ($entry in $selectedEntries) {
        $sourceInfo = Resolve-WorkloadSource -Entry $entry -RepoRoot $repoRoot -HarnessRoot $HarnessFixtureRoot
        $workloadResult = Invoke-WorkloadBenchmark -Entry $entry -SourceInfo $sourceInfo -ActiveCombos $activeCombos.ToArray() -ModeMatrix $modeMatrix -WorkRoot $workRoot -AllowedRoot $bundleDir
        $workloadsList.Add($workloadResult)
    }

    $binaryDriftFailures = New-Object System.Collections.Generic.List[object]
    foreach ($state in $toolStates) {
        $shaAfter = Get-FileSha256 $state.absolutePath
        $state.sha256AfterRun = $shaAfter
        $state.binaryUnchangedDuringRun = ($shaAfter -eq $state.sha256)
        if (-not $state.binaryUnchangedDuringRun) {
            $binaryDriftFailures.Add([ordered]@{ workload = $null; tool = $state.id; mode = $null; phase = 'provenance'; round = $null; sampleIndex = $null; failure = 'tool SHA-256 changed during run' })
        }
    }

    $capabilityFailures = New-Object System.Collections.Generic.List[object]
    foreach ($matrixEntry in $modeMatrix) {
        if ($matrixEntry.status -in @('supported', 'n/a')) { continue }
        $capabilityFailures.Add([ordered]@{
            workload = $null
            tool = $matrixEntry.tool
            mode = $matrixEntry.mode
            phase = 'capability-probe'
            round = $null
            sampleIndex = $null
            failures = @([string]$matrixEntry.reason)
        })
    }

    $quietMisses = New-Object System.Collections.Generic.List[object]
    $measuredRoundCount = 0
    $measuredQuietMetCount = 0
    foreach ($workload in $workloadsList) {
        foreach ($round in $workload.rounds) {
            if ($round.phase -ne 'measured') { continue }
            $measuredRoundCount++
            if ($round.quiet.enabled -and $round.quiet.met) { $measuredQuietMetCount++ }
            if ($round.quiet.enabled -and -not $round.quiet.met) {
                $quietMisses.Add([ordered]@{ workload = $workload.id; phase = $round.phase; round = $round.round; reason = [string]$round.quiet.reason; observedCpuPercent = $round.quiet.observedCpuPercent })
            }
        }
        foreach ($pair in @($workload.noiseControl.pairs)) {
            if ($pair.quiet.enabled -and -not $pair.quiet.met) {
                $quietMisses.Add([ordered]@{ workload = $workload.id; phase = 'noise-control'; round = [int]$pair.pair; reason = [string]$pair.quiet.reason; observedCpuPercent = $pair.quiet.observedCpuPercent })
            }
        }
    }

    $allFailures = New-Object System.Collections.Generic.List[object]
    foreach ($workload in $workloadsList) {
        foreach ($failure in @($workload.gate.failures)) { $allFailures.Add($failure) }
    }
    foreach ($failure in $capabilityFailures.ToArray()) { $allFailures.Add($failure) }
    foreach ($failure in $binaryDriftFailures.ToArray()) { $allFailures.Add($failure) }
    if ($FailIfBusy) {
        foreach ($miss in $quietMisses) {
            $allFailures.Add([ordered]@{ workload = $miss.workload; tool = $null; mode = $null; phase = 'quiet-gate'; round = $miss.round; sampleIndex = $null; failure = "quiet window not met: $($miss.reason) (observed CPU $($miss.observedCpuPercent)%)" })
        }
    }

    $preliminaryReasons = New-Object System.Collections.Generic.List[string]
    if ($Preliminary) { $preliminaryReasons.Add('-Preliminary was requested') }
    if ($Warmups -lt 2) { $preliminaryReasons.Add("warmups=$Warmups (< 2)") }
    if ($Samples -lt 3) { $preliminaryReasons.Add("samples=$Samples (< 3)") }
    if ($SkipQuietGate) { $preliminaryReasons.Add('quiet gate skipped by -SkipQuietGate') }
    if ($QuietWaitMilliseconds -lt 500) { $preliminaryReasons.Add("quiet wait=$QuietWaitMilliseconds ms (< 500 ms)") }
    if ($QuietCpuPercent -gt 25) { $preliminaryReasons.Add("quiet CPU threshold=$QuietCpuPercent% (> 25%)") }
    if ($quietMisses.Count -gt 0) { $preliminaryReasons.Add("$($quietMisses.Count) sampled window(s) did not observe a quiet CPU window") }
    $isPreliminary = $preliminaryReasons.Count -gt 0

    $warmupRunCount = 0
    $measuredRunCount = 0
    $noiseRunCount = 0
    $referenceRunCount = 0
    foreach ($workload in $workloadsList) {
        foreach ($round in $workload.rounds) {
            $activeCount = $activeCombos.Count
            if ($round.phase -eq 'warmup') { $warmupRunCount += $activeCount } else { $measuredRunCount += $activeCount }
        }
        $noiseRunCount += @($workload.noiseControl.pairs).Count * 2
        if ($workload.kind -ne 'version') { $referenceRunCount++ }
    }

    $quietSettings = [ordered]@{
        enabled = -not $SkipQuietGate
        waitBeforeProbeMilliseconds = $QuietWaitMilliseconds
        thresholdCpuPercent = $QuietCpuPercent
        probeMilliseconds = $QuietProbeMilliseconds
        requiredConsecutiveWindows = $QuietConsecutiveWindows
        timeoutSeconds = $QuietTimeoutSeconds
        failIfBusy = [bool]$FailIfBusy
        measuredRounds = $measuredRoundCount
        measuredRoundsQuietMet = $measuredQuietMetCount
        misses = $quietMisses.ToArray()
    }

    $gatePassed = ($allFailures.Count -eq 0) -and (@($workloadsList | Where-Object { $_.status -ne 'pass' }).Count -eq 0)
    $runnerPath = [IO.Path]::GetFullPath($PSCommandPath)
    $runnerSha256 = Get-FileSha256 $runnerPath
    $gitMetadata = Get-GitMetadata -Root $repoRoot

    $reproduceParts = New-Object System.Collections.Generic.List[string]
    foreach ($part in @('pwsh', '-NoProfile', '-File', $runnerPath, '-Workloads', (($selectedEntries | ForEach-Object { $_.id }) -join ','), '-Tscs', $toolStateById['tscs'].absolutePath, '-Tsgo', $toolStateById['tsgo'].absolutePath, '-TscRs', $toolStateById['tsc-rs'].absolutePath, '-Tsrs', $toolStateById['tsrs'].absolutePath, '-Warmups', [string]$Warmups, '-Samples', [string]$Samples, '-TimeoutSeconds', [string]$TimeoutSeconds, '-NoiseControlPairs', [string]$NoiseControlPairs, '-QuietWaitMilliseconds', [string]$QuietWaitMilliseconds, '-QuietCpuPercent', [string]$QuietCpuPercent, '-QuietProbeMilliseconds', [string]$QuietProbeMilliseconds, '-QuietConsecutiveWindows', [string]$QuietConsecutiveWindows, '-QuietTimeoutSeconds', [string]$QuietTimeoutSeconds)) {
        $reproduceParts.Add((Quote-ProcessArgument $part))
    }
    $reproduceParts.Add('-CatalogPath')
    $reproduceParts.Add((Quote-ProcessArgument $catalogFull))
    if ($selectedEntries | Where-Object { $_.source -eq 'harness' }) {
        $reproduceParts.Add('-HarnessFixtureRoot')
        $reproduceParts.Add((Quote-ProcessArgument ([IO.Path]::GetFullPath($HarnessFixtureRoot))))
    }
    if ($FailIfBusy) { $reproduceParts.Add('-FailIfBusy') }
    if ($SkipQuietGate) { $reproduceParts.Add('-SkipQuietGate') }
    if ($Preliminary) { $reproduceParts.Add('-Preliminary') }
    if ($Label) { $reproduceParts.Add('-Label'); $reproduceParts.Add((Quote-ProcessArgument $Label)) }
    $reproduceCommand = $reproduceParts -join ' '

    $bundle = [ordered]@{
        schemaVersion = 1
        bundleId = $bundleId
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
        label = if ($Label) { $Label } else { $null }
        preliminary = $isPreliminary
        preliminaryReasons = $preliminaryReasons.ToArray()
        runner = [ordered]@{
            path = $runnerPath
            sha256 = $runnerSha256
            version = $script:RunnerVersion
            powershellVersion = $PSVersionTable.PSVersion.ToString()
        }
        repository = [ordered]@{
            root = $repoRoot
            head = $gitMetadata.head
            branch = $gitMetadata.branch
            dirty = $gitMetadata.dirty
        }
        invocation = [ordered]@{
            commandLine = [Environment]::CommandLine
            reproduceCommand = $reproduceCommand
        }
        machine = [ordered]@{
            machineName = [Environment]::MachineName
            osDescription = [Runtime.InteropServices.RuntimeInformation]::OSDescription
            osArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
            processArchitecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
            logicalProcessorCount = [Environment]::ProcessorCount
            dotnetVersion = [Environment]::Version.ToString()
            powershellVersion = $PSVersionTable.PSVersion.ToString()
            culture = [Globalization.CultureInfo]::CurrentCulture.Name
        }
        settings = [ordered]@{
            workloads = @($selectedEntries | ForEach-Object { $_.id })
            catalogPath = $catalogFull
            catalogSha256 = $catalogSha256
            harnessFixtureRoot = [IO.Path]::GetFullPath($HarnessFixtureRoot)
            warmups = $Warmups
            samples = $Samples
            timeoutSeconds = $TimeoutSeconds
            noiseControlPairs = $NoiseControlPairs
            quiet = $quietSettings
            referenceCombo = 'tscs/default'
            environmentOverrides = $script:EnvironmentOverrides
        }
        tools = $toolStates.ToArray()
        modeMatrix = $modeMatrix
        workloads = $workloadsList.ToArray()
        gate = [ordered]@{
            passed = $gatePassed
            failures = @($allFailures.ToArray())
            counts = [ordered]@{
                capabilityProbes = @($modeMatrix).Count
                referenceRuns = $referenceRunCount
                warmupRuns = $warmupRunCount
                measuredRuns = $measuredRunCount
                noiseControlRuns = $noiseRunCount
            }
            naCombos = @($modeMatrix | Where-Object { $_.status -eq 'n/a' } | ForEach-Object { [ordered]@{ tool = $_.tool; mode = $_.mode; flag = $_.flag; reason = $_.reason } })
        }
    }

    $bundleJsonPath = Join-Path $bundleDir 'bundle.json'
    $reportMdPath = Join-Path $bundleDir 'report.md'
    $bundleJson = $bundle | ConvertTo-Json -Depth 100
    $reportMarkdown = Build-MarkdownReport -Bundle $bundle
    Write-Utf8Lf -Path $bundleJsonPath -Text $bundleJson
    Write-Utf8Lf -Path $reportMdPath -Text $reportMarkdown

    if (-not $KeepWork) {
        try {
            Remove-DirectorySafely -Path $workRoot -AllowedRoot $bundleDir
        }
        catch {
            Write-Warning "Could not remove work directory '$workRoot': $($_.Exception.Message)"
        }
    }

    [Console]::Out.WriteLine("Bundle: $bundleJsonPath")
    [Console]::Out.WriteLine("Report: $reportMdPath")
    $gateWord = if ($gatePassed) { 'PASS' } else { 'FAIL' }
    [Console]::Out.WriteLine("Gate: $gateWord | measured samples=$measuredRunCount | capability probes=$(@($modeMatrix).Count) | N/A modes=$(@($bundle.gate.naCombos).Count) | preliminary=$isPreliminary")
    if (-not $gatePassed) {
        foreach ($failure in $allFailures) {
            $detail = if ($failure.PSObject.Properties.Name.Contains('failures')) { $failure.failures -join '; ' } elseif ($failure.PSObject.Properties.Name.Contains('failure')) { $failure.failure } else { $failure | ConvertTo-Json -Compress -Depth 6 }
            [Console]::Out.WriteLine("FAIL: workload=$($failure.workload) tool=$($failure.tool) mode=$($failure.mode) phase=$($failure.phase): $detail")
        }
    }

    return $(if ($gatePassed) { 0 } else { 1 })
}

if ($SelfTest) {
    Invoke-SelfTest
    return
}

$exitCode = Invoke-Benchmark
exit $exitCode
