param(
    [ValidateSet('version', 'medium', 'declarations', 'huge-file')]
    [string]$Workload = 'huge-file',
    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\profiles\latest')
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$oracle = [IO.Path]::GetFullPath($Oracle)
if (-not (Test-Path -LiteralPath $oracle -PathType Leaf)) {
    throw "Oracle executable not found: $oracle. Run eng/bootstrap-oracle.ps1 first."
}

$traceCommand = Get-Command dotnet-trace -ErrorAction SilentlyContinue
if (-not $traceCommand) {
    throw 'dotnet-trace is required. Install it with: dotnet tool install --global dotnet-trace'
}

Push-Location $repoRoot
try {
    dotnet publish src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -r win-x64 --self-contained false -p:PublishAot=false -o artifacts/publish/win-x64-coreclr --nologo
    if ($LASTEXITCODE -ne 0) { throw 'CoreCLR candidate publish failed.' }
    dotnet build tools/Harness/TypeScriptCS.Harness.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Harness build failed.' }

    $fixtureRoot = Join-Path $OutputDirectory 'fixture'
    & tools/Harness/bin/Release/net11.0/tscs-harness.exe `
        --oracle $oracle `
        --candidate (Join-Path $repoRoot 'artifacts/publish/win-x64-coreclr/tsc-cs.dll') `
        --candidate-dotnet `
        --samples 1 --warmups 1 `
        --output $fixtureRoot `
        --filter "^$Workload$"
    if ($LASTEXITCODE -ne 0) { throw 'Fixture generation or output gate failed.' }

    $dll = Join-Path $repoRoot 'artifacts/publish/win-x64-coreclr/tsc-cs.dll'
    $fixtureDirectory = Join-Path $fixtureRoot "$Workload\candidate"
    $tracePath = Join-Path $OutputDirectory "$Workload.nettrace"
    $traceArguments = [System.Collections.Generic.List[string]]::new()
    $traceArguments.Add('dotnet')
    $traceArguments.Add($dll)
    if ($Workload -eq 'version') {
        $traceArguments.Add('--version')
    }
    else {
        $traceArguments.Add('--project')
        $traceArguments.Add('.')
        $traceArguments.Add('--pretty')
        $traceArguments.Add('false')
    }
    Push-Location $fixtureDirectory
    try {
        & dotnet-trace collect --profile dotnet-sampled-thread-time --format Speedscope --output $tracePath -- @traceArguments
        if ($LASTEXITCODE -ne 0) { throw 'dotnet-trace collection failed.' }
    }
    finally {
        Pop-Location
    }

    dotnet-trace report $tracePath topN --number 30
    if ($LASTEXITCODE -ne 0) { throw 'dotnet-trace report failed.' }
}
finally {
    Pop-Location
}
