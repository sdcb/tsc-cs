using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ModuleTests
{
    [Fact]
    public void ResolverFollowsPinnedUpstreamExtensionPrecedence()
    {
        using var project = TemporaryProject.Create(
            "{}",
            ("src/a.ts", ""),
            ("src/a.tsx", ""),
            ("src/b.tsx", ""),
            ("src/b.ts", ""),
            ("src/only.d.ts", ""),
            ("src/style.mts", ""),
            ("src/dir/index.d.ts", ""));
        var containingFile = Path.Combine(project.Directory, "src", "main.ts");

        var jsImport = ModuleResolver.Default.Resolve(containingFile, "./a.js");
        Assert.NotNull(jsImport);
        Assert.EndsWith("a.ts", jsImport.FilePath);
        Assert.True(jsImport.MappedFromJavaScript);

        var jsxImport = ModuleResolver.Default.Resolve(containingFile, "./b.jsx");
        Assert.NotNull(jsxImport);
        Assert.EndsWith("b.tsx", jsxImport.FilePath);

        var declarationImport = ModuleResolver.Default.Resolve(containingFile, "./only.js");
        Assert.NotNull(declarationImport);
        Assert.EndsWith("only.d.ts", declarationImport.FilePath);
        Assert.True(declarationImport.IsDeclarationFile);

        var indexImport = ModuleResolver.Default.Resolve(containingFile, "./dir");
        Assert.NotNull(indexImport);
        Assert.EndsWith(Path.Combine("dir", "index.d.ts"), indexImport.FilePath);

        var esmImport = ModuleResolver.Default.Resolve(containingFile, "./style.mjs");
        Assert.NotNull(esmImport);
        Assert.EndsWith("style.mts", esmImport.FilePath);
    }

    [Fact]
    public void ResolvesRelativeModuleGraphWithJavaScriptMappingAndDirectoryIndex()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "moduleResolution": "bundler",
                "strict": true,
                "skipLibCheck": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts",
                "import greet, { add, type Named } from './lib';\n" +
                "import { format } from './format.js';\n" +
                "const item: Named = { name: 'Ada', count: 2 };\n" +
                "const total: number = add(item.count, 3);\n" +
                "const message: string = format(total);\n" +
                "const greeting: string = greet(message);\n"),
            ("src/format.ts", "export function format(value: number): string { return 'n'; }\n"),
            ("src/lib/index.ts",
                "export interface Named { name: string; count: number }\n" +
                "export function add(a: number, b: number): number { return a + b; }\n" +
                "export default function greet(value: string): string { return value; }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
        Assert.Equal(
            ["index.ts", Path.Combine("lib", "index.ts"), "format.ts"],
            result.Files.Select(file => Path.GetRelativePath(Path.Combine(project.Directory, "src"), file.Source.FilePath)).ToArray());
        Assert.Equal(3, result.EmittedFiles.Count);
        Assert.Contains(Path.Combine(project.Directory, "out", "lib", "index.js"), result.EmittedFiles);
        Assert.Empty(result.LoadedLibraryFiles);

        var index = Assert.Single(result.Files, file => file.Source.FilePath.EndsWith("index.ts", StringComparison.OrdinalIgnoreCase) && !file.Source.FilePath.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}"));
        Assert.Collection(
            index.Semantics.Imports,
            import =>
            {
                Assert.Equal("./lib", import.Specifier);
                Assert.EndsWith(Path.Combine("lib", "index.ts"), import.ResolvedPath!);
            },
            import =>
            {
                Assert.Equal("./format.js", import.Specifier);
                Assert.EndsWith("format.ts", import.ResolvedPath!);
            });
    }

    [Fact]
    public void ResolvesDeclarationFileImportsAndDirectoryIndexesWithoutEmittingDeclarations()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "skipLibCheck": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts",
                "import { Contract } from './types';\n" +
                "import { run } from './pkg';\n" +
                "import { Declared } from './decls/index.js';\n" +
                "const contract: Contract = { id: 1 };\n" +
                "const value: number = run(contract.id);\n" +
                "const declared: Declared = { ok: true };\n"),
            ("src/types.d.ts", "export interface Contract { id: number }\n"),
            ("src/pkg/index.ts", "export function run(id: number): number { return id; }\n"),
            ("src/decls/index.d.ts", "export interface Declared { ok: boolean }\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(4, result.Files.Count);
        Assert.Equal(2, result.Files.Count(file => file.IsDeclarationFile));
        Assert.Contains(result.Files, file => file.IsDeclarationFile && file.Source.FilePath.EndsWith("types.d.ts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Files, file => file.IsDeclarationFile && file.Source.FilePath.EndsWith(Path.Combine("decls", "index.d.ts"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, result.EmittedFiles.Count);
        Assert.Contains(Path.Combine(project.Directory, "out", "index.js"), result.EmittedFiles);
        Assert.Contains(Path.Combine(project.Directory, "out", "pkg", "index.js"), result.EmittedFiles);
        Assert.DoesNotContain(result.EmittedFiles, path => path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(result.LoadedLibraryFiles);
    }

    [Fact]
    public void LinksNamespaceImportsAndRejectsTypeOnlyNamespaceValueUse()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/api.ts",
                "export function add(a: number, b: number): number { return a + b; }\n" +
                "export const version: number = 1;\n"),
            ("src/index.ts",
                "import * as api from './api';\n" +
                "import type * as typesOnly from './api';\n" +
                "const total: number = api.add(1, 2);\n" +
                "const version: number = api.version;\n" +
                "const bad: number = typesOnly.add(1, 2);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1361, diagnostic.Code);
        Assert.Contains("'typesOnly' cannot be used as a value", diagnostic.Message);
    }

    [Fact]
    public void LinksRelayedImportsAndLocalDefaultAliasExports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/source.ts", "export const answer: number = 42;\n"),
            ("src/relay.ts", "import { answer } from './source';\nexport { answer as relayed };\n"),
            ("src/default-value.ts", "const value: number = 7;\nexport { value as default };\n"),
            ("src/index.ts",
                "import value from './default-value';\n" +
                "import { relayed } from './relay';\n" +
                "const total: number = value + relayed;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(4, result.Files.Count);
    }

    [Fact]
    public void LinksNamedDefaultAliasedAndStarReExports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/shared.ts",
                "export interface User { name: string }\n" +
                "export const answer: number = 42;\n" +
                "export function greet(name: string): string { return name; }\n"),
            ("src/default.ts", "export default function defaultGreeting(): string { return 'hello'; }\n"),
            ("src/more.ts", "export const extra: number = 8;\n"),
            ("src/barrel.ts",
                "export { answer as total, User, greet as welcome } from './shared';\n" +
                "export { default } from './default';\n" +
                "export * from './more';\n" +
                "export interface Barrel { ok: boolean }\n"),
            ("src/index.ts",
                "import defaultGreeting from './barrel';\n" +
                "import { total, welcome, extra, User } from './barrel';\n" +
                "const user: User = { name: 'Ada' };\n" +
                "const sum: number = total + extra;\n" +
                "const text: string = welcome(user.name);\n" +
                "const hello: string = defaultGreeting();\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(5, result.Files.Count);
        Assert.Equal(5, result.Files.Select(file => file.Source.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void LinksImportedGenericTypesAndTypeOnlyImports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/types.ts",
                "export interface Box<T> { value: T }\n" +
                "export type Identity<T> = T;\n" +
                "export interface User { name: string }\n" +
                "export const runtime: number = 1;\n"),
            ("src/contracts.ts",
                "import type { User } from './types';\n" +
                "export type { User };\n" +
                "export interface Envelope { user: User }\n"),
            ("src/index.ts",
                "import type { Box, Identity, runtime } from './types';\n" +
                "import type { User, Envelope } from './contracts';\n" +
                "const box: Box<number> = { value: 1 };\n" +
                "const id: Identity<string> = 'ok';\n" +
                "const user: User = { name: 'Ada' };\n" +
                "const envelope: Envelope = { user };\n" +
                "type Runtime = typeof runtime;\n" +
                "const check: Runtime = 1;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
    }

    [Fact]
    public void LinksNamespaceExportAliasesQualifiedTypesAndPerSpecifierTypeExports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/use.ts"]
            }
            """,
            ("src/mod.ts",
                "export interface Foo { x: number }\n" +
                "export const foo: Foo = { x: 1 };\n" +
                "export type Bar = string;\n"),
            ("src/barrel.ts",
                "export * as ns from './mod';\n" +
                "export { type Foo, foo as value, type Bar } from './mod';\n"),
            ("src/use.ts",
                "import { ns, Foo, value, Bar } from './barrel';\n" +
                "const a: Foo = { x: ns.foo.x };\n" +
                "const b: Bar = 'ok';\n" +
                "const c: number = value.x;\n" +
                "type T = ns.Foo;\n" +
                "const t: T = { x: 2 };\n" +
                "type V = typeof ns.foo;\n" +
                "const v: V = { x: 3 };\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
    }

    [Fact]
    public void LinksDefaultExpressionExports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/answer.ts", "const answer: number = 42;\nexport default answer;\n"),
            ("src/literal.ts", "export default 7;\n"),
            ("src/index.ts",
                "import answer from './answer';\n" +
                "import seven from './literal';\n" +
                "const total: number = answer + seven;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
    }

    [Fact]
    public void LinksClassAndEnumExportsAsTypesAndValues()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/models.ts",
                "export class User {\n" +
                "  name: string;\n" +
                "  constructor(name: string) { this.name = name; }\n" +
                "}\n" +
                "export enum Role { Admin, Guest }\n" +
                "export default class DefaultBox {\n" +
                "  value: number;\n" +
                "  constructor(value: number) { this.value = value; }\n" +
                "}\n"),
            ("src/reexport.ts", "class Local { id: number = 1; }\nexport { Local };\n"),
            ("src/index.ts",
                "import DefaultBox, { User, Role } from './models';\n" +
                "import { Local } from './reexport';\n" +
                "const user: User = new User('Ada');\n" +
                "const name: string = user.name;\n" +
                "const role: Role = Role.Admin;\n" +
                "const box: DefaultBox = new DefaultBox(3);\n" +
                "const value: number = box.value;\n" +
                "const local: Local = new Local();\n" +
                "const id: number = local.id;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(3, result.Files.Count);
    }

    [Fact]
    public void LinksImportEqualsRequireUnderCommonJs()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "commonjs",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/req.ts", "export const z: number = 1;\n"),
            ("src/index.ts", "import req = require('./req');\nconst z: number = req.z;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(2, result.Files.Count);
    }

    [Fact]
    public void PerSpecifierTypeExportRejectsValueUse()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/mod.ts", "export const foo: number = 1;\n"),
            ("src/contracts.ts", "export { type foo } from './mod';\n"),
            ("src/index.ts", "import { foo } from './contracts';\nconst value: number = foo;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(1362, diagnostic.Code);
        Assert.Contains("'foo' cannot be used as a value because it was exported using 'export type'", diagnostic.Message);
    }

    [Fact]
    public void TypeOnlyImportsAndReExportsRejectValueUsage()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/types.ts",
                "export interface User { name: string }\n" +
                "export function fn(value: number): number { return value; }\n"),
            ("src/contracts.ts", "export type { fn } from './types';\n"),
            ("src/index.ts",
                "import type { fn } from './types';\n" +
                "import { fn as reexported } from './contracts';\n" +
                "const first: number = fn(1);\n" +
                "const second: number = reexported(1);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        Assert.Equal([1361, 1362], result.Diagnostics.Select(diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("'fn' cannot be used as a value because it was imported using 'import type'", result.Diagnostics.First().Message);
        Assert.Contains("'reexported' cannot be used as a value because it was exported using 'export type'", result.Diagnostics.Last().Message);
    }

    [Fact]
    public void ReportsMissingModulesWithoutCascadingNameErrors()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts", "src/barrel.ts"]
            }
            """,
            ("src/index.ts",
                "import { value, MissingType } from './missing';\n" +
                "import type * as missingNamespace from './missing-namespace';\n" +
                "const n: number = value;\n" +
                "const x: MissingType = 1;\n" +
                "missingNamespace.thing;\n"),
            ("src/barrel.ts", "export { thing } from './missing-barrel';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.True(result.HasErrors);
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(3, result.Diagnostics.Count());
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(2307, diagnostic.Code));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("'./missing'"));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("'./missing-namespace'"));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("'./missing-barrel'"));
        var index = Assert.Single(result.Files, file => file.Source.FilePath.EndsWith("index.ts", StringComparison.OrdinalIgnoreCase));
        Assert.All(index.Semantics.Imports, import => Assert.Null(import.ResolvedPath));
    }

    [Fact]
    public void ReportsMissingExportedMembersWithAliasAndLocalSuggestions()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/provider.ts",
                "export const present: number = 1;\n" +
                "export default function defaultFn(): number { return 2; }\n" +
                "interface Hidden { x: number }\n" +
                "interface Aliased { y: number }\n" +
                "export { Aliased as PublicAliased };\n"),
            ("src/index.ts",
                "import { absent, Hidden, Aliased } from './provider';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Equal([2305, 2459, 2460], result.Diagnostics.Select(diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Module '\"./provider\"' has no exported member 'absent'", result.Diagnostics.ElementAt(0).Message);
        Assert.Contains("declares 'Hidden' locally, but it is not exported", result.Diagnostics.ElementAt(1).Message);
        Assert.Contains("declares 'Aliased' locally, but it is exported as 'PublicAliased'", result.Diagnostics.ElementAt(2).Message);
    }

    [Fact]
    public void SuggestsDefaultImportFormsAndReportsNonModuleTargets()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/one.ts", "export const onlyNamed: number = 1;\n"),
            ("src/two.ts", "export const a: number = 1; export const b: number = 2;\n"),
            ("src/withdefault.ts", "export default function f(): number { return 1; }\n"),
            ("src/script.ts", "const local: number = 1;\n"),
            ("src/index.ts",
                "import one from './one';\n" +
                "import two from './two';\n" +
                "import { missing } from './withdefault';\n" +
                "import { local } from './script';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Equal([1192, 1192, 2614, 2306], result.Diagnostics.Select(diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("has no default export", result.Diagnostics.ElementAt(0).Message);
        Assert.Contains("has no default export", result.Diagnostics.ElementAt(1).Message);
        Assert.Contains("import missing from \"./withdefault\"", result.Diagnostics.ElementAt(2).Message);
        Assert.Contains("script.ts' is not a module", result.Diagnostics.ElementAt(3).Message);
    }

    [Fact]
    public void ReportsAmbiguousStarReExportsWithoutBreakingImports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/amb-use.ts"]
            }
            """,
            ("src/amb-a.ts", "export const same: number = 1;\nexport const onlyA: number = 1;\n"),
            ("src/amb-b.ts", "export const same: number = 2;\nexport const onlyB: number = 2;\n"),
            ("src/amb.ts", "export * from './amb-a';\nexport * from './amb-b';\n"),
            ("src/amb-use.ts", "import { same, onlyA, onlyB } from './amb';\nconst value: number = same + onlyA + onlyB;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2308, diagnostic.Code);
        Assert.Contains("Module './amb-a' has already exported a member named 'same'", diagnostic.Message);
        Assert.EndsWith(Path.Combine("src", "amb.ts"), diagnostic.FilePath);
    }

    [Fact]
    public void TypeQueryCanInspectValuesThroughTypeOnlyReExports()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/source.ts", "export const value: number = 1;\n"),
            ("src/barrel.ts", "export type { value } from './source';\n"),
            ("src/index.ts",
                "import { value } from './barrel';\n" +
                "type ValueType = typeof value;\n" +
                "const copy: ValueType = 2;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
    }

    [Fact]
    public void TypeQueryOnImportedInterfaceReportsOnlyTypeError()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/types.ts", "export interface User { name: string }\n"),
            ("src/index.ts", "import { User } from './types';\ntype UserValue = typeof User;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2693, diagnostic.Code);
        Assert.Contains("'User' only refers to a type, but is being used as a value here", diagnostic.Message);
    }

    [Fact]
    public void HandlesImportAndReExportCyclesLazily()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/a.ts",
                "import { b, type B } from './b';\n" +
                "export interface A { b: B }\n" +
                "export function a(): number { return b(); }\n"),
            ("src/b.ts",
                "import { a } from './a';\n" +
                "import type { A } from './a';\n" +
                "export interface B { a: A }\n" +
                "export function b(): number { return a(); }\n"),
            ("src/barrel-a.ts",
                "export * from './barrel-b';\n" +
                "export interface RootA { x: number }\n"),
            ("src/barrel-b.ts",
                "export * from './barrel-a';\n" +
                "export interface RootB { y: string }\n"),
            ("src/index.ts",
                "import { a } from './a';\n" +
                "import { b } from './b';\n" +
                "import type { RootA, RootB } from './barrel-a';\n" +
                "const total: number = a() + b();\n" +
                "const rootA: RootA = { x: 1 };\n" +
                "const rootB: RootB = { y: 'ok' };\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(5, result.Files.Count);
    }

    [Fact]
    public void PropagatesDependencyDiagnosticsOnceAcrossDiamondGraph()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/c.ts", "export const bad: number = 'oops';\n"),
            ("src/left.ts", "export { bad } from './c';\n"),
            ("src/right.ts", "export { bad } from './c';\n"),
            ("src/index.ts",
                "import { bad as leftBad } from './left';\n" +
                "import { bad as rightBad } from './right';\n" +
                "const x: number = leftBad;\n" +
                "const y: number = rightBad;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.EndsWith(Path.Combine("src", "c.ts"), diagnostic.FilePath);
        Assert.Equal(4, result.Files.Count);
        Assert.Single(result.Files, file => file.Source.FilePath.EndsWith(Path.Combine("src", "c.ts"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ChecksCallsThroughImportedFunctionTypes()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/math.ts", "export function add(a: number, b: number): number { return a + b; }\n"),
            ("src/index.ts", "import { add } from './math';\nadd('wrong', 2);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("is not assignable to parameter of type 'number'", diagnostic.Message);
    }

    [Fact]
    public void NoEmitOnErrorSuppressesOutputWhenDependencyFails()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "module": "esnext",
                "strict": true,
                "noEmitOnError": true,
                "rootDir": "src",
                "outDir": "out"
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/bad.ts", "export const value: number = 'wrong';\n"),
            ("src/index.ts", "import { value } from './bad';\nexport const result: number = value;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.EndsWith(Path.Combine("src", "bad.ts"), diagnostic.FilePath);
        Assert.Empty(result.EmittedFiles);
        Assert.False(Directory.Exists(Path.Combine(project.Directory, "out")));
    }

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(diagnostic => $"TS{diagnostic.Code}: {diagnostic.Message} ({diagnostic.FilePath}:{diagnostic.Span.Start})"));

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
