param(
    [switch]$PublishAot
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location $repoRoot
try {
    dotnet test TypeScriptCS.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

    & tools/Conformance/bin/Release/net11.0/tscs-conformance.exe selfcheck
    if ($LASTEXITCODE -ne 0) { throw 'Conformance runner self-checks failed' }

    if ($PublishAot) {
        dotnet publish src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -r win-x64 -p:PublishAot=true --self-contained true -o artifacts/publish/win-x64-aot
        if ($LASTEXITCODE -ne 0) { throw 'Native AOT publish failed' }
        & artifacts/publish/win-x64-aot/tsc-cs.exe --version
        if ($LASTEXITCODE -ne 0) { throw 'Published executable failed its smoke check' }
    }
}
finally {
    Pop-Location
}
