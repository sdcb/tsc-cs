param(
    [Parameter(Mandatory = $true)]
    [string]$PackagePath
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$sourceDirectory = Join-Path $repoRoot 'src/TypeScriptCS.Core/linqpad-samples'
$packageFullPath = [IO.Path]::GetFullPath($PackagePath)

if (-not (Test-Path -LiteralPath $packageFullPath -PathType Leaf)) {
    throw "Package not found: $packageFullPath"
}

$expectedNames = @(Get-ChildItem -LiteralPath $sourceDirectory -File -Filter '*.linq' |
    Sort-Object Name |
    ForEach-Object Name)
if ($expectedNames.Count -eq 0) {
    throw 'No LINQPad sample sources were found.'
}

$archive = [IO.Compression.ZipFile]::OpenRead($packageFullPath)
try {
    $entries = @($archive.Entries)
    $sampleEntries = @($entries |
        Where-Object { $_.FullName.StartsWith('linqpad-samples/', [StringComparison]::Ordinal) } |
        Sort-Object FullName)
    $packedNames = @($sampleEntries | ForEach-Object { $_.FullName.Substring('linqpad-samples/'.Length) })
    if (($expectedNames -join "`n") -cne ($packedNames -join "`n")) {
        throw "LINQPad sample payload mismatch. Expected [$($expectedNames -join ', ')], packed [$($packedNames -join ', ')]."
    }

    foreach ($entry in $sampleEntries) {
        $reader = [IO.StreamReader]::new($entry.Open(), [Text.Encoding]::UTF8)
        try {
            $text = $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }

        $queryEnd = $text.IndexOf('</Query>', [StringComparison]::Ordinal)
        if ($queryEnd -lt 0) {
            throw "$($entry.FullName) has no closing </Query> header."
        }

        $header = [System.Xml.XmlDocument]::new()
        $header.LoadXml($text.Substring(0, $queryEnd + '</Query>'.Length))
        if ($header.DocumentElement.LocalName -ne 'Query' -or $header.DocumentElement.GetAttribute('Kind') -ne 'Program') {
            throw ('{0} must use <Query Kind="Program">.' -f $entry.FullName)
        }

        $references = @($header.SelectNodes("/*[local-name()='Query']/*[local-name()='NuGetReference']"))
        if ($references.Count -ne 1 -or $references[0].InnerText.Trim() -ne 'Sdcb.TypeScriptCS.Core') {
            throw "$($entry.FullName) must reference Sdcb.TypeScriptCS.Core exactly once."
        }

        if (@($header.SelectNodes("/*[local-name()='Query']/*[local-name()='Namespace']")).Count -eq 0) {
            throw "$($entry.FullName) declares no namespaces."
        }
    }

    $nuspecEntry = $entries |
        Where-Object { $_.FullName -notmatch '/' -and $_.FullName.EndsWith('.nuspec', [StringComparison]::OrdinalIgnoreCase) } |
        Select-Object -First 1
    if ($null -eq $nuspecEntry) {
        throw 'The package has no root .nuspec manifest.'
    }

    $reader = [IO.StreamReader]::new($nuspecEntry.Open(), [Text.Encoding]::UTF8)
    try {
        $manifest = [System.Xml.XmlDocument]::new()
        $manifest.LoadXml($reader.ReadToEnd())
    }
    finally {
        $reader.Dispose()
    }

    $tagsNode = $manifest.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='tags']")
    $tags = @(($tagsNode.InnerText -split '\s+') | Where-Object { $_ -ne '' })
    if ($tags -notcontains 'linqpad-samples') {
        throw "The .nuspec is missing the linqpad-samples tag (tags: $($tags -join ' '))."
    }

    if (@($entries | Where-Object { $_.FullName -eq 'lib/net11.0/TypeScriptCS.Core.dll' }).Count -eq 0) {
        throw 'The package is missing lib/net11.0/TypeScriptCS.Core.dll.'
    }

    Write-Host "Verified $($sampleEntries.Count) LINQPad samples in $packageFullPath"
}
finally {
    $archive.Dispose()
}
