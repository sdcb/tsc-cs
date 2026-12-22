using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserDeclarationTests
{
    [Fact]
    public void ParsesClassHeritageMembersConstructorsPropertiesMethodsAccessorsAndStaticBlocks()
    {
        const string text =
            "export abstract class Base<T> extends Parent<T> implements A, B<T> {\n" +
            "    public static readonly version: string = \"1\";\n" +
            "    #secret?: number;\n" +
            "    protected abstract run(input: T): void;\n" +
            "    override toString(): string { return \"base\"; }\n" +
            "    constructor(private readonly value: T) { super(); }\n" +
            "    get current(): T { return this.value; }\n" +
            "    set current(v: T) { this.value = v; }\n" +
            "    [Symbol.iterator](): Iterator<T> { return this.values(); }\n" +
            "    async *stream(): AsyncGenerator<T> {}\n" +
            "    static { this.count = 1; }\n" +
            "    [key: string]: unknown;\n" +
            "    accessor label: string = \"x\";\n" +
            "    declare field: T;\n" +
            "    ;\n" +
            "}\n" +
            "const Impl = class extends Base<number> { async method<U>(x: U): Promise<U> { return x; } };";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(file.Statements[0]);
        Assert.Equal(SyntaxKind.ClassDeclaration, declaration.Kind);
        Assert.Equal(SyntaxModifiers.Export | SyntaxModifiers.Abstract, declaration.Modifiers);
        Assert.Equal("Base", declaration.Name!.Value);
        var typeParameter = Assert.Single(declaration.TypeParameters);
        Assert.Equal("T", typeParameter.Name.Value);

        Assert.Equal(2, declaration.HeritageClauses.Count);
        Assert.Equal(SyntaxKind.ExtendsKeyword, declaration.HeritageClauses[0].Token);
        var extended = Assert.Single(declaration.HeritageClauses[0].Types);
        Assert.Equal("Parent", Assert.IsType<IdentifierExpressionSyntax>(extended.Expression).Value);
        Assert.Single(extended.TypeArguments);
        Assert.Equal(SyntaxKind.ImplementsKeyword, declaration.HeritageClauses[1].Token);
        Assert.Equal(2, declaration.HeritageClauses[1].Types.Count);

        Assert.Equal(14, declaration.Members.Count);
        var version = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[0]);
        Assert.Equal(SyntaxModifiers.Public | SyntaxModifiers.Static | SyntaxModifiers.Readonly, version.Modifiers);
        Assert.Equal("version", version.Name.Value);
        Assert.IsType<KeywordTypeSyntax>(version.Type);
        Assert.Equal("\"1\"", version.Initializer!.Text);

        var secret = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[1]);
        var secretName = Assert.IsType<LiteralNameSyntax>(secret.Name);
        Assert.Equal(SyntaxKind.PrivateIdentifier, secretName.Kind);
        Assert.Equal("#secret", secretName.Value);
        Assert.True(secret.IsOptional);

        var abstractMethod = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[2]);
        Assert.Equal(SyntaxModifiers.Protected | SyntaxModifiers.Abstract, abstractMethod.Modifiers);
        Assert.Equal("run", abstractMethod.Name.Value);
        Assert.Null(abstractMethod.Body);

        var overrideMethod = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[3]);
        Assert.Equal(SyntaxModifiers.Override, overrideMethod.Modifiers);
        Assert.NotNull(overrideMethod.Body);

        var constructor = Assert.IsType<ConstructorDeclarationSyntax>(declaration.Members[4]);
        Assert.Equal(SyntaxKind.Constructor, constructor.Kind);
        var parameter = Assert.Single(constructor.Parameters);
        Assert.Equal(SyntaxModifiers.Private | SyntaxModifiers.Readonly, parameter.Modifiers);
        Assert.Equal("value", parameter.Name.Value);
        var superCall = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(constructor.Body!.Statements)).Expression);
        Assert.IsType<SuperExpressionSyntax>(superCall.Expression);

        var getter = Assert.IsType<GetAccessorDeclarationSyntax>(declaration.Members[5]);
        Assert.Equal("current", getter.Name.Value);
        Assert.NotNull(getter.Body);
        var setter = Assert.IsType<SetAccessorDeclarationSyntax>(declaration.Members[6]);
        Assert.Equal("current", setter.Name.Value);
        Assert.Single(setter.Parameters);

        var iterator = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[7]);
        var computedName = Assert.IsType<ComputedPropertyNameSyntax>(iterator.Name);
        Assert.Equal("Symbol.iterator", computedName.Expression.Text);
        var returnType = Assert.IsType<TypeReferenceSyntax>(iterator.ReturnType);
        Assert.Equal("Iterator", returnType.TypeName.Value);

        var stream = Assert.IsType<MethodDeclarationSyntax>(declaration.Members[8]);
        Assert.True(stream.IsGenerator);
        Assert.Equal(SyntaxModifiers.Async, stream.Modifiers);
        Assert.IsType<ClassStaticBlockDeclarationSyntax>(declaration.Members[9]);
        var index = Assert.IsType<ClassIndexSignatureSyntax>(declaration.Members[10]);
        Assert.Equal("key", index.ParameterName.Value);
        Assert.Equal(SyntaxKind.StringType, index.KeyType.Kind);
        Assert.Equal(SyntaxKind.UnknownType, index.ValueType.Kind);

        var label = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[11]);
        Assert.Equal(SyntaxModifiers.Accessor, label.Modifiers);
        var field = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[12]);
        Assert.Equal(SyntaxModifiers.Declare, field.Modifiers);
        Assert.IsType<SemicolonClassElementSyntax>(declaration.Members[13]);

        var implementationStatement = Assert.IsType<VariableStatementSyntax>(file.Statements[1]);
        var classExpression = Assert.IsType<ClassExpressionSyntax>(implementationStatement.DeclarationList.Declarations[0].Initializer);
        Assert.Null(classExpression.Name);
        var expressionMethod = Assert.IsType<MethodDeclarationSyntax>(Assert.Single(classExpression.Members));
        Assert.Equal("method", expressionMethod.Name.Value);
        Assert.Equal(SyntaxModifiers.Async, expressionMethod.Modifiers);
        Assert.Equal("U", Assert.Single(expressionMethod.TypeParameters).Name.Value);
    }

    [Fact]
    public void ParsesEnumsNamespacesModulesAndAmbientDeclarations()
    {
        const string text =
            "export const enum Direction { Up, Down = 2, \"Left\" = -1, }\n" +
            "declare enum Ambient { A = 1, }\n" +
            "declare namespace NS.Inner {\n" +
            "  export interface Thing { value: string; }\n" +
            "  export enum E { A }\n" +
            "}\n" +
            "declare module \"pkg\" {\n" +
            "  export type X = string;\n" +
            "  export function f(): void;\n" +
            "}\n" +
            "declare global { interface Window { x: number; } }\n" +
            "declare module \"side-effect\";\n" +
            "module Legacy { export const x: number; }\n" +
            "namespace A.B.C { const y = 1; }";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var direction = Assert.IsType<EnumDeclarationSyntax>(file.Statements[0]);
        Assert.Equal(SyntaxModifiers.Export | SyntaxModifiers.Const, direction.Modifiers);
        Assert.Equal("Direction", direction.Name.Value);
        Assert.Equal(3, direction.Members.Count);
        Assert.Equal("Up", direction.Members[0].Name.Value);
        Assert.Null(direction.Members[0].Initializer);
        Assert.Equal("Down", direction.Members[1].Name.Value);
        Assert.Equal("2", direction.Members[1].Initializer!.Text);
        var left = Assert.IsType<LiteralNameSyntax>(direction.Members[2].Name);
        Assert.Equal(SyntaxKind.StringLiteral, left.Kind);
        Assert.Equal("-1", direction.Members[2].Initializer!.Text);

        var ambient = Assert.IsType<EnumDeclarationSyntax>(file.Statements[1]);
        Assert.Equal(SyntaxModifiers.Declare, ambient.Modifiers);

        var ns = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[2]);
        Assert.Equal(SyntaxKind.NamespaceKeyword, ns.Keyword);
        Assert.Equal(SyntaxModifiers.Declare, ns.Modifiers);
        Assert.Equal("NS", ns.NameText);
        var inner = Assert.IsType<ModuleDeclarationSyntax>(ns.Body);
        Assert.Equal("Inner", inner.NameText);
        Assert.Equal(SyntaxModifiers.Export, inner.Modifiers);
        var innerBlock = Assert.IsType<ModuleBlockSyntax>(inner.Body);
        Assert.IsType<InterfaceDeclarationSyntax>(innerBlock.Statements[0]);
        Assert.IsType<EnumDeclarationSyntax>(innerBlock.Statements[1]);

        var externalModule = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[3]);
        Assert.Equal(SyntaxKind.ModuleKeyword, externalModule.Keyword);
        Assert.IsType<LiteralExpressionSyntax>(externalModule.Name);
        var externalBlock = Assert.IsType<ModuleBlockSyntax>(externalModule.Body);
        Assert.Equal(2, externalBlock.Statements.Count);
        var externalFunction = Assert.IsType<FunctionDeclarationSyntax>(externalBlock.Statements[1]);
        Assert.Null(externalFunction.Body);

        var global = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[4]);
        Assert.Equal(SyntaxKind.GlobalKeyword, global.Keyword);
        Assert.Equal("global", global.NameText);
        Assert.IsType<ModuleBlockSyntax>(global.Body);

        var ambientExternal = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[5]);
        Assert.Null(ambientExternal.Body);
        Assert.IsType<LiteralExpressionSyntax>(ambientExternal.Name);

        var legacy = Assert.IsType<ModuleDeclarationSyntax>(file.Statements[6]);
        Assert.Equal(SyntaxKind.ModuleKeyword, legacy.Keyword);
        Assert.IsType<ModuleBlockSyntax>(legacy.Body);

        SyntaxNode? deepest = file.Statements[7];
        var names = new List<string>();
        while (deepest is ModuleDeclarationSyntax module)
        {
            names.Add(module.NameText);
            deepest = module.Body;
        }

        Assert.Equal(["A", "B", "C"], names);
        Assert.IsType<ModuleBlockSyntax>(deepest);
    }

    [Fact]
    public void ParsesImportExportVariantsImportEqualsAndImportAttributes()
    {
        const string text =
            "import \"side-effect\";\n" +
            "import def, * as ns from \"pkg\" with { type: \"json\" };\n" +
            "import type { Foo, type Bar as Baz, default as D } from \"types\";\n" +
            "import type * as T from \"types\";\n" +
            "import type from \"default-type\";\n" +
            "import type TypeDefault from \"types\";\n" +
            "import legacy = require(\"legacy\");\n" +
            "import type Alias = NS.Thing;\n" +
            "export import re = require(\"re\");\n" +
            "export type { Foo as PublicFoo, type Bar } from \"types\" with { t: \"x\" };\n" +
            "export * as ns from \"pkg\" assert { type: \"json\" };\n" +
            "export { local as \"external\" };\n" +
            "export as namespace Global;\n" +
            "export = legacy;\n" +
            "export default class {}";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.True(file.IsExternalModule);
        Assert.True(file.HasAnyExport);
        Assert.Equal(15, file.Statements.Count);

        var sideEffect = Assert.IsType<ImportDeclarationSyntax>(file.Statements[0]);
        Assert.Equal("\"side-effect\"", sideEffect.ModuleSpecifier);
        Assert.Null(sideEffect.DefaultImport);

        var combined = Assert.IsType<ImportDeclarationSyntax>(file.Statements[1]);
        Assert.Equal("def", combined.DefaultImport!.Value);
        Assert.Equal("ns", combined.NamespaceImport!.Value);
        var withAttributes = Assert.IsType<ImportAttributesSyntax>(combined.ImportAttributes);
        Assert.Equal(SyntaxKind.WithKeyword, withAttributes.Keyword);
        var withAttribute = Assert.Single(withAttributes.Attributes);
        Assert.Equal("type", withAttribute.Name.Value);
        Assert.Equal("\"json\"", withAttribute.Value.Text);

        var typeNamed = Assert.IsType<ImportDeclarationSyntax>(file.Statements[2]);
        Assert.True(typeNamed.IsTypeOnly);
        Assert.Equal(3, typeNamed.NamedImports.Count);
        Assert.False(typeNamed.NamedImports[0].IsTypeOnly);
        Assert.Equal("Foo", typeNamed.NamedImports[0].ImportedName.Value);
        Assert.True(typeNamed.NamedImports[1].IsTypeOnly);
        Assert.Equal("Bar", typeNamed.NamedImports[1].ImportedName.Value);
        Assert.Equal("Baz", typeNamed.NamedImports[1].LocalName.Value);
        Assert.Equal("default", typeNamed.NamedImports[2].ImportedName.Value);
        Assert.Equal("D", typeNamed.NamedImports[2].LocalName.Value);

        var typeNamespace = Assert.IsType<ImportDeclarationSyntax>(file.Statements[3]);
        Assert.True(typeNamespace.IsTypeOnly);
        Assert.Equal("T", typeNamespace.NamespaceImport!.Value);

        var defaultNamedType = Assert.IsType<ImportDeclarationSyntax>(file.Statements[4]);
        Assert.False(defaultNamedType.IsTypeOnly);
        Assert.Equal("type", defaultNamedType.DefaultImport!.Value);

        var typeOnlyDefault = Assert.IsType<ImportDeclarationSyntax>(file.Statements[5]);
        Assert.True(typeOnlyDefault.IsTypeOnly);
        Assert.Equal("TypeDefault", typeOnlyDefault.DefaultImport!.Value);

        var legacy = Assert.IsType<ImportEqualsDeclarationSyntax>(file.Statements[6]);
        Assert.False(legacy.IsTypeOnly);
        Assert.Equal("legacy", legacy.Name.Value);
        var requireCall = Assert.IsType<ExternalModuleReferenceSyntax>(legacy.ModuleReference);
        Assert.Equal("\"legacy\"", requireCall.Expression.Text);

        var typeAliasImport = Assert.IsType<ImportEqualsDeclarationSyntax>(file.Statements[7]);
        Assert.True(typeAliasImport.IsTypeOnly);
        Assert.Equal("NS.Thing", Assert.IsType<QualifiedNameSyntax>(typeAliasImport.ModuleReference).Value);

        var exportedImport = Assert.IsType<ImportEqualsDeclarationSyntax>(file.Statements[8]);
        Assert.Equal(SyntaxModifiers.Export, exportedImport.Modifiers);

        var typeExport = Assert.IsType<ExportDeclarationSyntax>(file.Statements[9]);
        Assert.True(typeExport.IsTypeOnly);
        Assert.Equal(2, typeExport.NamedExports.Count);
        Assert.Equal("Foo", typeExport.NamedExports[0].LocalName.Value);
        Assert.Equal("PublicFoo", typeExport.NamedExports[0].ExportedName.Value);
        Assert.False(typeExport.NamedExports[0].IsTypeOnly);
        Assert.True(typeExport.NamedExports[1].IsTypeOnly);
        Assert.Equal("Bar", typeExport.NamedExports[1].LocalName.Value);
        Assert.Equal(SyntaxKind.WithKeyword, typeExport.ImportAttributes!.Keyword);

        var namespaceExport = Assert.IsType<ExportDeclarationSyntax>(file.Statements[10]);
        Assert.Equal("ns", namespaceExport.NamespaceExport!.Value);
        Assert.Equal(SyntaxKind.AssertKeyword, namespaceExport.ImportAttributes!.Keyword);

        var stringExport = Assert.IsType<ExportDeclarationSyntax>(file.Statements[11]);
        var stringSpecifier = Assert.Single(stringExport.NamedExports);
        Assert.Equal("local", stringSpecifier.LocalName.Value);
        Assert.Equal("\"external\"", stringSpecifier.ExportedName.Value);

        var globalExport = Assert.IsType<NamespaceExportDeclarationSyntax>(file.Statements[12]);
        Assert.Equal("Global", globalExport.Name.Value);

        var exportEquals = Assert.IsType<ExportAssignmentSyntax>(file.Statements[13]);
        Assert.True(exportEquals.IsExportEquals);
        Assert.Equal("legacy", exportEquals.Expression.Text);

        var defaultClass = Assert.IsType<ClassDeclarationSyntax>(file.Statements[14]);
        Assert.Equal(SyntaxModifiers.Export | SyntaxModifiers.Default, defaultClass.Modifiers);
        Assert.Null(defaultClass.Name);
        Assert.Empty(defaultClass.Members);
    }

    [Fact]
    public void DisambiguatesTypeKeywordInImportAndExportSpecifiersLikeUpstream()
    {
        const string text =
            "import { type as Foo } from \"m\";\n" +
            "import { type as as } from \"m\";\n" +
            "import { type as as as } from \"m\";\n" +
            "export { type as } from \"m\";\n" +
            "export { type as as as } from \"m\";";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var firstImport = Assert.Single(Assert.IsType<ImportDeclarationSyntax>(file.Statements[0]).NamedImports);
        Assert.False(firstImport.IsTypeOnly);
        Assert.Equal("type", firstImport.ImportedName.Value);
        Assert.Equal("Foo", firstImport.LocalName.Value);
        var secondImport = Assert.Single(Assert.IsType<ImportDeclarationSyntax>(file.Statements[1]).NamedImports);
        Assert.False(secondImport.IsTypeOnly);
        Assert.Equal("type", secondImport.ImportedName.Value);
        Assert.Equal("as", secondImport.LocalName.Value);
        var thirdImport = Assert.Single(Assert.IsType<ImportDeclarationSyntax>(file.Statements[2]).NamedImports);
        Assert.True(thirdImport.IsTypeOnly);
        Assert.Equal("as", thirdImport.ImportedName.Value);
        Assert.Equal("as", thirdImport.LocalName.Value);

        var firstExport = Assert.Single(Assert.IsType<ExportDeclarationSyntax>(file.Statements[3]).NamedExports);
        Assert.True(firstExport.IsTypeOnly);
        Assert.Equal("as", firstExport.LocalName.Value);
        Assert.Equal("as", firstExport.ExportedName.Value);
        var secondExport = Assert.Single(Assert.IsType<ExportDeclarationSyntax>(file.Statements[4]).NamedExports);
        Assert.True(secondExport.IsTypeOnly);
        Assert.Equal("as", secondExport.LocalName.Value);
        Assert.Equal("as", secondExport.ExportedName.Value);
    }
}
