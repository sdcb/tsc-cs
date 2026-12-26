[CmdletBinding()]
param(
    [ValidateSet('freeze', 'verify', 'run')]
    [string]$Mode = 'verify',
    [ValidateSet('20261223', '20261224', '20261224-r2', '20261224-r3', '20261224-r4', '20261225-r5', '20261225-r6')]
    [string]$Batch = '20261223',
    [string]$ProjectRoot = 'C:\Users\sdfly\scratch\tsc-cs-real-projects',
    [string]$Oracle = (Join-Path $PSScriptRoot '..\artifacts\tools\tsgo.exe'),
    [string]$Candidate = (Join-Path $PSScriptRoot '..\src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'),
    [ValidateSet('check', 'emit')]
    [string]$Variant = 'check',
    [string[]]$Filter = @(),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\real-projects\latest'),
    [string]$Upstream = (Join-Path $PSScriptRoot '..\.reference\typescript-go'),
    [switch]$Force,
    [switch]$FailOnDifference,
    [int]$TimeoutSeconds = 90
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'process-tree-job.ps1')
if (Test-Path variable:PSNativeCommandUseErrorActionPreference) {
    $PSNativeCommandUseErrorActionPreference = $false
}

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$frozenRoot = Join-Path $repoRoot "benchmarks\real-projects\$Batch"
$manifestPath = Join-Path $frozenRoot 'manifest.json'
$projectArtifactsRoot = Join-Path $repoRoot 'artifacts\real-projects'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$expectedCandidateVersion = 'Version 0.4.0'

function Get-FileSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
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
    if ($Batch -eq '20261225-r6') {
        return @(
            [ordered]@{
                id = 'vue'
                repoUrl = 'https://github.com/vuejs/core.git'
                tag = 'v3.5.48'
                commit = '66fe123e2cf87e5e9ee752e0d90af2494ca3048c'
                checkoutDirectory = 'vue'
                rationale = 'Framework monorepo subset built from source (shared, reactivity, runtime-core, compiler-core): strict TypeScript, path-mapped internal packages, conditional/mapped/template-literal types, AST transforms, and runtime core without DOM.'
                externalDependencies = [ordered]@{
                    '@babel/parser' = '7.29.21'
                    '@babel/types' = '7.29.20'
                    '@types/node' = '26.6.12'
                    entities = '7.0.1'
                    'estree-walker' = '2.0.2'
                    'source-map-js' = '1.3.0'
                }
                configs = [ordered]@{
                    check = 'configs/vue/check.tsconfig.json'
                    emit = 'configs/vue/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'hono'
                repoUrl = 'https://github.com/honojs/hono.git'
                tag = 'v5.0.5'
                commit = '10314ab3bf8d90105a520dda1090aebeafc322e8'
                checkoutDirectory = 'hono'
                rationale = 'Web-standards Node/edge framework with 157 strict TypeScript source modules: generic route inference, middleware composition, JSX runtime, validators, and Node core module references.'
                externalDependencies = [ordered]@{
                    '@types/node' = '24.19.5'
                }
                configs = [ordered]@{
                    check = 'configs/hono/check.tsconfig.json'
                    emit = 'configs/hono/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'routing-controllers'
                repoUrl = 'https://github.com/typestack/routing-controllers.git'
                tag = 'v0.11.3'
                commit = '4cb8880050baeb40c0f96e019db5f4566be86baa'
                checkoutDirectory = 'routing-controllers'
                rationale = 'Decorator-heavy TypeScript controller framework: 107 production source modules using experimental decorators, emitDecoratorMetadata, class-transformer/class-validator declarations, CommonJS emit, and Node core APIs.'
                externalDependencies = [ordered]@{
                    '@types/node' = '16.18.126'
                    'class-transformer' = '0.5.1'
                    'class-validator' = '0.14.4'
                    cookie = '1.1.1'
                    glob = '11.1.0'
                    'reflect-metadata' = '0.2.2'
                    'template-url' = '1.0.0'
                }
                configs = [ordered]@{
                    check = 'configs/routing-controllers/check.tsconfig.json'
                    emit = 'configs/routing-controllers/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'ts-essentials'
                repoUrl = 'https://github.com/ts-essentials/ts-essentials.git'
                tag = 'v9.4.2'
                commit = '8e625d9f554fe2607e5cf53706bdf23301643247'
                checkoutDirectory = 'ts-essentials'
                rationale = 'Pure type-level library with 73 modules: deep mapped/conditional/tuple transformations, opaque types, strict omit/pick helpers, and declaration compilation without runtime dependencies.'
                configs = [ordered]@{
                    check = 'configs/ts-essentials/check.tsconfig.json'
                    emit = 'configs/ts-essentials/emit.tsconfig.json'
                }
            }
        )
    }

    if ($Batch -eq '20261225-r5') {
        return @(
            [ordered]@{
                id = 'ky'
                repoUrl = 'https://github.com/sindresorhus/ky.git'
                tag = 'v2.3.0'
                commit = '253f2974a1c8e61f885a62206471e4e3972518b5'
                checkoutDirectory = 'ky'
                rationale = 'Pinned ESM fetch client with NodeNext resolution, conditional response/schema types, erasable syntax constraints, and strict indexed-access options.'
                externalDependencies = [ordered]@{
                    '@type-challenges/utils' = '0.1.1'
                }
                configs = [ordered]@{
                    check = 'configs/ky/check.tsconfig.json'
                    emit = 'configs/ky/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'lit'
                repoUrl = 'https://github.com/lit/lit.git'
                tag = 'lit@3.3.3'
                commit = '20afabd3c5bfd49fdcdf1b8518e05c7f99a46db6'
                checkoutDirectory = 'lit'
                rationale = 'Core Lit packages plus the complete standard-decorator test sources: NodeNext ESM, DOM template types, private accessor/setter decorators, and decorator metadata contexts without experimentalDecorators.'
                externalDependencies = [ordered]@{
                    chai = '5.3.1'
                    'assertion-error' = '2.0.1'
                    'check-error' = '2.1.3'
                    'deep-eql' = '5.0.2'
                    loupe = '3.2.1'
                    pathval = '2.0.1'
                    '@types/mocha' = '9.1.1'
                    '@types/chai' = '4.3.20'
                    '@types/trusted-types' = '2.0.7'
                    '@webcomponents/webcomponentsjs' = '2.8.0'
                }
                configs = [ordered]@{
                    check = 'configs/lit/check.tsconfig.json'
                    emit = 'configs/lit/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'react-hook-form'
                repoUrl = 'https://github.com/react-hook-form/react-hook-form.git'
                tag = 'v7.94.0'
                commit = '236477d0660dc03c99f8f194a0c3399dce7fe229'
                checkoutDirectory = 'react-hook-form'
                rationale = 'Dense React hooks/TSX library with deep path, mapped, conditional, and field-array generic types; classic JSX emit against React 19 declarations.'
                externalDependencies = [ordered]@{
                    react = '19.2.7'
                    '@types/react' = '19.2.17'
                    csstype = '3.2.3'
                }
                configs = [ordered]@{
                    check = 'configs/react-hook-form/check.tsconfig.json'
                    emit = 'configs/react-hook-form/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'class-validator'
                repoUrl = 'https://github.com/typestack/class-validator.git'
                tag = 'v0.15.1'
                commit = '2e1a5c27dbd65b80e27fe96b49bd6e6641fa3603'
                checkoutDirectory = 'class-validator'
                rationale = 'Production source plus the complete sample set: legacy property/custom-constraint decorators, emitDecoratorMetadata, CommonJS resolution, and validator/libphonenumber declaration imports.'
                externalDependencies = [ordered]@{
                    validator = '13.15.22'
                    '@types/validator' = '13.15.3'
                    'libphonenumber-js' = '1.11.1'
                    '@types/node' = '20.12.10'
                    'undici-types' = '5.26.5'
                }
                configs = [ordered]@{
                    check = 'configs/class-validator/check.tsconfig.json'
                    emit = 'configs/class-validator/emit.tsconfig.json'
                }
            }
        )
    }

    if ($Batch -eq '20261224-r4') {
        return @(
            [ordered]@{
                id = 'valtio'
                repoUrl = 'https://github.com/pmndrs/valtio.git'
                tag = 'pinned-main-26d8ca8'
                commit = '26d8ca8cb6e5bb3b9516d429e50bc5aab1f42e0d'
                checkoutDirectory = 'valtio'
                rationale = 'Strict, type-heavy proxy state library: source-only exactOptionalPropertyTypes, noUncheckedIndexedAccess, .ts import specifiers, and path aliases.'
                externalDependencies = [ordered]@{
                    'proxy-compare' = '3.0.1'
                    react = '19.2.5'
                    '@types/react' = '19.2.14'
                    csstype = '3.2.4'
                    '@redux-devtools/extension' = '4.0.1'
                    redux = '5.0.1'
                }
                configs = [ordered]@{
                    check = 'configs/valtio/check.tsconfig.json'
                    emit = 'configs/valtio/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'is'
                repoUrl = 'https://github.com/sindresorhus/is.git'
                tag = 'pinned-main-e9c026c'
                commit = 'e9c026c611c1160eaad50da00be4e676b626018f'
                checkoutDirectory = 'is'
                rationale = 'Small strict NodeNext ESM type-guard library: relative .ts imports, rewriteRelativeImportExtensions, rich conditional return types, and isolated declarations.'
                externalDependencies = [ordered]@{
                    '@types/node' = '20.8.5'
                    'undici-types' = '5.25.3'
                }
                configs = [ordered]@{
                    check = 'configs/is/check.tsconfig.json'
                    emit = 'configs/is/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'cmdk'
                repoUrl = 'https://github.com/pacocoursey/cmdk.git'
                tag = 'pinned-main-dd2250e'
                commit = 'dd2250ed608443e8f32bafc5fa2d1d07a3746aa3'
                checkoutDirectory = 'cmdk'
                rationale = 'Dense single-package React TSX component: classic JSX emit, polymorphic asChild/Radix declarations, DOM refs, and layered overlay behavior.'
                externalDependencies = [ordered]@{
                    '@radix-ui/react-dialog' = '1.1.6'
                    '@radix-ui/react-primitive' = '2.0.2'
                    '@radix-ui/react-id' = '1.1.0'
                    '@radix-ui/react-compose-refs' = '1.1.1'
                    '@types/react' = '18.3.3'
                    '@types/react-dom' = '18.3.0'
                    '@types/prop-types' = '15.7.15'
                    csstype = '3.2.4'
                    '@types/node' = '20.8.5'
                    'undici-types' = '5.25.3'
                }
                configs = [ordered]@{
                    check = 'configs/cmdk/check.tsconfig.json'
                    emit = 'configs/cmdk/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'floating-ui'
                repoUrl = 'https://github.com/floating-ui/floating-ui.git'
                tag = 'pinned-main-799dfa3'
                commit = '799dfa3c01a50f6e777ea5bf543e5d9865f4cc9c'
                checkoutDirectory = 'floating-ui'
                rationale = 'Monorepo React package with multi-tsconfig project references: automatic react-jsx runtime, cross-package path aliases, strict exactOptionalPropertyTypes, and TSX hooks/components.'
                externalDependencies = [ordered]@{
                    react = '18.3.1'
                    'react-dom' = '18.3.1'
                    '@types/react' = '18.3.19'
                    '@types/react-dom' = '18.3.1'
                    '@types/prop-types' = '15.7.15'
                    csstype = '3.2.4'
                    scheduler = '0.23.2'
                    'js-tokens' = '4.0.0'
                    'loose-envify' = '1.4.0'
                    tabbable = '6.2.0'
                    'use-isomorphic-layout-effect' = '1.2.1'
                    '@types/node' = '20.8.5'
                    'undici-types' = '5.25.3'
                }
                configs = [ordered]@{
                    check = 'configs/floating-ui/check.tsconfig.json'
                    emit = 'configs/floating-ui/emit.tsconfig.json'
                }
            }
        )
    }

    if ($Batch -in @('20261224', '20261224-r2', '20261224-r3')) {
        $specs = @(
            [ordered]@{
                id = 'sonner'
                repoUrl = 'https://github.com/emilkowalski/sonner.git'
                tag = 'pinned-main-0d32cb4'
                commit = '0d32cb4cdab9bba16d373bd2b73450c1ae4a321b'
                checkoutDirectory = 'sonner'
                rationale = 'Small modern React component library: TSX, classic JSX emit, hooks, and React/ReactDOM declaration resolution.'
                externalDependencies = [ordered]@{
                    react = '18.3.1'
                    'react-dom' = '18.3.1'
                    '@types/react' = '18.2.0'
                    '@types/react-dom' = '18.0.11'
                    '@types/prop-types' = '15.7.15'
                    '@types/scheduler' = '0.28.0'
                    csstype = '3.2.4'
                    'js-tokens' = '4.0.0'
                    'loose-envify' = '1.4.0'
                    scheduler = '0.23.2'
                }
                configs = [ordered]@{
                    check = 'configs/sonner/check.tsconfig.json'
                    emit = 'configs/sonner/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'tsyringe'
                repoUrl = 'https://github.com/microsoft/tsyringe.git'
                tag = 'pinned-main-7822233'
                commit = '78222334f49265ea2874fac2c73284345c1124d9'
                checkoutDirectory = 'tsyringe'
                rationale = 'Microsoft dependency-injection library: NodeNext CommonJS package, legacy decorators, decorator metadata, and import helpers.'
                externalDependencies = [ordered]@{
                    'reflect-metadata' = '0.1.13'
                    tslib = '1.14.1'
                }
                configs = [ordered]@{
                    check = 'configs/tsyringe/check.tsconfig.json'
                    emit = 'configs/tsyringe/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'class-transformer'
                repoUrl = 'https://github.com/typestack/class-transformer.git'
                tag = 'pinned-main-a2734a5'
                commit = 'a2734a5d154c9b0beb9a10555a04416bc371de06'
                checkoutDirectory = 'class-transformer'
                rationale = 'Decorator-heavy serialization/transformation library: CommonJS emit with decorator metadata and inline-source source maps.'
                configs = [ordered]@{
                    check = 'configs/class-transformer/check.tsconfig.json'
                    emit = 'configs/class-transformer/emit.tsconfig.json'
                }
            }
            [ordered]@{
                id = 'tsdoc'
                repoUrl = 'https://github.com/microsoft/tsdoc.git'
                tag = 'pinned-main-b314616'
                commit = 'b314616a1ac607fab11b5197992550d47b49c76e'
                checkoutDirectory = 'tsdoc'
                rationale = 'Monorepo package from Microsoft TSDoc: dense JSDoc, classes, enums, static APIs, and cross-module imports.'
                configs = [ordered]@{
                    check = 'configs/tsdoc/check.tsconfig.json'
                    emit = 'configs/tsdoc/emit.tsconfig.json'
                }
            }
        )
        if ($Batch -in @('20261224-r2', '20261224-r3')) {
            $specs[0].externalDependencies['@types/node'] = '18.15.0'
        }
        if ($Batch -eq '20261224-r3') {
            $specs[2].externalDependencies = [ordered]@{
                '@types/node' = '20.8.5'
                'undici-types' = '5.25.3'
            }
        }

        return $specs
    }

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
    if (Test-Path -LiteralPath (Join-Path $CheckoutRoot 'package.json') -PathType Leaf) {
        $paths.Add('package.json')
    }

    switch ($ProjectId) {
        'vue' {
            $paths.Add('packages/global.d.ts')
            foreach ($packageName in @('shared', 'reactivity', 'runtime-core', 'compiler-core')) {
                $paths.Add("packages/$packageName/package.json")
                $packageSource = Join-Path $CheckoutRoot "packages\$packageName\src"
                Get-ChildItem -LiteralPath $packageSource -Recurse -File -Filter '*.ts' | ForEach-Object {
                    $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                    if ($relative -notmatch '(^|/)__tests__/' -and $relative -notmatch '\.spec\.ts$') {
                        $paths.Add($relative)
                    }
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'hono' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -File -Include '*.ts', '*.mts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '\.test\.tsx?$') {
                    $paths.Add($relative)
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'routing-controllers' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '^src/test/' -and $relative -notmatch '\.spec\.ts$') {
                    $paths.Add($relative)
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'ts-essentials' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'lib') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
        }
        'ky' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'source') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules\@type-challenges\utils') -Recurse -File | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
        }
        'lit' {
            foreach ($packageName in @('reactive-element', 'lit-html', 'lit-element', 'lit')) {
                $paths.Add("packages/$packageName/package.json")
                $packageSource = Join-Path $CheckoutRoot "packages\$packageName\src"
                Get-ChildItem -LiteralPath $packageSource -Recurse -File -Filter '*.ts' | ForEach-Object {
                    $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                    if ($relative -notlike "packages/$packageName/src/test/*") {
                        $paths.Add($relative)
                    }
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'packages\reactive-element\src\test\decorators-modern') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            $paths.Add('packages/reactive-element/src/test/test-helpers.ts')
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'react-hook-form' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -File -Include '*.ts', '*.tsx' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '^src/(__tests__|__typetest__)/' -and $relative -notmatch '\.test\.tsx?$') {
                    $paths.Add($relative)
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'class-validator' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '\.spec\.ts$') {
                    $paths.Add($relative)
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'sample') -Recurse -File -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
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
        'sonner' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -File -Include '*.ts', '*.tsx' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            $sonnerPackages = @(
                'node_modules\@types\react',
                'node_modules\@types\react-dom',
                'node_modules\@types\prop-types',
                'node_modules\@types\scheduler',
                'node_modules\csstype',
                'node_modules\react',
                'node_modules\react-dom',
                'node_modules\scheduler',
                'node_modules\js-tokens',
                'node_modules\loose-envify')
            if ($Batch -in @('20261224-r2', '20261224-r3')) {
                $sonnerPackages += 'node_modules\@types\node'
            }

            foreach ($packageDirectory in $sonnerPackages) {
                Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $packageDirectory) -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'tsyringe' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -Filter '*.ts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '(^|/)__tests__/') {
                    $paths.Add($relative)
                }
            }
            foreach ($packageDirectory in @('node_modules\reflect-metadata', 'node_modules\tslib')) {
                Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $packageDirectory) -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'class-transformer' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -Filter '*.ts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '\.spect\.ts$') {
                    $paths.Add($relative)
                }
            }
            if ($Batch -eq '20261224-r3') {
                foreach ($packageDirectory in @('node_modules\@types\node', 'node_modules\undici-types')) {
                    Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $packageDirectory) -Recurse -File | ForEach-Object {
                        $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                    }
                }
            }
        }
        'tsdoc' {
            $paths.Add('tsdoc/package.json')
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'tsdoc\src') -Recurse -Filter '*.ts' | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/')
                if ($relative -notmatch '(^|/)__tests__/') {
                    $paths.Add($relative)
                }
            }
        }
        'valtio' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'src') -Recurse -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            foreach ($packageDirectory in @(
                'node_modules\proxy-compare',
                'node_modules\react',
                'node_modules\@types\react',
                'node_modules\csstype',
                'node_modules\@redux-devtools\extension',
                'node_modules\redux')) {
                Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $packageDirectory) -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'is' {
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'source') -Recurse -Filter '*.ts' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            foreach ($packageDirectory in @('node_modules\@types\node', 'node_modules\undici-types')) {
                Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot $packageDirectory) -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'cmdk' {
            $paths.Add('cmdk/package.json')
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'cmdk\src') -Recurse -File -Include '*.ts', '*.tsx' | ForEach-Object {
                $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'cmdk\node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
        }
        'floating-ui' {
            $paths.Add('config/env.d.ts')
            foreach ($packageName in @('core', 'utils', 'dom', 'react-dom', 'react')) {
                $packageRoot = Join-Path $CheckoutRoot "packages\$packageName"
                $paths.Add("packages/$packageName/package.json")
                Get-ChildItem -LiteralPath (Join-Path $packageRoot 'src') -Recurse -File -Include '*.ts', '*.tsx' | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
            }
            Get-ChildItem -LiteralPath (Join-Path $CheckoutRoot 'node_modules') -Directory | Where-Object { $_.Name -ne '.bin' } | ForEach-Object {
                Get-ChildItem -LiteralPath $_.FullName -Recurse -File | ForEach-Object {
                    $paths.Add([IO.Path]::GetRelativePath($CheckoutRoot, $_.FullName).Replace('\', '/'))
                }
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

        $projectEntry = [ordered]@{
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
        }
        if ($spec.Contains('externalDependencies')) {
            $projectEntry.externalDependencies = $spec.externalDependencies
        }

        $projects.Add($projectEntry)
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
        name = "ten-hour-real-projects-$Batch"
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
    $lockPath = Join-Path $repoRoot 'upstream.lock.json'
    if (-not (Test-Path -LiteralPath $lockPath -PathType Leaf)) {
        throw "Upstream lock not found: $lockPath"
    }
    $lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -Depth 12
    if ([string]$Manifest.toolchain.typescriptGoCommit -ne [string]$lock.upstream.commit) {
        throw "Frozen manifest typescript-go commit does not match upstream.lock.json."
    }
    if ([string]$Manifest.toolchain.typescriptSubmoduleCommit -ne [string]$lock.upstream.submodule.commit) {
        throw "Frozen manifest TypeScript submodule commit does not match upstream.lock.json."
    }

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

function Assert-ToolProvenance {
    $lockPath = Join-Path $repoRoot 'upstream.lock.json'
    if (-not (Test-Path -LiteralPath $lockPath -PathType Leaf)) {
        throw "Upstream lock not found: $lockPath"
    }
    $lock = Get-Content -LiteralPath $lockPath -Raw | ConvertFrom-Json -Depth 12

    if (-not (Test-Path -LiteralPath $Oracle -PathType Leaf)) {
        throw "Pinned oracle not found: $Oracle"
    }
    $oracleIdentity = Get-ToolIdentity $Oracle
    $expectedOracleSha256 = ([string]$lock.oracle.observedSha256).ToUpperInvariant()
    if ($oracleIdentity.sha256 -ne $expectedOracleSha256) {
        throw "Oracle SHA-256 $($oracleIdentity.sha256) does not match upstream.lock.json $expectedOracleSha256."
    }
    if ($lock.oracle.observedSizeBytes -and [long]$oracleIdentity.bytes -ne [long]$lock.oracle.observedSizeBytes) {
        throw "Oracle size $($oracleIdentity.bytes) does not match upstream.lock.json $($lock.oracle.observedSizeBytes)."
    }
    $expectedOracleVersion = "Version $($lock.upstream.reportedVersion)"
    $oracleVersion = ((& $Oracle --version) | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $oracleVersion -ne $expectedOracleVersion) {
        throw "Unexpected oracle version '$oracleVersion'; expected '$expectedOracleVersion'."
    }

    if (-not (Test-Path -LiteralPath (Join-Path $Upstream '.git'))) {
        throw "Pinned upstream checkout not found: $Upstream"
    }
    $upstreamHead = ((& git -C $Upstream rev-parse HEAD) | Select-Object -First 1).Trim()
    if ($LASTEXITCODE -ne 0 -or $upstreamHead -ne [string]$lock.upstream.commit) {
        throw "Upstream checkout $upstreamHead does not match upstream.lock.json $($lock.upstream.commit)."
    }
    $submoduleRelative = if ($lock.upstream.submodule.path) { [string]$lock.upstream.submodule.path } else { '_submodules/TypeScript' }
    $submoduleRoot = Join-Path $Upstream $submoduleRelative
    if (-not (Test-Path -LiteralPath (Join-Path $submoduleRoot '.git'))) {
        throw "Pinned TypeScript submodule checkout not found: $submoduleRoot"
    }
    $submoduleHead = ((& git -C $submoduleRoot rev-parse HEAD) | Select-Object -First 1).Trim()
    if ($LASTEXITCODE -ne 0 -or $submoduleHead -ne [string]$lock.upstream.submodule.commit) {
        throw "TypeScript submodule $submoduleHead does not match upstream.lock.json $($lock.upstream.submodule.commit)."
    }

    if (-not (Test-Path -LiteralPath $Candidate -PathType Leaf)) {
        throw "Candidate not found: $Candidate"
    }
    $candidateVersion = ((& $Candidate --version) | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $candidateVersion -ne $expectedCandidateVersion) {
        throw "Unexpected candidate version '$candidateVersion'; expected '$expectedCandidateVersion'."
    }
    $candidateIdentity = Get-ToolIdentity $Candidate
    $candidateLeaf = Split-Path -Leaf $Candidate
    if ($candidateLeaf -ieq 'tscs.exe' -and (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $Candidate) 'tscs.dll'))) {
        if (-not ($candidateIdentity.payload | Where-Object { $_.name -ieq 'TypeScriptCS.Core.dll' })) {
            throw 'Framework-dependent candidate payload is missing TypeScriptCS.Core.dll.'
        }
    }

    return [ordered]@{
        oracle = $oracleIdentity
        candidate = $candidateIdentity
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

function Materialize-FrozenProject($Project, [string]$VariantName, [string]$RunRoot) {
    if (-not $Project.configs.PSObject.Properties.Name.Contains($VariantName)) {
        return $null
    }

    $check = Join-Path $ProjectRoot $Project.checkoutDirectory
    $targetRoot = Join-Path $RunRoot $Project.id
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
    $oracleCounts = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
    foreach ($line in $OracleDiagnostics.canonical) {
        if (-not $oracleCounts.ContainsKey($line)) { $oracleCounts[$line] = 0 }
        $oracleCounts[$line]++
    }

    $candidateCounts = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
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

    $oracleGlobalCounts = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
    foreach ($line in $OracleDiagnostics.globalLines) {
        if (-not $oracleGlobalCounts.ContainsKey($line)) { $oracleGlobalCounts[$line] = 0 }
        $oracleGlobalCounts[$line]++
    }

    $candidateGlobalCounts = [System.Collections.Generic.Dictionary[string, int]]::new([System.StringComparer]::Ordinal)
    foreach ($line in $CandidateDiagnostics.globalLines) {
        if (-not $candidateGlobalCounts.ContainsKey($line)) { $candidateGlobalCounts[$line] = 0 }
        $candidateGlobalCounts[$line]++
    }

    $missingGlobal = New-Object System.Collections.Generic.List[string]
    $extraGlobal = New-Object System.Collections.Generic.List[string]
    $allGlobalKeys = @($oracleGlobalCounts.Keys + $candidateGlobalCounts.Keys | Sort-Object -Unique -CaseSensitive)
    foreach ($key in $allGlobalKeys) {
        $o = if ($oracleGlobalCounts.ContainsKey($key)) { [int]$oracleGlobalCounts[$key] } else { 0 }
        $c = if ($candidateGlobalCounts.ContainsKey($key)) { [int]$candidateGlobalCounts[$key] } else { 0 }
        for ($i = 0; $i -lt [Math]::Max($o, $c); $i++) {
            if ($i -ge $c) { $missingGlobal.Add($key) }
            elseif ($i -ge $o) { $extraGlobal.Add($key) }
        }
    }

    return [ordered]@{
        match = ($missing.Count -eq 0 -and $extra.Count -eq 0 -and
                 $missingGlobal.Count -eq 0 -and $extraGlobal.Count -eq 0)
        missingCount = $missing.Count
        extraCount = $extra.Count
        missing = @($missing | Select-Object -First 25)
        extra = @($extra | Select-Object -First 25)
        missingGlobalCount = $missingGlobal.Count
        extraGlobalCount = $extraGlobal.Count
        missingGlobal = @($missingGlobal | Select-Object -First 25)
        extraGlobal = @($extraGlobal | Select-Object -First 25)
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
    $job = [TypeScriptCS.Eng.ProcessTreeJob]::TryAttach($process)
    try {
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
    $oracleMap = [System.Collections.Generic.Dictionary[string,string]]::new([System.StringComparer]::Ordinal)
    foreach ($a in $OracleArtifacts) { $oracleMap[$a.path] = $a.sha256 }
    $candidateMap = [System.Collections.Generic.Dictionary[string,string]]::new([System.StringComparer]::Ordinal)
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
    $manifest = Read-FrozenManifest
    Assert-FrozenManifestIntegrity $manifest
    $defaultCandidate = [IO.Path]::GetFullPath((Join-Path $repoRoot 'src\TypeScriptCS.Cli\bin\Release\net11.0\tscs.exe'))
    $candidateFull = [IO.Path]::GetFullPath($Candidate)
    $candidateIsDefault = $candidateFull -eq $defaultCandidate
    $candidateIsManaged = Test-Path -LiteralPath (Join-Path (Split-Path -Parent $candidateFull) 'tscs.dll') -PathType Leaf
    if ($candidateIsDefault -or $candidateIsManaged) {
        dotnet build (Join-Path $repoRoot 'src\TypeScriptCS.Cli\TypeScriptCS.Cli.csproj') -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Release CLI candidate build failed.' }
    }
    elseif (-not (Test-Path -LiteralPath $candidateFull -PathType Leaf)) {
        throw "Candidate not found: $Candidate"
    }
    $toolIdentity = Assert-ToolProvenance
    if (-not $candidateIsDefault -and $candidateIsManaged) {
        $freshIdentity = Get-ToolIdentity $defaultCandidate
        if ($toolIdentity.candidate.payloadDigest -ne $freshIdentity.payloadDigest) {
            throw 'Explicit framework-dependent candidate payload does not match a fresh Release build of the current source.'
        }
    }
    $outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
    $repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $outputRoot.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Output directory must stay inside the repository for this harness: $outputRoot"
    }

    New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null
    $results = New-Object System.Collections.Generic.List[object]
    $matchedProjectCount = 0
    $runRoot = Join-Path $projectArtifactsRoot ('runs\' + $Batch + '\' + $Variant + '\' + [Guid]::NewGuid().ToString('N'))
    foreach ($project in $manifest.projects) {
        if ($Filter.Count -gt 0 -and $project.id -notin $Filter) {
            continue
        }
        $matchedProjectCount++

        if (-not $project.configs.PSObject.Properties.Name.Contains($Variant)) {
            Write-Output "[SKIP] $($project.id) $Variant (not applicable to declaration-only project)"
            $results.Add([ordered]@{ id = $project.id; variant = $Variant; status = 'skip'; reason = 'variant-not-defined' })
            continue
        }

        $work = Materialize-FrozenProject $project $Variant $runRoot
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
        $stderrMatch = (($oracleRun.stderr.Replace("`r`n", "`n").TrimEnd()) -ceq
                        ($candidateRun.stderr.Replace("`r`n", "`n").TrimEnd()))
        $artifactComparison = if ($Variant -eq 'emit') {
            Compare-Artifacts $oracleRun.artifacts $candidateRun.artifacts
        } else {
            [ordered]@{ match = $true; oracleFileCount = 0; candidateFileCount = 0; missing = @(); extra = @(); changed = @() }
        }

        $pass = (-not $oracleRun.timedOut) -and (-not $candidateRun.timedOut) -and
                ($oracleRun.exitCode -eq $candidateRun.exitCode) -and
                $diagnosticComparison.match -and $stderrMatch -and $artifactComparison.match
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
                stderrMatch = $stderrMatch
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

    if ($matchedProjectCount -eq 0 -or $results.Count -eq 0) {
        throw 'No real-project entries matched the requested batch/filter; refusing to emit an empty PASS summary.'
    }

    $postToolIdentity = Assert-ToolProvenance
    $binaryUnchangedDuringRun =
        $toolIdentity.candidate.payloadDigest -eq $postToolIdentity.candidate.payloadDigest -and
        $toolIdentity.oracle.payloadDigest -eq $postToolIdentity.oracle.payloadDigest

    $summary = [ordered]@{
        schemaVersion = 1
        generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
        candidate = $toolIdentity.candidate
        oracle = $toolIdentity.oracle
        variant = $Variant
        binaryUnchangedDuringRun = $binaryUnchangedDuringRun
        workDirectory = $runRoot
        projects = $results.ToArray()
    }
    Write-Utf8Lf `
        -Path (Join-Path $outputRoot 'summary.json') `
        -Text ($summary | ConvertTo-Json -Depth 14)
    Write-Output "Summary: $(Join-Path $outputRoot 'summary.json')"

    if (-not $binaryUnchangedDuringRun) {
        Write-Output 'Binary payload changed during real-project run; treating result as failed.'
        exit 1
    }

    if ($FailOnDifference -and @($results | Where-Object { $_.status -eq 'fail' }).Count -gt 0) {
        exit 1
    }
}

switch ($Mode) {
    'freeze' { Write-FreezeManifest }
    'verify' { Assert-FrozenManifestIntegrity (Read-FrozenManifest) }
    'run' { Run-FrozenProjects }
}
