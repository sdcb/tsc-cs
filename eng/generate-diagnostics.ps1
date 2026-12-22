param(
    [string]$ReferenceRoot = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [string]$Output = (Join-Path $PSScriptRoot '..\src\TypeScriptCS.Core\Diagnostics\DiagnosticMessages.Generated.cs')
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$input = Join-Path ([IO.Path]::GetFullPath($ReferenceRoot)) '_submodules\TypeScript\src\compiler\diagnosticMessages.json'
if (-not (Test-Path -LiteralPath $input)) {
    throw "Pinned diagnostic catalog not found: $input. Run eng/bootstrap-oracle.ps1 first."
}

dotnet run --project (Join-Path $repoRoot 'tools\Generators\Diagnostics\TypeScriptCS.Generators.Diagnostics.csproj') -c Release -- $input ([IO.Path]::GetFullPath($Output))
if ($LASTEXITCODE -ne 0) { throw 'Diagnostic catalog generation failed' }
