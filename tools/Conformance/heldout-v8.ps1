[CmdletBinding()]
param(
    [string]$Repo = '',
    [string]$TypeScriptRoot = '',
    [string]$Seed = 'tscs-heldout-v8-20261225-530d61f',
    [string]$Output = '',
    [switch]$Check
)

# Deterministic generator/verifier for the frozen held-out v8 manifest.
# Selection happens before execution: no oracle/candidate process is started here.
# Eligibility mirrors the option catalog in tools/Conformance/TestConfiguration.cs
# at tscs 530d61f; structural/execution skips that remain are reported by the runner.

$ErrorActionPreference = 'Stop'

if (-not $Repo) {
    $Repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
}
$repoFull = [IO.Path]::GetFullPath($Repo)

if (-not $Output) {
    $Output = Join-Path $repoFull 'benchmarks\conformance\heldout-20261225-stratified-v8.json'
}
$outputFull = [IO.Path]::GetFullPath($Output)

if (-not $TypeScriptRoot) {
    $TypeScriptRoot = Join-Path $repoFull '.reference\typescript-go\_submodules\TypeScript'
}
$tsRoot = [IO.Path]::GetFullPath($TypeScriptRoot)
if (-not (Test-Path -LiteralPath $tsRoot -PathType Container)) {
    throw "Pinned TypeScript submodule not found: $tsRoot. Run ./eng/bootstrap-oracle.ps1 or pass -TypeScriptRoot."
}

$lockPath = Join-Path $repoFull 'upstream.lock.json'
if (-not (Test-Path -LiteralPath $lockPath -PathType Leaf)) {
    throw "Upstream lock file not found: $lockPath"
}
$lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json
$oracleCommit = [string]$lock.upstream.commit
$typeScriptCommit = [string]$lock.upstream.submodule.commit

function Assert-PinnedGit([string]$Path, [string]$ExpectedCommit, [string]$Label) {
    if (-not (Test-Path -LiteralPath (Join-Path $Path '.git'))) {
        throw "$Label is not a Git checkout: $Path"
    }
    $head = ((& git -C $Path rev-parse HEAD 2>$null) | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0 -or ([string]$head).Trim() -ne $ExpectedCommit) {
        throw "$Label checkout is $head; upstream.lock.json requires $ExpectedCommit."
    }
    $status = & git -C $Path status --porcelain --untracked-files=normal 2>$null
    if ($LASTEXITCODE -ne 0 -or $status) {
        throw "$Label worktree is dirty; held-out verification requires clean pinned inputs."
    }
}

$repoHead = & git -C $repoFull rev-parse HEAD 2>$null
if ($LASTEXITCODE -ne 0 -or -not $repoHead) {
    throw "Unable to read repository Git HEAD: $repoFull"
}
$repoStatus = & git -C $repoFull status --porcelain --untracked-files=normal 2>$null
if ($LASTEXITCODE -ne 0 -or $repoStatus) {
    throw "Repository worktree is dirty; held-out verification requires a clean tree: $repoFull"
}
$upstreamRoot = [IO.Path]::GetFullPath((Join-Path $repoFull '.reference\typescript-go'))
if (-not (Test-Path -LiteralPath (Join-Path $upstreamRoot '.git'))) {
    $upstreamRoot = [IO.Path]::GetFullPath((Join-Path $tsRoot '..\..'))
}
Assert-PinnedGit $upstreamRoot $oracleCommit 'typescript-go'
Assert-PinnedGit $tsRoot $typeScriptCommit 'TypeScript submodule'

function New-OrdinalSet([string[]]$Values) {
    $set = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($value in $Values) {
        [void]$set.Add($value)
    }
    return ,$set
}

function Get-Sha256Hex([string]$Text) {
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text))).ToLowerInvariant()
}

function Get-FileSha256Hex([string]$Path) {
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($Path))).ToLowerInvariant()
}

$excludeManifests = @(
    'manifest.json',
    'heldout-20261223-stratified.json',
    'heldout-20261224-stratified-v2.json',
    'heldout-20261224-stratified-v3.json',
    'heldout-20261224-stratified-v4.json',
    'heldout-20261224-stratified-v5.json',
    'heldout-20261224-stratified-v6.json',
    'heldout-20261224-stratified-v7.json'
)

$protectedManifestPaths = @(
    foreach ($manifestName in $excludeManifests) {
        [IO.Path]::GetFullPath((Join-Path $repoFull "benchmarks\conformance\$manifestName"))
    }
)
$protectedPaths = [Collections.Generic.List[string]]::new()
foreach ($protectedManifestPath in $protectedManifestPaths) {
    $protectedPaths.Add($protectedManifestPath)
}
$protectedPaths.Add([IO.Path]::GetFullPath((Join-Path $repoFull 'upstream.lock.json')))
foreach ($version in 1..8) {
    $priorScript = Join-Path $repoFull "tools\Conformance\heldout-v$version.ps1"
    if (Test-Path -LiteralPath $priorScript -PathType Leaf) {
        $protectedPaths.Add([IO.Path]::GetFullPath($priorScript))
    }
}
foreach ($protectedPath in $protectedPaths) {
    if ([string]::Equals($protectedPath, $outputFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to overwrite protected frozen file: $outputFull"
    }
}

$protectedHashes = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($protectedPath in $protectedPaths) {
    if (-not (Test-Path -LiteralPath $protectedPath -PathType Leaf)) {
        throw "Protected frozen file not found: $protectedPath"
    }
    $protectedHashes[$protectedPath] = Get-FileSha256Hex $protectedPath
}

function Assert-ProtectedFilesUnchanged {
    foreach ($entry in $protectedHashes.GetEnumerator()) {
        $current = Get-FileSha256Hex $entry.Key
        if (-not [string]::Equals($current, $entry.Value, [StringComparison]::Ordinal)) {
            throw "Protected frozen file changed during verification: $($entry.Key)"
        }
    }
}

$exclude = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$exclusionSources = [Collections.Generic.List[object]]::new()
foreach ($manifestName in $excludeManifests) {
    $manifestPath = Join-Path $repoFull "benchmarks\conformance\$manifestName"
    $manifestJson = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $sourceSet = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($case in $manifestJson.cases) {
        if ($case.source) {
            $source = ([string]$case.source).Replace('\', '/').TrimStart('/')
            [void]$sourceSet.Add($source)
            [void]$exclude.Add($source)
        }
    }
    $exclusionSources.Add([pscustomobject]@{ Name = $manifestName; Paths = $sourceSet })
}

$sortedExclude = [string[]]@($exclude)
[Array]::Sort($sortedExclude, [StringComparer]::Ordinal)
$excludeDigest = Get-Sha256Hex ([string]::Join([string][char]10, $sortedExclude))

# Option catalog copied from tools/Conformance/TestConfiguration.cs at 530d61f.
$knownDirectives = New-OrdinalSet @(
    'target', 'module', 'moduleresolution', 'moduledetection', 'strict', 'strictnullchecks',
    'strictfunctiontypes', 'strictbindcallapply', 'strictbuiltiniteratorreturn',
    'strictpropertyinitialization', 'noimplicitany', 'noimplicitthis', 'noimplicitreturns',
    'noimplicitoverride', 'nofallthroughcasesinswitch', 'exactoptionalpropertytypes',
    'nouncheckedindexedaccess', 'nouncheckedsideeffectimports', 'nopropertyaccessfromindexsignature',
    'nounusedlocals', 'nounusedparameters', 'useunknownincatchvariables', 'usedefineforclassfields',
    'preserveconstenums', 'removecomments', 'esmoduleinterop', 'allowsyntheticdefaultimports',
    'forceconsistentcasinginfilenames', 'isolatedmodules', 'isolateddeclarations', 'verbatimmodulesyntax',
    'erasablesyntaxonly', 'allowunreachablecode', 'allowunusedlabels', 'allowumdglobalaccess', 'noresolve',
    'downleveliteration', 'noemithelpers', 'importhelpers', 'preservesymlinks', 'experimentaldecorators',
    'emitdecoratormetadata', 'skiplibcheck', 'skipdefaultlibcheck', 'noerrortruncation', 'declaration',
    'declarationmap', 'emitdeclarationonly', 'sourcemap', 'inlinesources', 'noemit', 'noemitonerror', 'nolib',
    'resolvejsonmodule', 'alwaysstrict', 'lib', 'outdir', 'rootdir', 'declarationdir', 'jsx', 'jsxfactory',
    'jsxfragmentfactory', 'jsximportsource', 'reactnamespace', 'sourceroot', 'maproot', 'noimplicitreferences',
    'notypesandsymbols', 'filename', 'currentdirectory', 'symlink', 'link'
)
$structuralDirectives = New-OrdinalSet @('filename', 'currentdirectory', 'symlink', 'link')
$varyOptions = @(
    'target', 'module', 'moduleresolution', 'moduledetection', 'strict', 'strictnullchecks',
    'strictfunctiontypes', 'strictbindcallapply', 'strictbuiltiniteratorreturn',
    'strictpropertyinitialization', 'noimplicitany', 'noimplicitthis', 'noimplicitreturns',
    'noimplicitoverride', 'nofallthroughcasesinswitch', 'exactoptionalpropertytypes',
    'nouncheckedindexedaccess', 'nouncheckedsideeffectimports', 'nopropertyaccessfromindexsignature',
    'nounusedlocals', 'nounusedparameters', 'useunknownincatchvariables', 'usedefineforclassfields',
    'preserveconstenums', 'removecomments', 'esmoduleinterop', 'allowsyntheticdefaultimports',
    'forceconsistentcasinginfilenames', 'isolatedmodules', 'isolateddeclarations', 'verbatimmodulesyntax',
    'erasablesyntaxonly', 'allowunreachablecode', 'allowunusedlabels', 'allowumdglobalaccess', 'noresolve',
    'downleveliteration', 'noemithelpers', 'importhelpers', 'preservesymlinks', 'experimentaldecorators',
    'emitdecoratormetadata', 'skiplibcheck', 'skipdefaultlibcheck', 'noerrortruncation', 'declaration',
    'declarationmap', 'emitdeclarationonly', 'sourcemap', 'inlinesources', 'noemit', 'noemitonerror', 'nolib',
    'resolvejsonmodule', 'alwaysstrict', 'jsx'
)
$supportedTargets = New-OrdinalSet @('es6', 'es2015', 'es2016', 'es2017', 'es2018', 'es2019', 'es2020', 'es2021', 'es2022', 'es2023', 'es2024', 'es2025', 'esnext')
$supportedModules = New-OrdinalSet @('commonjs', 'es6', 'es2015', 'es2020', 'es2022', 'esnext', 'node16', 'node18', 'node20', 'nodenext', 'preserve')
$supportedModuleResolutions = New-OrdinalSet @('node16', 'nodenext', 'bundler')
$supportedModuleDetections = New-OrdinalSet @('auto', 'legacy', 'force')
$supportedJsx = New-OrdinalSet @('preserve', 'react', 'react-native', 'react-jsx', 'react-jsxdev')
$supportedLibs = New-OrdinalSet @(
    'es5', 'es6', 'es2015', 'es7', 'es2016', 'es2017', 'es2018', 'es2019', 'es2020', 'es2021', 'es2022', 'es2023',
    'es2024', 'es2025', 'esnext', 'dom', 'dom.iterable', 'dom.asynciterable', 'webworker', 'webworker.importscripts',
    'webworker.iterable', 'webworker.asynciterable', 'scripthost', 'es2015.core', 'es2015.collection',
    'es2015.generator', 'es2015.iterable', 'es2015.promise', 'es2015.proxy', 'es2015.reflect', 'es2015.symbol',
    'es2015.symbol.wellknown', 'es2016.array.include', 'es2016.intl', 'es2017.arraybuffer', 'es2017.date',
    'es2017.object', 'es2017.sharedmemory', 'es2017.string', 'es2017.intl', 'es2017.typedarrays',
    'es2018.asyncgenerator', 'es2018.asynciterable', 'esnext.asynciterable', 'es2018.intl', 'es2018.promise',
    'es2018.regexp', 'es2019.array', 'es2019.object', 'es2019.string', 'es2019.symbol', 'esnext.symbol',
    'es2019.intl', 'es2020.bigint', 'esnext.bigint', 'es2020.date', 'es2020.promise', 'es2020.sharedmemory',
    'es2020.string', 'es2020.symbol.wellknown', 'es2020.intl', 'es2020.number', 'es2021.promise', 'es2021.string',
    'es2021.weakref', 'esnext.weakref', 'es2021.intl', 'es2022.array', 'es2022.error', 'es2022.intl', 'es2022.object',
    'es2022.string', 'es2022.regexp', 'es2023.array', 'es2023.collection', 'es2023.intl', 'es2024.arraybuffer',
    'es2024.collection', 'es2024.object', 'esnext.object', 'es2024.promise', 'es2024.regexp', 'esnext.regexp',
    'es2024.sharedmemory', 'es2024.string', 'esnext.string', 'es2025.collection', 'es2025.float16', 'esnext.float16',
    'es2025.intl', 'es2025.iterator', 'esnext.iterator', 'es2025.promise', 'esnext.promise', 'es2025.regexp',
    'esnext.array', 'esnext.collection', 'esnext.date', 'esnext.decorators', 'esnext.disposable', 'esnext.error',
    'esnext.intl', 'esnext.sharedmemory', 'esnext.temporal', 'esnext.typedarrays', 'decorators', 'decorators.legacy'
)

function Get-Values([string]$Raw) {
    return @($Raw.Split(',') | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
}

function Test-Overlaps([string[]]$Values, [string[]]$Wanted) {
    foreach ($value in $Values) {
        if ($Wanted -contains $value) { return $true }
    }
    return $false
}

function Test-StaticallyAvailable([Collections.Generic.Dictionary[string, string]]$Settings, [Collections.Generic.HashSet[string]]$AllNames) {
    foreach ($name in $AllNames) {
        if (-not $knownDirectives.Contains($name)) { return $false }
    }
    foreach ($name in @('esmoduleinterop', 'allowsyntheticdefaultimports', 'alwaysstrict')) {
        if ($Settings.ContainsKey($name) -and $Settings[$name].ToLowerInvariant() -eq 'false') { return $false }
    }
    $checks = @(
        @('target', $supportedTargets), @('module', $supportedModules),
        @('moduleresolution', $supportedModuleResolutions), @('moduledetection', $supportedModuleDetections),
        @('jsx', $supportedJsx)
    )
    foreach ($check in $checks) {
        $name = [string]$check[0]
        if (-not $Settings.ContainsKey($name)) { continue }
        $entries = @(Get-Values $Settings[$name])
        if ($entries.Count -eq 0) { return $false }
        if (@($entries | Where-Object { $_ -eq '*' -or $_.StartsWith('-') -or $_.StartsWith('!') }).Count -gt 0) { return $false }
        if (@($entries | Where-Object { $check[1].Contains($_) }).Count -eq 0) { return $false }
    }
    if ($Settings.ContainsKey('lib')) {
        $entries = @(Get-Values $Settings['lib'])
        if ($entries.Count -eq 0) { return $false }
        foreach ($entry in $entries) {
            if (-not $supportedLibs.Contains($entry)) { return $false }
        }
    }
    $variations = 1
    foreach ($name in $varyOptions) {
        if (-not $Settings.ContainsKey($name)) { continue }
        $entries = @(Get-Values $Settings[$name])
        $distinct = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $entries) {
            $canonical = $entry
            if (($name -eq 'target' -or $name -eq 'module') -and $entry -eq 'es6') { $canonical = 'es2015' }
            if ($name -eq 'moduleresolution' -and $entry -eq 'node') { $canonical = 'node10' }
            [void]$distinct.Add($canonical)
        }
        if ($distinct.Count -gt 1) { $variations *= $distinct.Count }
    }
    return $variations -le 25
}

function Get-Stratum([string]$RelLower, [string]$BaseLower, [Collections.Generic.Dictionary[string, string]]$Settings, [string[]]$ModuleValues) {
    if ($RelLower.Contains('/moduleresolution/') -or $Settings.ContainsKey('moduleresolution')) { return 'module-resolution' }
    if ($RelLower.Contains('/conformance/node/') -or (Test-Overlaps $ModuleValues @('nodenext', 'node16', 'node18', 'node20'))) { return 'nodenext' }
    if ($RelLower.Contains('decorator') -or $Settings.ContainsKey('experimentaldecorators') -or $Settings.ContainsKey('emitdecoratormetadata')) { return 'decorators' }
    if ($RelLower.EndsWith('.tsx') -or $RelLower.Contains('/jsx/') -or $Settings.ContainsKey('jsx')) { return 'jsx' }
    if ($RelLower.Contains('/types/conditional/') -or [regex]::IsMatch($BaseLower, 'conditionaltype|infertype|inferfrom|conditional(?!operator)')) { return 'conditional' }
    if ($RelLower.Contains('mapped')) { return 'mapped' }
    if ($RelLower.Contains('/types/typeparameters/') -or $RelLower.Contains('/typeinference/') -or [regex]::IsMatch($BaseLower, '(?<!non)generic|typeparameter|typeargument|inference')) { return 'generics' }
    if ((Test-Overlaps $ModuleValues @('es6', 'es2015', 'es2020', 'es2022', 'esnext', 'preserve')) -or
        $RelLower.Contains('/externalmodules/es6/') -or $RelLower.Contains('/externalmodules/esnext/') -or
        ($RelLower.Contains('/externalmodules/typeonly/') -and ($ModuleValues.Count -eq 0 -or (Test-Overlaps $ModuleValues @('es6', 'es2015', 'es2020', 'es2022', 'esnext', 'preserve'))))) { return 'esm-modules' }
    if ($RelLower.Contains('/controlflow/') -or [regex]::IsMatch($BaseLower, 'narrow|typeguard|discriminant|controlflow|flowanalysis')) { return 'control-flow' }
    if ($RelLower.Contains('/classes/') -or $RelLower.Contains('/class')) { return 'classes' }
    if ($RelLower.Contains('/parser/') -or $BaseLower.StartsWith('parser')) { return 'parser' }
    if ($RelLower.Contains('/declarationemit/') -or $RelLower.Contains('/declarations/') -or $BaseLower.StartsWith('declaration') -or $BaseLower.Contains('declarationemit')) { return 'declarations' }
    if ($RelLower.Contains('/conformance/types/')) { return 'types' }
    return $null
}

$baselineRoot = Join-Path $tsRoot 'tests\baselines\reference'
if (-not (Test-Path -LiteralPath $baselineRoot -PathType Container)) {
    throw "Official baseline directory not found: $baselineRoot"
}
$baselineStems = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($baselineFile in [IO.Directory]::EnumerateFiles($baselineRoot)) {
    $name = [IO.Path]::GetFileName($baselineFile)
    $token = $null
    if ($name.EndsWith('.errors.txt', [StringComparison]::OrdinalIgnoreCase)) {
        $token = $name.Substring(0, $name.Length - '.errors.txt'.Length)
    }
    elseif ($name.EndsWith('.types', [StringComparison]::OrdinalIgnoreCase)) {
        $token = $name.Substring(0, $name.Length - '.types'.Length)
    }
    else { continue }
    $paren = $token.IndexOf('(')
    if ($paren -ge 0) { $token = $token.Substring(0, $paren) }
    [void]$baselineStems.Add($token)
}

$casesRoot = Join-Path $tsRoot 'tests\cases'
if (-not (Test-Path -LiteralPath $casesRoot -PathType Container)) {
    throw "Official tests/cases directory not found: $casesRoot"
}

$directiveRegex = [regex]::new('(?m)^//\s*@(\w+)\s*:\s*([^\r\n]*)')
$strata = @(
    'module-resolution', 'nodenext', 'decorators', 'jsx', 'conditional', 'mapped', 'generics',
    'esm-modules', 'control-flow', 'classes', 'parser', 'declarations', 'types'
)
$expectedPerStratum = 6
$expectedTotal = $strata.Count * $expectedPerStratum

function Get-SelectionResult {
    param([string]$SelectionSeed)

    $candidates = [Collections.Generic.List[object]]::new()
    $inventoryPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($suite in @('compiler', 'conformance')) {
        $suiteRoot = Join-Path $casesRoot $suite
        foreach ($file in [IO.Directory]::EnumerateFiles($suiteRoot, '*', [IO.SearchOption]::AllDirectories)) {
            if (-not ($file.EndsWith('.ts', [StringComparison]::OrdinalIgnoreCase) -or $file.EndsWith('.tsx', [StringComparison]::OrdinalIgnoreCase))) { continue }
            $rel = [IO.Path]::GetRelativePath($tsRoot, $file).Replace('\', '/')
            [void]$inventoryPaths.Add($rel)
            if ($exclude.Contains($rel)) { continue }
            $stem = [IO.Path]::GetFileNameWithoutExtension($file)
            if (-not $baselineStems.Contains($stem)) { continue }
            $text = [IO.File]::ReadAllText($file)
            $settings = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
            $allNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach ($match in $directiveRegex.Matches($text)) {
                $name = $match.Groups[1].Value.ToLowerInvariant()
                [void]$allNames.Add($name)
                if ($structuralDirectives.Contains($name)) { continue }
                $value = $match.Groups[2].Value.Trim()
                if ($value.EndsWith(';')) { $value = $value.Substring(0, $value.Length - 1) }
                $settings[$name] = $value
            }
            if (-not (Test-StaticallyAvailable $settings $allNames)) { continue }
            $relLower = $rel.ToLowerInvariant()
            $baseLower = $stem.ToLowerInvariant()
            $moduleValues = if ($settings.ContainsKey('module')) { [string[]]@(Get-Values $settings['module']) } else { [string[]]@() }
            $stratum = Get-Stratum $relLower $baseLower $settings $moduleValues
            if (-not $stratum) { continue }
            $digest = Get-Sha256Hex ($SelectionSeed + '|' + $rel)
            $candidates.Add([pscustomobject]@{ Rel = $rel; Stem = $stem; Stratum = $stratum; Digest = $digest })
        }
    }

    $selected = [Collections.Generic.List[object]]::new()
    $selectedPaths = [Collections.Generic.List[string]]::new()
    $seenIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $seenPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $stratumSummary = [Collections.Generic.List[string]]::new()
    $stratumCounts = [ordered]@{}
    foreach ($stratum in $strata) {
        $pool = @($candidates | Where-Object { $_.Stratum -eq $stratum })
        if ($pool.Count -lt $expectedPerStratum) {
            throw "Stratum '$stratum' has only $($pool.Count) eligible unused cases; expected at least $expectedPerStratum."
        }
        $byDigest = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
        foreach ($candidate in $pool) { $byDigest[$candidate.Digest] = $candidate }
        $digests = [string[]]@($byDigest.Keys)
        [Array]::Sort($digests, [StringComparer]::Ordinal)
        $stratumSummary.Add("$stratum=$($pool.Count)")
        $picked = 0
        for ($index = 0; $index -lt $expectedPerStratum; $index++) {
            $digest = $digests[$index]
            $item = $byDigest[$digest]
            $cleanStem = ($item.Stem.ToLowerInvariant() -replace '[^a-z0-9]+', '')
            if (-not $cleanStem) { $cleanStem = 'case' }
            $id = "heldout8/$stratum/$cleanStem-$($digest.Substring(0, 8))"
            if (-not $seenIds.Add($id)) { throw "Duplicate selected case id: $id ($($item.Rel))" }
            if (-not $seenPaths.Add($item.Rel)) { throw "Duplicate selected source path: $($item.Rel)" }
            $selected.Add([ordered]@{
                id = $id
                source = $item.Rel
                mode = 'check'
                cluster = $stratum
                tags = @('held-out', 'checking', $stratum)
            })
            $selectedPaths.Add($item.Rel)
            $picked++
        }
        if ($picked -ne $expectedPerStratum) {
            throw "Stratum '$stratum' selected $picked cases; expected $expectedPerStratum."
        }
        $stratumCounts[$stratum] = $picked
    }

    if ($selected.Count -ne $expectedTotal) {
        throw "Selected $($selected.Count) cases; expected $expectedTotal."
    }
    foreach ($stratum in $strata) {
        if ([int]$stratumCounts[$stratum] -ne $expectedPerStratum) {
            throw "Stratum '$stratum' has $($stratumCounts[$stratum]) cases; expected $expectedPerStratum."
        }
    }

    $repoRootWithSeparator = $tsRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $verifiedInventorySources = 0
    foreach ($selectedPath in $selectedPaths) {
        $fullSource = [IO.Path]::GetFullPath((Join-Path $tsRoot ($selectedPath.Replace('/', '\'))))
        if (-not $fullSource.StartsWith($repoRootWithSeparator, [StringComparison]::OrdinalIgnoreCase) -or
            -not $inventoryPaths.Contains($selectedPath) -or
            -not (Test-Path -LiteralPath $fullSource -PathType Leaf)) {
            throw "Selected source path is not in the pinned official inventory: $selectedPath"
        }
        $verifiedInventorySources++
    }

    $overlapPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($sourceManifest in $exclusionSources) {
        foreach ($selectedPath in $selectedPaths) {
            if ($sourceManifest.Paths.Contains($selectedPath)) {
                [void]$overlapPaths.Add($selectedPath)
            }
        }
    }
    if ($overlapPaths.Count -ne 0) {
        $sample = [string[]]@($overlapPaths)
        [Array]::Sort($sample, [StringComparer]::Ordinal)
        throw "Selected cases overlap excluded manifests ($($overlapPaths.Count)): $($sample -join ', ')"
    }
    foreach ($selectedPath in $selectedPaths) {
        if ($exclude.Contains($selectedPath)) {
            throw "Selected source path is in the exclusion union: $selectedPath"
        }
    }

    $description = "Independent eighth held-out stratified sample of $($selected.Count) official TypeScript compiler/conformance source cases selected before execution from the pinned inventory outside the frozen curated manifest and held-out v1-v7. Seed: $SelectionSeed. Exclusions: union of source paths in benchmarks/conformance/manifest.json and heldout-20261223-stratified.json plus heldout-20261224-stratified-v2.json through heldout-20261224-stratified-v7.json ($($sortedExclude.Count) unique paths; sorted newline-joined SHA-256 $excludeDigest). Eligible unused cases have an official diagnostics or types baseline and directives statically compatible with the pinned oracle runner option catalog. Stratum priority: $($strata -join ', '). Within each disjoint stratum take the six lowest SHA-256(seed + '|' + source path) values. Pinned oracle: microsoft/typescript-go@$oracleCommit (TypeScript submodule $typeScriptCommit). Mode check compares diagnostics against the pinned oracle; runner skips remain visible. Determinism: source paths are normalized to forward-slash repository-relative paths, candidates are ordered only by the seed-keyed SHA-256, and the manifest is serialized with UTF-8 (no BOM) and LF newlines."

    $manifest = [ordered]@{
        schemaVersion = 1
        name = 'heldout-20261225-stratified-v8'
        description = $description
        cases = @($selected)
    }
    $json = ($manifest | ConvertTo-Json -Depth 8).Replace(([string][char]13 + [string][char]10), [string][char]10) + [string][char]10

    return [pscustomobject]@{
        Json = $json
        Sha256 = (Get-Sha256Hex $json)
        SelectedCount = $selected.Count
        SelectedPaths = @($selectedPaths)
        VerifiedInventorySources = $verifiedInventorySources
        InventoryPathCount = $inventoryPaths.Count
        CandidateCount = $candidates.Count
        StratumSummary = @($stratumSummary)
        OverlapCount = $overlapPaths.Count
    }
}

$first = Get-SelectionResult $Seed
$second = Get-SelectionResult $Seed
if ($first.Sha256 -ne $second.Sha256 -or $first.Json -cne $second.Json) {
    throw "Deterministic regeneration failed: first SHA256 $($first.Sha256), second SHA256 $($second.Sha256)."
}
if ($first.SelectedCount -ne $expectedTotal -or $first.OverlapCount -ne 0 -or $first.VerifiedInventorySources -ne $expectedTotal) {
    throw "Frozen manifest verification failed: cases=$($first.SelectedCount), overlap=$($first.OverlapCount), inventory=$($first.VerifiedInventorySources)."
}

if ($Check) {
    if (-not (Test-Path -LiteralPath $outputFull -PathType Leaf)) {
        throw "Manifest not found for verification: $outputFull"
    }
    $existingHash = Get-FileSha256Hex $outputFull
    if ($existingHash -ne $first.Sha256) {
        throw "Manifest verification failed: $outputFull SHA256 is $existingHash, expected $($first.Sha256)."
    }
    $existing = [IO.File]::ReadAllText($outputFull)
    if ($existing -cne $first.Json) {
        throw "Manifest verification failed: $outputFull does not match deterministic regeneration (seed $Seed)."
    }
    Assert-ProtectedFilesUnchanged
    Write-Output "verified $outputFull"
    Write-Output "generationSha256=$($first.Sha256) repeatSha256=$($second.Sha256) deterministic=true"
    Write-Output "cases=$($first.SelectedCount) configurations=expanded-by-runner seed=$Seed excludePaths=$($sortedExclude.Count) excludeSetSha256=$excludeDigest"
    Write-Output "strata: $($first.StratumSummary -join ', ')"
    Write-Output "inventoryPaths=$($first.InventoryPathCount) verifiedInventorySources=$($first.VerifiedInventorySources) overlapPaths=$($first.OverlapCount)"
    Write-Output "protectedFilesUnchanged=$($protectedHashes.Count)"
    Write-Output "manifestSha256=$existingHash"
}
else {
    $directory = [IO.Path]::GetDirectoryName($outputFull)
    if ($directory) { [void][IO.Directory]::CreateDirectory($directory) }
    [IO.File]::WriteAllText($outputFull, $first.Json, [Text.UTF8Encoding]::new($false))
    $writtenHash = Get-FileSha256Hex $outputFull
    if ($writtenHash -ne $first.Sha256) {
        throw "Written manifest SHA256 mismatch: $writtenHash, expected $($first.Sha256)."
    }
    Assert-ProtectedFilesUnchanged
    Write-Output "wrote $outputFull"
    Write-Output "generationSha256=$($first.Sha256) repeatSha256=$($second.Sha256) deterministic=true"
    Write-Output "cases=$($first.SelectedCount) configurations=expanded-by-runner seed=$Seed excludePaths=$($sortedExclude.Count) excludeSetSha256=$excludeDigest"
    Write-Output "strata: $($first.StratumSummary -join ', ')"
    Write-Output "inventoryPaths=$($first.InventoryPathCount) verifiedInventorySources=$($first.VerifiedInventorySources) overlapPaths=$($first.OverlapCount)"
    Write-Output "protectedFilesUnchanged=$($protectedHashes.Count)"
    Write-Output "manifestSha256=$writtenHash"
}
