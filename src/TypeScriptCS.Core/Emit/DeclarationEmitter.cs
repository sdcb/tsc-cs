using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private readonly CodeWriter _writer = new();
    private readonly TypePrinter _typePrinter;
    private readonly DeclaredTypePrinter _declaredTypePrinter;
    private SourceFileSyntax _sourceFile = null!;
    private SourceMapBuilder? _sourceMap;
    private int _sourceIndex;

    private readonly Dictionary<string, List<IndexedDeclaration>> _declarationsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImportBinding> _importBindingsByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _exportedNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _localExportNames = new(StringComparer.Ordinal);
    private readonly HashSet<StatementSyntax> _selectedStatements = [];
    private readonly HashSet<string> _usedImportLocals = new(StringComparer.Ordinal);
    private readonly Dictionary<FunctionDeclarationSyntax, DeclaredType> _functionReturnCache = [];
    private readonly Dictionary<string, DeclaredType> _functionReturnByNameCache = new(StringComparer.Ordinal);
    private readonly Dictionary<ClassDeclarationSyntax, Dictionary<string, DeclaredType>> _classPropertyTypeCache = [];
    private readonly Dictionary<string, DeclaredType> _topLevelTypes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _inferringTopLevel = new(StringComparer.Ordinal);
    private bool _sawNonExportedDeclaration;
    private bool _hasExternalModuleIndicator;
    private bool _hasExplicitModuleMarker;

    private sealed record IndexedDeclaration(string Name, StatementSyntax Statement, VariableDeclarationSyntax? VariableDeclaration = null);

    private sealed record ImportBinding(ImportDeclarationSyntax Import, string LocalName);

    public DeclarationEmitter()
    {
        _typePrinter = new TypePrinter(_writer, EnterNode, ExitNode);
        _declaredTypePrinter = new DeclaredTypePrinter(_writer, _typePrinter);
    }

    public string Emit(SourceFileSyntax sourceFile)
    {
        _sourceFile = sourceFile;
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        if (!sourceFile.IsExternalModule)
        {
            EmitScriptStatements(sourceFile.Statements);
            return _writer.ToString();
        }

        EmitExternalModule(sourceFile);
        return _writer.ToString();
    }

    public DeclarationEmitResult EmitWithSourceMap(
        SourceFileSyntax sourceFile,
        string generatedFileName,
        string sourceFileNameInMap,
        string? sourceContent = null,
        bool includeSourcesContent = false)
    {
        _sourceMap = new SourceMapBuilder();
        _sourceIndex = _sourceMap.AddSource(sourceFileNameInMap, includeSourcesContent ? sourceContent : null);
        var declaration = Emit(sourceFile);
        var sourceMap = _sourceMap.ToJson(generatedFileName, includeSourcesContent);
        _sourceMap = null;
        var generatedBaseName = Path.GetFileName(generatedFileName);
        if (declaration.Length > 0 && !declaration.EndsWith('\n'))
        {
            declaration += "\n";
        }

        // The pinned typescript-go oracle appends the declaration sourceMappingURL without a
        // trailing line break (internal/compiler/emitter.go printSourceFile).
        declaration += $"//# sourceMappingURL={generatedBaseName}.map";
        return new DeclarationEmitResult(declaration, sourceMap, generatedBaseName + ".map");
    }

    private void EmitScriptStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
        }
    }

    private void EmitExternalModule(SourceFileSyntax sourceFile)
    {
        BuildDeclarationIndex(sourceFile);

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportDeclarationSyntax import:
                    if (IsSideEffectImport(import))
                    {
                        _selectedStatements.Add(statement);
                    }

                    break;
                case ImportEqualsDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    _selectedStatements.Add(exportDeclaration);
                    if (exportDeclaration.ModuleSpecifier is null && exportDeclaration.NamedExports.Count == 0 && exportDeclaration.NamespaceExport is null)
                    {
                        _hasExplicitModuleMarker = true;
                    }

                    break;
                case ExportAssignmentSyntax:
                    _selectedStatements.Add(statement);
                    break;
                case NamespaceExportDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    break;
                default:
                    if (HasExportOrDeclareModifier(statement))
                    {
                        SelectStatement(statement);
                    }

                    break;
            }
        }

        foreach (var exportName in _localExportNames)
        {
            SelectName(exportName);
        }

        foreach (var selected in _selectedStatements.ToArray())
        {
            if (selected is ExportAssignmentSyntax assignment)
            {
                SelectNames(CollectExpressionReferences(assignment.Expression));
            }
            else if (selected is ExportDeclarationSyntax exportDeclaration && exportDeclaration.ModuleSpecifier is null)
            {
                foreach (var specifier in exportDeclaration.NamedExports)
                {
                    SelectName(specifier.LocalName.Value);
                }
            }
        }

        var queue = new Queue<StatementSyntax>();
        _queuedStatements.Clear();
        foreach (var selected in _selectedStatements)
        {
            if (_queuedStatements.Add(selected))
            {
                queue.Enqueue(selected);
            }
        }

        while (queue.Count > 0)
        {
            var statement = queue.Dequeue();
            foreach (var reference in CollectStatementReferences(statement))
            {
                var before = _selectedStatements.Count;
                SelectName(reference);
                if (_selectedStatements.Count == before)
                {
                    continue;
                }

                foreach (var added in _selectedStatements)
                {
                    if (_queuedStatements.Add(added))
                    {
                        queue.Enqueue(added);
                    }
                }
            }
        }

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportDeclarationSyntax import:
                    if (IsSideEffectImport(import))
                    {
                        EmitImport(import);
                        _hasExternalModuleIndicator = true;
                    }
                    else if (HasUsedImportBinding(import))
                    {
                        EmitImport(import);
                        _hasExternalModuleIndicator = true;
                    }

                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    if (_selectedStatements.Contains(importEquals))
                    {
                        EmitImportEquals(importEquals);
                        _hasExternalModuleIndicator = true;
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    EmitExport(exportDeclaration);
                    _hasExternalModuleIndicator = true;
                    break;
                case ExportAssignmentSyntax assignment:
                    EmitExportAssignment(assignment);
                    _hasExternalModuleIndicator = true;
                    break;
                case NamespaceExportDeclarationSyntax namespaceExport:
                    _writer.Write("export as namespace ");
                    WriteIdentifier(namespaceExport.Name);
                    _writer.WriteLine(";");
                    _hasExternalModuleIndicator = true;
                    break;
                default:
                    if (_selectedStatements.Contains(statement) && IsDeclarationStatement(statement))
                    {
                        if (HasExportModifier(statement))
                        {
                            _hasExternalModuleIndicator = true;
                        }

                        if (!IsExportedStatement(statement))
                        {
                            _sawNonExportedDeclaration = true;
                        }

                        EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
                    }

                    break;
            }
        }

        if ((_sawNonExportedDeclaration && !_hasExplicitModuleMarker) || !_hasExternalModuleIndicator)
        {
            _writer.WriteLine("export {};");
        }
    }

    private void BuildDeclarationIndex(SourceFileSyntax sourceFile)
    {
        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    AddDeclaration(interfaceDeclaration.Name.Value, statement);
                    break;
                case TypeAliasDeclarationSyntax alias:
                    AddDeclaration(alias.Name.Value, statement);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    if (classDeclaration.Name is not null)
                    {
                        AddDeclaration(classDeclaration.Name.Value, statement);
                    }

                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    AddDeclaration(enumDeclaration.Name.Value, statement);
                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    if (functionDeclaration.Name.Span.Length > 0)
                    {
                        AddDeclaration(functionDeclaration.Name.Value, statement);
                    }

                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            AddDeclaration(identifier.Value, statement, declaration);
                        }
                    }

                    break;
                case ModuleDeclarationSyntax moduleDeclaration when moduleDeclaration.Name is IdentifierNameSyntax identifier:
                    AddDeclaration(identifier.Value, statement);
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    AddDeclaration(importEquals.Name.Value, statement);
                    break;
                case ImportDeclarationSyntax import:
                    if (import.DefaultImport is not null)
                    {
                        _importBindingsByName[import.DefaultImport.Value] = new ImportBinding(import, import.DefaultImport.Value);
                    }

                    if (import.NamespaceImport is not null)
                    {
                        _importBindingsByName[import.NamespaceImport.Value] = new ImportBinding(import, import.NamespaceImport.Value);
                    }

                    foreach (var specifier in import.NamedImports)
                    {
                        _importBindingsByName[specifier.LocalName.Value] = new ImportBinding(import, specifier.LocalName.Value);
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration when exportDeclaration.ModuleSpecifier is null:
                    foreach (var specifier in exportDeclaration.NamedExports)
                    {
                        var localName = specifier.LocalName.Value;
                        _localExportNames.Add(localName);
                        _exportedNames.Add(localName);
                    }

                    break;
            }

            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration when (interfaceDeclaration.Modifiers & SyntaxModifiers.Export) != 0:
                    _exportedNames.Add(interfaceDeclaration.Name.Value);
                    break;
                case TypeAliasDeclarationSyntax alias when (alias.Modifiers & SyntaxModifiers.Export) != 0:
                    _exportedNames.Add(alias.Name.Value);
                    break;
                case ClassDeclarationSyntax classDeclaration when (classDeclaration.Modifiers & SyntaxModifiers.Export) != 0 && classDeclaration.Name is not null:
                    _exportedNames.Add(classDeclaration.Name.Value);
                    break;
                case FunctionDeclarationSyntax functionDeclaration when (functionDeclaration.Modifiers & SyntaxModifiers.Export) != 0 && functionDeclaration.Name.Span.Length > 0:
                    _exportedNames.Add(functionDeclaration.Name.Value);
                    break;
                case EnumDeclarationSyntax enumDeclaration when (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0:
                    _exportedNames.Add(enumDeclaration.Name.Value);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration when (moduleDeclaration.Modifiers & SyntaxModifiers.Export) != 0 && moduleDeclaration.Name is IdentifierNameSyntax identifier:
                    _exportedNames.Add(identifier.Value);
                    break;
                case VariableStatementSyntax variableStatement when (variableStatement.Modifiers & SyntaxModifiers.Export) != 0:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            _exportedNames.Add(identifier.Value);
                        }
                    }

                    break;
                case ImportEqualsDeclarationSyntax importEquals when (importEquals.Modifiers & SyntaxModifiers.Export) != 0:
                    _exportedNames.Add(importEquals.Name.Value);
                    break;
            }
        }
    }

    private void AddDeclaration(string name, StatementSyntax statement, VariableDeclarationSyntax? variableDeclaration = null)
    {
        if (!_declarationsByName.TryGetValue(name, out var entries))
        {
            entries = [];
            _declarationsByName[name] = entries;
        }

        entries.Add(new IndexedDeclaration(name, statement, variableDeclaration));
    }

    private void SelectStatement(StatementSyntax statement)
    {
        _selectedStatements.Add(statement);
    }

    private void SelectName(string name)
    {
        if (_importBindingsByName.TryGetValue(name, out var importBinding))
        {
            _usedImportLocals.Add(importBinding.LocalName);
            return;
        }

        if (!_declarationsByName.TryGetValue(name, out var entries))
        {
            return;
        }

        foreach (var entry in entries)
        {
            SelectStatement(entry.Statement);
        }
    }

    private void SelectNames(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            SelectName(name);
        }
    }

    private readonly HashSet<StatementSyntax> _queuedStatements = [];

    private static bool IsSideEffectImport(ImportDeclarationSyntax import) =>
        import.DefaultImport is null && import.NamespaceImport is null && import.NamedImports.Count == 0;

    private bool HasUsedImportBinding(ImportDeclarationSyntax import)
    {
        if (import.DefaultImport is not null && _usedImportLocals.Contains(import.DefaultImport.Value))
        {
            return true;
        }

        if (import.NamespaceImport is not null && _usedImportLocals.Contains(import.NamespaceImport.Value))
        {
            return true;
        }

        return import.NamedImports.Any(specifier => _usedImportLocals.Contains(specifier.LocalName.Value));
    }

    private static bool HasExportOrDeclareModifier(StatementSyntax statement) => GetModifiers(statement) is SyntaxModifiers modifiers &&
        (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0;

    private static bool HasExportModifier(StatementSyntax statement) => GetModifiers(statement) is SyntaxModifiers modifiers &&
        (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) != 0;

    private bool IsExportedStatement(StatementSyntax statement)
    {
        var modifiers = GetModifiers(statement);
        if (modifiers is not null && (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) != 0)
        {
            return true;
        }

        return GetDeclarationNames(statement).Any(_exportedNames.Contains);
    }

    private static SyntaxModifiers? GetModifiers(StatementSyntax statement) => statement switch
    {
        InterfaceDeclarationSyntax declaration => declaration.Modifiers,
        TypeAliasDeclarationSyntax declaration => declaration.Modifiers,
        ClassDeclarationSyntax declaration => declaration.Modifiers,
        FunctionDeclarationSyntax declaration => declaration.Modifiers,
        EnumDeclarationSyntax declaration => declaration.Modifiers,
        VariableStatementSyntax declaration => declaration.Modifiers,
        ModuleDeclarationSyntax declaration => declaration.Modifiers,
        ImportEqualsDeclarationSyntax declaration => declaration.Modifiers,
        _ => null,
    };

    private static IEnumerable<string> GetDeclarationNames(StatementSyntax statement) => statement switch
    {
        InterfaceDeclarationSyntax declaration => [declaration.Name.Value],
        TypeAliasDeclarationSyntax declaration => [declaration.Name.Value],
        ClassDeclarationSyntax declaration when declaration.Name is not null => [declaration.Name.Value],
        FunctionDeclarationSyntax declaration when declaration.Name.Span.Length > 0 => [declaration.Name.Value],
        EnumDeclarationSyntax declaration => [declaration.Name.Value],
        VariableStatementSyntax declaration => declaration.DeclarationList.Declarations
            .Where(static item => item.Name is IdentifierNameSyntax)
            .Select(static item => ((IdentifierNameSyntax)item.Name).Value),
        ModuleDeclarationSyntax declaration when declaration.Name is IdentifierNameSyntax identifier => [identifier.Value],
        ImportEqualsDeclarationSyntax declaration => [declaration.Name.Value],
        _ => [],
    };

    private static bool IsDeclarationStatement(StatementSyntax statement) => statement is
        InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax or VariableStatementSyntax or
        FunctionDeclarationSyntax or ClassDeclarationSyntax or EnumDeclarationSyntax or
        ModuleDeclarationSyntax or ImportEqualsDeclarationSyntax;

    private void EmitDeclarationStatement(
        StatementSyntax statement,
        bool inNamespace,
        bool keepExport,
        TypePrintContext? parentContext,
        bool inheritedAmbient)
    {
        switch (statement)
        {
            case InterfaceDeclarationSyntax interfaceDeclaration:
                EmitInterface(interfaceDeclaration, inNamespace, keepExport, parentContext);
                break;
            case TypeAliasDeclarationSyntax alias:
                EmitTypeAlias(alias, inNamespace, keepExport, parentContext);
                break;
            case VariableStatementSyntax variable:
                EmitVariable(variable, inNamespace, keepExport, parentContext);
                break;
            case FunctionDeclarationSyntax function:
                EmitFunction(function, inNamespace, keepExport, parentContext);
                break;
            case ClassDeclarationSyntax classDeclaration:
                EmitClass(classDeclaration, inNamespace, keepExport, parentContext);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                EmitEnum(enumDeclaration, inNamespace, keepExport);
                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                EmitModule(moduleDeclaration, inNamespace, keepExport, inheritedAmbient, parentContext);
                break;
            case ImportEqualsDeclarationSyntax importEquals:
                EmitImportEquals(importEquals);
                break;
        }
    }

    private void EmitDeclarationPrefix(SyntaxModifiers modifiers, bool inNamespace, bool keepExport, bool addDeclare)
    {
        if (inNamespace)
        {
            if (keepExport && (modifiers & SyntaxModifiers.Export) != 0)
            {
                _writer.Write("export ");
            }

            return;
        }

        EmitExport(modifiers);
        if (addDeclare && (modifiers & SyntaxModifiers.Default) == 0)
        {
            _writer.Write("declare ");
        }
    }

    private void EmitInterface(InterfaceDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: false);
        _writer.Write("interface ");
        WriteIdentifier(declaration.Name);
        var context = _typePrinter.PrintTypeParameters(declaration.TypeParameters, parentContext);
        if (declaration.Extends.Count > 0)
        {
            _writer.Write(" extends ");
            for (var i = 0; i < declaration.Extends.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                _typePrinter.Print(declaration.Extends[i], context);
            }
        }

        _writer.WriteLine(" {");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            _typePrinter.PrintTypeElement(member, context);
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.Write('}');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitTypeAlias(TypeAliasDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: false);
        _writer.Write("type ");
        WriteIdentifier(declaration.Name);
        var context = _typePrinter.PrintTypeParameters(declaration.TypeParameters, parentContext);
        _writer.Write(" = ");
        _typePrinter.Print(declaration.Type, context);
        _writer.Write(';');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitVariable(VariableStatementSyntax statement, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(statement);
        EmitDeclarationPrefix(statement.Modifiers, inNamespace, keepExport, addDeclare: true);
        EnterNode(statement.DeclarationList);
        var declarationKind = statement.DeclarationList.IsUsing ? "const" : statement.DeclarationList.DeclarationKind.GetText();
        _writer.Write(declarationKind);
        _writer.Write(' ');
        for (var i = 0; i < statement.DeclarationList.Declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var declaration = statement.DeclarationList.Declarations[i];
            EnterNode(declaration);
            WriteBindingName(declaration.Name);
            if (declaration.Type is null && declarationKind == "const" && declaration.Initializer is not null && IsLiteralInitializer(declaration.Initializer))
            {
                _writer.Write(" = ");
                _writer.WriteUtf8(declaration.Initializer.Source.Slice(declaration.Initializer.Span));
                ExitNode(declaration);
                continue;
            }

            var inferred = declaration.Type is not null
                ? new SyntaxDeclaredType(declaration.Type)
                : InferVariableDeclarationType(declaration, scope: null);
            _writer.Write(": ");
            _declaredTypePrinter.Print(inferred, parentContext);
            ExitNode(declaration);
        }

        ExitNode(statement.DeclarationList);
        _writer.Write(';');
        ExitNode(statement);
        _writer.WriteLine();
    }

    private static bool IsLiteralInitializer(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal => literal.Kind is SyntaxKind.NumericLiteralExpression or SyntaxKind.StringLiteralExpression or
            SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression or SyntaxKind.BigIntLiteralExpression or
            SyntaxKind.NoSubstitutionTemplateLiteral,
        PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.MinusToken or SyntaxKind.PlusToken, Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } } => true,
        _ => false,
    };

    private void EmitFunction(FunctionDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: true);
        if ((declaration.Modifiers & SyntaxModifiers.Async) != 0)
        {
            _writer.Write("async ");
        }

        _writer.Write("function");
        if (declaration.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }

        var functionContext = _typePrinter.PrintTypeParameters(declaration.TypeParameters, parentContext);
        var functionScope = CreateFunctionScope(declaration, parent: null);
        _writer.Write('(');
        for (var i = 0; i < declaration.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            PrintParameterSignature(declaration.Parameters[i], functionContext, includeParameterProperties: false, stripParameterProperties: false, functionScope);
        }

        _writer.Write(')');
        var returnType = declaration.ReturnType is not null
            ? new SyntaxDeclaredType(declaration.ReturnType)
            : InferFunctionReturnType(declaration);
        var returnContext = ContextForScope(functionScope, functionContext);
        _writer.Write(": ");
        _declaredTypePrinter.Print(returnType, returnContext);
        _writer.Write(';');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void PrintParameterSignature(
        ParameterSyntax parameter,
        TypePrintContext? context,
        bool includeParameterProperties,
        bool stripParameterProperties,
        InferenceScope? scope)
    {
        if (includeParameterProperties && !stripParameterProperties)
        {
            if ((parameter.Modifiers & SyntaxModifiers.Public) != 0) _writer.Write("public ");
            if ((parameter.Modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
            if ((parameter.Modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
            if ((parameter.Modifiers & SyntaxModifiers.Readonly) != 0) _writer.Write("readonly ");
        }

        if (parameter.IsRest)
        {
            _writer.Write("...");
        }

        WriteBindingName(parameter.Name);
        if (parameter.IsOptional || (parameter.Initializer is not null && !parameter.IsRest))
        {
            _writer.Write('?');
        }

        DeclaredType type;
        if (parameter.Type is not null)
        {
            type = new SyntaxDeclaredType(parameter.Type);
        }
        else if (scope is not null && parameter.Name is IdentifierNameSyntax identifier && scope.TryGetLocal(identifier.Value, out var localType))
        {
            type = localType;
        }
        else if (parameter.Initializer is not null)
        {
            type = InferExpressionType(parameter.Initializer, scope);
        }
        else if (parameter.IsRest)
        {
            type = new ArrayDeclaredType(new KeywordDeclaredType("any"));
        }
        else
        {
            type = new KeywordDeclaredType("any");
        }

        _writer.Write(": ");
        _declaredTypePrinter.Print(type, context);
    }

    private void EmitClass(ClassDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: true);
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            _writer.Write("abstract ");
        }

        _writer.Write("class");
        if (declaration.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }

        var classContext = _typePrinter.PrintTypeParameters(declaration.TypeParameters, parentContext);
        PrintHeritage(declaration.HeritageClauses, classContext);
        _writer.WriteLine(" {");
        _writer.Indent();

        var expandParameterProperties = inNamespace;
        if (expandParameterProperties)
        {
            var constructor = declaration.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
            if (constructor is not null)
            {
                foreach (var parameter in constructor.Parameters)
                {
                    if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
                    {
                        continue;
                    }

                    EmitParameterProperty(parameter, classContext);
                }
            }
        }

        var classScope = new InferenceScope { ClassDeclaration = declaration };
        foreach (var member in declaration.Members)
        {
            EmitClassMember(member, classContext, classScope, expandParameterProperties);
        }

        _writer.Unindent();
        _writer.Write('}');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitParameterProperty(ParameterSyntax parameter, TypePrintContext? context)
    {
        if ((parameter.Modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((parameter.Modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((parameter.Modifiers & SyntaxModifiers.Readonly) != 0) _writer.Write("readonly ");
        WriteBindingName(parameter.Name);
        if (parameter.IsOptional || parameter.Initializer is not null)
        {
            _writer.Write('?');
        }

        if ((parameter.Modifiers & SyntaxModifiers.Private) == 0)
        {
            var type = parameter.Type is not null
                ? new SyntaxDeclaredType(parameter.Type)
                : InferVariableDeclarationType(new VariableDeclarationSyntax(parameter.Source, parameter.Span, parameter.Name, false, null, parameter.Initializer), scope: null);
            _writer.Write(": ");
            _declaredTypePrinter.Print(type, context);
        }

        _writer.WriteLine(";");
    }

    private void PrintHeritage(IReadOnlyList<HeritageClauseSyntax> clauses, TypePrintContext? context)
    {
        foreach (var clause in clauses)
        {
            if (clause.Token == SyntaxKind.ExtendsKeyword)
            {
                _writer.Write(" extends ");
            }
            else if (clause.Token == SyntaxKind.ImplementsKeyword)
            {
                _writer.Write(" implements ");
            }
            else
            {
                continue;
            }

            for (var i = 0; i < clause.Types.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var expression = clause.Types[i];
                _writer.WriteUtf8(expression.Expression.Source.Slice(expression.Expression.Span));
                _typePrinter.PrintTypeArguments(expression.TypeArguments, context);
            }
        }
    }

    private void EmitClassMember(ClassElementSyntax member, TypePrintContext? classContext, InferenceScope classScope, bool stripParameterPropertyModifiers)
    {
        switch (member)
        {
            case PropertyDeclarationSyntax property:
                EnterNode(property);
                EmitMemberModifiers(property.Modifiers);
                PrintName(property.Name);
                if (property.IsOptional)
                {
                    _writer.Write('?');
                }

                var propertyType = property.Type is not null
                    ? new SyntaxDeclaredType(property.Type)
                    : property.Initializer is not null
                        ? InferExpressionType(property.Initializer, classScope)
                        : new KeywordDeclaredType("any");
                _writer.Write(": ");
                _declaredTypePrinter.Print(propertyType, classContext);
                _writer.Write(';');
                ExitNode(property);
                _writer.WriteLine();
                break;
            case ConstructorDeclarationSyntax constructor:
                EnterNode(constructor);
                EmitMethodModifiers(constructor.Modifiers);
                _writer.Write("constructor(");
                for (var i = 0; i < constructor.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    PrintParameterSignature(constructor.Parameters[i], classContext, includeParameterProperties: true, stripParameterPropertyModifiers, classScope);
                }

                _writer.Write(");");
                ExitNode(constructor);
                _writer.WriteLine();
                break;
            case MethodDeclarationSyntax method:
                EnterNode(method);
                EmitMethodModifiers(method.Modifiers);
                PrintName(method.Name);
                if (method.IsOptional)
                {
                    _writer.Write('?');
                }

                var methodContext = _typePrinter.PrintTypeParameters(method.TypeParameters, classContext);
                _writer.Write('(');
                for (var i = 0; i < method.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    PrintParameterSignature(method.Parameters[i], methodContext, includeParameterProperties: false, stripParameterProperties: false, scope: null);
                }

                _writer.Write(')');
                var methodReturn = method.ReturnType is not null
                    ? new SyntaxDeclaredType(method.ReturnType)
                    : method.Body is not null
                        ? InferMethodReturnType(method, classScope)
                        : new KeywordDeclaredType("any");
                _writer.Write(": ");
                _declaredTypePrinter.Print(methodReturn, methodContext);
                _writer.Write(';');
                ExitNode(method);
                _writer.WriteLine();
                break;
            case GetAccessorDeclarationSyntax getter:
                EnterNode(getter);
                EmitMethodModifiers(getter.Modifiers);
                _writer.Write("get ");
                PrintName(getter.Name);
                _writer.Write('(');
                PrintParameterList(getter.Parameters, classContext, classScope);
                _writer.Write(')');
                var getterReturn = getter.ReturnType is not null
                    ? new SyntaxDeclaredType(getter.ReturnType)
                    : getter.Body is not null
                        ? InferAccessorReturnType(getter.Body, classScope)
                        : new KeywordDeclaredType("any");
                _writer.Write(": ");
                _declaredTypePrinter.Print(getterReturn, classContext);
                _writer.Write(';');
                ExitNode(getter);
                _writer.WriteLine();
                break;
            case SetAccessorDeclarationSyntax setter:
                EnterNode(setter);
                EmitMethodModifiers(setter.Modifiers);
                _writer.Write("set ");
                PrintName(setter.Name);
                _writer.Write('(');
                PrintParameterList(setter.Parameters, classContext, classScope);
                _writer.Write(");");
                ExitNode(setter);
                _writer.WriteLine();
                break;
            case ClassIndexSignatureSyntax index:
                EnterNode(index);
                EmitMemberModifiers(index.Modifiers);
                _writer.Write('[');
                WriteIdentifier(index.ParameterName);
                _writer.Write(": ");
                _typePrinter.Print(index.KeyType, classContext);
                _writer.Write("]: ");
                _typePrinter.Print(index.ValueType, classContext);
                _writer.Write(';');
                ExitNode(index);
                _writer.WriteLine();
                break;
        }
    }

    private void PrintParameterList(IReadOnlyList<ParameterSyntax> parameters, TypePrintContext? context, InferenceScope? scope)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            PrintParameterSignature(parameters[i], context, includeParameterProperties: false, stripParameterProperties: false, scope);
        }
    }

    private DeclaredType InferMethodReturnType(MethodDeclarationSyntax method, InferenceScope classScope)
    {
        if (method.ReturnType is not null)
        {
            return new SyntaxDeclaredType(method.ReturnType);
        }

        if (method.Body is null)
        {
            return new KeywordDeclaredType("any");
        }

        var scope = new InferenceScope { Parent = classScope, ClassDeclaration = classScope.ClassDeclaration };
        foreach (var parameter in method.Parameters)
        {
            if (parameter.Name is IdentifierNameSyntax identifier)
            {
                scope.Locals[identifier.Value] = parameter.Type is not null
                    ? new SyntaxDeclaredType(parameter.Type)
                    : new KeywordDeclaredType("any");
            }
        }

        var returns = new List<DeclaredType>();
        CollectReturnTypes(method.Body.Statements, scope, returns);
        return returns.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returns);
    }

    private DeclaredType InferAccessorReturnType(BlockSyntax body, InferenceScope classScope)
    {
        var scope = new InferenceScope { Parent = classScope, ClassDeclaration = classScope.ClassDeclaration };
        var returns = new List<DeclaredType>();
        CollectReturnTypes(body.Statements, scope, returns);
        return returns.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returns);
    }

    private void EmitMemberModifiers(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) _writer.Write("public ");
        if ((modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((modifiers & SyntaxModifiers.Static) != 0) _writer.Write("static ");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) _writer.Write("abstract ");
        if ((modifiers & SyntaxModifiers.Readonly) != 0) _writer.Write("readonly ");
    }

    private void EmitMethodModifiers(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) _writer.Write("public ");
        if ((modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((modifiers & SyntaxModifiers.Static) != 0) _writer.Write("static ");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) _writer.Write("abstract ");
    }

    private void EmitEnum(EnumDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: true);
        _writer.Write("enum ");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(" {");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            EnterNode(member);
            PrintName(member.Name);
            if (member.Initializer is not null)
            {
                _writer.Write(" = ");
                _writer.WriteUtf8(member.Initializer.Source.Slice(member.Initializer.Span));
            }

            _writer.Write(',');
            ExitNode(member);
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.Write('}');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitModule(
        ModuleDeclarationSyntax declaration,
        bool inNamespace,
        bool keepExport,
        bool inheritedAmbient,
        TypePrintContext? parentContext)
    {
        EmitDeclarationPrefix(declaration.Modifiers, inNamespace, keepExport, addDeclare: true);
        _writer.Write(declaration.Keyword == SyntaxKind.NamespaceKeyword ? "namespace " : declaration.Keyword == SyntaxKind.GlobalKeyword ? "global" : "module ");
        if (declaration.Keyword != SyntaxKind.GlobalKeyword)
        {
            _writer.WriteUtf8(declaration.Name.Source.Slice(declaration.Name.Span));
        }

        if (declaration.Body is ModuleBlockSyntax block)
        {
            var ambient = inheritedAmbient || (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
            EmitModuleBlock(block, ambient);
        }
        else if (declaration.Body is ModuleDeclarationSyntax nested)
        {
            _writer.Write('.');
            _writer.WriteUtf8(nested.Name.Source.Slice(nested.Name.Span));
            if (nested.Body is ModuleBlockSyntax nestedBlock)
            {
                EmitModuleBlock(nestedBlock, inheritedAmbient || (declaration.Modifiers & SyntaxModifiers.Declare) != 0);
            }
            else
            {
                _writer.WriteLine(";");
            }
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void EmitModuleBlock(ModuleBlockSyntax block, bool ambient)
    {
        _writer.WriteLine(" {");
        _writer.Indent();
        if (ambient)
        {
            foreach (var statement in block.Statements)
            {
                if (IsDeclarationStatement(statement))
                {
                    EmitNestedStatement(statement, keepExport: false, ambientNamespace: true);
                }
            }
        }
        else
        {
            var selected = SelectNamespaceMembers(block.Statements, out var needsMarker);
            foreach (var statement in block.Statements)
            {
                if (!selected.Contains(statement) || !IsDeclarationStatement(statement))
                {
                    continue;
                }

                EmitNestedStatement(statement, keepExport: needsMarker, ambientNamespace: false);
            }

            if (needsMarker)
            {
                _writer.WriteLine("export {};");
            }
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private HashSet<StatementSyntax> SelectNamespaceMembers(IReadOnlyList<StatementSyntax> statements, out bool needsMarker)
    {
        var declarationsByName = new Dictionary<string, List<StatementSyntax>>(StringComparer.Ordinal);
        var exported = new List<StatementSyntax>();
        var exportedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in statements)
        {
            if (!IsDeclarationStatement(statement))
            {
                continue;
            }

            var names = GetDeclarationNames(statement).ToArray();
            foreach (var name in names)
            {
                if (!declarationsByName.TryGetValue(name, out var entries))
                {
                    entries = [];
                    declarationsByName[name] = entries;
                }

                entries.Add(statement);
            }

            if (((GetModifiers(statement) ?? SyntaxModifiers.None) & SyntaxModifiers.Export) != 0)
            {
                exported.Add(statement);
                foreach (var name in names)
                {
                    exportedNames.Add(name);
                }
            }
        }

        var selected = new HashSet<StatementSyntax>(exported);
        var queue = new Queue<StatementSyntax>(exported);
        needsMarker = false;
        while (queue.Count > 0)
        {
            var statement = queue.Dequeue();
            foreach (var reference in CollectStatementReferences(statement))
            {
                if (!declarationsByName.TryGetValue(reference, out var entries))
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (!selected.Add(entry))
                    {
                        continue;
                    }

                    if (!exportedNames.Contains(reference))
                    {
                        needsMarker = true;
                    }

                    queue.Enqueue(entry);
                }
            }
        }

        return selected;
    }

    private void EmitNestedStatement(StatementSyntax statement, bool keepExport, bool ambientNamespace)
    {
        EmitDeclarationStatement(statement, inNamespace: true, keepExport, parentContext: null, inheritedAmbient: ambientNamespace);
    }

    private void EmitImport(ImportDeclarationSyntax import)
    {
        if (IsSideEffectImport(import))
        {
            _writer.Write("import ");
            _writer.Write(import.ModuleSpecifier);
            EmitImportAttributes(import.ImportAttributes);
            _writer.WriteLine(";");
            return;
        }

        var keepDefault = import.DefaultImport is not null && _usedImportLocals.Contains(import.DefaultImport.Value);
        var keepNamespace = import.NamespaceImport is not null && _usedImportLocals.Contains(import.NamespaceImport.Value);
        var keptSpecifiers = import.NamedImports.Where(specifier => _usedImportLocals.Contains(specifier.LocalName.Value)).ToArray();
        if (!keepDefault && !keepNamespace && keptSpecifiers.Length == 0)
        {
            return;
        }

        _writer.Write("import ");
        if (import.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        var wroteClause = false;
        if (keepDefault)
        {
            WriteIdentifier(import.DefaultImport!);
            wroteClause = true;
        }

        if (keepNamespace)
        {
            if (wroteClause)
            {
                _writer.Write(", ");
            }

            _writer.Write("* as ");
            WriteIdentifier(import.NamespaceImport!);
            wroteClause = true;
        }

        if (keptSpecifiers.Length > 0)
        {
            if (wroteClause)
            {
                _writer.Write(", ");
            }

            _writer.Write("{ ");
            for (var i = 0; i < keptSpecifiers.Length; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var item = keptSpecifiers[i];
                if (item.IsTypeOnly)
                {
                    _writer.Write("type ");
                }

                WriteIdentifier(item.ImportedName);
                if (!item.LocalName.Source.SpanEquals(item.LocalName.Span, item.ImportedName.Span))
                {
                    _writer.Write(" as ");
                    WriteIdentifier(item.LocalName);
                }
            }

            _writer.Write(" }");
        }

        _writer.Write(" from ");
        _writer.Write(import.ModuleSpecifier);
        EmitImportAttributes(import.ImportAttributes);
        _writer.WriteLine(";");
    }

    private void EmitImportAttributes(ImportAttributesSyntax? attributes)
    {
        if (attributes is null || attributes.Attributes.Count == 0)
        {
            return;
        }

        _writer.Write(attributes.Keyword == SyntaxKind.AssertKeyword ? " assert { " : " with { ");
        for (var i = 0; i < attributes.Attributes.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var attribute = attributes.Attributes[i];
            WriteIdentifier(attribute.Name);
            _writer.Write(": ");
            _writer.WriteUtf8(attribute.Value.Source.Slice(attribute.Value.Span));
        }

        _writer.Write(" }");
    }

    private void EmitExport(ExportDeclarationSyntax export)
    {
        _writer.Write("export ");
        if (export.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        if (export.NamespaceExport is not null)
        {
            _writer.Write("* as ");
            WriteIdentifier(export.NamespaceExport);
            if (export.ModuleSpecifier is not null)
            {
                _writer.Write(" from ");
                _writer.Write(export.ModuleSpecifier);
            }

            EmitImportAttributes(export.ImportAttributes);
            _writer.WriteLine(";");
            return;
        }

        if (export.ModuleSpecifier is not null && export.NamedExports.Count == 0)
        {
            _writer.Write("* from ");
            _writer.Write(export.ModuleSpecifier);
            EmitImportAttributes(export.ImportAttributes);
            _writer.WriteLine(";");
            return;
        }

        if (export.NamedExports.Count == 0)
        {
            _writer.Write("{}");
        }
        else
        {
            _writer.Write("{ ");
            for (var i = 0; i < export.NamedExports.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var specifier = export.NamedExports[i];
                if (specifier.IsTypeOnly)
                {
                    _writer.Write("type ");
                }

                WriteIdentifier(specifier.LocalName);
                if (!specifier.LocalName.Source.SpanEquals(specifier.LocalName.Span, specifier.ExportedName.Span))
                {
                    _writer.Write(" as ");
                    WriteIdentifier(specifier.ExportedName);
                }
            }

            _writer.Write(" }");
        }

        if (export.ModuleSpecifier is not null)
        {
            _writer.Write(" from ");
            _writer.Write(export.ModuleSpecifier);
        }

        EmitImportAttributes(export.ImportAttributes);
        _writer.WriteLine(";");
    }

    private void EmitImportEquals(ImportEqualsDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("import ");
        if (declaration.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        WriteIdentifier(declaration.Name);
        _writer.Write(" = ");
        _writer.WriteUtf8(declaration.ModuleReference.Source.Slice(declaration.ModuleReference.Span));
        _writer.WriteLine(";");
    }

    private void EmitExportAssignment(ExportAssignmentSyntax assignment)
    {
        _writer.Write(assignment.IsExportEquals ? "export = " : "export default ");
        _writer.WriteUtf8(assignment.Expression.Source.Slice(assignment.Expression.Span));
        _writer.WriteLine(";");
    }

    private void EmitExport(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Export) == 0)
        {
            return;
        }

        _writer.Write("export ");
        if ((modifiers & SyntaxModifiers.Default) != 0)
        {
            _writer.Write("default ");
        }
    }

    private void WriteBindingName(NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                _writer.Write('{');
                for (var i = 0; i < objectPattern.Elements.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    var element = objectPattern.Elements[i];
                    if (element.IsRest) _writer.Write("...");
                    if (element.PropertyName is not null)
                    {
                        WriteBindingName(element.PropertyName);
                        _writer.Write(": ");
                    }

                    WriteBindingName(element.Name);
                    if (element.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        _writer.WriteUtf8(element.Initializer.Source.Slice(element.Initializer.Span));
                    }
                }

                _writer.Write('}');
                break;
            case ArrayBindingPatternSyntax arrayPattern:
                _writer.Write('[');
                for (var i = 0; i < arrayPattern.Elements.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    var element = arrayPattern.Elements[i];
                    if (element.IsRest) _writer.Write("...");
                    if (element.Name.Span.Length == 0 && element.PropertyName is null && element.Initializer is null) continue;
                    WriteBindingName(element.Name);
                    if (element.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        _writer.WriteUtf8(element.Initializer.Source.Slice(element.Initializer.Span));
                    }
                }

                _writer.Write(']');
                break;
            default:
                WriteIdentifier(name);
                break;
        }
    }

    private void PrintName(NameSyntax name)
    {
        var map = _sourceMap is not null && name.Span.Length > 0;
        if (map)
        {
            EnterNode(name);
        }

        _writer.WriteUtf8(name.Source.Slice(name.Span));
        if (map)
        {
            ExitNode(name);
        }
    }

    private void WriteIdentifier(SyntaxNode identifier)
    {
        var map = _sourceMap is not null && identifier.Span.Length > 0;
        if (map)
        {
            EnterNode(identifier);
        }

        _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
        if (map)
        {
            ExitNode(identifier);
        }
    }

    private void EnterNode(SyntaxNode node) => MapSourcePosition(node.Span.Start);

    private void ExitNode(SyntaxNode node) => MapSourcePosition(node.Span.End);

    private void MapSourcePosition(int position)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var linePosition = _sourceFile.Source.GetLinePosition(position);
        _sourceMap.AddMapping(
            _writer.CurrentLine,
            _writer.NextWriteColumn,
            _sourceIndex,
            linePosition.Line,
            linePosition.Character);
    }
}

public sealed record DeclarationEmitResult(string Declaration, string SourceMap, string SourceMapFileName);
