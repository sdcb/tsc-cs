param(
    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [int]$Samples = 5,
    [int]$Warmups = 3,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\benchmarks\latest'),
    [string]$Filter = '^(version|medium|declarations|huge-file)$',
    [switch]$ServerGc
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location $repoRoot
try {
    dotnet publish src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -r win-x64 -p:PublishAot=true --self-contained true -o artifacts/publish/win-x64-aot
    if ($LASTEXITCODE -ne 0) { throw 'Native AOT publish failed' }
    dotnet build tools/Harness/TypeScriptCS.Harness.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Harness build failed' }

    $arguments = @(
        '--oracle', [IO.Path]::GetFullPath($Oracle),
        '--candidate', (Join-Path $repoRoot 'artifacts\publish\win-x64-aot\tsc-cs.exe'),
        '--samples', $Samples,
        '--warmups', $Warmups,
        '--output', [IO.Path]::GetFullPath($OutputDirectory),
        '--filter', $Filter
    )
    if ($ServerGc) { $arguments += '--server-gc' }
    & tools/Harness/bin/Release/net11.0/tscs-harness.exe @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Differential benchmark failed' }
}
finally {
    Pop-Location
}
