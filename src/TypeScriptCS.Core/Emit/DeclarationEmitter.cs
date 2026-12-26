using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Project;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private readonly CodeWriter _writer = new();
    private readonly TypePrinter _typePrinter;
    private readonly DeclaredTypePrinter _declaredTypePrinter;
    private readonly bool _strictNullChecks;
    private readonly string? _moduleKind;
    private readonly bool _resolveJsonModule;
    private readonly ModuleResolver _moduleResolver;
    private readonly DiagnosticBag? _diagnostics;
    private DeclarationDiagnosticContext? _diagnosticContext;
    private SourceFileSyntax _sourceFile = null!;
    private SourceMapBuilder? _sourceMap;
    private int _sourceIndex;
    private List<MappingFrame>? _mappingFramesStorage;
    private List<MappingFrame> _mappingFrames => _mappingFramesStorage ??= [];

    private sealed class MappingFrame(SyntaxNode node, int line, int column, int indentLevel)
    {
        public SyntaxNode Node { get; } = node;
        public int Line { get; } = line;
        public int Column { get; } = column;
        public int IndentLevel { get; } = indentLevel;
        public int EndLine { get; set; }
        public int EndColumn { get; set; }
        public List<MappingFrame> Children { get; } = [];
    }

    private Dictionary<string, DeclarationEntry>? _declarationsByNameStorage;
    private Dictionary<string, Dictionary<string, ExpressionSyntax>>? _enumConstInitializersStorage;
    private readonly List<string> _namespacePath = [];
    private Dictionary<string, ImportBinding>? _importBindingsByNameStorage;
    private HashSet<string>? _localExportNamesStorage;
    private HashSet<StatementSyntax>? _selectedStatementsStorage;
    private HashSet<StatementSyntax>? _overloadImplementationStatementsStorage;
    private HashSet<string>? _usedImportLocalsStorage;
    private HashSet<string>? _statementReferencesStorage;
    private Dictionary<FunctionDeclarationSyntax, DeclaredType>? _functionReturnCacheStorage;
    private Dictionary<(SourceFileSyntax File, string Name), DeclaredType>? _topLevelTypesStorage;
    private HashSet<(SourceFileSyntax File, string Name)>? _inferringTopLevelStorage;
    private readonly Dictionary<string, SourceFileSyntax> _projectFilesByPath;
    private string? _lastNormalizedProjectPathInput;
    private string? _lastNormalizedProjectPathResult;
    private Dictionary<SourceFileSyntax, FileDeclarationIndex>? _fileIndexCacheStorage;
    private Dictionary<string, DeclarationEntry> _declarationsByName => _declarationsByNameStorage ??= new(StringComparer.Ordinal);
    private Dictionary<string, ImportBinding> _importBindingsByName => _importBindingsByNameStorage ??= new(StringComparer.Ordinal);
    private HashSet<string> _localExportNames => _localExportNamesStorage ??= new(StringComparer.Ordinal);
    private HashSet<StatementSyntax> _selectedStatements => _selectedStatementsStorage ??= [];
    private HashSet<string> _usedImportLocals => _usedImportLocalsStorage ??= new(StringComparer.Ordinal);
    private HashSet<string> _statementReferences => _statementReferencesStorage ??= new(StringComparer.Ordinal);
    private Dictionary<FunctionDeclarationSyntax, DeclaredType> _functionReturnCache => _functionReturnCacheStorage ??= [];
    private Dictionary<(SourceFileSyntax File, string Name), DeclaredType> _topLevelTypes => _topLevelTypesStorage ??= [];
    private HashSet<(SourceFileSyntax File, string Name)> _inferringTopLevel => _inferringTopLevelStorage ??= [];
    private Dictionary<SourceFileSyntax, FileDeclarationIndex> _fileIndexCache => _fileIndexCacheStorage ??= [];
    private bool _sawNonExportedDeclaration;
    private bool _hasExternalModuleIndicator;
    private bool _hasScopeMarker;

    private readonly record struct IndexedDeclaration(string Name, StatementSyntax Statement, VariableDeclarationSyntax? VariableDeclaration = null);

    private struct DeclarationEntry
    {
        private StatementSyntax? _first;
        private List<StatementSyntax>? _additional;

        public DeclarationEntry(StatementSyntax first)
        {
            _first = first;
        }

        public void Add(StatementSyntax statement)
        {
            if (_first is null)
            {
                _first = statement;
                return;
            }

            (_additional ??= new List<StatementSyntax>(2)).Add(statement);
        }

        public void SelectStatements(HashSet<StatementSyntax> selected)
        {
            if (_first is not null)
            {
                selected.Add(_first);
            }

            if (_additional is null)
            {
                return;
            }

            for (var index = 0; index < _additional.Count; index++)
            {
                selected.Add(_additional[index]);
            }
        }

        public bool AllStatementsSelectedAndPure(HashSet<StatementSyntax> selected)
        {
            if (_first is not null &&
                (!selected.Contains(_first) || !IsPureReferenceClosureStatement(_first)))
            {
                return false;
            }

            if (_additional is not null)
            {
                for (var index = 0; index < _additional.Count; index++)
                {
                    if (!selected.Contains(_additional[index]) ||
                        !IsPureReferenceClosureStatement(_additional[index]))
                    {
                        return false;
                    }
                }
            }

            return true;
        }
    }

    private static bool IsPureReferenceClosureStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case InterfaceDeclarationSyntax:
            case TypeAliasDeclarationSyntax:
            case EnumDeclarationSyntax:
            case ImportEqualsDeclarationSyntax:
                return true;
            case VariableStatementSyntax variable:
                var declarations = variable.DeclarationList.Declarations;
                for (var index = 0; index < declarations.Count; index++)
                {
                    if (declarations[index].Type is null)
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private sealed record ImportBinding(ImportDeclarationSyntax Import, string LocalName);

    private readonly record struct DeclarationDiagnosticContext(string Name, TextSpan Span);

    private static readonly Regex TripleSlashReferencePattern = new(
        @"^///\s*<reference\s+(?<attributes>[^>]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ReferenceAttributePattern = new(
        @"(?<name>[A-Za-z][A-Za-z0-9_-]*)\s*=\s*(?:""(?<double>[^""]*)""|'(?<single>[^']*)')",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public DeclarationEmitter(
        bool strictNullChecks = true,
        IEnumerable<SourceFileSyntax>? projectSyntax = null,
        string? moduleKind = null,
        bool resolveJsonModule = true,
        ModuleResolver? moduleResolver = null,
        DiagnosticBag? diagnostics = null,
        string? newLine = null)
    {
        _writer.NewLine = NormalizeNewLine(newLine);
        _strictNullChecks = strictNullChecks;
        _moduleKind = string.IsNullOrWhiteSpace(moduleKind) ? null : moduleKind.Trim().ToLowerInvariant();
        _resolveJsonModule = resolveJsonModule;
        _moduleResolver = moduleResolver ?? ModuleResolver.Default;
        _diagnostics = diagnostics;
        _projectFilesByPath = BuildProjectFileIndex(projectSyntax);

        _typePrinter = new TypePrinter(_writer, EnterNode, ExitNode);
        _declaredTypePrinter = new DeclaredTypePrinter(
            _writer,
            _typePrinter,
            ResolveDeclaredTypeName,
            ResolveModuleNamespaceType);
    }

    internal DeclarationEmitter(
        bool strictNullChecks,
        Dictionary<string, SourceFileSyntax> projectFilesByPath,
        string? moduleKind,
        bool resolveJsonModule,
        ModuleResolver moduleResolver,
        DiagnosticBag diagnostics,
        string? newLine = null)
    {
        _writer.NewLine = NormalizeNewLine(newLine);
        _strictNullChecks = strictNullChecks;
        _moduleKind = string.IsNullOrWhiteSpace(moduleKind) ? null : moduleKind.Trim().ToLowerInvariant();
        _resolveJsonModule = resolveJsonModule;
        _moduleResolver = moduleResolver;
        _diagnostics = diagnostics;
        _projectFilesByPath = projectFilesByPath;
        _typePrinter = new TypePrinter(_writer, EnterNode, ExitNode);
        _declaredTypePrinter = new DeclaredTypePrinter(
            _writer,
            _typePrinter,
            ResolveDeclaredTypeName,
            ResolveModuleNamespaceType);
    }

    private static string NormalizeNewLine(string? value) =>
        value == "\r\n" || string.Equals(value, "crlf", StringComparison.OrdinalIgnoreCase)
            ? "\r\n"
            : "\n";

    internal static Dictionary<string, SourceFileSyntax> BuildProjectFileIndex(IEnumerable<SourceFileSyntax>? projectSyntax)
    {
        var initialCapacity = projectSyntax is IReadOnlyCollection<SourceFileSyntax> collection
            ? collection.Count
            : 0;
        var index = new Dictionary<string, SourceFileSyntax>(initialCapacity, StringComparer.OrdinalIgnoreCase);
        if (projectSyntax is not null)
        {
            foreach (var file in projectSyntax)
            {
                index[NormalizeProjectPath(file.Source.FilePath)] = file;
            }
        }

        return index;
    }

    private string NormalizeProjectPathCached(string path)
    {
        if (string.Equals(_lastNormalizedProjectPathInput, path, StringComparison.OrdinalIgnoreCase))
        {
            return _lastNormalizedProjectPathResult!;
        }

        var normalized = NormalizeProjectPath(path);
        _lastNormalizedProjectPathInput = path;
        _lastNormalizedProjectPathResult = normalized;
        return normalized;
    }

    public string Emit(SourceFileSyntax sourceFile)
    {
        _sourceFile = sourceFile;
        _overloadImplementationStatementsStorage?.Clear();
        CollectFunctionOverloadImplementations(sourceFile.Statements);
        _currentDeclarationScope = CreateScopeVisibilityIfNeeded(
            sourceFile.Statements,
            isGlobalScript: !sourceFile.IsExternalModule,
            isAmbientScope: false,
            outer: null);
        _typePrinter.SetMappingEnabled(_sourceMap is not null);
        var normalizedSourcePath = NormalizeProjectPathCached(sourceFile.Source.FilePath);
        if (!_projectFilesByPath.ContainsKey(normalizedSourcePath))
        {
            _projectFilesByPath[normalizedSourcePath] = sourceFile;
        }
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        EmitLeadingLibReferenceDirectives(sourceFile);
        if (!sourceFile.IsExternalModule)
        {
            EmitScriptStatements(sourceFile.Statements);
            return _writer.DrainToString();
        }

        if (CanEmitExternalModuleDirectly(sourceFile))
        {
            EmitExternalModuleDirectly(sourceFile);
        }
        else
        {
            EmitExternalModule(sourceFile);
        }

        return _writer.DrainToString();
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
        declaration += $"//# sourceMappingURL={SourceMapBuilder.EncodeUri(generatedBaseName + ".map")}";
        return new DeclarationEmitResult(declaration, sourceMap, generatedBaseName + ".map");
    }

    private void EmitLeadingLibReferenceDirectives(SourceFileSyntax sourceFile)
    {
        var limit = sourceFile.Statements.Count > 0 ? sourceFile.Statements[0].Span.Start : sourceFile.Source.Length;
        if (limit <= 0)
        {
            return;
        }

        var prefix = sourceFile.Source.ToString(new TextSpan(0, limit));
        foreach (var rawLine in prefix.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r').TrimStart();
            if (line.Length > 0 && line[0] == '\uFEFF')
            {
                line = line[1..].TrimStart();
            }

            if (!line.StartsWith("///", StringComparison.Ordinal))
            {
                continue;
            }

            var match = TripleSlashReferencePattern.Match(line);
            if (!match.Success)
            {
                continue;
            }

            string? lib = null;
            string? preserve = null;
            foreach (Match attribute in ReferenceAttributePattern.Matches(match.Groups["attributes"].Value))
            {
                var name = attribute.Groups["name"].Value;
                var value = attribute.Groups["double"].Success
                    ? attribute.Groups["double"].Value
                    : attribute.Groups["single"].Value;
                if (string.Equals(name, "lib", StringComparison.Ordinal))
                {
                    lib = value;
                }
                else if (string.Equals(name, "preserve", StringComparison.Ordinal))
                {
                    preserve = value;
                }
            }

            if (lib is not null && string.Equals(preserve, "true", StringComparison.Ordinal))
            {
                _writer.Write("/// <reference lib=\"");
                _writer.Write(lib);
                _writer.Write("\" preserve=\"true\" />");
                _writer.WriteLine();
            }
        }
    }

    private void EmitScriptStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
        }
    }

    private static bool CanEmitExternalModuleDirectly(SourceFileSyntax sourceFile)
    {
        var statements = sourceFile.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            switch (statements[statementIndex])
            {
                case ImportDeclarationSyntax import:
                    if (!IsSideEffectImport(import))
                    {
                        return false;
                    }

                    break;
                case ExportDeclarationSyntax:
                case ExportAssignmentSyntax:
                    return false;
                case InterfaceDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case TypeAliasDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case ClassDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case FunctionDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case EnumDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case VariableStatementSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0)
                    {
                        return false;
                    }

                    break;
                case ModuleDeclarationSyntax declaration:
                    if ((declaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) == 0 &&
                        !IsAmbientModuleDeclaration(declaration))
                    {
                        return false;
                    }

                    break;
                case ImportEqualsDeclarationSyntax:
                case NamespaceExportDeclarationSyntax:
                    break;
                default:
                    // Unrecognized or irrelevant statement kinds keep the full selection path.
                    return false;
            }
        }

        return true;
    }

    private void EmitExternalModuleDirectly(SourceFileSyntax sourceFile)
    {
        var statements = sourceFile.Statements;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case ImportDeclarationSyntax import:
                    EmitImport(import);
                    _hasExternalModuleIndicator = true;
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    EmitImportEquals(importEquals);
                    _hasExternalModuleIndicator = true;
                    break;
                case NamespaceExportDeclarationSyntax namespaceExport:
                    _writer.Write("export as namespace ");
                    WriteIdentifier(namespaceExport.Name);
                    _writer.WriteLine(";");
                    _hasExternalModuleIndicator = true;
                    break;
                case InterfaceDeclarationSyntax:
                case TypeAliasDeclarationSyntax:
                case VariableStatementSyntax:
                case FunctionDeclarationSyntax:
                case ClassDeclarationSyntax:
                case EnumDeclarationSyntax:
                    _hasExternalModuleIndicator = true;
                    EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration:
                    if ((moduleDeclaration.Modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) != 0)
                    {
                        _hasExternalModuleIndicator = true;
                    }

                    EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
                    break;
            }
        }

        if (!_hasExternalModuleIndicator)
        {
            _writer.WriteLine("export {};");
        }
    }

    private void EmitExternalModule(SourceFileSyntax sourceFile)
    {
        _selectedStatements.EnsureCapacity(Math.Max(16, sourceFile.Statements.Count));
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
                    _hasScopeMarker = true;
                    break;
                case ExportAssignmentSyntax:
                    _selectedStatements.Add(statement);
                    _hasScopeMarker = true;
                    break;
                case NamespaceExportDeclarationSyntax:
                    _selectedStatements.Add(statement);
                    break;
                default:
                    if (HasExportModifier(statement) || IsAmbientModuleDeclaration(statement))
                    {
                        SelectStatement(statement);
                    }

                    break;
            }
        }

        if (_localExportNamesStorage is { } localExportNames)
        {
            foreach (var exportName in localExportNames)
            {
                SelectName(exportName);
            }
        }

        if (_hasScopeMarker)
        {
            foreach (var selected in _selectedStatements.ToArray())
            {
                if (selected is ExportAssignmentSyntax assignment &&
                    !(assignment.Expression is PropertyAccessExpressionSyntax &&
                      ShouldExpandDefaultExport(assignment.Expression, out _)))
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
        }

        var needsReferenceClosure = _importBindingsByNameStorage is not null;
        if (!needsReferenceClosure)
        {
            foreach (var entry in _declarationsByName.Values)
            {
                if (!entry.AllStatementsSelectedAndPure(_selectedStatements))
                {
                    needsReferenceClosure = true;
                    break;
                }
            }
        }

        if (needsReferenceClosure)
        {
            var queue = new Queue<StatementSyntax>();
            _queuedStatements.Clear();
            foreach (var selected in _selectedStatements)
            {
                if (_queuedStatements.Add(selected))
                {
                    queue.Enqueue(selected);
                }
            }

            var statementReferences = _statementReferences;
            while (queue.Count > 0)
            {
                var statement = queue.Dequeue();
                statementReferences.Clear();
                CollectStatementReferences(statement, statementReferences);
                foreach (var reference in statementReferences)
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

                        if (!HasExportModifier(statement) && !IsAmbientModuleDeclaration(statement))
                        {
                            _sawNonExportedDeclaration = true;
                        }

                        EmitDeclarationStatement(statement, inNamespace: false, keepExport: false, parentContext: null, inheritedAmbient: false);
                    }

                    break;
            }
        }

        if ((_sawNonExportedDeclaration && !_hasScopeMarker) || !_hasExternalModuleIndicator)
        {
            _writer.WriteLine("export {};");
        }
    }

    private void BuildDeclarationIndex(SourceFileSyntax sourceFile)
    {
        var statementCount = sourceFile.Statements.Count;
        _declarationsByName.EnsureCapacity(statementCount);
        _importBindingsByNameStorage?.EnsureCapacity(Math.Max(4, statementCount / 4));
        _localExportNamesStorage?.EnsureCapacity(Math.Max(4, statementCount / 4));
        for (var statementIndex = 0; statementIndex < statementCount; statementIndex++)
        {
            var statement = sourceFile.Statements[statementIndex];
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
                    var variableDeclarations = variableStatement.DeclarationList.Declarations;
                    for (var declarationIndex = 0; declarationIndex < variableDeclarations.Count; declarationIndex++)
                    {
                        var declaration = variableDeclarations[declarationIndex];
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            AddDeclaration(identifier.Value, statement);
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

                    for (var specifierIndex = 0; specifierIndex < import.NamedImports.Count; specifierIndex++)
                    {
                        var specifier = import.NamedImports[specifierIndex];
                        _importBindingsByName[specifier.LocalName.Value] = new ImportBinding(import, specifier.LocalName.Value);
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration when exportDeclaration.ModuleSpecifier is null:
                    for (var specifierIndex = 0; specifierIndex < exportDeclaration.NamedExports.Count; specifierIndex++)
                    {
                        var specifier = exportDeclaration.NamedExports[specifierIndex];
                        var localName = specifier.LocalName.Value;
                        _localExportNames.Add(localName);
                    }

                    break;
            }
        }
    }

    private void AddDeclaration(string name, StatementSyntax statement)
    {
        ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_declarationsByName, name, out var exists);
        if (!exists)
        {
            entry = new DeclarationEntry(statement);
            return;
        }

        entry.Add(statement);
    }

    private void SelectStatement(StatementSyntax statement)
    {
        _selectedStatements.Add(statement);
    }

    private void SelectName(string name)
    {
        if (_importBindingsByNameStorage is { } importBindings &&
            importBindings.TryGetValue(name, out var importBinding))
        {
            _usedImportLocals.Add(importBinding.LocalName);
            return;
        }

        if (!_declarationsByName.TryGetValue(name, out var entry))
        {
            return;
        }

        entry.SelectStatements(_selectedStatements);
    }

    private void SelectNames(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            SelectName(name);
        }
    }

    private HashSet<StatementSyntax>? _queuedStatementsStorage;
    private HashSet<StatementSyntax> _queuedStatements => _queuedStatementsStorage ??= [];

    private static bool IsSideEffectImport(ImportDeclarationSyntax import) =>
        !import.IsTypeOnly &&
        !import.HasNamedImportsClause &&
        import.DefaultImport is null &&
        import.NamespaceImport is null &&
        import.NamedImports.Count == 0;

    private bool HasUsedImportBinding(ImportDeclarationSyntax import)
    {
        var usedImportLocals = _usedImportLocalsStorage;
        if (usedImportLocals is null)
        {
            return false;
        }

        if (import.DefaultImport is not null && usedImportLocals.Contains(import.DefaultImport.Value))
        {
            return true;
        }

        if (import.NamespaceImport is not null && usedImportLocals.Contains(import.NamespaceImport.Value))
        {
            return true;
        }

        return import.NamedImports.Any(specifier => usedImportLocals.Contains(specifier.LocalName.Value));
    }

    private static bool HasExportModifier(StatementSyntax statement) => GetModifiers(statement) is SyntaxModifiers modifiers &&
        (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Default)) != 0;

    private static bool IsAmbientModuleDeclaration(StatementSyntax statement) =>
        statement is ModuleDeclarationSyntax moduleDeclaration &&
        (moduleDeclaration.Keyword == SyntaxKind.GlobalKeyword || moduleDeclaration.Name is not IdentifierNameSyntax);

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

    private void CollectFunctionOverloadImplementations(IReadOnlyList<StatementSyntax> statements)
    {
        HashSet<string>? signatureNames = null;
        foreach (var statement in statements)
        {
            if (statement is FunctionDeclarationSyntax { Body: null } signature &&
                signature.Name.Span.Length > 0)
            {
                (signatureNames ??= new HashSet<string>(StringComparer.Ordinal)).Add(signature.Name.Value);
            }
        }

        if (signatureNames is null)
        {
            return;
        }

        foreach (var statement in statements)
        {
            if (statement is FunctionDeclarationSyntax { Body: not null } implementation &&
                implementation.Name.Span.Length > 0 &&
                signatureNames.Contains(implementation.Name.Value))
            {
                (_overloadImplementationStatementsStorage ??= []).Add(implementation);
            }
        }
    }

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
                if (_overloadImplementationStatementsStorage?.Contains(function) != true)
                {
                    EmitFunction(function, inNamespace, keepExport, parentContext);
                }

                break;
            case ClassDeclarationSyntax classDeclaration:
                EmitClass(classDeclaration, inNamespace, keepExport, parentContext);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                EmitEnum(enumDeclaration, inNamespace, keepExport, inheritedAmbient);
                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                EmitModule(moduleDeclaration, inNamespace, keepExport, inheritedAmbient, parentContext);
                break;
            case ImportEqualsDeclarationSyntax importEquals:
                EmitImportEquals(importEquals);
                break;
            case ExportDeclarationSyntax exportDeclaration:
                EmitExport(exportDeclaration);
                break;
            case ExportAssignmentSyntax exportAssignment:
                EmitExportAssignment(exportAssignment);
                break;
        }
    }

    private void EmitDeclarationPrefix(
        SyntaxModifiers modifiers,
        bool inNamespace,
        bool keepExport,
        bool addDeclare,
        int mappedExportEnd = -1,
        int mappedDeclareEnd = -1,
        int mappedDefaultEnd = -1)
    {
        if (inNamespace)
        {
            if (keepExport && (modifiers & SyntaxModifiers.Export) != 0)
            {
                _writer.Write("export ");
            }

            return;
        }

        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            if (mappedExportEnd >= 0)
            {
                MapSourcePosition(mappedExportEnd - 6);
            }

            _writer.Write("export");
            if (mappedExportEnd >= 0)
            {
                MapSourcePosition(mappedExportEnd);
            }

            _writer.Write(' ');
            if ((modifiers & SyntaxModifiers.Default) != 0)
            {
                if (mappedDefaultEnd >= 0)
                {
                    MapSourcePosition(mappedDefaultEnd - 7);
                }

                _writer.Write("default");
                if (mappedDefaultEnd >= 0)
                {
                    MapSourcePosition(mappedDefaultEnd);
                }

                _writer.Write(' ');
            }
        }
        if (addDeclare && (modifiers & SyntaxModifiers.Default) == 0)
        {
            if (mappedDeclareEnd >= 0)
            {
                MapSourcePosition(mappedDeclareEnd - 7);
            }

            _writer.Write("declare");
            if (mappedDeclareEnd >= 0)
            {
                MapSourcePosition(mappedDeclareEnd);
            }

            _writer.Write(' ');
        }
    }

    private int FindDeclareEnd(SourceText source, int start, int limit, SyntaxModifiers modifiers)
    {
        if (_sourceMap is null || (modifiers & SyntaxModifiers.Declare) == 0)
        {
            return -1;
        }

        var declarePosition = SourceMapRanges.FindToken(source, start, Math.Max(start, limit), "declare");
        return declarePosition >= 0 ? declarePosition + 7 : -1;
    }

    private int FindDefaultEnd(SourceText source, int start, int limit, SyntaxModifiers modifiers)
    {
        if (_sourceMap is null || (modifiers & SyntaxModifiers.Default) == 0)
        {
            return -1;
        }

        var defaultPosition = SourceMapRanges.FindToken(source, start, Math.Max(start, limit), "default");
        return defaultPosition >= 0 ? defaultPosition + 7 : -1;
    }

    private int FindExportEnd(InterfaceDeclarationSyntax declaration) =>
        _sourceMap is null
            ? -1
            : FindExportEnd(declaration.Source, declaration.Span.Start, declaration.Name.Span.Start, declaration.Modifiers);

    private int FindExportEnd(TypeAliasDeclarationSyntax declaration) =>
        _sourceMap is null
            ? -1
            : FindExportEnd(declaration.Source, declaration.Span.Start, declaration.Name.Span.Start, declaration.Modifiers);

    private int FindExportEnd(SourceText source, int start, int nameStart, SyntaxModifiers modifiers)
    {
        if (_sourceMap is null || (modifiers & SyntaxModifiers.Export) == 0)
        {
            return -1;
        }

        var exportPosition = SourceMapRanges.FindToken(source, start, nameStart, "export");
        return exportPosition >= 0 ? exportPosition + 6 : -1;
    }

    private TypePrintContext? PrintTypeParameters(IReadOnlyList<TypeParameterSyntax> typeParameters, TypePrintContext? parentContext = null)
    {
        if (typeParameters.Count == 0)
        {
            return parentContext;
        }

        var used = parentContext?.ScopeNames is not null
            ? new HashSet<string>(parentContext.ScopeNames, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var renames = parentContext?.Renames is not null
            ? new Dictionary<string, string>(parentContext.Renames, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        if (parentContext is not null)
        {
            foreach (var renamed in parentContext.Renames.Values)
            {
                used.Add(renamed);
            }

            foreach (var renamed in parentContext.InferRenames.Values)
            {
                used.Add(renamed);
            }
        }

        var printedNames = new string[typeParameters.Count];
        for (var i = 0; i < typeParameters.Count; i++)
        {
            var original = typeParameters[i].Name.Value;
            var candidate = original;
            if (used.Contains(candidate))
            {
                var suffix = 1;
                do
                {
                    candidate = original + "_" + suffix++;
                }
                while (used.Contains(candidate));
            }

            used.Add(candidate);
            renames[original] = candidate;
            printedNames[i] = candidate;
        }

        var childContext = new TypePrintContext
        {
            ScopeNames = used,
            Renames = renames,
            InferRenames = parentContext?.InferRenames ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ValueTypeAnnotations = parentContext?.ValueTypeAnnotations ?? new Dictionary<string, TypeSyntax>(StringComparer.Ordinal),
            ResolveValueQueries = parentContext?.ResolveValueQueries ?? false,
        };

        _writer.Write('<');
        for (var i = 0; i < typeParameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var parameter = typeParameters[i];
            var map = _sourceMap is not null && parameter.Span.Length > 0;
            if (map)
            {
                EnterNode(parameter);
            }

            if ((parameter.Modifiers & SyntaxModifiers.Const) != 0)
            {
                _writer.Write("const ");
            }

            if ((parameter.Modifiers & SyntaxModifiers.In) != 0)
            {
                _writer.Write("in ");
            }

            if ((parameter.Modifiers & SyntaxModifiers.Out) != 0)
            {
                _writer.Write("out ");
            }

            MapSourcePosition(parameter.Name.Span.Start);
            _writer.Write(printedNames[i]);
            MapSourcePosition(SourceMapRanges.GetEnd(parameter.Name));
            if (parameter.Constraint is not null)
            {
                _writer.Write(" extends ");
                _typePrinter.Print(parameter.Constraint, childContext);
            }

            if (parameter.Default is not null)
            {
                _writer.Write(" = ");
                _typePrinter.Print(parameter.Default, childContext);
            }

            if (map)
            {
                ExitNode(parameter);
            }
        }

        _writer.Write('>');
        return childContext;
    }

    private void EmitInterface(InterfaceDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: (declaration.Modifiers & SyntaxModifiers.Declare) != 0,
            mappedExportEnd: FindExportEnd(declaration),
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers));
        _writer.Write("interface ");
        WriteIdentifier(declaration.Name);
        var context = PrintTypeParameters(declaration.TypeParameters, parentContext);
        if (declaration.Extends.Count > 0)
        {
            var heritageSearchStart = declaration.TypeParameters.Count > 0
                ? SourceMapRanges.GetEnd(declaration.TypeParameters[^1])
                : declaration.Name.Span.End;
            var extendsPosition = SourceMapRanges.FindToken(
                declaration.Source,
                heritageSearchStart,
                declaration.Span.End,
                "extends");
            if (extendsPosition >= 0)
            {
                MapSourcePosition(extendsPosition);
            }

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
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: (declaration.Modifiers & SyntaxModifiers.Declare) != 0,
            mappedExportEnd: FindExportEnd(declaration),
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers));
        _writer.Write("type ");
        WriteIdentifier(declaration.Name);
        var context = PrintTypeParameters(declaration.TypeParameters, parentContext);
        _writer.Write(" = ");
        _typePrinter.Print(declaration.Type, context);
        _writer.Write(';');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitVariable(VariableStatementSyntax statement, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        var declarations = statement.DeclarationList.Declarations;
        var firstDeclarationIndex = 0;
        while (firstDeclarationIndex < declarations.Count &&
               !IntroducesBindingName(declarations[firstDeclarationIndex].Name))
        {
            firstDeclarationIndex++;
        }

        if (firstDeclarationIndex == declarations.Count)
        {
            return;
        }

        EnterNode(statement);
        EmitDeclarationPrefix(
            statement.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: true,
            mappedExportEnd: (statement.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0
                ? FindExportEnd(
                    statement.Source,
                    statement.Span.Start,
                    statement.DeclarationList.Span.Start,
                    statement.Modifiers)
                : -1,
            mappedDefaultEnd: FindDefaultEnd(
                statement.Source,
                statement.Span.Start,
                statement.DeclarationList.Span.Start,
                statement.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                statement.Source,
                statement.Span.Start,
                statement.DeclarationList.Span.Start,
                statement.Modifiers));
        EnterNode(statement.DeclarationList);
        var declarationKind = statement.DeclarationList.IsUsing ? "const" : statement.DeclarationList.DeclarationKind.GetText();
        var hasPatternInitializers = false;
        for (var i = firstDeclarationIndex; i < declarations.Count; i++)
        {
            var declaration = declarations[i];
            if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                HasAnyBindingInitializers(declaration.Name))
            {
                hasPatternInitializers = true;
                break;
            }
        }

        List<(VariableDeclarationSyntax Declaration, NameSyntax Name, DeclaredType? Inferred, bool EmitOriginal)>? emissionItems = null;
        if (hasPatternInitializers)
        {
            emissionItems = [];
            for (var i = firstDeclarationIndex; i < declarations.Count; i++)
            {
                var declaration = declarations[i];
                if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                    HasAnyBindingInitializers(declaration.Name))
                {
                    var patternType = InferVariableDeclarationType(declaration, scope: null);
                    var identifiers = new List<IdentifierNameSyntax>();
                    CollectBindingPatternIdentifiers(declaration.Name, identifiers);
                    if (identifiers.Count == 0)
                    {
                        continue;
                    }

                    var bindingScope = new InferenceScope
                    {
                        SourceFile = SourceFileForNode(declaration) ?? _sourceFile,
                    };
                    BindBindingPatternLocals(declaration.Name, patternType, bindingScope);
                    foreach (var identifier in identifiers)
                    {
                        var identifierType = bindingScope.Locals.TryGetValue(identifier.Value, out var resolved)
                            ? resolved
                            : new KeywordDeclaredType("any");
                        emissionItems.Add((declaration, identifier, identifierType, false));
                    }
                }
                else if (IntroducesBindingName(declaration.Name))
                {
                    emissionItems.Add((declaration, declaration.Name, null, true));
                }
            }
        }

        _writer.Write(declarationKind);
        _writer.Write(' ');
        var emissionCount = emissionItems?.Count ?? declarations.Count - firstDeclarationIndex;
        var wroteDeclaration = false;
        for (var i = 0; i < emissionCount; i++)
        {
            VariableDeclarationSyntax declaration;
            NameSyntax name;
            DeclaredType? flattenedType;
            bool emitOriginal;
            if (emissionItems is null)
            {
                declaration = declarations[firstDeclarationIndex + i];
                if (!IntroducesBindingName(declaration.Name))
                {
                    continue;
                }

                name = declaration.Name;
                flattenedType = null;
                emitOriginal = true;
            }
            else
            {
                (declaration, name, flattenedType, emitOriginal) = emissionItems[i];
            }

            if (wroteDeclaration)
            {
                _writer.Write(", ");
            }

            wroteDeclaration = true;
            EnterNode(declaration);
            WriteBindingName(name);
            if (emitOriginal &&
                declaration.Type is null &&
                declarationKind == "const" &&
                declaration.Initializer is not null &&
                TryGetConstantLiteralText(declaration.Initializer, scope: null, out var literalText))
            {
                _writer.Write(" = ");
                _writer.Write(literalText);
                ExitNode(declaration);
                continue;
            }

            var explicitType = declaration.Type;
            if (emitOriginal && explicitType is not null)
            {
                ReportVariableDeclarationPrivateNames(declaration, _currentDeclarationScope);
                _writer.Write(": ");
                _declaredTypePrinter.Print(explicitType, parentContext);
                ExitNode(declaration);
                continue;
            }

            var inferred = flattenedType ?? InferVariableDeclarationType(declaration, scope: null);
            var isConstUniqueSymbol = emitOriginal &&
                                      declarationKind == "const" &&
                                      declaration.Initializer is CallExpressionSyntax symbolCall &&
                                      IsGlobalSymbolFactoryCall(symbolCall, scope: null);
            if (name is IdentifierNameSyntax identifierName)
            {
                var exportedVariableName = (_sourceFile.IsExternalModule &&
                                           (statement.Modifiers & SyntaxModifiers.Export) != 0)
                    ? identifierName.Value
                    : null;
                CheckSerializedType(inferred, identifierName.Span, exportedVariableName);
            }

            _writer.Write(": ");
            var previousDiagnosticContext = _diagnosticContext;
            _diagnosticContext = new DeclarationDiagnosticContext(
                name is IdentifierNameSyntax identifier ? identifier.Value : name.Source.ToString(name.Span),
                name.Span);
            try
            {
                if (isConstUniqueSymbol)
                {
                    _writer.Write("unique symbol");
                }
                else
                {
                    _declaredTypePrinter.Print(inferred, parentContext);
                }
            }
            finally
            {
                _diagnosticContext = previousDiagnosticContext;
            }
            ExitNode(declaration);
        }

        ExitNode(statement.DeclarationList);
        _writer.Write(';');
        ExitNode(statement);
        _writer.WriteLine();
    }

    private static bool HasAnyBindingInitializers(NameSyntax name, int depth = 0)
    {
        if (depth > 64)
        {
            return false;
        }

        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.Initializer is not null ||
                        HasAnyBindingInitializers(element.Name, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    if (element.Initializer is not null ||
                        HasAnyBindingInitializers(element.Name, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    private static void CollectBindingPatternIdentifiers(
        NameSyntax name,
        List<IdentifierNameSyntax> identifiers,
        int depth = 0)
    {
        if (depth > 64)
        {
            return;
        }

        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (identifier.Value.Length > 0)
                {
                    identifiers.Add(identifier);
                }

                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectBindingPatternIdentifiers(element.Name, identifiers, depth + 1);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    CollectBindingPatternIdentifiers(element.Name, identifiers, depth + 1);
                }

                break;
        }
    }

    private static bool IntroducesBindingName(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax:
                return true;
            case ObjectBindingPatternSyntax objectPattern:
                for (var i = 0; i < objectPattern.Elements.Count; i++)
                {
                    if (IntroducesBindingName(objectPattern.Elements[i].Name))
                    {
                        return true;
                    }
                }

                return false;
            case ArrayBindingPatternSyntax arrayPattern:
                for (var i = 0; i < arrayPattern.Elements.Count; i++)
                {
                    var element = arrayPattern.Elements[i];
                    if (!DeclaredBindingPattern.IsOmittedArrayElement(element) &&
                        IntroducesBindingName(element.Name))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return true;
        }
    }

    private bool TryGetConstantLiteralText(ExpressionSyntax expression, InferenceScope? scope, out string text) =>
        TryGetConstantLiteralText(expression, scope, active: null, out text);

    private bool TryGetConstantLiteralText(
        ExpressionSyntax expression,
        InferenceScope? scope,
        HashSet<VariableDeclarationSyntax>? active,
        out string text)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.StringLiteralExpression:
                text = JsStringCodec.Quote(literal.CookedValue);
                return true;
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.NoSubstitutionTemplateLiteral:
                text = JsStringCodec.Quote(literal.CookedValue);
                return true;
            case LiteralExpressionSyntax literal when literal.Kind is SyntaxKind.NumericLiteralExpression or
                SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression or SyntaxKind.BigIntLiteralExpression:
                text = literal.Source.ToString(literal.Span);
                return true;
            case PrefixUnaryExpressionSyntax
            {
                OperatorToken: SyntaxKind.MinusToken or SyntaxKind.PlusToken,
                Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } numeric,
            } prefix:
                text = (prefix.OperatorToken == SyntaxKind.MinusToken ? "-" : "+") + numeric.Source.ToString(numeric.Span);
                return true;
            case IdentifierExpressionSyntax identifier:
                if (scope?.TryGetLocal(identifier.Value, out _) == true)
                {
                    text = string.Empty;
                    return false;
                }

                var resolved = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
                if (resolved is null ||
                    resolved.Declaration.Statement is not VariableStatementSyntax variableStatement ||
                    variableStatement.DeclarationList.DeclarationKind != SyntaxKind.ConstKeyword ||
                    resolved.Declaration.VariableDeclaration is not { } variableDeclaration ||
                    variableDeclaration.Type is not null ||
                    variableDeclaration.Initializer is not { } initializer)
                {
                    text = string.Empty;
                    return false;
                }

                active ??= new HashSet<VariableDeclarationSyntax>(ReferenceEqualityComparer.Instance);
                if (!active.Add(variableDeclaration))
                {
                    text = string.Empty;
                    return false;
                }

                try
                {
                    return TryGetConstantLiteralText(
                        initializer,
                        new InferenceScope { SourceFile = resolved.File },
                        active,
                        out text);
                }
                finally
                {
                    active.Remove(variableDeclaration);
                }
            default:
                text = string.Empty;
                return false;
        }
    }

    private void EmitFunction(FunctionDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: true,
            mappedExportEnd: (declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0
                ? FindExportEnd(
                    declaration.Source,
                    declaration.Span.Start,
                    declaration.Name.Span.Length > 0 ? declaration.Name.Span.Start : declaration.Span.End,
                    declaration.Modifiers)
                : -1,
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Length > 0 ? declaration.Name.Span.Start : declaration.Span.End,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Length > 0 ? declaration.Name.Span.Start : declaration.Span.End,
                declaration.Modifiers));
        _writer.Write("function");
        if (declaration.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }
        else
        {
            _writer.Write(' ');
        }

        var functionContext = PrintTypeParameters(declaration.TypeParameters, parentContext);
        var functionScope = CreateBindingAwareFunctionScope(declaration, parent: null);
        _writer.Write('(');
        for (var i = 0; i < declaration.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            PrintParameterSignature(
                declaration.Parameters[i],
                functionContext,
                includeParameterProperties: false,
                stripParameterProperties: false,
                functionScope,
                IsOptionalDeclarationParameter(declaration.Parameters, i));
        }

        _writer.Write(')');
        var returnType = declaration.ReturnType is not null
            ? new SyntaxDeclaredType(declaration.ReturnType)
            : InferFunctionReturnTypeWithBindingPatterns(declaration);
        if (declaration.ReturnType is null)
        {
            var returnDiagnosticSpan = declaration.Name.Span.Length > 0 ? declaration.Name.Span : declaration.Span;
            CheckSerializedType(returnType, returnDiagnosticSpan);
        }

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
        InferenceScope? scope,
        bool optionalInDeclaration)
    {
        EnterNode(parameter);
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
        if (optionalInDeclaration)
        {
            var questionPosition = FindOptionalTokenPosition(parameter.Name);
            _writer.Write('?');
            if (questionPosition >= 0)
            {
                MapSourcePosition(questionPosition + 1);
            }
        }

        DeclaredType type;
        if (parameter.Type is not null)
        {
            type = new SyntaxDeclaredType(parameter.Type);
        }
        else if (parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                 ShouldInferBindingPatternType(parameter.Name, parameter.Initializer))
        {
            type = InferBindingPatternParameterType(parameter.Name, scope);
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

        if (parameter.Initializer is not null && !parameter.IsRest && !optionalInDeclaration && _strictNullChecks)
        {
            type = AddUndefinedToDeclaredType(type);
        }
        else if (optionalInDeclaration &&
                 includeParameterProperties &&
                 parameter.IsOptional &&
                 parameter.Type is not null &&
                 _strictNullChecks &&
                 (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
        {
            type = AddUndefinedToDeclaredType(type);
        }

        _writer.Write(": ");
        _declaredTypePrinter.Print(type, context);
        ExitNode(parameter);
    }

    private static bool IsOptionalDeclarationParameter(IReadOnlyList<ParameterSyntax> parameters, int index)
    {
        var parameter = parameters[index];
        if (parameter.IsOptional || parameter.IsRest)
        {
            return parameter.IsOptional;
        }

        if (parameter.Initializer is null)
        {
            return false;
        }

        for (var i = index + 1; i < parameters.Count; i++)
        {
            if (parameters[i].IsRest)
            {
                // A trailing rest parameter does not make an earlier defaulted parameter
                // required in a declaration signature.
                continue;
            }

            if (!IsOptionalDeclarationParameter(parameters, i))
            {
                return false;
            }
        }

        return true;
    }

    private static DeclaredType AddUndefinedToDeclaredType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "any" or "undefined" } => type,
        SyntaxDeclaredType syntax when TypeSyntaxContainsUndefined(syntax.Syntax) => type,
        UnionDeclaredType union when union.Types.Any(static item => item is KeywordDeclaredType { Keyword: "undefined" }) => type,
        _ => new UnionDeclaredType([type, new KeywordDeclaredType("undefined")]),
    };

    private static bool TypeSyntaxContainsUndefined(TypeSyntax syntax) => syntax switch
    {
        KeywordTypeSyntax { Kind: SyntaxKind.UndefinedType } => true,
        UnionTypeSyntax union => union.Types.Any(TypeSyntaxContainsUndefined),
        ParenthesizedTypeSyntax parenthesized => TypeSyntaxContainsUndefined(parenthesized.Type),
        _ => false,
    };

    private static int FindOptionalTokenPosition(NameSyntax name)
    {
        var position = SourceMapRanges.SkipTrivia(name.Source, SourceMapRanges.GetEnd(name));
        return position < name.Source.Bytes.Length && name.Source.Bytes[position] == (byte)'?'
            ? position
            : -1;
    }

    private void EmitClass(ClassDeclarationSyntax declaration, bool inNamespace = false, bool keepExport = false, TypePrintContext? parentContext = null)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: true,
            mappedExportEnd: (declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0
                ? FindExportEnd(
                    declaration.Source,
                    declaration.Span.Start,
                    declaration.Name is not null
                        ? declaration.Name.Span.Start
                        : declaration.Members.Count > 0 ? declaration.Members[0].Span.Start : declaration.Span.End,
                    declaration.Modifiers)
                : -1,
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name is not null
                    ? declaration.Name.Span.Start
                    : declaration.Members.Count > 0 ? declaration.Members[0].Span.Start : declaration.Span.End,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name is not null
                    ? declaration.Name.Span.Start
                    : declaration.Members.Count > 0 ? declaration.Members[0].Span.Start : declaration.Span.End,
                declaration.Modifiers));
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            WriteMappedModifier(declaration, "abstract");
        }

        _writer.Write("class");
        if (declaration.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }

        var classContext = PrintTypeParameters(declaration.TypeParameters, parentContext);
        PrintHeritage(declaration.HeritageClauses, classContext);
        _writer.WriteLine(" {");
        _writer.Indent();

        if (declaration.Members.Any(IsPrivateIdentifierMember))
        {
            _writer.WriteLine("#private;");
        }

        var overloadImplementations = CollectClassOverloadImplementations(declaration.Members);
        var expandParameterProperties = true;
        if (expandParameterProperties)
        {
            var constructor = declaration.Members.OfType<ConstructorDeclarationSyntax>()
                .FirstOrDefault(static member => member.Body is not null) ??
                declaration.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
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
            if (IsPrivateIdentifierMember(member) || overloadImplementations.Contains(member))
            {
                continue;
            }

            EmitClassMember(declaration, member, classContext, classScope, expandParameterProperties);
        }

        _writer.Unindent();
        _writer.Write('}');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private static HashSet<ClassElementSyntax> CollectClassOverloadImplementations(
        IReadOnlyList<ClassElementSyntax> members)
    {
        var result = new HashSet<ClassElementSyntax>();
        var methodSignatures = new HashSet<string>(StringComparer.Ordinal);
        var hasConstructorSignature = false;
        foreach (var member in members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax { Body: null }:
                    hasConstructorSignature = true;
                    break;
                case MethodDeclarationSyntax { Body: null } signature:
                    methodSignatures.Add(GetClassMemberOverloadName(signature.Name));
                    break;
            }
        }

        if (!hasConstructorSignature && methodSignatures.Count == 0)
        {
            return result;
        }

        foreach (var member in members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax { Body: not null } when hasConstructorSignature:
                    result.Add(member);
                    break;
                case MethodDeclarationSyntax { Body: not null } implementation when
                    methodSignatures.Contains(GetClassMemberOverloadName(implementation.Name)):
                    result.Add(member);
                    break;
            }
        }

        return result;
    }

    private static string GetClassMemberOverloadName(NameSyntax name) =>
        name is ComputedPropertyNameSyntax computed
            ? "[" + computed.Source.ToString(computed.Span) + "]"
            : name.Value;

    private void EmitParameterProperty(ParameterSyntax parameter, TypePrintContext? context)
    {
        if ((parameter.Modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((parameter.Modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((parameter.Modifiers & SyntaxModifiers.Readonly) != 0) _writer.Write("readonly ");
        WriteBindingName(parameter.Name);
        if (parameter.IsOptional)
        {
            _writer.Write('?');
        }

        if ((parameter.Modifiers & SyntaxModifiers.Private) == 0)
        {
            var type = parameter.Type is not null
                ? new SyntaxDeclaredType(parameter.Type)
                : InferVariableDeclarationType(new VariableDeclarationSyntax(parameter.Source, parameter.Span, parameter.Name, false, null, parameter.Initializer), scope: null);
            if (parameter.IsOptional && parameter.Type is not null && _strictNullChecks)
            {
                type = AddUndefinedToDeclaredType(type);
            }
            _writer.Write(": ");
            _declaredTypePrinter.Print(type, context);
        }

        _writer.WriteLine(";");
    }

    private static NameSyntax? GetClassMemberName(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Name,
        MethodDeclarationSyntax method => method.Name,
        GetAccessorDeclarationSyntax getter => getter.Name,
        SetAccessorDeclarationSyntax setter => setter.Name,
        _ => null,
    };

    private static bool IsPrivateIdentifierName(NameSyntax name) =>
        name.Kind == SyntaxKind.PrivateIdentifier ||
        (name is IdentifierNameSyntax identifier && identifier.Value.StartsWith("#", StringComparison.Ordinal));

    private static bool IsPrivateIdentifierMember(ClassElementSyntax member) =>
        GetClassMemberName(member) is { } name && IsPrivateIdentifierName(name);

    private void PrintHeritage(IReadOnlyList<HeritageClauseSyntax> clauses, TypePrintContext? context)
    {
        foreach (var clause in clauses)
        {
            if (clause.Token == SyntaxKind.ExtendsKeyword)
            {
                MapSourcePosition(SourceMapRanges.GetStart(clause));
                _writer.Write(" extends ");
            }
            else if (clause.Token == SyntaxKind.ImplementsKeyword)
            {
                MapSourcePosition(SourceMapRanges.GetStart(clause));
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
                EnterNode(expression.Expression);
                _writer.WriteUtf8(expression.Expression.Source.Slice(expression.Expression.Span));
                ExitNode(expression.Expression);
                _typePrinter.PrintTypeArguments(expression.TypeArguments, context);
            }

            ExitNode(clause);
        }
    }

    private void EmitClassMember(
        ClassDeclarationSyntax declaration,
        ClassElementSyntax member,
        TypePrintContext? classContext,
        InferenceScope classScope,
        bool stripParameterPropertyModifiers)
    {
        switch (member)
        {
            case PropertyDeclarationSyntax property:
                EnterNode(property);
                EmitMemberModifiers(property, property.Modifiers);
                if ((property.Modifiers & SyntaxModifiers.Accessor) != 0)
                {
                    WriteMappedModifier(property, "accessor");
                }

                PrintName(property.Name);
                if (property.IsOptional)
                {
                    var questionPosition = FindOptionalTokenPosition(property.Name);
                    _writer.Write('?');
                    if (questionPosition >= 0)
                    {
                        MapSourcePosition(questionPosition + 1);
                    }
                }

                if ((property.Modifiers & SyntaxModifiers.Private) != 0)
                {
                    _writer.Write(';');
                    ExitNode(property);
                    _writer.WriteLine();
                    break;
                }

                if (property.Type is null &&
                    (property.Modifiers & SyntaxModifiers.Readonly) != 0 &&
                    property.Initializer is not null &&
                    TryGetConstantLiteralText(property.Initializer, classScope, out var propertyLiteral))
                {
                    _writer.Write(" = ");
                    _writer.Write(propertyLiteral);
                    _writer.Write(';');
                    ExitNode(property);
                    _writer.WriteLine();
                    break;
                }

                var propertyType = property.Type is not null
                    ? new SyntaxDeclaredType(property.Type)
                    : property.Initializer is not null
                        ? InferExpressionType(property.Initializer, classScope)
                        : new KeywordDeclaredType("any");
                if (property.Type is null)
                {
                    CheckSerializedType(propertyType, property.Name.Span);
                }

                _writer.Write(": ");
                _declaredTypePrinter.Print(propertyType, classContext);
                _writer.Write(';');
                ExitNode(property);
                _writer.WriteLine();
                break;
            case ConstructorDeclarationSyntax constructor:
                EnterNode(constructor);
                EmitMethodModifiers(constructor, constructor.Modifiers);
                _writer.Write("constructor(");
                for (var i = 0; i < constructor.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    PrintParameterSignature(
                        constructor.Parameters[i],
                        classContext,
                        includeParameterProperties: true,
                        stripParameterPropertyModifiers,
                        classScope,
                        IsOptionalDeclarationParameter(constructor.Parameters, i));
                }

                _writer.Write(");");
                ExitNode(constructor);
                _writer.WriteLine();
                break;
            case MethodDeclarationSyntax method:
                EnterNode(method);
                EmitMethodModifiers(method, method.Modifiers);
                PrintName(method.Name);
                if (method.IsOptional)
                {
                    var questionPosition = FindOptionalTokenPosition(method.Name);
                    _writer.Write('?');
                    if (questionPosition >= 0)
                    {
                        MapSourcePosition(questionPosition + 1);
                    }
                }

                var methodContext = PrintTypeParameters(method.TypeParameters, classContext);
                var methodReturn = method.ReturnType is not null
                    ? new SyntaxDeclaredType(method.ReturnType)
                    : method.Body is not null
                        ? InferMethodReturnType(method, classScope)
                        : new KeywordDeclaredType("any");
                if (method.ReturnType is null && method.Body is not null)
                {
                    CheckSerializedType(methodReturn, method.Name.Span);
                }

                var computedAnyMethod = method.Name is ComputedPropertyNameSyntax computedMethodName &&
                    InferExpressionType(computedMethodName.Expression, classScope) is KeywordDeclaredType { Keyword: "any" };
                _writer.Write(computedAnyMethod ? ": (" : "(");
                for (var i = 0; i < method.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    PrintParameterSignature(
                        method.Parameters[i],
                        methodContext,
                        includeParameterProperties: false,
                        stripParameterProperties: false,
                        scope: null,
                        IsOptionalDeclarationParameter(method.Parameters, i));
                }

                _writer.Write(')');
                _writer.Write(computedAnyMethod ? " => " : ": ");
                _declaredTypePrinter.Print(methodReturn, methodContext);
                _writer.Write(';');
                ExitNode(method);
                _writer.WriteLine();
                break;
            case GetAccessorDeclarationSyntax getter:
                EnterNode(getter);
                EmitMethodModifiers(getter, getter.Modifiers);
                _writer.Write("get ");
                PrintName(getter.Name);
                _writer.Write('(');
                PrintParameterList(getter.Parameters, classContext, classScope);
                _writer.Write(')');
                var getterReturn = InferGetterReturnType(declaration, getter, classScope);
                if (getter.ReturnType is null)
                {
                    CheckSerializedType(getterReturn, getter.Name.Span);
                }

                _writer.Write(": ");
                _declaredTypePrinter.Print(getterReturn, classContext);
                _writer.Write(';');
                ExitNode(getter);
                _writer.WriteLine();
                break;
            case SetAccessorDeclarationSyntax setter:
                EnterNode(setter);
                EmitMethodModifiers(setter, setter.Modifiers);
                _writer.Write("set ");
                PrintName(setter.Name);
                _writer.Write('(');
                var setterScope = new InferenceScope { Parent = classScope, ClassDeclaration = classScope.ClassDeclaration };
                var matchingGetter = declaration.Members
                    .OfType<GetAccessorDeclarationSyntax>()
                    .FirstOrDefault(candidate => candidate.Name.Value == setter.Name.Value);
                if (matchingGetter is not null && setter.Parameters.Count == 1 && setter.Parameters[0].Name is IdentifierNameSyntax setterParameter)
                {
                    setterScope.Locals[setterParameter.Value] = matchingGetter.ReturnType is not null
                        ? new SyntaxDeclaredType(matchingGetter.ReturnType)
                        : matchingGetter.Body is not null
                            ? InferAccessorReturnType(matchingGetter.Body, classScope)
                            : new KeywordDeclaredType("any");
                }

                PrintParameterList(setter.Parameters, classContext, setterScope);
                _writer.Write(");");
                ExitNode(setter);
                _writer.WriteLine();
                break;
            case ClassIndexSignatureSyntax index:
                EnterNode(index);
                EmitMemberModifiers(index, index.Modifiers);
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

            PrintParameterSignature(
                parameters[i],
                context,
                includeParameterProperties: false,
                stripParameterProperties: false,
                scope,
                IsOptionalDeclarationParameter(parameters, i));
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

        if (_methodReturnCache.TryGetValue(method, out var cached))
        {
            return cached;
        }

        _methodReturnCache[method] = new KeywordDeclaredType("any");
        var scope = new InferenceScope
        {
            Parent = classScope,
            ClassDeclaration = classScope.ClassDeclaration,
            SourceFile = classScope.SourceFile ?? _sourceFile,
        };
        BindParameterLocals(method.Parameters, scope);

        var returns = new List<DeclaredType>();
        CollectReturnTypes(method.Body.Statements, scope, returns);
        var inferred = returns.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returns);
        _methodReturnCache[method] = inferred;
        return inferred;
    }

    private DeclaredType InferAccessorReturnType(BlockSyntax body, InferenceScope classScope)
    {
        var scope = new InferenceScope
        {
            Parent = classScope,
            ClassDeclaration = classScope.ClassDeclaration,
            SourceFile = classScope.SourceFile ?? _sourceFile,
        };
        var returns = new List<DeclaredType>();
        CollectReturnTypes(body.Statements, scope, returns);
        return returns.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returns);
    }

    private DeclaredType InferGetterReturnType(
        ClassDeclarationSyntax declaration,
        GetAccessorDeclarationSyntax getter,
        InferenceScope classScope)
    {
        if (getter.ReturnType is not null)
        {
            return new SyntaxDeclaredType(getter.ReturnType);
        }

        foreach (var candidate in declaration.Members)
        {
            if (candidate is SetAccessorDeclarationSyntax setter &&
                setter.Name.Value == getter.Name.Value &&
                (setter.Modifiers & SyntaxModifiers.Static) == (getter.Modifiers & SyntaxModifiers.Static) &&
                setter.Parameters.Count > 0)
            {
                var parameterType = setter.Parameters[0].Type;
                if (parameterType is not null)
                {
                    return new SyntaxDeclaredType(parameterType);
                }

                break;
            }
        }

        return getter.Body is not null
            ? InferAccessorReturnType(getter.Body, classScope)
            : new KeywordDeclaredType("any");
    }

    private void EmitMemberModifiers(SyntaxNode member, SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) WriteMappedModifier(member, "public");
        if ((modifiers & SyntaxModifiers.Private) != 0) WriteMappedModifier(member, "private");
        if ((modifiers & SyntaxModifiers.Protected) != 0) WriteMappedModifier(member, "protected");
        if ((modifiers & SyntaxModifiers.Static) != 0) WriteMappedModifier(member, "static");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) WriteMappedModifier(member, "abstract");
        if ((modifiers & SyntaxModifiers.Readonly) != 0) WriteMappedModifier(member, "readonly");
    }

    private void EmitMethodModifiers(SyntaxNode member, SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) WriteMappedModifier(member, "public");
        if ((modifiers & SyntaxModifiers.Private) != 0) WriteMappedModifier(member, "private");
        if ((modifiers & SyntaxModifiers.Protected) != 0) WriteMappedModifier(member, "protected");
        if ((modifiers & SyntaxModifiers.Static) != 0) WriteMappedModifier(member, "static");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) WriteMappedModifier(member, "abstract");
    }

    private void WriteMappedModifier(SyntaxNode member, string keyword)
    {
        var limit = member switch
        {
            PropertyDeclarationSyntax property => property.Name.Span.Start,
            MethodDeclarationSyntax method => method.Name.Span.Start,
            GetAccessorDeclarationSyntax getter => getter.Name.Span.Start,
            SetAccessorDeclarationSyntax setter => setter.Name.Span.Start,
            ClassIndexSignatureSyntax index => index.ParameterName.Span.Start,
            ClassDeclarationSyntax declaration when declaration.Name is not null => declaration.Name.Span.Start,
            ClassExpressionSyntax expression when expression.Name is not null => expression.Name.Span.Start,
            _ => member.Span.End,
        };
        var keywordPosition = SourceMapRanges.FindToken(member.Source, member.Span.Start, limit, keyword);
        if (keywordPosition >= 0)
        {
            MapSourcePosition(keywordPosition);
        }

        _writer.Write(keyword);
        if (keywordPosition >= 0)
        {
            MapSourcePosition(keywordPosition + keyword.Length);
        }

        _writer.Write(' ');
    }

    private void EmitEnum(
        EnumDeclarationSyntax declaration,
        bool inNamespace = false,
        bool keepExport = false,
        bool inheritedAmbient = false)
    {
        EnterNode(declaration);
        var isConst = (declaration.Modifiers & SyntaxModifiers.Const) != 0;
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: true,
            mappedExportEnd: (declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0
                ? FindExportEnd(
                    declaration.Source,
                    declaration.Span.Start,
                    declaration.Name.Span.Start,
                    declaration.Modifiers)
                : -1,
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers));
        _writer.Write(isConst ? "const enum " : "enum ");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(" {");
        _writer.Indent();
        var previousMembers = new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal);
        var previousValue = EnumConstantValue.Unknown;
        var hasPrevious = false;
        var isAmbient = inheritedAmbient || (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
        for (var memberIndex = 0; memberIndex < declaration.Members.Count; memberIndex++)
        {
            var member = declaration.Members[memberIndex];
            EnterNode(member);
            PrintName(member.Name);
            var value = EnumConstantValue.Unknown;
            if (member.Initializer is not null)
            {
                if (EnumConstantEvaluator.TryEvaluate(
                        member.Initializer,
                        previousMembers,
                        out value,
                        declaration.Name.Value,
                        ResolveEnumConstInitializer) &&
                    value.IsKnown)
                {
                    _writer.Write(" = ");
                    _writer.Write(value.ToLiteral());
                }
            }
            else if (isAmbient && !isConst)
            {
                value = EnumConstantValue.Unknown;
            }
            else if (!hasPrevious)
            {
                value = EnumConstantValue.FromNumber(0);
                _writer.Write(" = ");
                _writer.Write(value.ToLiteral());
            }
            else if (previousValue.Kind == EnumConstantValueKind.Number)
            {
                value = EnumConstantValue.FromNumber(previousValue.Number + 1);
                _writer.Write(" = ");
                _writer.Write(value.ToLiteral());
            }

            previousMembers[GetEnumMemberName(member.Name)] = value;
            previousValue = value;
            hasPrevious = true;

            if (memberIndex + 1 < declaration.Members.Count)
            {
                _writer.Write(',');
            }

            ExitNode(member);
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.Write('}');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private static string GetEnumMemberName(NameSyntax name)
    {
        if (name is LiteralNameSyntax && name.Kind == SyntaxKind.StringLiteral)
        {
            var decoded = JsStringLiteralDecoder.DecodeQuoted(name.Source.Slice(name.Span));
            return decoded.IsValid ? decoded.Value : name.Value[1..^1];
        }

        return name.Text;
    }

    private ExpressionSyntax? ResolveEnumConstInitializer(string name)
    {
        if (_enumConstInitializersStorage is null)
        {
            _enumConstInitializersStorage = new Dictionary<string, Dictionary<string, ExpressionSyntax>>(StringComparer.Ordinal);
            if (_sourceFile is not null)
            {
                Collect(_sourceFile.Statements, string.Empty);
            }

            foreach (var file in _projectFilesByPath.Values)
            {
                if (file is not null && !ReferenceEquals(file, _sourceFile))
                {
                    Collect(file.Statements, string.Empty);
                }
            }
        }

        for (var length = _namespacePath.Count; length >= 0; length--)
        {
            var pathKey = string.Join('\0', _namespacePath.Take(length));
            if (_enumConstInitializersStorage.TryGetValue(pathKey, out var scope) &&
                scope.TryGetValue(name, out var initializer))
            {
                return initializer;
            }
        }

        return null;

        void Collect(IReadOnlyList<StatementSyntax> statements, string pathKey)
        {
            foreach (var statement in statements)
            {
                switch (statement)
                {
                    case VariableStatementSyntax variable
                        when variable.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword:
                        foreach (var declaration in variable.DeclarationList.Declarations)
                        {
                            if (declaration.Type is null &&
                                declaration.Initializer is { } initializer &&
                                declaration.Name is IdentifierNameSyntax identifier)
                            {
                                if (!_enumConstInitializersStorage.TryGetValue(pathKey, out var scope))
                                {
                                    scope = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
                                    _enumConstInitializersStorage[pathKey] = scope;
                                }

                                scope.TryAdd(identifier.Value, initializer);
                            }
                        }

                        break;
                    case ModuleDeclarationSyntax moduleDeclaration
                        when moduleDeclaration.Name is IdentifierNameSyntax moduleName:
                        var nestedPath = pathKey.Length == 0
                            ? moduleName.Value
                            : pathKey + "\0" + moduleName.Value;
                        if (moduleDeclaration.Body is ModuleBlockSyntax moduleBlock)
                        {
                            Collect(moduleBlock.Statements, nestedPath);
                        }
                        else if (moduleDeclaration.Body is StatementSyntax nestedStatement)
                        {
                            Collect([nestedStatement], nestedPath);
                        }

                        break;
                    case BlockSyntax block:
                        Collect(block.Statements, pathKey);
                        break;
                }
            }
        }
    }

    private void EmitModule(
        ModuleDeclarationSyntax declaration,
        bool inNamespace,
        bool keepExport,
        bool inheritedAmbient,
        TypePrintContext? parentContext)
    {
        EnterNode(declaration);
        EmitDeclarationPrefix(
            declaration.Modifiers,
            inNamespace,
            keepExport,
            addDeclare: true,
            mappedExportEnd: (declaration.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Default)) != 0
                ? FindExportEnd(
                    declaration.Source,
                    declaration.Span.Start,
                    declaration.Name.Span.Start,
                    declaration.Modifiers)
                : -1,
            mappedDefaultEnd: FindDefaultEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers),
            mappedDeclareEnd: FindDeclareEnd(
                declaration.Source,
                declaration.Span.Start,
                declaration.Name.Span.Start,
                declaration.Modifiers));
        if (declaration.Keyword == SyntaxKind.GlobalKeyword)
        {
            var globalPosition = SourceMapRanges.FindToken(
                declaration.Source,
                declaration.Span.Start,
                declaration.Span.End,
                "global");
            if (globalPosition >= 0)
            {
                MapSourcePosition(globalPosition);
                _writer.Write("global");
                MapSourcePosition(globalPosition + 6);
            }
            else
            {
                _writer.Write("global");
            }
        }
        else
        {
            _writer.Write(declaration.Keyword == SyntaxKind.NamespaceKeyword ? "namespace " : "module ");
            WriteIdentifier(declaration.Name);
        }

        if (declaration.Body is ModuleBlockSyntax block)
        {
            var ambient = inheritedAmbient || (declaration.Modifiers & SyntaxModifiers.Declare) != 0;
            _namespacePath.Add(declaration.NameText);
            try
            {
                EmitModuleBlock(block, ambient, SourceMapRanges.GetEnd(declaration), declaration);
            }
            finally
            {
                _namespacePath.RemoveAt(_namespacePath.Count - 1);
            }
        }
        else if (declaration.Body is ModuleDeclarationSyntax nested)
        {
            _writer.Write('.');
            WriteIdentifier(nested.Name);
            if (nested.Body is ModuleBlockSyntax nestedBlock)
            {
                _namespacePath.Add(declaration.NameText);
                _namespacePath.Add(nested.NameText);
                try
                {
                    EmitModuleBlock(
                        nestedBlock,
                        inheritedAmbient || (declaration.Modifiers & SyntaxModifiers.Declare) != 0,
                        SourceMapRanges.GetEnd(nested),
                        nested,
                        declaration);
                }
                finally
                {
                    _namespacePath.RemoveAt(_namespacePath.Count - 1);
                    _namespacePath.RemoveAt(_namespacePath.Count - 1);
                }
            }
            else
            {
                _writer.Write(';');
                ExitNode(nested);
                ExitNode(declaration);
                _writer.WriteLine();
            }
        }
        else
        {
            _writer.Write(';');
            ExitNode(declaration);
            _writer.WriteLine();
        }
    }

    private void EmitModuleBlock(ModuleBlockSyntax block, bool ambient, int enclosingEnd = -1, params SyntaxNode[] closingNodes)
    {
        CollectFunctionOverloadImplementations(block.Statements);
        _writer.Write(' ');
        MapSourcePosition(SourceMapRanges.GetStart(block));
        _writer.Write('{');
        _writer.WriteLine();
        _writer.Indent();
        var previousVisibilityScope = _currentDeclarationScope;
        _currentDeclarationScope = CreateScopeVisibilityIfNeeded(
            block.Statements,
            isGlobalScript: false,
            isAmbientScope: ambient,
            outer: previousVisibilityScope);
        try
        {
            if (ambient)
            {
                foreach (var statement in block.Statements)
                {
                    if (IsDeclarationStatement(statement) ||
                        statement is ExportDeclarationSyntax or ExportAssignmentSyntax)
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
        }
        finally
        {
            _currentDeclarationScope = previousVisibilityScope;
        }

        _writer.Unindent();
        _writer.Write('}');
        MapSourcePosition(enclosingEnd >= 0 ? enclosingEnd : SourceMapRanges.GetEnd(block));
        foreach (var closingNode in closingNodes)
        {
            ExitNode(closingNode);
        }

        _writer.WriteLine();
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
            EnterNode(import);
            var sideEffectModulePosition = _sourceMap is null
                ? -1
                : SourceMapRanges.FindText(import.Source, import.Span.Start, import.Span.End, import.ModuleSpecifier);
            _writer.Write("import ");
            WriteMappedModuleSpecifier(sideEffectModulePosition, import.ModuleSpecifier);
            EmitImportAttributes(import.ImportAttributes);
            _writer.Write(';');
            ExitNode(import);
            _writer.WriteLine();
            return;
        }

        var usedImportLocals = _usedImportLocalsStorage;
        var keepDefault = import.DefaultImport is not null && usedImportLocals?.Contains(import.DefaultImport.Value) == true;
        var keepNamespace = import.NamespaceImport is not null && usedImportLocals?.Contains(import.NamespaceImport.Value) == true;
        var keptSpecifiers = usedImportLocals is null
            ? []
            : import.NamedImports.Where(specifier => usedImportLocals.Contains(specifier.LocalName.Value)).ToArray();
        if (!keepDefault && !keepNamespace && keptSpecifiers.Length == 0)
        {
            return;
        }

        EnterNode(import);
        var modulePosition = _sourceMap is null
            ? -1
            : SourceMapRanges.FindText(import.Source, import.Span.Start, import.Span.End, import.ModuleSpecifier);
        var searchEnd = modulePosition >= 0 ? modulePosition : import.Span.End;
        var importKeywordPosition = _sourceMap is null
            ? -1
            : SourceMapRanges.FindToken(import.Source, import.Span.Start, searchEnd, "import");
        var clauseStart = importKeywordPosition >= 0
            ? SourceMapRanges.SkipTrivia(import.Source, importKeywordPosition + 6, searchEnd)
            : -1;
        var clauseEnd = -1;
        if (_sourceMap is not null)
        {
            if (import.NamedImports.Count > 0)
            {
                var openBrace = clauseStart >= 0
                    ? SourceMapRanges.FindByteForward(import.Source, clauseStart, searchEnd, (byte)'{')
                    : -1;
                var closeBrace = openBrace >= 0
                    ? SourceMapRanges.FindByteForward(import.Source, openBrace + 1, searchEnd, (byte)'}')
                    : -1;
                if (closeBrace >= 0)
                {
                    clauseEnd = closeBrace + 1;
                }
            }
            else if (import.NamespaceImport is not null)
            {
                clauseEnd = SourceMapRanges.GetEnd(import.NamespaceImport);
            }
            else if (import.DefaultImport is not null)
            {
                clauseEnd = SourceMapRanges.GetEnd(import.DefaultImport);
            }
        }

        _writer.Write("import ");
        if (clauseStart >= 0)
        {
            MapSourcePosition(clauseStart);
        }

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

            if (_sourceMap is not null && import.NamespaceImport is not null)
            {
                var starPosition = SourceMapRanges.FindByteForward(
                    import.Source,
                    Math.Max(0, clauseStart),
                    import.NamespaceImport.Span.Start,
                    (byte)'*');
                if (starPosition >= 0)
                {
                    MapSourcePosition(starPosition);
                }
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

            if (_sourceMap is not null)
            {
                var openBrace = SourceMapRanges.FindByteForward(
                    import.Source,
                    Math.Max(0, clauseStart),
                    searchEnd,
                    (byte)'{');
                if (openBrace >= 0)
                {
                    MapSourcePosition(openBrace);
                }
            }

            _writer.Write("{ ");
            for (var i = 0; i < keptSpecifiers.Length; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var item = keptSpecifiers[i];
                EnterNode(item);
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

                ExitNode(item);
            }

            _writer.Write(" }");
        }

        if (clauseEnd >= 0)
        {
            MapSourcePosition(clauseEnd);
        }

        _writer.Write(" from ");
        WriteMappedModuleSpecifier(modulePosition, import.ModuleSpecifier);
        EmitImportAttributes(import.ImportAttributes);
        _writer.Write(';');
        ExitNode(import);
        _writer.WriteLine();
    }

    private void WriteMappedModuleSpecifier(int position, string moduleSpecifier)
    {
        if (position < 0)
        {
            _writer.Write(moduleSpecifier);
            return;
        }

        MapSourcePosition(position);
        _writer.Write(moduleSpecifier);
        MapSourcePosition(position + SourceMapRanges.GetUtf8ByteLength(moduleSpecifier));
    }

    private void EmitImportAttributes(ImportAttributesSyntax? attributes)
    {
        if (attributes is null || attributes.Attributes.Count == 0)
        {
            return;
        }

        // Provenance: pinned typescript-go internal/transformers/declarations/transform.go
        // tryGetResolutionModeOverride. Declarations retain only a valid resolution-mode
        // override; arbitrary type/json attributes are erased.
        var retained = attributes.Attributes.FirstOrDefault(IsResolutionModeOverrideAttribute);
        if (retained is null)
        {
            return;
        }

        _writer.Write(attributes.Keyword == SyntaxKind.AssertKeyword ? " assert { " : " with { ");
        WriteIdentifier(retained.Name);
        _writer.Write(": ");
        _writer.WriteUtf8(retained.Value.Source.Slice(retained.Value.Span));

        _writer.Write(" }");
    }

    private static bool IsResolutionModeOverrideAttribute(ImportAttributeSyntax attribute)
    {
        var rawName = attribute.Name.Source.Slice(attribute.Name.Span);
        var name = rawName.Length >= 2 && rawName[0] is (byte)'\'' or (byte)'"'
            ? TypeScriptCS.StringUtil.JsStringLiteralDecoder.DecodeQuoted(rawName).Value
            : attribute.Name.Value;
        if (!string.Equals(name, "resolution-mode", StringComparison.Ordinal))
        {
            return false;
        }

        return attribute.Value is LiteralExpressionSyntax
        {
            Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            CookedValue: "import" or "require",
        };
    }

    private void EmitExport(ExportDeclarationSyntax export)
    {
        EnterNode(export);
        var modulePosition = export.ModuleSpecifier is null || _sourceMap is null
            ? -1
            : SourceMapRanges.FindText(export.Source, export.Span.Start, export.Span.End, export.ModuleSpecifier);
        var searchEnd = modulePosition >= 0 ? modulePosition : export.Span.End;
        _writer.Write("export ");
        if (export.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        if (export.NamespaceExport is not null)
        {
            if (_sourceMap is not null)
            {
                var starPosition = SourceMapRanges.FindByteForward(export.Source, export.Span.Start, searchEnd, (byte)'*');
                if (starPosition >= 0)
                {
                    MapSourcePosition(starPosition);
                }
            }

            _writer.Write("* as ");
            WriteIdentifier(export.NamespaceExport);
            if (export.ModuleSpecifier is not null)
            {
                _writer.Write(" from ");
                WriteMappedModuleSpecifier(modulePosition, export.ModuleSpecifier);
            }

            EmitImportAttributes(export.ImportAttributes);
            _writer.Write(';');
            ExitNode(export);
            _writer.WriteLine();
            return;
        }

        if (export.ModuleSpecifier is not null && export.NamedExports.Count == 0)
        {
            _writer.Write("* from ");
            WriteMappedModuleSpecifier(modulePosition, export.ModuleSpecifier);
            EmitImportAttributes(export.ImportAttributes);
            _writer.Write(';');
            ExitNode(export);
            _writer.WriteLine();
            return;
        }

        var openBracePosition = _sourceMap is null
            ? -1
            : SourceMapRanges.FindByteForward(export.Source, export.Span.Start, searchEnd, (byte)'{');
        var closeBracePosition = openBracePosition >= 0 && _sourceMap is not null
            ? SourceMapRanges.FindByteForward(export.Source, openBracePosition + 1, searchEnd, (byte)'}')
            : -1;
        if (export.NamedExports.Count == 0)
        {
            if (openBracePosition >= 0)
            {
                MapSourcePosition(openBracePosition);
            }

            _writer.Write("{}");
            if (closeBracePosition >= 0)
            {
                MapSourcePosition(closeBracePosition + 1);
            }
        }
        else
        {
            if (openBracePosition >= 0)
            {
                MapSourcePosition(openBracePosition);
            }

            _writer.Write("{ ");
            for (var i = 0; i < export.NamedExports.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var specifier = export.NamedExports[i];
                EnterNode(specifier);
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

                ExitNode(specifier);
            }

            if (HasTrailingCommaBeforeClosing(
                    export.Source,
                    export.NamedExports[^1].Span,
                    export.Span,
                    '}'))
            {
                _writer.Write(',');
            }

            _writer.Write(" }");
            if (closeBracePosition >= 0)
            {
                MapSourcePosition(closeBracePosition + 1);
            }
        }

        if (export.ModuleSpecifier is not null)
        {
            _writer.Write(" from ");
            WriteMappedModuleSpecifier(modulePosition, export.ModuleSpecifier);
        }

        EmitImportAttributes(export.ImportAttributes);
        _writer.Write(';');
        ExitNode(export);
        _writer.WriteLine();
    }

    private void EmitImportEquals(ImportEqualsDeclarationSyntax declaration)
    {
        EnterNode(declaration);
        EmitExport(declaration.Modifiers);
        _writer.Write("import ");
        if (declaration.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        WriteIdentifier(declaration.Name);
        _writer.Write(" = ");
        if (declaration.ModuleReference is ExternalModuleReferenceSyntax external &&
            external.Expression is LiteralExpressionSyntax literal)
        {
            EnterNode(external);
            _writer.Write("require(");
            EnterNode(literal);
            _writer.WriteUtf8(literal.Source.Slice(literal.Span));
            ExitNode(literal);
            _writer.Write(')');
            ExitNode(external);
        }
        else
        {
            EnterNode(declaration.ModuleReference);
            _writer.WriteUtf8(declaration.ModuleReference.Source.Slice(declaration.ModuleReference.Span));
            ExitNode(declaration.ModuleReference);
        }

        _writer.Write(';');
        ExitNode(declaration);
        _writer.WriteLine();
    }

    private void EmitExportAssignment(ExportAssignmentSyntax assignment)
    {
        if (!assignment.IsExportEquals &&
            IsDefaultExportLiteralInitializer(assignment.Expression))
        {
            var defaultName = AllocateDefaultExportName();
            var literalExpression = UnwrapDefaultExportLiteralExpression(assignment.Expression);
            _writer.Write("declare const ");
            _writer.Write(defaultName);
            _writer.Write(" = ");
            EnterNode(literalExpression);
            _writer.WriteUtf8(literalExpression.Source.Slice(literalExpression.Span));
            ExitNode(literalExpression);
            _writer.WriteLine(";");
            _writer.Write("export default ");
            _writer.Write(defaultName);
            _writer.WriteLine(";");
            return;
        }

        if (!assignment.IsExportEquals &&
            ShouldExpandDefaultExport(assignment.Expression, out var inferredDefaultType))
        {
            CheckSerializedType(inferredDefaultType, assignment.Span);
            var defaultName = AllocateDefaultExportName();
            _writer.Write("declare const ");
            _writer.Write(defaultName);
            _writer.Write(": ");
            var previousDiagnosticContext = _diagnosticContext;
            _diagnosticContext = new DeclarationDiagnosticContext("default", assignment.Span);
            try
            {
                _declaredTypePrinter.Print(inferredDefaultType);
            }
            finally
            {
                _diagnosticContext = previousDiagnosticContext;
            }

            _writer.WriteLine(";");
            _writer.Write("export default ");
            _writer.Write(defaultName);
            _writer.WriteLine(";");
            return;
        }

        _writer.Write(assignment.IsExportEquals ? "export = " : "export default ");
        EnterNode(assignment.Expression);
        _writer.WriteUtf8(assignment.Expression.Source.Slice(assignment.Expression.Span));
        ExitNode(assignment.Expression);
        _writer.Write(';');
        _writer.WriteLine();
    }

    private static bool IsDefaultExportLiteralInitializer(ExpressionSyntax expression)
    {
        expression = UnwrapDefaultExportLiteralExpression(expression);
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is LiteralExpressionSyntax literal)
        {
            return literal.Kind is SyntaxKind.NumericLiteralExpression or
                SyntaxKind.BigIntLiteralExpression or
                SyntaxKind.StringLiteralExpression or
                SyntaxKind.NoSubstitutionTemplateLiteral or
                SyntaxKind.TrueLiteralExpression or
                SyntaxKind.FalseLiteralExpression;
        }

        return expression is PrefixUnaryExpressionSyntax
        {
            OperatorToken: SyntaxKind.MinusToken,
            Operand: LiteralExpressionSyntax
            {
                Kind: SyntaxKind.NumericLiteralExpression or SyntaxKind.BigIntLiteralExpression,
            },
        };
    }

    private static ExpressionSyntax UnwrapDefaultExportLiteralExpression(ExpressionSyntax expression)
    {
        while (true)
        {
            if (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
                continue;
            }

            if (expression is PrefixUnaryExpressionSyntax
                {
                    OperatorToken: SyntaxKind.PlusToken,
                    Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } operand,
                })
            {
                expression = operand;
                continue;
            }

            return expression;
        }
    }

    internal static bool HasTrailingCommaBeforeClosing(
        SourceText source,
        TextSpan lastElementSpan,
        TextSpan parentSpan,
        char closingToken)
    {
        if (lastElementSpan.End < parentSpan.Start || lastElementSpan.End > parentSpan.End)
        {
            return false;
        }

        for (var position = lastElementSpan.End; position < parentSpan.End;)
        {
            var value = source[position];
            if (value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
                continue;
            }

            if (value == (byte)'/' && position + 1 < parentSpan.End)
            {
                var next = source[position + 1];
                if (next == (byte)'/')
                {
                    position += 2;
                    while (position < parentSpan.End && source[position] is not ((byte)'\r' or (byte)'\n'))
                    {
                        position++;
                    }

                    continue;
                }

                if (next == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < parentSpan.End &&
                           !(source[position] == (byte)'*' && source[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position = Math.Min(position + 2, parentSpan.End);
                    continue;
                }
            }

            if (value == (byte)',')
            {
                return true;
            }

            if (value == (byte)closingToken)
            {
                return false;
            }

            position++;
        }

        return false;
    }

    private string AllocateDefaultExportName()
    {
        if (_sourceFile is null)
        {
            return "_default";
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in _sourceFile.Statements)
        {
            foreach (var name in GetDeclarationNames(statement))
            {
                used.Add(name);
            }

            switch (statement)
            {
                case ImportDeclarationSyntax import:
                    if (import.DefaultImport is not null) used.Add(import.DefaultImport.Value);
                    if (import.NamespaceImport is not null) used.Add(import.NamespaceImport.Value);
                    foreach (var specifier in import.NamedImports) used.Add(specifier.LocalName.Value);
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    used.Add(importEquals.Name.Value);
                    break;
            }
        }

        var scanner = new Scanner(_sourceFile.Source, new DiagnosticBag());
        scanner.NextToken();
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            if (scanner.Token.Kind == SyntaxKind.Identifier)
            {
                used.Add(_sourceFile.Source.ToString(scanner.Token.Span));
            }

            scanner.NextToken();
        }

        if (!used.Contains("_default"))
        {
            return "_default";
        }

        for (var suffix = 1; ; suffix++)
        {
            var candidate = "_default_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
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
        if (name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
        {
            DeclaredBindingPattern.Write(_writer, name);
            return;
        }

        WriteIdentifier(name);
    }

    private void PrintName(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            EnterNode(computed);
            _writer.Write('[');
            EnterNode(computed.Expression);
            _writer.WriteUtf8(computed.Expression.Source.Slice(computed.Expression.Span));
            ExitNode(computed.Expression);
            _writer.Write(']');
            ExitNode(computed);
            return;
        }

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

    private void EnterNode(SyntaxNode node)
    {
        if (_sourceMap is null || _sourceFile is null || !IsCurrentSource(node))
        {
            return;
        }

        MapSourcePosition(SourceMapRanges.GetStart(node));
        var frame = new MappingFrame(node, _writer.CurrentLine, _writer.NextWriteColumn, _writer.IndentLevel);
        if (_mappingFrames.Count > 0)
        {
            _mappingFrames[^1].Children.Add(frame);
        }

        _mappingFrames.Add(frame);
    }

    private void ExitNode(SyntaxNode node)
    {
        if (_sourceMap is null || _sourceFile is null || !IsCurrentSource(node))
        {
            return;
        }

        var frameIndex = FindMappingFrame(node);
        if (frameIndex >= 0)
        {
            var frame = _mappingFrames[frameIndex];
            frame.EndLine = _writer.CurrentLine;
            frame.EndColumn = _writer.NextWriteColumn;
            if (frameIndex > 0 && frameIndex == _mappingFrames.Count - 1)
            {
                InjectNameTokenMappings(frame, _mappingFrames[frameIndex - 1]);
            }

            InjectNodeMappings(frame);
            MapSourcePosition(SourceMapRanges.GetEnd(node));
            _mappingFrames.RemoveRange(frameIndex, _mappingFrames.Count - frameIndex);
            return;
        }

        MapSourcePosition(SourceMapRanges.GetEnd(node));
    }

    private bool IsCurrentSource(SyntaxNode node) =>
        _sourceFile is not null &&
        (ReferenceEquals(node.Source, _sourceFile.Source) ||
         string.Equals(node.Source.FilePath, _sourceFile.Source.FilePath, StringComparison.Ordinal));

    private int FindMappingFrame(SyntaxNode node)
    {
        for (var i = _mappingFrames.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_mappingFrames[i].Node, node))
            {
                return i;
            }
        }

        return -1;
    }

    private static MappingFrame? FindChildFrame(MappingFrame parent, SyntaxNode? node)
    {
        if (node is null)
        {
            return null;
        }

        foreach (var child in parent.Children)
        {
            if (ReferenceEquals(child.Node, node))
            {
                return child;
            }
        }

        return null;
    }

    private void AddDeferredSourceMapping(int generatedLine, int generatedColumn, int sourcePosition)
    {
        if (_sourceMap is null || _sourceFile is null || sourcePosition < 0)
        {
            return;
        }

        var linePosition = _sourceFile.Source.GetLinePosition(sourcePosition);
        _sourceMap.AddDeferredMapping(
            generatedLine,
            generatedColumn,
            _sourceIndex,
            linePosition.Line,
            linePosition.Character);
    }

    private void InjectQuestionTokenMappings(NameSyntax name, int generatedLine, int generatedQuestionColumn)
    {
        var questionPosition = FindOptionalTokenPosition(name);
        if (questionPosition < 0)
        {
            return;
        }

        AddDeferredSourceMapping(generatedLine, generatedQuestionColumn, questionPosition);
        AddDeferredSourceMapping(generatedLine, generatedQuestionColumn + 1, questionPosition + 1);
    }

    private void InjectNameTokenMappings(MappingFrame frame, MappingFrame parent)
    {
        if (frame.Node is not NameSyntax name)
        {
            return;
        }

        if (parent.Node is PropertySignatureSyntax property &&
            ReferenceEquals(property.Name, name) &&
            property.IsOptional)
        {
            InjectQuestionTokenMappings(name, frame.EndLine, frame.EndColumn);
            return;
        }

        if (parent.Node is MethodSignatureSyntax method &&
            ReferenceEquals(method.Name, name) &&
            method.IsOptional)
        {
            InjectQuestionTokenMappings(name, frame.EndLine, frame.EndColumn);
            return;
        }

        if (parent.Node is ParameterSyntax directParameter && ReferenceEquals(directParameter.Name, name))
        {
            if (directParameter.IsRest)
            {
                AddDeferredSourceMapping(frame.Line, frame.Column - 3, SourceMapRanges.GetStart(directParameter));
            }

            if (directParameter.IsOptional)
            {
                InjectQuestionTokenMappings(name, frame.EndLine, frame.EndColumn);
            }

            return;
        }

        IReadOnlyList<ParameterSyntax>? parameters = parent.Node switch
        {
            MethodSignatureSyntax methodSignature => methodSignature.Parameters,
            CallSignatureSyntax callSignature => callSignature.Parameters,
            ConstructSignatureSyntax constructSignature => constructSignature.Parameters,
            FunctionTypeSyntax functionType => functionType.Parameters,
            _ => null,
        };
        if (parameters is null)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (!ReferenceEquals(parameter.Name, name))
            {
                continue;
            }

            if (parameter.IsRest)
            {
                AddDeferredSourceMapping(frame.Line, frame.Column - 3, SourceMapRanges.GetStart(parameter));
            }

            if (parameter.IsOptional)
            {
                InjectQuestionTokenMappings(name, frame.EndLine, frame.EndColumn);
            }

            return;
        }
    }

    private void InjectNodeMappings(MappingFrame frame)
    {
        switch (frame.Node)
        {
            case PropertySignatureSyntax property:
                InjectReadonlyModifierMapping(frame, property.Source, property.Span.Start, property.Name.Span.Start, property.Modifiers);
                break;
            case IndexSignatureSyntax index:
                InjectReadonlyModifierMapping(frame, index.Source, index.Span.Start, index.ParameterName.Span.Start, index.Modifiers);
                break;
            case MethodSignatureSyntax method:
                InjectReadonlyModifierMapping(frame, method.Source, method.Span.Start, method.Name.Span.Start, method.Modifiers);
                var methodNameFrame = FindChildFrame(frame, method.Name);
                if (methodNameFrame is not null)
                {
                    InjectTypeParameterMappings(
                        frame,
                        method.TypeParameters,
                        methodNameFrame.EndLine,
                        methodNameFrame.EndColumn + (method.IsOptional ? 1 : 0));
                }

                break;
            case CallSignatureSyntax call:
                InjectTypeParameterMappings(frame, call.TypeParameters, frame.Line, frame.Column);
                break;
            case ConstructSignatureSyntax construct:
                InjectTypeParameterMappings(frame, construct.TypeParameters, frame.Line, frame.Column + 4);
                break;
            case FunctionTypeSyntax function:
                InjectTypeParameterMappings(
                    frame,
                    function.TypeParameters,
                    frame.Line,
                    frame.Column + (function.IsConstructor ? 4 : 0));
                break;
            case MappedTypeSyntax mapped:
                InjectMappedTypeMappings(frame, mapped);
                break;
        }
    }

    private void InjectReadonlyModifierMapping(
        MappingFrame frame,
        SourceText source,
        int memberStart,
        int nameStart,
        SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Readonly) == 0)
        {
            return;
        }

        var readonlyPosition = SourceMapRanges.FindToken(source, memberStart, nameStart, "readonly");
        if (readonlyPosition >= 0)
        {
            AddDeferredSourceMapping(frame.Line, frame.Column + 8, readonlyPosition + 8);
        }
    }

    private void InjectTypeParameterMappings(
        MappingFrame parent,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        int linesStart,
        int lessThanColumn)
    {
        if (typeParameters.Count == 0)
        {
            return;
        }

        var line = linesStart;
        var column = lessThanColumn + 1;
        foreach (var parameter in typeParameters)
        {
            var constraintFrame = FindChildFrame(parent, parameter.Constraint);
            var defaultFrame = FindChildFrame(parent, parameter.Default);
            var nameStartLine = line;
            var nameStartColumn = column;
            var nameEndLine = nameStartLine;
            var nameEndColumn = nameStartColumn + Math.Max(1, parameter.Name.Value.Length);
            if (constraintFrame is not null && constraintFrame.Line == nameStartLine)
            {
                var expectedNameEnd = constraintFrame.Column - 9;
                if (expectedNameEnd >= nameStartColumn)
                {
                    nameEndColumn = expectedNameEnd;
                }
            }
            else if (defaultFrame is not null && defaultFrame.Line == nameStartLine)
            {
                var expectedNameEnd = defaultFrame.Column - 3;
                if (expectedNameEnd >= nameStartColumn)
                {
                    nameEndColumn = expectedNameEnd;
                }
            }

            AddDeferredSourceMapping(nameStartLine, nameStartColumn, SourceMapRanges.GetStart(parameter.Name));
            AddDeferredSourceMapping(nameEndLine, nameEndColumn, SourceMapRanges.GetEnd(parameter.Name));

            int endLine;
            int endColumn;
            if (defaultFrame is not null)
            {
                endLine = defaultFrame.EndLine;
                endColumn = defaultFrame.EndColumn;
            }
            else if (constraintFrame is not null)
            {
                endLine = constraintFrame.EndLine;
                endColumn = constraintFrame.EndColumn;
            }
            else
            {
                endLine = nameEndLine;
                endColumn = nameEndColumn;
            }

            AddDeferredSourceMapping(endLine, endColumn, SourceMapRanges.GetEnd(parameter));
            line = endLine;
            column = endColumn + 2;
        }
    }

    private void InjectMappedTypeMappings(MappingFrame frame, MappedTypeSyntax mapped)
    {
        var constraintFrame = FindChildFrame(frame, mapped.Constraint);
        var baseIndent = (frame.IndentLevel + 1) * 4;
        var statementLine = frame.Line + 1;
        var hasReadonly = (mapped.Modifiers & SyntaxModifiers.Readonly) != 0;
        var nameStartColumn = baseIndent + (hasReadonly ? 10 : 1);
        var nameEndColumn = constraintFrame is not null && constraintFrame.Line == statementLine
            ? constraintFrame.Column - 4
            : nameStartColumn + Math.Max(1, mapped.TypeParameterName.Value.Length);
        AddDeferredSourceMapping(statementLine, nameStartColumn, SourceMapRanges.GetStart(mapped.TypeParameterName));
        AddDeferredSourceMapping(statementLine, nameEndColumn, SourceMapRanges.GetEnd(mapped.TypeParameterName));

        if (hasReadonly)
        {
            var readonlyPosition = SourceMapRanges.FindToken(
                mapped.Source,
                mapped.Span.Start,
                mapped.TypeParameterName.Span.Start,
                "readonly");
            if (readonlyPosition >= 0)
            {
                AddDeferredSourceMapping(statementLine, baseIndent, readonlyPosition);
                AddDeferredSourceMapping(statementLine, baseIndent + 8, readonlyPosition + 8);
            }
        }

        if (mapped.QuestionToken is null)
        {
            return;
        }

        var sourceSearchStart = SourceMapRanges.GetEnd(mapped.NameType ?? (SyntaxNode)mapped.Constraint);
        var sourceSearchEnd = mapped.Type is not null
            ? SourceMapRanges.GetStart(mapped.Type)
            : mapped.Span.End;
        var questionPosition = SourceMapRanges.FindToken(mapped.Source, sourceSearchStart, sourceSearchEnd, "?");
        if (questionPosition < 0)
        {
            return;
        }

        int questionLine;
        int questionColumn;
        var typeFrame = FindChildFrame(frame, mapped.Type);
        if (typeFrame is not null)
        {
            questionLine = typeFrame.Line;
            questionColumn = typeFrame.Column - 3;
        }
        else
        {
            var baseFrame = FindChildFrame(frame, mapped.NameType) ?? constraintFrame;
            questionLine = baseFrame?.EndLine ?? statementLine;
            questionColumn = (baseFrame?.EndColumn ?? nameEndColumn) + 1;
        }

        AddDeferredSourceMapping(questionLine, questionColumn, questionPosition);
        AddDeferredSourceMapping(questionLine, questionColumn + 1, questionPosition + 1);
    }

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
