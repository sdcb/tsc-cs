using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

internal sealed class ModuleGraph
{
    private static readonly string[] TypeScriptReferenceExtensions =
        [".ts", ".tsx", ".d.ts", ".cts", ".d.cts", ".mts", ".d.mts"];
    private static readonly string[] JavaScriptReferenceExtensions =
        [".ts", ".tsx", ".d.ts", ".js", ".jsx", ".cts", ".d.cts", ".cjs", ".mts", ".d.mts", ".mjs"];

    private static readonly Regex ReferencePathPattern = new(
        "^///\\s*<reference\\s+path\\s*=\\s*(['\"])(?<path>[^'\"]+)\\1\\s*/>",
        RegexOptions.CultureInvariant);

    private static readonly Regex ReferenceLibPattern = new(
        "^///\\s*<reference\\s+lib\\s*=\\s*(['\"])(?<lib>[^'\"]+)\\1[^>]*/>",
        RegexOptions.CultureInvariant);

    // Build scans each module's directives once; cache the per-module reference-lib matches so
    // GetReferencedLibraries can reuse them without decoding and rescanning every source file.
    internal readonly record struct LibraryReferenceDirective(string Name, TextSpan Span);

    private static readonly ConditionalWeakTable<SourceModule, LibraryReferenceDirective[]> ReferencedLibraries = new();

    private ModuleGraph(ModuleLinkContext context)
    {
        Context = context;
    }

    public ModuleLinkContext Context { get; }

    public IReadOnlyList<SourceModule> Modules => Context.Modules;

    public static ModuleGraph Build(CompilerProject project, ModuleResolver resolver)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var expectedModuleCount = Math.Max(16, project.SourceFiles.Count * 2);
        var modules = new Dictionary<string, SourceModule>(expectedModuleCount, comparer);
        var orderedModules = new List<SourceModule>(expectedModuleCount);
        var queued = new HashSet<string>(expectedModuleCount, comparer);
        var queue = new Queue<string>(project.SourceFiles.Count);
        var noResolve = project.Options.NoResolve;
        var experimentalDecorators = project.Options.EffectiveExperimentalDecorators;
        DiagnosticBag? referencePathDiagnostics = null;

        var initialPaths = new List<string>(project.SourceFiles.Count);
        foreach (var sourceFile in project.SourceFiles)
        {
            var fullPath = PathUtilities.GetFullPath(sourceFile);
            if (queued.Add(fullPath))
            {
                initialPaths.Add(fullPath);
            }
        }

        // All project roots are known before dependency discovery, so their file reads and
        // parses can run in parallel while preserving the original root order in the graph.
        var initialModules = new SourceModule?[initialPaths.Count];
        if (initialPaths.Count > 1 && Environment.ProcessorCount > 1)
        {
            var errors = new Exception?[initialPaths.Count];
            Parallel.For(
                0,
                initialPaths.Count,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, initialPaths.Count) },
                index =>
                {
                    try
                    {
                        initialModules[index] = ParseModule(
                            initialPaths[index],
                            resolver,
                            project.TypeDirectiveFiles.Contains(initialPaths[index]),
                            experimentalDecorators);
                    }
                    catch (Exception exception)
                    {
                        errors[index] = exception;
                    }
                });
            foreach (var error in errors)
            {
                if (error is not null)
                {
                    ExceptionDispatchInfo.Capture(error).Throw();
                }
            }
        }
        else
        {
            for (var index = 0; index < initialPaths.Count; index++)
            {
                initialModules[index] = ParseModule(
                    initialPaths[index],
                    resolver,
                    project.TypeDirectiveFiles.Contains(initialPaths[index]),
                    experimentalDecorators);
            }
        }

        foreach (var initialModule in initialModules)
        {
            var module = initialModule!;
            modules[module.FilePath] = module;
            orderedModules.Add(module);
            ProcessModule(module, queue, queued, resolver, project.Options, noResolve, project.Options.NoCheck, ref referencePathDiagnostics);
        }

        while (queue.Count > 0)
        {
            var filePath = queue.Dequeue();
            if (modules.ContainsKey(filePath))
            {
                continue;
            }

            var module = ParseModule(filePath, resolver, experimentalDecorators: experimentalDecorators);
            modules[filePath] = module;
            orderedModules.Add(module);
            ProcessModule(module, queue, queued, resolver, project.Options, noResolve, project.Options.NoCheck, ref referencePathDiagnostics);
        }

        if (referencePathDiagnostics is not null)
        {
            // Missing reference-path directives are include diagnostics, not syntax errors.
            // Compilation skips semantic checking for modules with any error in their
            // parse-stage diagnostic bag, so keep these diagnostics on a dedicated generated
            // declaration module while checking the referencing source file normally.
            var syntheticPath = CreateReferenceDiagnosticsPath(project, modules);
            var syntheticSource = SourceText.FromString(string.Empty, syntheticPath);
            var syntheticSyntax = new SourceFileSyntax(syntheticSource, [], isExternalModule: true, hasAnyExport: true);
            var syntheticModule = new SourceModule(
                syntheticPath,
                syntheticSource,
                syntheticSyntax,
                referencePathDiagnostics,
                isGeneratedLibrary: true)
            {
                ImpliedNodeFormat = ModuleFormat.EsModule,
                IsAmbientContext = true,
                IsReferencePathDiagnosticModule = true,
            };
            modules[syntheticPath] = syntheticModule;
            orderedModules.Add(syntheticModule);
            ReferencedLibraries.AddOrUpdate(syntheticModule, Array.Empty<LibraryReferenceDirective>());
        }

        return new ModuleGraph(new ModuleLinkContext(orderedModules, project.Options));
    }

    private static SourceModule ParseModule(
        string filePath,
        ModuleResolver resolver,
        bool isTypeDirectiveFile = false,
        bool experimentalDecorators = false)
    {
        var isJson = filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var diagnostics = new DiagnosticBag();
        SourceText source;
        SourceFileSyntax syntax;
        if (isJson)
        {
            source = SourceText.FromFile(filePath, filePath);
            JsonModuleParser.Parse(source, diagnostics);
            var syntheticSource = SourceText.FromString("export {};\n", filePath);
            syntax = Compiler.ParseSourceFileRobust(syntheticSource, new DiagnosticBag());
        }
        else
        {
            source = SourceText.FromFile(filePath, filePath);
            syntax = Compiler.ParseSourceFileRobust(source, diagnostics, experimentalDecorators);
        }

        return new SourceModule(filePath, source, syntax, diagnostics)
        {
            ImpliedNodeFormat = resolver.GetFileModuleFormat(filePath),
            IsJsonFile = isJson,
            IsTypeDirectiveFile = isTypeDirectiveFile,
        };
    }

    private static void ProcessModule(
        SourceModule module,
        Queue<string> queue,
        HashSet<string> queued,
        ModuleResolver resolver,
        CompilerOptions options,
        bool noResolve,
        bool globalNoCheck,
        ref DiagnosticBag? referencePathDiagnostics)
    {
        if (module.IsJsonFile)
        {
            ReferencedLibraries.AddOrUpdate(module, Array.Empty<LibraryReferenceDirective>());
            return;
        }

        var filePath = module.FilePath;
        var source = module.Source;
        var syntax = module.Syntax;
        if (!noResolve)
        {
            foreach (var directive in EnumerateReferencePathDirectiveSpans(source))
            {
                var directory = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                var resolution = ResolveReferencePath(directory, directive.PathText, options);
                if (resolution.FilePath is null)
                {
                    // Provenance: pinned typescript-go internal/compiler/program.go
                    // GetIncludeProcessorDiagnostics suppresses per-file include diagnostics when
                    // SkipTypeChecking sees @ts-nocheck or --noCheck.
                    if (globalNoCheck || syntax.IsNoCheck)
                    {
                        continue;
                    }

                    ReportIncludeDiagnostic(
                        ref referencePathDiagnostics,
                        module,
                        directive.PathSpan,
                        resolution.Code,
                        resolution.Message);
                    continue;
                }

                var referencedPath = resolution.FilePath;
                if (HasFileExtension(directive.PathText) &&
                    string.Equals(
                        Path.GetFullPath(filePath),
                        Path.GetFullPath(referencedPath),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    if (!globalNoCheck && !syntax.IsNoCheck)
                    {
                        ReportIncludeDiagnostic(
                            ref referencePathDiagnostics,
                            module,
                            directive.PathSpan,
                            1006,
                            DiagnosticMessages.Format(1006));
                    }

                    continue;
                }

                if (queued.Add(referencedPath))
                {
                    queue.Enqueue(referencedPath);
                }
            }
        }

        ReferencedLibraries.AddOrUpdate(
            module,
            ExtractReferencedLibraries(source));

        var mayContainImportReferences = source.Bytes.IndexOf("import"u8) >= 0;
        // Provenance: pinned typescript-go internal/parser/references.go and
        // internal/compiler/filesparser.go schedule all top-level static module references
        // before dynamic import()/require() references, independent of source statement order.
        foreach (var statement in syntax.Statements)
        {
            var rawSpecifier = statement switch
            {
                ImportDeclarationSyntax { HasParseError: false } import => import.ModuleSpecifier,
                ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax { Expression: LiteralExpressionSyntax literal } } => literal.Text,
                ExportDeclarationSyntax { ModuleSpecifier: not null, HasParseError: false } export => export.ModuleSpecifier,
                _ => null,
            };
            if (!string.IsNullOrEmpty(rawSpecifier))
            {
                var specifier = Unquote(rawSpecifier);
                AddEdge(
                    module,
                    statement,
                    rawSpecifier,
                    specifier,
                    FindSpecifierSpan(statement, rawSpecifier),
                    statement is ImportDeclarationSyntax or ImportEqualsDeclarationSyntax,
                    resolver,
                    queue,
                    queued,
                    noResolve);
            }
        }

        if (!mayContainImportReferences)
        {
            return;
        }

        // Import type nodes are type-level dependencies and are not dynamic-import calls.
        // Queue every conditional target selected by an explicit resolution-mode override as
        // well as the containing file's default mode so the checker can link the resolved binder.
        // Provenance: pinned typescript-go internal/parser/references.go and
        // internal/ast/utilities.go ForEachDynamicImportOrRequireCall collect literal
        // import-type specifiers and runtime import() calls from AST nodes in source order.
        var dynamicImports = new List<(CallExpressionSyntax Call, LiteralExpressionSyntax Literal)>();
        foreach (var statement in syntax.Statements)
        {
            // Dynamic imports may appear in any expression position, including nested
            // functions, classes, JSX, and initializers.
            foreach (var call in EnumerateDynamicImportCalls(statement))
            {
                if (TryGetDynamicImportSpecifier(call, out var literal))
                {
                    dynamicImports.Add((call, literal));
                }
            }
        }

        var importTypes = syntax.ImportTypes;
        var importTypeIndex = 0;
        var dynamicIndex = 0;
        while (importTypeIndex < importTypes.Count || dynamicIndex < dynamicImports.Count)
        {
            var nextDynamicPosition = dynamicIndex < dynamicImports.Count
                ? dynamicImports[dynamicIndex].Literal.Span.Start
                : int.MaxValue;
            if (importTypeIndex < importTypes.Count &&
                importTypes[importTypeIndex].Span.Start < nextDynamicPosition)
            {
                var importType = importTypes[importTypeIndex++];
                if (importType.Argument is not LiteralTypeSyntax
                    {
                        Literal: LiteralExpressionSyntax
                        {
                            Kind: SyntaxKind.StringLiteralExpression,
                        } literal,
                    })
                {
                    continue;
                }

                var rawSpecifier = literal.Text;
                var specifier = literal.CookedValue;
                foreach (var mode in new[] { ModuleFormat.None, ModuleFormat.EsModule, ModuleFormat.CommonJs })
                {
                    var resolution = noResolve ? null : resolver.Resolve(filePath, specifier, mode);
                    if (resolution is null)
                    {
                        continue;
                    }

                    module.AddImportTypeReference(new ModuleImportTypeReference(
                        rawSpecifier,
                        specifier,
                        literal.Span,
                        resolution.FilePath));
                    if (queued.Add(resolution.FilePath))
                    {
                        queue.Enqueue(resolution.FilePath);
                    }
                }

                continue;
            }

            var (dynamicCall, dynamicLiteral) = dynamicImports[dynamicIndex++];
            AddEdge(
                module,
                dynamicCall,
                dynamicLiteral.Text,
                dynamicLiteral.CookedValue,
                dynamicLiteral.Span,
                isImport: true,
                resolver,
                queue,
                queued,
                noResolve);
        }
    }

    private static void ReportIncludeDiagnostic(
        ref DiagnosticBag? target,
        SourceModule module,
        TextSpan span,
        int code,
        string message)
    {
        var pending = new DiagnosticBag();
        pending.ReportError(module.Source, span, code, message);
        pending.RemoveSuppressedByComments(
            module.Source,
            module.Syntax.CommentDirectives,
            reportUnused: false,
            consumeExpectErrors: false);
        if (pending.Count == 0)
        {
            return;
        }

        target ??= new DiagnosticBag();
        target.AddRange(pending);
    }

    private static void AddEdge(
        SourceModule module,
        SyntaxNode node,
        string rawSpecifier,
        string specifier,
        TextSpan specifierSpan,
        bool isImport,
        ModuleResolver resolver,
        Queue<string> queue,
        HashSet<string> queued,
        bool noResolve)
    {
        var resolution = noResolve ? null : resolver.Resolve(module.FilePath, specifier);
        module.Edges[node] = new ModuleEdge(
            node,
            rawSpecifier,
            specifier,
            specifierSpan,
            resolution,
            isImport);

        if (resolution is not null && queued.Add(resolution.FilePath))
        {
            queue.Enqueue(resolution.FilePath);
        }
    }

    private static bool TryGetDynamicImportSpecifier(
        CallExpressionSyntax call,
        out LiteralExpressionSyntax literal)
    {
        var callee = call.Expression;
        while (callee is ParenthesizedExpressionSyntax parenthesized)
        {
            callee = parenthesized.Expression;
        }

        var isDynamicImport = callee switch
        {
            IdentifierExpressionSyntax { Value: "import" } => true,
            MetaPropertySyntax { IsDeferredImport: true } => true,
            _ => false,
        };
        if (isDynamicImport &&
            call.Arguments.Count > 0 &&
            call.Arguments[0] is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } candidate)
        {
            literal = candidate;
            return true;
        }

        literal = null!;
        return false;
    }

    private static IEnumerable<CallExpressionSyntax> EnumerateDynamicImportCalls(SyntaxNode root)
    {
        var stack = new Stack<SyntaxNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is CallExpressionSyntax dynamicCall && TryGetDynamicImportSpecifier(dynamicCall, out _))
            {
                yield return dynamicCall;
            }

            switch (node)
            {
                case SourceFileSyntax sourceFile:
                    PushStatements(stack, sourceFile.Statements);
                    break;
                case BlockSyntax block:
                    PushStatements(stack, block.Statements);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration:
                    PushIfNotNull(stack, moduleDeclaration.Body);
                    break;
                case ModuleBlockSyntax moduleBlock:
                    PushStatements(stack, moduleBlock.Statements);
                    break;
                case VariableStatementSyntax variableStatement:
                    stack.Push(variableStatement.DeclarationList);
                    break;
                case VariableDeclarationListSyntax declarationList:
                    PushReverse(stack, declarationList.Declarations);
                    break;
                case VariableDeclarationSyntax declaration:
                    PushIfNotNull(stack, declaration.Initializer);
                    stack.Push(declaration.Name);
                    break;
                case ParameterSyntax parameter:
                    PushIfNotNull(stack, parameter.Initializer);
                    stack.Push(parameter.Name);
                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    PushIfNotNull(stack, functionDeclaration.Body);
                    PushReverse(stack, functionDeclaration.Parameters);
                    break;
                case ExpressionStatementSyntax expressionStatement:
                    stack.Push(expressionStatement.Expression);
                    break;
                case ReturnStatementSyntax returnStatement:
                    PushIfNotNull(stack, returnStatement.Expression);
                    break;
                case IfStatementSyntax ifStatement:
                    PushIfNotNull(stack, ifStatement.ElseStatement);
                    stack.Push(ifStatement.ThenStatement);
                    stack.Push(ifStatement.Condition);
                    break;
                case WhileStatementSyntax whileStatement:
                    stack.Push(whileStatement.Statement);
                    stack.Push(whileStatement.Condition);
                    break;
                case ForStatementSyntax forStatement:
                    stack.Push(forStatement.Statement);
                    PushIfNotNull(stack, forStatement.Incrementor);
                    PushIfNotNull(stack, forStatement.Condition);
                    PushIfNotNull(stack, forStatement.InitializerExpression);
                    PushIfNotNull(stack, forStatement.InitializerDeclaration);
                    break;
                case ForInStatementSyntax forInStatement:
                    stack.Push(forInStatement.Statement);
                    stack.Push(forInStatement.Expression);
                    PushIfNotNull(stack, forInStatement.InitializerExpression);
                    PushIfNotNull(stack, forInStatement.InitializerDeclaration);
                    break;
                case ForOfStatementSyntax forOfStatement:
                    stack.Push(forOfStatement.Statement);
                    stack.Push(forOfStatement.Expression);
                    PushIfNotNull(stack, forOfStatement.InitializerExpression);
                    PushIfNotNull(stack, forOfStatement.InitializerDeclaration);
                    break;
                case DoStatementSyntax doStatement:
                    stack.Push(doStatement.Condition);
                    stack.Push(doStatement.Statement);
                    break;
                case ThrowStatementSyntax throwStatement:
                    stack.Push(throwStatement.Expression);
                    break;
                case LabeledStatementSyntax labeledStatement:
                    stack.Push(labeledStatement.Statement);
                    break;
                case WithStatementSyntax withStatement:
                    stack.Push(withStatement.Statement);
                    stack.Push(withStatement.Expression);
                    break;
                case SwitchStatementSyntax switchStatement:
                    stack.Push(switchStatement.CaseBlock);
                    stack.Push(switchStatement.Expression);
                    break;
                case CaseBlockSyntax caseBlock:
                    PushReverse(stack, caseBlock.Clauses);
                    break;
                case CaseClauseSyntax caseClause:
                    PushStatements(stack, caseClause.Statements);
                    stack.Push(caseClause.Expression);
                    break;
                case DefaultClauseSyntax defaultClause:
                    PushStatements(stack, defaultClause.Statements);
                    break;
                case TryStatementSyntax tryStatement:
                    PushIfNotNull(stack, tryStatement.FinallyBlock);
                    PushIfNotNull(stack, tryStatement.CatchClause);
                    stack.Push(tryStatement.TryBlock);
                    break;
                case CatchClauseSyntax catchClause:
                    stack.Push(catchClause.Block);
                    PushIfNotNull(stack, catchClause.VariableDeclaration);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    PushReverse(stack, enumDeclaration.Members);
                    break;
                case EnumMemberSyntax enumMember:
                    PushIfNotNull(stack, enumMember.Initializer);
                    break;
                case ExportAssignmentSyntax exportAssignment:
                    stack.Push(exportAssignment.Expression);
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    stack.Push(importEquals.ModuleReference);
                    break;
                case ExternalModuleReferenceSyntax externalModuleReference:
                    stack.Push(externalModuleReference.Expression);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    PushReverse(stack, classDeclaration.Members);
                    PushReverse(stack, classDeclaration.HeritageClauses);
                    break;
                case ClassExpressionSyntax classExpression:
                    PushReverse(stack, classExpression.Members);
                    PushReverse(stack, classExpression.HeritageClauses);
                    break;
                case HeritageClauseSyntax heritageClause:
                    PushReverse(stack, heritageClause.Types);
                    break;
                case ExpressionWithTypeArgumentsSyntax expressionWithTypeArguments:
                    stack.Push(expressionWithTypeArguments.Expression);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    stack.Push(staticBlock.Body);
                    break;
                case ConstructorDeclarationSyntax constructorDeclaration:
                    PushIfNotNull(stack, constructorDeclaration.Body);
                    PushReverse(stack, constructorDeclaration.Parameters);
                    break;
                case PropertyDeclarationSyntax propertyDeclaration:
                    PushIfNotNull(stack, propertyDeclaration.Initializer);
                    stack.Push(propertyDeclaration.Name);
                    break;
                case MethodDeclarationSyntax methodDeclaration:
                    PushIfNotNull(stack, methodDeclaration.Body);
                    PushReverse(stack, methodDeclaration.Parameters);
                    stack.Push(methodDeclaration.Name);
                    break;
                case GetAccessorDeclarationSyntax getAccessor:
                    PushIfNotNull(stack, getAccessor.Body);
                    PushReverse(stack, getAccessor.Parameters);
                    stack.Push(getAccessor.Name);
                    break;
                case SetAccessorDeclarationSyntax setAccessor:
                    PushIfNotNull(stack, setAccessor.Body);
                    PushReverse(stack, setAccessor.Parameters);
                    stack.Push(setAccessor.Name);
                    break;
                case ComputedPropertyNameSyntax computedPropertyName:
                    stack.Push(computedPropertyName.Expression);
                    break;
                case ObjectBindingPatternSyntax objectBindingPattern:
                    PushReverse(stack, objectBindingPattern.Elements);
                    break;
                case ArrayBindingPatternSyntax arrayBindingPattern:
                    PushReverse(stack, arrayBindingPattern.Elements);
                    break;
                case BindingElementSyntax bindingElement:
                    PushIfNotNull(stack, bindingElement.Initializer);
                    stack.Push(bindingElement.Name);
                    PushIfNotNull(stack, bindingElement.PropertyName);
                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    PushReverse(stack, objectLiteral.Properties);
                    break;
                case PropertyAssignmentSyntax propertyAssignment:
                    stack.Push(propertyAssignment.Initializer);
                    stack.Push(propertyAssignment.Name);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthandProperty:
                    PushIfNotNull(stack, shorthandProperty.Initializer);
                    stack.Push(shorthandProperty.Name);
                    break;
                case SpreadAssignmentSyntax spreadAssignment:
                    stack.Push(spreadAssignment.Expression);
                    break;
                case SpreadElementSyntax spreadElement:
                    stack.Push(spreadElement.Expression);
                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    PushReverse(stack, arrayLiteral.Elements);
                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    stack.Push(parenthesized.Expression);
                    break;
                case PrefixUnaryExpressionSyntax prefixUnary:
                    stack.Push(prefixUnary.Operand);
                    break;
                case PostfixUnaryExpressionSyntax postfixUnary:
                    stack.Push(postfixUnary.Operand);
                    break;
                case BinaryExpressionSyntax binary:
                    stack.Push(binary.Right);
                    stack.Push(binary.Left);
                    break;
                case ConditionalExpressionSyntax conditional:
                    stack.Push(conditional.WhenFalse);
                    stack.Push(conditional.WhenTrue);
                    stack.Push(conditional.Condition);
                    break;
                case CallExpressionSyntax call:
                    PushReverse(stack, call.Arguments);
                    stack.Push(call.Expression);
                    break;
                case NewExpressionSyntax newExpression:
                    PushReverse(stack, newExpression.Arguments);
                    stack.Push(newExpression.Expression);
                    break;
                case PropertyAccessExpressionSyntax propertyAccess:
                    stack.Push(propertyAccess.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    stack.Push(elementAccess.ArgumentExpression);
                    stack.Push(elementAccess.Expression);
                    break;
                case AssignmentExpressionSyntax assignment:
                    stack.Push(assignment.Right);
                    stack.Push(assignment.Left);
                    break;
                case TemplateExpressionSyntax template:
                    PushReverse(stack, template.Spans);
                    break;
                case TemplateSpanSyntax templateSpan:
                    stack.Push(templateSpan.Expression);
                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    stack.Push(taggedTemplate.Template);
                    stack.Push(taggedTemplate.Tag);
                    break;
                case ArrowFunctionSyntax arrow:
                    stack.Push(arrow.Body);
                    PushReverse(stack, arrow.Parameters);
                    break;
                case AsExpressionSyntax asExpression:
                    stack.Push(asExpression.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    stack.Push(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    stack.Push(instantiation.Expression);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    stack.Push(typeAssertion.Expression);
                    break;
                case YieldExpressionSyntax yieldExpression:
                    PushIfNotNull(stack, yieldExpression.Expression);
                    break;
                case FunctionExpressionSyntax functionExpression:
                    stack.Push(functionExpression.Declaration);
                    break;
                case JsxElementSyntax jsxElement:
                    stack.Push(jsxElement.ClosingElement);
                    PushReverse(stack, jsxElement.Children);
                    stack.Push(jsxElement.OpeningElement);
                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosing:
                    stack.Push(jsxSelfClosing.Attributes);
                    stack.Push(jsxSelfClosing.TagName);
                    break;
                case JsxFragmentSyntax jsxFragment:
                    PushReverse(stack, jsxFragment.Children);
                    break;
                case JsxOpeningElementSyntax jsxOpening:
                    stack.Push(jsxOpening.Attributes);
                    stack.Push(jsxOpening.TagName);
                    break;
                case JsxClosingElementSyntax jsxClosing:
                    stack.Push(jsxClosing.TagName);
                    break;
                case JsxAttributesSyntax jsxAttributes:
                    PushReverse(stack, jsxAttributes.Properties);
                    break;
                case JsxAttributeSyntax jsxAttribute:
                    PushIfNotNull(stack, jsxAttribute.Initializer);
                    stack.Push(jsxAttribute.Name);
                    break;
                case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                    stack.Push(jsxSpreadAttribute.Expression);
                    break;
                case JsxExpressionSyntax jsxExpression:
                    PushIfNotNull(stack, jsxExpression.Expression);
                    break;
            }

            if (node.HasDecorators)
            {
                for (var i = node.Decorators.Count - 1; i >= 0; i--)
                {
                    stack.Push(node.Decorators[i].Expression);
                }
            }
        }
    }

    private static void PushStatements(Stack<SyntaxNode> stack, IReadOnlyList<StatementSyntax> statements)
    {
        for (var i = statements.Count - 1; i >= 0; i--)
        {
            stack.Push(statements[i]);
        }
    }

    private static void PushReverse<T>(Stack<SyntaxNode> stack, IReadOnlyList<T> nodes)
        where T : SyntaxNode
    {
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            stack.Push(nodes[i]);
        }
    }

    private static void PushIfNotNull(Stack<SyntaxNode> stack, SyntaxNode? node)
    {
        if (node is not null)
        {
            stack.Push(node);
        }
    }

    private static string CreateReferenceDiagnosticsPath(CompilerProject project, Dictionary<string, SourceModule> modules)
    {
        var basePath = project.ConfigPath.Length > 0
            ? project.ConfigPath + "::reference-directives"
            : Path.Combine(project.Directory, "::reference-directives");
        var candidate = basePath;
        var suffix = 1;
        while (modules.ContainsKey(candidate))
        {
            candidate = basePath + ":" + suffix++;
        }

        return candidate;
    }

    internal static TextSpan FindSpecifierSpan(StatementSyntax statement, string rawSpecifier)
    {
        // SourceText spans and scanner tokens are UTF-8 byte offsets. Search the raw statement
        // bytes instead of mixing decoded UTF-16 string indices into a byte-based TextSpan.
        var needle = Encoding.UTF8.GetBytes(rawSpecifier);
        var relativeOffset = statement.Source.Slice(statement.Span).LastIndexOf(needle);
        return relativeOffset >= 0
            ? new TextSpan(statement.Span.Start + relativeOffset, needle.Length)
            : statement.Span;
    }

    internal static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '\'' || value[0] == '"') && value[^1] == value[0]
            ? value[1..^1]
            : value;

    internal static IEnumerable<string> EnumerateReferencePathDirectives(SourceText source)
    {
        foreach (var directive in EnumerateReferencePathDirectiveSpans(source))
        {
            yield return directive.PathText;
        }
    }

    internal readonly record struct ReferencePathDirective(string PathText, TextSpan PathSpan);

    internal static IEnumerable<ReferencePathDirective> EnumerateReferencePathDirectiveSpans(SourceText source)
    {
        foreach (var comment in GetLeadingReferenceComments(source))
        {
            var match = ReferencePathPattern.Match(comment.Text);
            if (!match.Success)
            {
                continue;
            }

            var pathGroup = match.Groups["path"];
            var utf16Start = comment.Utf16Start + pathGroup.Index;
            var utf16End = utf16Start + pathGroup.Length;
            var start = source.Utf16OffsetToUtf8Offset(utf16Start);
            var end = source.Utf16OffsetToUtf8Offset(utf16End);
            yield return new ReferencePathDirective(pathGroup.Value, new TextSpan(start, end - start));
        }
    }

    internal readonly record struct ReferencePathResolution(string? FilePath, int Code, string Message);

    internal static ReferencePathResolution ResolveReferencePath(
        string directory,
        string pathText,
        CompilerOptions options)
    {
        // Provenance: pinned typescript-go internal/compiler/fileloader.go
        // getSourceFileFromReference. Supported extensions depend on allowJs; extensionless
        // references probe the first supported extension group and otherwise report TS6231.
        var displayPath = pathText.Replace('\\', '/');
        var referencedPath = Path.GetFullPath(Path.Combine(
            directory,
            pathText.Replace('/', Path.DirectorySeparatorChar)));
        var supported = options.AllowJs
            ? JavaScriptReferenceExtensions
            : TypeScriptReferenceExtensions;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (HasFileExtension(referencedPath))
        {
            var supportedWithJson = options.EffectiveResolveJsonModule &&
                referencedPath.EndsWith(".json", comparison);
            if (!supportedWithJson &&
                !supported.Any(extension => referencedPath.EndsWith(extension, comparison)))
            {
                if (IsJavaScriptFileExtension(referencedPath, comparison))
                {
                    return new ReferencePathResolution(
                        null,
                        6504,
                        DiagnosticMessages.Format(6504, displayPath));
                }

                return new ReferencePathResolution(
                    null,
                    6054,
                    DiagnosticMessages.Format(6054, displayPath, FormatExtensionList(supported)));
            }

            return File.Exists(referencedPath)
                ? new ReferencePathResolution(referencedPath, 0, string.Empty)
                : new ReferencePathResolution(null, 6053, DiagnosticMessages.Format(6053, displayPath));
        }

        var firstGroup = options.AllowJs
            ? new[] { ".ts", ".tsx", ".d.ts", ".js", ".jsx" }
            : new[] { ".ts", ".tsx", ".d.ts" };
        foreach (var extension in firstGroup)
        {
            var candidate = referencedPath + extension;
            if (File.Exists(candidate))
            {
                return new ReferencePathResolution(candidate, 0, string.Empty);
            }
        }

        return new ReferencePathResolution(
            null,
            6231,
            DiagnosticMessages.Format(6231, displayPath, FormatExtensionList(supported)));
    }

    private static bool HasFileExtension(string path)
    {
        var slash = path.LastIndexOfAny(['/', '\\']);
        var baseName = slash >= 0 ? path[(slash + 1)..] : path;
        return baseName.Contains('.');
    }

    private static bool IsJavaScriptFileExtension(string path, StringComparison comparison) =>
        path.EndsWith(".js", comparison) ||
        path.EndsWith(".jsx", comparison) ||
        path.EndsWith(".cjs", comparison) ||
        path.EndsWith(".mjs", comparison);

    private static string FormatExtensionList(IReadOnlyList<string> extensions) =>
        "'" + string.Join("', '", extensions) + "'";

    internal static IReadOnlyList<string> GetReferencedLibraries(IEnumerable<SourceModule> modules)
    {
        var libraries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in modules)
        {
            foreach (var directive in GetReferencedLibraryDirectives(module))
            {
                if (!string.IsNullOrWhiteSpace(directive.Name) && seen.Add(directive.Name))
                {
                    libraries.Add(directive.Name);
                }
            }
        }

        return libraries;
    }

    internal static IReadOnlyList<LibraryReferenceDirective> GetReferencedLibraryDirectives(SourceModule module)
    {
        if (!ReferencedLibraries.TryGetValue(module, out var directives))
        {
            directives = ScanReferencedLibraries(module.Source);
            ReferencedLibraries.AddOrUpdate(module, directives);
        }

        return directives;
    }

    private static LibraryReferenceDirective[] ScanReferencedLibraries(SourceText source)
    {
        return ExtractReferencedLibraries(source);
    }

    private static LibraryReferenceDirective[] ExtractReferencedLibraries(SourceText source)
    {
        List<LibraryReferenceDirective>? libraries = null;
        foreach (var comment in GetLeadingReferenceComments(source))
        {
            var match = ReferenceLibPattern.Match(comment.Text);
            if (!match.Success)
            {
                continue;
            }

            var group = match.Groups["lib"];
            var utf16Start = comment.Utf16Start + group.Index;
            var start = source.Utf16OffsetToUtf8Offset(utf16Start);
            var end = source.Utf16OffsetToUtf8Offset(utf16Start + group.Length);
            libraries ??= [];
            libraries.Add(new LibraryReferenceDirective(group.Value, new TextSpan(start, end - start)));
        }

        return libraries is null ? Array.Empty<LibraryReferenceDirective>() : libraries.ToArray();
    }

    private readonly record struct LeadingReferenceComment(int Utf16Start, string Text);

    private static LeadingReferenceComment[] GetLeadingReferenceComments(SourceText source)
    {
        // Provenance: pinned typescript-go internal/parser/parser.go getCommentPragmas.
        // Only leading comment trivia participates; block comments are skipped wholesale and
        // '///' sequences inside them are never pragmas.
        var bytes = source.Bytes;
        List<LeadingReferenceComment>? comments = null;
        var position = 0;
        if (bytes.Length >= 2 && bytes[0] == (byte)'#' && bytes[1] == (byte)'!')
        {
            position = SkipToLineEnd(bytes, 2);
        }

        while (position < bytes.Length)
        {
            var current = bytes[position];
            if (current is (byte)' ' or (byte)'\t' or (byte)'\v' or (byte)'\f' or (byte)'\r' or (byte)'\n')
            {
                position++;
                continue;
            }

            if (current >= 0x80)
            {
                var status = Rune.DecodeFromUtf8(bytes[position..], out var rune, out var consumed);
                if (status == OperationStatus.Done && (rune.Value == 0xFEFF || Rune.IsWhiteSpace(rune)))
                {
                    position += consumed;
                    continue;
                }

                break;
            }

            if (current != (byte)'/' || position + 1 >= bytes.Length)
            {
                break;
            }

            var next = bytes[position + 1];
            if (next == (byte)'/')
            {
                var lineStart = position;
                position = SkipToLineEnd(bytes, position + 2);
                var line = bytes[lineStart..position];
                if (line.StartsWith("///"u8) && line.IndexOf("<reference"u8) >= 0)
                {
                    (comments ??= []).Add(new LeadingReferenceComment(
                        source.Utf8OffsetToUtf16Offset(lineStart),
                        Encoding.UTF8.GetString(line)));
                }

                continue;
            }

            if (next == (byte)'*')
            {
                position += 2;
                var close = bytes[position..].IndexOf("*/"u8);
                if (close < 0)
                {
                    break;
                }

                position += close + 2;
                continue;
            }

            break;
        }

        return comments is null ? Array.Empty<LeadingReferenceComment>() : comments.ToArray();
    }

    private static int SkipToLineEnd(ReadOnlySpan<byte> bytes, int position)
    {
        while (position < bytes.Length && bytes[position] != (byte)'\r' && bytes[position] != (byte)'\n')
        {
            position++;
        }

        return position;
    }
}
