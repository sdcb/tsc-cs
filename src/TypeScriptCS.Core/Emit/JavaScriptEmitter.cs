using System.Buffers;
using System.Text;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private readonly CodeWriter _writer = new();
    private readonly JavaScriptEmitOptions _options;
    private readonly int _targetVersion;
    private readonly bool _isCommonJs;
    private readonly bool _isTargetEsNext;
    private readonly bool _effectiveUseDefineForClassFields;
    private readonly string _jsxMode;
    private SourceMapBuilder? _sourceMap;
    private SourceFileSyntax? _sourceFile;
    private bool _sourceMayHaveComments;
    private bool _hasEnumSyntax;
    private bool _hasNamespaceOrEnumSyntax;
    private bool _hasPreparedSource;
    private int _sourceIndex;
    private HashSet<int>? _emittedLeadingCommentsStorage;
    private HashSet<string>? _emittedNamespaceDeclarationsStorage;
    private Dictionary<EnumDeclarationSyntax, EnumDeclarationPlan>? _enumDeclarationPlansStorage;
    private Dictionary<string, ExpressionSyntax>? _enumConstInitializersStorage;
    private Dictionary<string, Dictionary<string, EnumConstantValue>>? _constEnumMemberValues;
    private List<CommonJsTopLevelSpan>? _commonJsTopLevelSpansStorage;
    private HashSet<int> _emittedLeadingComments => _emittedLeadingCommentsStorage ??= [];
    private HashSet<string> _emittedNamespaceDeclarations => _emittedNamespaceDeclarationsStorage ??= new(StringComparer.Ordinal);
    private Dictionary<EnumDeclarationSyntax, EnumDeclarationPlan> _enumDeclarationPlans =>
        _enumDeclarationPlansStorage ??= new(ReferenceEqualityComparer.Instance);
    private List<CommonJsTopLevelSpan> _commonJsTopLevelSpans => _commonJsTopLevelSpansStorage ??= [];
    private int _blockScopedStatementDepth;
    private string? _staticBlockSuperTempName;
    private string? _staticBlockClassTempName;
    private Dictionary<AssignmentExpressionSyntax, string>? _staticBlockSuperValueTemps;
    private Dictionary<AssignmentExpressionSyntax, string>? _staticBlockSuperKeyTemps;
    private Dictionary<ExpressionSyntax, StaticBlockSuperUpdatePlan>? _staticBlockSuperUpdatePlans;
    private bool _suppressStaticBlockSuperAssignmentParens;

    private readonly record struct CommonJsTopLevelSpan(StatementSyntax Statement, int StartLine, int EndLine);

    private sealed record EnumDeclarationPlan(
        bool EmitVariable,
        bool HasPreviousDeclaration,
        EnumConstantValue PreviousValue,
        Dictionary<string, EnumConstantValue> InitialValues,
        IReadOnlySet<string> AllMemberNames,
        IReadOnlyDictionary<string, EnumConstantValue> MemberValues);

    private sealed record PreparedEnumExports(
        Dictionary<string, EnumConstantValue> Constants,
        HashSet<string> EnumRoots);

    public JavaScriptEmitter()
        : this(new JavaScriptEmitOptions())
    {
    }

    public JavaScriptEmitter(JavaScriptEmitOptions options)
    {
        _options = options;
        _writer.NewLine = options.NewLine == "\r\n" ||
            string.Equals(options.NewLine, "crlf", StringComparison.OrdinalIgnoreCase)
                ? "\r\n"
                : "\n";
        var parsed = options.Parsed;
        _targetVersion = parsed.TargetVersion;
        _isCommonJs = parsed.IsCommonJs;
        _isTargetEsNext = parsed.IsTargetEsNext;
        _effectiveUseDefineForClassFields = parsed.EffectiveUseDefineForClassFields;
        _jsxMode = parsed.JsxMode;
    }

    private bool IsTargetAtLeast(int year) => _targetVersion >= year;

    public string Emit(SourceFileSyntax sourceFile)
    {
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        PreAnalyzeSourceFile(sourceFile);
        if (_hasEnumSyntax)
        {
            PrepareEnumDeclarationFeatures(sourceFile.Statements);
            if (_options.InlineConstEnums)
            {
                PrepareConstEnumValues(sourceFile.Statements);
            }
        }

        PrepareObjectRestAssignmentsForSourceFile(sourceFile);
        _emittedEsmModuleIndicator = false;
        var startIndex = 0;
        HashSet<string>? unusedImportIdentifiers = null;
        if (sourceFile.IsExternalModule && !_isCommonJs)
        {
            while (startIndex < sourceFile.Statements.Count &&
                   sourceFile.Statements[startIndex] is ExpressionStatementSyntax { Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } })
            {
                EmitStatement(sourceFile.Statements[startIndex]);
                WriteTrailingLineComment(sourceFile.Statements[startIndex]);
                startIndex++;
            }
        }

        var jsxRuntimeImport = _jsxAutoImport && !_isCommonJs;
        var deferJsxRuntimeImport = jsxRuntimeImport && _usesExternalHelpers;
        if (jsxRuntimeImport && !deferJsxRuntimeImport)
        {
            EmitJsxRuntimeImportIfNeeded();
        }

        if (sourceFile.IsExternalModule && _isCommonJs)
        {
            if (HasUseStrictDirective(sourceFile))
            {
                while (startIndex < sourceFile.Statements.Count &&
                       sourceFile.Statements[startIndex] is ExpressionStatementSyntax { Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } })
                {
                    EmitStatement(sourceFile.Statements[startIndex]);
                    WriteTrailingLineComment(sourceFile.Statements[startIndex]);
                    startIndex++;
                }
            }
            else
            {
                _writer.WriteLine("\"use strict\";");
            }

            EmitDetachedLeadingFileComments();
            if (_usesExternalHelpers)
            {
                EmitHoistedTempDeclarations();
            }

            EmitRequestedHelpers();
            EmitObjectRestFileHoistedTemps();
            if (!_usesExternalHelpers)
            {
                EmitHoistedTempDeclarations();
            }

            EmitCommonJsPrologue();
            EmitExternalHelpersRequireIfNeeded();
            EmitJsxRuntimeRequireIfNeeded();
        }
        else if (!sourceFile.IsExternalModule && !jsxRuntimeImport)
        {
            if (!HasUseStrictDirective(sourceFile))
            {
                _writer.WriteLine("\"use strict\";");
            }
            else
            {
                while (startIndex < sourceFile.Statements.Count &&
                       sourceFile.Statements[startIndex] is ExpressionStatementSyntax { Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } })
                {
                    EmitStatement(sourceFile.Statements[startIndex]);
                    WriteTrailingLineComment(sourceFile.Statements[startIndex]);
                    startIndex++;
                }
            }

            EmitDetachedLeadingFileComments();
            EmitRequestedHelpers();
            EmitObjectRestFileHoistedTemps();
            EmitHoistedTempDeclarations();
        }
        else
        {
            EmitDetachedLeadingFileComments();
            if (_usesExternalHelpers)
            {
                EmitHoistedTempDeclarations();
                EmitObjectRestFileHoistedTemps();
                EmitExternalHelpersImportIfNeeded();
                if (deferJsxRuntimeImport)
                {
                    EmitJsxRuntimeImportIfNeeded();
                }
            }
            else
            {
                EmitRequestedHelpers();
                EmitObjectRestFileHoistedTemps();
                EmitHoistedTempDeclarations();
            }
        }

        for (var statementIndex = startIndex; statementIndex < sourceFile.Statements.Count; statementIndex++)
        {
            var statement = sourceFile.Statements[statementIndex];
            if (statement is InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax)
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (statement is ImportDeclarationSyntax import &&
                ShouldEraseEsmImport(import, sourceFile, ref unusedImportIdentifiers))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (statement is ExportDeclarationSyntax export &&
                (export.IsTypeOnly || (_cjsPlan?.IsActive != true && ShouldEraseEsmExport(export))))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (ShouldSkipAmbientStatement(statement))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (_cjsPlan?.IsActive != true &&
                statement is ModuleDeclarationSyntax namespaceDeclaration &&
                !ShouldEmitNamespaceDeclaration(namespaceDeclaration))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (_hasUsingTransform && _cjsPlan?.IsActive != true && statement is VariableStatementSyntax { DeclarationList.IsUsing: true })
            {
                EmitStatementListFrom(sourceFile.Statements, isTopLevel: true, statementIndex, usingScratch: false);
                break;
            }

            if (_cjsPlan?.IsActive == true &&
                statement is ImportEqualsDeclarationSyntax importEquals &&
                _cjsPlan.SkipStatements.Contains(importEquals))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                continue;
            }

            if (_cjsPlan?.IsActive == true)
            {
                if (statement is not ExportDeclarationSyntax { ModuleSpecifier: null, NamedExports.Count: 0, NamespaceExport: null })
                {
                    WriteLeadingLineComments(statement);
                }

                var mappingStartLine = _sourceMap is not null ? _writer.CurrentLine : 0;
                EmitCommonJsTopLevelStatement(statement);
                WriteTrailingLineComment(statement);
                if (_sourceMap is not null && _writer.CurrentLine > mappingStartLine)
                {
                    _commonJsTopLevelSpans.Add(new CommonJsTopLevelSpan(statement, mappingStartLine, _writer.CurrentLine));
                }

                continue;
            }

            WriteLeadingLineComments(statement);
            EmitStatement(statement);
            WriteTrailingLineComment(statement);
        }

        EmitCjsExportEqualsIfNeeded();

        // The oracle keeps an external module's runtime identity by appending `export {};`
        // whenever elision removes every emitted import/export clause or declaration.
        if (!_emittedEsmModuleIndicator && sourceFile.IsExternalModule && !_isCommonJs)
        {
            _writer.WriteLine("export {};");
        }

        var trailingCommentStart = 0;
        if (sourceFile.Statements.Count > 0)
        {
            var lastStatementEnd = sourceFile.Statements[^1].Span.End;
            var bytes = sourceFile.Source.Bytes;
            var lineBreak = Math.Clamp(lastStatementEnd, 0, bytes.Length);
            while (lineBreak < bytes.Length && bytes[lineBreak] is not (byte)'\r' and not (byte)'\n')
            {
                lineBreak++;
            }

            trailingCommentStart = Math.Min(bytes.Length, lineBreak + 1);
        }

        EmitCommentsInRange(sourceFile.Source, trailingCommentStart, sourceFile.Source.Bytes.Length);

        return _writer.DrainToString();
    }

    private bool ShouldElideUnusedValueImport(
        ImportDeclarationSyntax import,
        SourceFileSyntax sourceFile,
        ref HashSet<string>? unusedImportIdentifiers)
    {
        if (_jsxAutomaticMode ||
            HasConfiguredJsxValueReferences() ||
            (_options.ExperimentalDecorators && _options.EmitDecoratorMetadata))
        {
            return false;
        }

        unusedImportIdentifiers ??= GetValueIdentifierNamesOutsideImports(sourceFile);
        return IsUnusedImport(import, unusedImportIdentifiers);
    }

    private bool ShouldEraseEsmImport(
        ImportDeclarationSyntax import,
        SourceFileSyntax sourceFile,
        ref HashSet<string>? unusedImportIdentifiers)
    {
        // `import type` declarations never survive into runtime output.
        if (import.IsTypeOnly)
        {
            return true;
        }

        // Provenance: with verbatimModuleSyntax the pinned oracle keeps every non-`import type`
        // declaration; type-only named specifiers are removed later and an all-type clause
        // becomes `import {} from "..."` (see EmitImportDeclaration).
        if (_semanticElisionSuppressed)
        {
            return false;
        }

        if (import.DefaultImport is null && import.NamespaceImport is null)
        {
            // Under default elision an empty `{}` clause and an all-`type` named clause carry
            // no runtime binding, so the whole import declaration is erased before link-time
            // side-effect evaluation.
            if ((import.NamedImports.Count == 0 && import.HasNamedImportsClause) ||
                (import.NamedImports.Count > 0 && import.NamedImports.All(static item => item.IsTypeOnly)))
            {
                return true;
            }
        }

        return ShouldElideUnusedValueImport(import, sourceFile, ref unusedImportIdentifiers);
    }

    private bool ShouldEraseEsmExport(ExportDeclarationSyntax export)
    {
        if (export.IsTypeOnly)
        {
            return true;
        }

        if (_semanticElisionSuppressed)
        {
            return false;
        }

        if (export.NamespaceExport is not null)
        {
            return false;
        }

        if (export.NamedExports.Count == 0)
        {
            // An empty local export marker carries no runtime export of its own. The printer
            // preserves module identity with a synthetic `export {};` after the statement list,
            // so elide the source declaration here just as the pinned oracle does.
            return export.ModuleSpecifier is null || !IsStarExportClause(export, export.Span.End);
        }

        // Re-export specifiers cannot be guessed from local value usage: the link-time
        // runtime export set decides whether each named re-export survives elision.
        return !export.NamedExports.Any(specifier => ShouldEmitExportSpecifier(export, specifier));
    }

    public JavaScriptEmitResult EmitWithSourceMap(
        SourceFileSyntax sourceFile,
        string generatedFileName,
        string sourceFileNameInMap,
        string? sourceContent = null,
        bool includeSourcesContent = false)
    {
        _sourceMap = new SourceMapBuilder();
        _sourceFile = sourceFile;
        _commonJsTopLevelSpansStorage?.Clear();
        var adjustedSourcePath = AdjustSourcePathForMapRoot(sourceFileNameInMap, _options);
        _sourceIndex = _sourceMap.AddSource(adjustedSourcePath, includeSourcesContent ? sourceContent : null);
        var javaScript = Emit(sourceFile);
        ApplyCommonJsTopLevelSourceMapFixes(sourceFile, javaScript);
        var sourceMap = _sourceMap.ToJson(generatedFileName, includeSourcesContent, sourceRoot: _options.SourceRoot);
        var generatedBaseName = Path.GetFileName(generatedFileName);
        if (javaScript.Length > 0 && !javaScript.EndsWith('\n'))
        {
            javaScript += "\n";
        }

        // The pinned typescript-go oracle writes the sourceMappingURL comment without a trailing
        // line break when a map is emitted (internal/compiler/emitter.go printSourceFile).
        if (_options.InlineSourceMap)
        {
            var encodedMap = Convert.ToBase64String(Encoding.UTF8.GetBytes(sourceMap));
            javaScript += $"//# sourceMappingURL=data:application/json;base64,{encodedMap}";
        }
        else
        {
            var mapLocation = string.IsNullOrEmpty(_options.MapRoot)
                ? generatedBaseName + ".map"
                : _options.MapRoot.Replace('\\', '/').TrimEnd('/') + "/" + generatedBaseName + ".map";
            javaScript += $"//# sourceMappingURL={SourceMapBuilder.EncodeUri(mapLocation)}";
        }
        _sourceMap = null;
        _sourceFile = null;
        return new JavaScriptEmitResult(javaScript, sourceMap, generatedBaseName + ".map");
    }

    private void ApplyCommonJsTopLevelSourceMapFixes(SourceFileSyntax sourceFile, string javaScript)
    {
        // Mirrors the parity between the pinned oracle's CommonJS transform and printer: lowered
        // top-level require/export statements retain the original import/export/declaration
        // source-map ranges, and cloned export names keep their original name ranges. The
        // module lowering writes these wrapper tokens directly, so reconcile their ranges here.
        if (_sourceMap is null || _sourceFile is null || _cjsPlan?.IsActive != true || _commonJsTopLevelSpans.Count == 0)
        {
            return;
        }

        var lines = javaScript.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var span in _commonJsTopLevelSpans)
        {
            var start = Math.Clamp(span.StartLine, 0, lines.Length);
            var end = Math.Clamp(span.EndLine, start, lines.Length);
            var consumed = new HashSet<int>();
            switch (span.Statement)
            {
                case ImportDeclarationSyntax import:
                    ApplyCommonJsImportMappings(sourceFile, import, lines, start, end, consumed);
                    break;
                case ImportEqualsDeclarationSyntax importEquals:
                    ApplyCommonJsImportEqualsMappings(importEquals, lines, start, end, consumed);
                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    ApplyCommonJsReexportMappings(exportDeclaration, lines, start, end, consumed);
                    break;
                case VariableStatementSyntax variable when _cjsPlan.DirectExportedVariables.ContainsKey(variable):
                    ApplyCommonJsExportedVariableMappings(variable, lines, start, end, consumed);
                    break;
            }

            ApplyCommonJsAttachedExportMappings(sourceFile, span.Statement, lines, start, end, consumed);
        }
    }

    private void ApplyCommonJsImportMappings(
        SourceFileSyntax sourceFile,
        ImportDeclarationSyntax import,
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed)
    {
        var requireLine = -1;
        for (var lineIndex = start; lineIndex < end; lineIndex++)
        {
            var code = GetGeneratedCode(lines[lineIndex], out var codeEnd);
            if (!code.Contains("require(", StringComparison.Ordinal))
            {
                continue;
            }

            MapDeferredSourcePositionAt(lineIndex, 0, SourceMapRanges.GetStart(import));
            MapDeferredSourcePositionAt(lineIndex, codeEnd, SourceMapRanges.GetEnd(import));
            if (import.NamespaceImport is { } namespaceImport && namespaceImport.Span.Length > 0)
            {
                var namespaceColumn = -1;
                if (code.StartsWith("const " + namespaceImport.Value + " =", StringComparison.Ordinal))
                {
                    namespaceColumn = "const ".Length;
                }
                else
                {
                    var marker = ", " + namespaceImport.Value + " = ";
                    var markerIndex = code.IndexOf(marker, StringComparison.Ordinal);
                    if (markerIndex >= 0)
                    {
                        namespaceColumn = markerIndex + 2;
                    }
                }

                if (namespaceColumn >= 0)
                {
                    MapDeferredSourcePositionAt(lineIndex, namespaceColumn, SourceMapRanges.GetStart(namespaceImport));
                    MapDeferredSourcePositionAt(
                        lineIndex,
                        namespaceColumn + namespaceImport.Value.Length,
                        SourceMapRanges.GetEnd(namespaceImport));
                }
            }

            consumed.Add(lineIndex);
            requireLine = lineIndex;
            break;
        }

        if (requireLine < 0 || _cjsPlan is null || !_cjsPlan.Imports.TryGetValue(import, out var importInfo))
        {
            return;
        }

        var cursor = requireLine + 1;
        if (importInfo.DefaultLocal is not null && importInfo.ModuleTempName is not null)
        {
            cursor = ApplyCommonJsImportAliasMappings(
                sourceFile,
                import,
                importInfo,
                "<default>",
                importInfo.ModuleTempName + ".default",
                getter: false,
                lines,
                cursor,
                end,
                consumed);
        }

        if (importInfo.NamespaceLocal is not null)
        {
            cursor = ApplyCommonJsImportAliasMappings(
                sourceFile,
                import,
                importInfo,
                "<namespace>",
                importInfo.NamespaceLocal,
                getter: false,
                lines,
                cursor,
                end,
                consumed);
        }

        foreach (var namedValue in importInfo.NamedValues)
        {
            cursor = ApplyCommonJsImportAliasMappings(
                sourceFile,
                import,
                importInfo,
                namedValue.LocalName,
                namedValue.Replacement,
                getter: true,
                lines,
                cursor,
                end,
                consumed);
        }
    }

    private int ApplyCommonJsImportAliasMappings(
        SourceFileSyntax sourceFile,
        ImportDeclarationSyntax import,
        CjsImportInfo importInfo,
        string bindingKey,
        string valueExpression,
        bool getter,
        string[] lines,
        int cursor,
        int end,
        HashSet<int> consumed)
    {
        if (!importInfo.ExportAliasesByBinding.TryGetValue(bindingKey, out var aliases))
        {
            return cursor;
        }

        var bindingNode = FindImportBindingNode(import, bindingKey);
        foreach (var alias in aliases)
        {
            if (alias.IsStringLiteral)
            {
                continue;
            }

            var lineIndex = getter
                ? FindGeneratedLine(
                    lines,
                    cursor,
                    end,
                    consumed,
                    code => code.StartsWith("Object.defineProperty(exports,", StringComparison.Ordinal))
                : FindGeneratedLine(
                    lines,
                    cursor,
                    end,
                    consumed,
                    code => code.StartsWith("exports." + alias.Text + " = " + valueExpression + ";", StringComparison.Ordinal));
            if (lineIndex < 0)
            {
                continue;
            }

            var code = GetGeneratedCode(lines[lineIndex], out _);
            if (getter)
            {
                var returnIndex = code.LastIndexOf("return ", StringComparison.Ordinal);
                if (bindingNode is not null && returnIndex >= 0)
                {
                    var valueColumn = returnIndex + "return ".Length;
                    MapDeferredSourcePositionAt(lineIndex, valueColumn, SourceMapRanges.GetStart(bindingNode));
                    MapDeferredSourcePositionAt(
                        lineIndex,
                        valueColumn + valueExpression.Length,
                        SourceMapRanges.GetEnd(bindingNode));
                }
            }
            else
            {
                var specifier = FindLocalExportSpecifier(sourceFile, alias.Text, localName: null);
                if (specifier is not null)
                {
                    MapDeferredSourcePositionAt(lineIndex, "exports.".Length, SourceMapRanges.GetStart(specifier.ExportedName));
                    MapDeferredSourcePositionAt(
                        lineIndex,
                        "exports.".Length + alias.Text.Length,
                        SourceMapRanges.GetEnd(specifier.ExportedName));
                }

                if (bindingNode is not null && bindingKey != "<namespace>")
                {
                    var valueColumn = "exports.".Length + alias.Text.Length + " = ".Length;
                    MapDeferredSourcePositionAt(lineIndex, valueColumn, SourceMapRanges.GetStart(bindingNode));
                    MapDeferredSourcePositionAt(
                        lineIndex,
                        valueColumn + valueExpression.Length,
                        SourceMapRanges.GetEnd(bindingNode));
                }
            }

            consumed.Add(lineIndex);
            cursor = lineIndex + 1;
        }

        return cursor;
    }

    private static SyntaxNode? FindImportBindingNode(ImportDeclarationSyntax import, string bindingKey)
    {
        return bindingKey switch
        {
            "<default>" => import.DefaultImport,
            "<namespace>" => import.NamespaceImport,
            _ => import.NamedImports
                .Where(specifier => !specifier.IsTypeOnly && specifier.LocalName.Value == bindingKey)
                .Select(static specifier => (SyntaxNode?)specifier.LocalName)
                .FirstOrDefault(),
        };
    }

    private void ApplyCommonJsImportEqualsMappings(
        ImportEqualsDeclarationSyntax importEquals,
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed)
    {
        for (var lineIndex = start; lineIndex < end; lineIndex++)
        {
            var code = GetGeneratedCode(lines[lineIndex], out var codeEnd);
            if (!code.Contains('='))
            {
                continue;
            }

            MapDeferredSourcePositionAt(lineIndex, 0, SourceMapRanges.GetStart(importEquals));
            MapDeferredSourcePositionAt(lineIndex, codeEnd, SourceMapRanges.GetEnd(importEquals));
            consumed.Add(lineIndex);
            return;
        }
    }

    private void ApplyCommonJsReexportMappings(
        ExportDeclarationSyntax exportDeclaration,
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed)
    {
        var namedExports = exportDeclaration.NamedExports.Where(static specifier => !specifier.IsTypeOnly).ToArray();
        if (exportDeclaration.NamespaceExport is { } namespaceExport)
        {
            var lineIndex = FindGeneratedLine(lines, start, end, consumed, code => code.StartsWith("exports.", StringComparison.Ordinal));
            if (lineIndex < 0)
            {
                return;
            }

            var code = GetGeneratedCode(lines[lineIndex], out var codeEnd);
            MapDeferredSourcePositionAt(lineIndex, 0, SourceMapRanges.GetStart(exportDeclaration));
            if (code.StartsWith("exports.", StringComparison.Ordinal))
            {
                MapDeferredSourcePositionAt(lineIndex, "exports.".Length, SourceMapRanges.GetStart(namespaceExport));
                MapDeferredSourcePositionAt(
                    lineIndex,
                    "exports.".Length + GetModuleExportNameText(namespaceExport).Length,
                    SourceMapRanges.GetEnd(namespaceExport));
            }

            MapDeferredSourcePositionAt(lineIndex, codeEnd, SourceMapRanges.GetEnd(exportDeclaration));
            consumed.Add(lineIndex);
            return;
        }

        if (namedExports.Length == 0)
        {
            var lineIndex = FindGeneratedLine(
                lines,
                start,
                end,
                consumed,
                code => code.StartsWith("__exportStar(", StringComparison.Ordinal));
            if (lineIndex < 0)
            {
                return;
            }

            GetGeneratedCode(lines[lineIndex], out var codeEnd);
            MapDeferredSourcePositionAt(lineIndex, 0, SourceMapRanges.GetStart(exportDeclaration));
            MapDeferredSourcePositionAt(lineIndex, codeEnd, SourceMapRanges.GetEnd(exportDeclaration));
            consumed.Add(lineIndex);
            return;
        }

        var requireLine = FindGeneratedLine(
            lines,
            start,
            end,
            consumed,
            code => code.Contains("require(", StringComparison.Ordinal));
        if (requireLine < 0)
        {
            return;
        }

        GetGeneratedCode(lines[requireLine], out var requireEnd);
        MapDeferredSourcePositionAt(requireLine, 0, SourceMapRanges.GetStart(exportDeclaration));
        MapDeferredSourcePositionAt(requireLine, requireEnd, SourceMapRanges.GetEnd(exportDeclaration));
        consumed.Add(requireLine);

        var getterLine = requireLine + 1;
        foreach (var specifier in namedExports)
        {
            getterLine = FindGeneratedLine(
                lines,
                getterLine,
                end,
                consumed,
                code => code.StartsWith("Object.defineProperty(exports,", StringComparison.Ordinal));
            if (getterLine < 0)
            {
                break;
            }

            var code = GetGeneratedCode(lines[getterLine], out var codeEnd);
            MapDeferredSourcePositionAt(getterLine, 0, SourceMapRanges.GetStart(specifier));
            MapDeferredSourcePositionAt(getterLine, codeEnd, SourceMapRanges.GetEnd(specifier));
            var returnIndex = code.LastIndexOf("return ", StringComparison.Ordinal);
            if (returnIndex >= 0)
            {
                var semicolonIndex = code.IndexOf(';', returnIndex + "return ".Length);
                if (semicolonIndex > returnIndex)
                {
                    var segmentStart = returnIndex + "return ".Length;
                    var dotIndex = code.LastIndexOf('.', semicolonIndex - 1);
                    if (dotIndex >= segmentStart)
                    {
                        MapDeferredSourcePositionAt(getterLine, dotIndex + 1, SourceMapRanges.GetStart(specifier.LocalName));
                        MapDeferredSourcePositionAt(getterLine, semicolonIndex, SourceMapRanges.GetEnd(specifier.LocalName));
                    }
                }
            }

            consumed.Add(getterLine);
            getterLine++;
        }
    }

    private void ApplyCommonJsExportedVariableMappings(
        VariableStatementSyntax variable,
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed)
    {
        var declarationKind = variable.DeclarationList.DeclarationKind.GetText();
        var cursor = start;
        foreach (var declaration in variable.DeclarationList.Declarations)
        {
            if (declaration.Name is not IdentifierNameSyntax identifier || declaration.Initializer is null)
            {
                continue;
            }

            var name = identifier.Value;
            var isPreservedExpression = declaration.Initializer is ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax;
            if (isPreservedExpression)
            {
                var declarationLine = FindGeneratedLine(
                    lines,
                    cursor,
                    end,
                    consumed,
                    code => code.StartsWith(declarationKind + " " + name + " = ", StringComparison.Ordinal));
                if (declarationLine < 0)
                {
                    continue;
                }

                var nameColumn = declarationKind.Length + 1;
                MapDeferredSourcePositionAt(declarationLine, 0, SourceMapRanges.GetStart(variable.DeclarationList));
                MapDeferredSourcePositionAt(declarationLine, nameColumn, SourceMapRanges.GetStart(identifier));
                MapDeferredSourcePositionAt(declarationLine, nameColumn + name.Length, SourceMapRanges.GetEnd(identifier));
                consumed.Add(declarationLine);

                var exportLine = FindGeneratedLine(
                    lines,
                    declarationLine + 1,
                    end,
                    consumed,
                    code => code.StartsWith("exports." + name + " = " + name + ";", StringComparison.Ordinal));
                // Each lowered declaration keeps the original declaration-list and variable-statement
                // ranges in the oracle printer. Multiline arrow/function/class initializers therefore
                // place both trailing mappings on the declaration's final line, not on its first line.
                var declarationEndLine = exportLine > declarationLine ? exportLine - 1 : declarationLine;
                GetGeneratedCode(lines[declarationEndLine], out var declarationCodeEnd);
                if (declarationCodeEnd > 0 && lines[declarationEndLine][declarationCodeEnd - 1] == ';')
                {
                    MapDeferredSourcePositionAt(
                        declarationEndLine,
                        declarationCodeEnd - 1,
                        SourceMapRanges.GetEnd(variable.DeclarationList));
                }

                MapDeferredSourcePositionAt(declarationEndLine, declarationCodeEnd, SourceMapRanges.GetEnd(variable));
                if (exportLine >= 0)
                {
                    GetGeneratedCode(lines[exportLine], out var exportCodeEnd);
                    var importPrefixLength = "exports.".Length;
                    var valueColumn = importPrefixLength + name.Length + " = ".Length;
                    MapDeferredSourcePositionAt(exportLine, 0, SourceMapRanges.GetStart(identifier));
                    MapDeferredSourcePositionAt(exportLine, importPrefixLength, SourceMapRanges.GetStart(identifier));
                    MapDeferredSourcePositionAt(exportLine, importPrefixLength + name.Length, SourceMapRanges.GetEnd(identifier));
                    MapDeferredSourcePositionAt(exportLine, valueColumn, SourceMapRanges.GetStart(identifier));
                    MapDeferredSourcePositionAt(exportLine, valueColumn + name.Length, SourceMapRanges.GetEnd(identifier));
                    MapDeferredSourcePositionAt(exportLine, exportCodeEnd, SourceMapRanges.GetEnd(variable));
                    consumed.Add(exportLine);
                    cursor = exportLine + 1;
                }
                else
                {
                    cursor = declarationLine + 1;
                }

                continue;
            }

            var assignmentLine = FindGeneratedLine(
                lines,
                cursor,
                end,
                consumed,
                code => code.StartsWith("exports." + name + " = ", StringComparison.Ordinal));
            if (assignmentLine < 0)
            {
                continue;
            }

            var prefixLength = "exports.".Length;
            MapDeferredSourcePositionAt(assignmentLine, 0, SourceMapRanges.GetStart(identifier));
            MapDeferredSourcePositionAt(assignmentLine, prefixLength, SourceMapRanges.GetStart(identifier));
            MapDeferredSourcePositionAt(assignmentLine, prefixLength + name.Length, SourceMapRanges.GetEnd(identifier));
            consumed.Add(assignmentLine);

            var depth = 0;
            var finalLine = end - 1;
            for (var lineIndex = assignmentLine; lineIndex < end; lineIndex++)
            {
                var code = GetGeneratedCode(lines[lineIndex], out _);
                UpdateDelimiterDepth(code, ref depth);
                if (depth == 0 && code.TrimEnd().EndsWith(';'))
                {
                    finalLine = lineIndex;
                    break;
                }
            }

            GetGeneratedCode(lines[finalLine], out var finalCodeEnd);
            MapDeferredSourcePositionAt(finalLine, finalCodeEnd, SourceMapRanges.GetEnd(variable));
            consumed.Add(finalLine);
            cursor = finalLine + 1;
        }
    }

    private void ApplyCommonJsAttachedExportMappings(
        SourceFileSyntax sourceFile,
        StatementSyntax statement,
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed)
    {
        if (_cjsPlan?.AttachedExports.TryGetValue(statement, out var attached) != true || attached is null)
        {
            return;
        }

        foreach (var export in attached)
        {
            if (export.SimpleExpression is null || export.ExportNameIsStringLiteral)
            {
                continue;
            }

            var lineIndex = FindGeneratedLine(
                lines,
                start,
                end,
                consumed,
                code => code.StartsWith("exports." + export.ExportName + " = " + export.SimpleExpression + ";", StringComparison.Ordinal));
            if (lineIndex < 0)
            {
                continue;
            }

            consumed.Add(lineIndex);
            var specifier = FindLocalExportSpecifier(sourceFile, export.ExportName, localName: null);
            if (specifier is null)
            {
                continue;
            }

            MapDeferredSourcePositionAt(lineIndex, "exports.".Length, SourceMapRanges.GetStart(specifier.ExportedName));
            MapDeferredSourcePositionAt(
                lineIndex,
                "exports.".Length + export.ExportName.Length,
                SourceMapRanges.GetEnd(specifier.ExportedName));
        }
    }

    private static ExportSpecifierSyntax? FindLocalExportSpecifier(SourceFileSyntax sourceFile, string exportName, string? localName)
    {
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is not ExportDeclarationSyntax { ModuleSpecifier: null } declaration)
            {
                continue;
            }

            foreach (var specifier in declaration.NamedExports)
            {
                if (specifier.IsTypeOnly || ToExportName(specifier.ExportedName).Text != exportName)
                {
                    continue;
                }

                if (localName is not null && specifier.LocalName.Value != localName)
                {
                    continue;
                }

                return specifier;
            }
        }

        return null;
    }

    private static int FindGeneratedLine(
        string[] lines,
        int start,
        int end,
        HashSet<int> consumed,
        Func<string, bool> predicate)
    {
        for (var lineIndex = Math.Max(0, start); lineIndex < Math.Min(end, lines.Length); lineIndex++)
        {
            if (consumed.Contains(lineIndex))
            {
                continue;
            }

            var code = GetGeneratedCode(lines[lineIndex], out _);
            if (predicate(code))
            {
                return lineIndex;
            }
        }

        return -1;
    }

    private static string GetGeneratedCode(string line, out int codeEnd)
    {
        codeEnd = line.Length;
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var character = line[i];
            if (quote != '\0')
            {
                if (character == '\\')
                {
                    i++;
                }
                else if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '"' or '\'' or '`')
            {
                quote = character;
                continue;
            }

            if (character == '/' && i + 1 < line.Length)
            {
                if (line[i + 1] == '/')
                {
                    codeEnd = i;
                    break;
                }

                if (line[i + 1] == '*')
                {
                    var commentEnd = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    if (commentEnd < 0)
                    {
                        codeEnd = i;
                        break;
                    }

                    i = commentEnd + 1;
                }
            }
        }

        while (codeEnd > 0 && char.IsWhiteSpace(line[codeEnd - 1]))
        {
            codeEnd--;
        }

        return line[..codeEnd];
    }

    private static void UpdateDelimiterDepth(string code, ref int depth)
    {
        var quote = '\0';
        for (var i = 0; i < code.Length; i++)
        {
            var character = code[i];
            if (quote != '\0')
            {
                if (character == '\\')
                {
                    i++;
                }
                else if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '"' or '\'' or '`')
            {
                quote = character;
                continue;
            }

            if (character == '/' && i + 1 < code.Length && code[i + 1] == '*')
            {
                var commentEnd = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (commentEnd < 0)
                {
                    break;
                }

                i = commentEnd + 1;
                continue;
            }

            if (character is '{' or '[' or '(')
            {
                depth++;
            }
            else if (character is '}' or ']' or ')')
            {
                depth = Math.Max(0, depth - 1);
            }
        }
    }

    private static string AdjustSourcePathForMapRoot(string sourcePath, JavaScriptEmitOptions options)
    {
        if (string.IsNullOrEmpty(options.MapRoot) ||
            !string.IsNullOrEmpty(options.SourceRoot) ||
            sourcePath.StartsWith('/', StringComparison.Ordinal) ||
            sourcePath.Contains("://", StringComparison.Ordinal))
        {
            return sourcePath;
        }

        var normalizedMapRoot = options.MapRoot.Replace('\\', '/').Trim('/');
        if (normalizedMapRoot.Length == 0)
        {
            return sourcePath;
        }

        var depth = normalizedMapRoot.Count(static character => character == '/') + 1;
        return string.Concat(Enumerable.Repeat("../", depth)) + sourcePath.TrimStart('/');
    }

    public void EmitStatement(StatementSyntax statement)
    {
        if (statement is FunctionDeclarationSyntax { Body: null })
        {
            // Overload signatures have no runtime representation, including when they
            // appear inside a function or block body.
            return;
        }

        EnterNode(statement);
        switch (statement)
        {
            case BlockSyntax block:
                EmitBlock(block);
                break;
            case VariableStatementSyntax variable:
                EmitVariableStatement(variable);
                RecordTopLevelRuntimeDeclaration(variable);
                break;
            case FunctionDeclarationSyntax function:
                EmitFunctionDeclaration(function);
                RecordTopLevelRuntimeDeclaration(function);
                break;
            case ClassDeclarationSyntax classDeclaration:
                WriteClassDeclaration(classDeclaration);
                RecordTopLevelRuntimeDeclaration(classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                var suppressEnumVariable = _blockScopedStatementDepth == 0 &&
                    _emittedNamespaceDeclarations.Contains(enumDeclaration.Name.Value);
                WriteEnumDeclaration(enumDeclaration, suppressVariable: suppressEnumVariable);
                if (_blockScopedStatementDepth == 0 &&
                    (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                    ((enumDeclaration.Modifiers & SyntaxModifiers.Const) == 0 || _options.PreserveConstEnums))
                {
                    _emittedNamespaceDeclarations.Add(enumDeclaration.Name.Value);
                }

                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                EmitNamespaceDeclaration(moduleDeclaration);
                break;
            case ExpressionStatementSyntax expression:
                _writer.Write(string.Empty);
                WriteExpression(expression.Expression, needsValue: false);
                _writer.Write(';');
                ExitNode(expression);
                _writer.WriteLine();
                break;
            case ReturnStatementSyntax returnStatement:
                _writer.Write("return");
                if (returnStatement.Expression is not null)
                {
                    _writer.Write(" ");
                    WriteExpression(returnStatement.Expression, parenthesizePrivateUpdateResult: false);
                }

                _writer.Write(';');
                ExitNode(returnStatement);
                _writer.WriteLine();
                break;
            case IfStatementSyntax ifStatement:
                EmitIfStatement(ifStatement);
                break;
            case WhileStatementSyntax whileStatement:
                _writer.Write("while (");
                WriteExpression(whileStatement.Condition);
                _writer.Write(')');
                EmitEmbeddedStatement(whileStatement.Statement);
                break;
            case ForStatementSyntax forStatement:
                EmitForStatement(forStatement);
                break;
            case ForInStatementSyntax forInStatement:
                EmitForInOrOfStatement("in", forInStatement.InitializerDeclaration, forInStatement.InitializerExpression, forInStatement.Expression, forInStatement.Statement);
                break;
            case ForOfStatementSyntax forOfStatement:
                if (TryEmitObjectRestForOf(forOfStatement))
                {
                    break;
                }

                if (_hasUsingTransform && forOfStatement.InitializerDeclaration?.IsUsing == true && !_isTargetEsNext)
                {
                    EmitForOfUsing(forOfStatement);
                }
                else
                {
                    EmitForInOrOfStatement("of", forOfStatement.InitializerDeclaration, forOfStatement.InitializerExpression, forOfStatement.Expression, forOfStatement.Statement, forOfStatement.IsAwait, forOfStatement);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                EmitSwitchStatement(switchStatement);
                break;
            case TryStatementSyntax tryStatement:
                EmitTryStatement(tryStatement);
                break;
            case LabeledStatementSyntax labeled:
                WriteIdentifier(labeled.Label);
                _writer.Write(": ");
                EmitStatement(labeled.Statement);
                break;
            case WithStatementSyntax withStatement:
                _writer.Write("with (");
                WriteExpression(withStatement.Expression);
                _writer.Write(')');
                EmitEmbeddedStatement(withStatement.Statement);
                break;
            case DebuggerStatementSyntax:
                _writer.Write("debugger;");
                ExitNode(statement);
                _writer.WriteLine();
                break;
            case DoStatementSyntax doStatement:
                EmitDoStatement(doStatement);
                break;
            case ThrowStatementSyntax throwStatement:
                _writer.Write("throw ");
                WriteExpression(throwStatement.Expression);
                _writer.Write(';');
                ExitNode(throwStatement);
                _writer.WriteLine();
                break;
            case BreakStatementSyntax breakStatement:
                _writer.Write("break");
                if (breakStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(breakStatement.Label);
                }

                _writer.Write(';');
                ExitNode(breakStatement);
                _writer.WriteLine();
                break;
            case ContinueStatementSyntax continueStatement:
                _writer.Write("continue");
                if (continueStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(continueStatement.Label);
                }

                _writer.Write(';');
                ExitNode(continueStatement);
                _writer.WriteLine();
                break;
            case EmptyStatementSyntax:
                _writer.Write(';');
                ExitNode(statement);
                _writer.WriteLine();
                break;
            case ImportDeclarationSyntax import:
                EmitImportDeclaration(import);
                break;
            case ImportEqualsDeclarationSyntax importEquals:
                if (!importEquals.IsTypeOnly)
                {
                    if (importEquals.ModuleReference is ExternalModuleReferenceSyntax)
                    {
                        _writer.Write("import ");
                        if (importEquals.IsTypeOnly) _writer.Write("type ");
                        WriteIdentifier(importEquals.Name);
                        _writer.Write(" = ");
                        _writer.WriteUtf8(importEquals.ModuleReference.Source.Slice(importEquals.ModuleReference.Span));
                    }
                    else
                    {
                        _writer.Write("var ");
                        WriteIdentifier(importEquals.Name);
                        _writer.Write(" = ");
                        WriteImportEqualsModuleReference(importEquals.ModuleReference);
                    }

                    _writer.Write(';');
                    ExitNode(importEquals);
                    _writer.WriteLine();
                }

                break;
            case ExportAssignmentSyntax assignment:
                if (!assignment.IsExportEquals)
                {
                    if (!IsTypeOnlyDefaultExport(assignment, _sourceFile))
                    {
                        _writer.Write("export default ");
                        WriteExpression(assignment.Expression);
                        _writer.Write(';');
                        ExitNode(assignment);
                        _writer.WriteLine();
                        _emittedEsmModuleIndicator = true;
                    }
                }
                else if (!_isCommonJs)
                {
                    // Preserve the legacy raw fallback for invalid ESM `export =` forms;
                    // CommonJS external modules lower this assignment in EmitCommonJsTopLevelStatement.
                    _writer.WriteLine(assignment.Text);
                }

                break;
            case ExportDeclarationSyntax export:
                EmitExportDeclaration(export);
                break;
            case InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax:
                break;
            default:
                _writer.WriteLine(statement.Text);
                break;
        }
    }

    private static bool ShouldSkipAmbientStatement(StatementSyntax statement) => statement switch
    {
        VariableStatementSyntax variable => (variable.Modifiers & SyntaxModifiers.Declare) != 0,
        FunctionDeclarationSyntax function => (function.Modifiers & SyntaxModifiers.Declare) != 0 || function.Body is null,
        ClassDeclarationSyntax classDeclaration => (classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0,
        EnumDeclarationSyntax enumDeclaration => (enumDeclaration.Modifiers & SyntaxModifiers.Declare) != 0,
        ModuleDeclarationSyntax module => (module.Modifiers & SyntaxModifiers.Declare) != 0,
        _ => false,
    };

    private void EmitVariableStatement(VariableStatementSyntax variable)
    {
        EmitExportPrefix(variable.Modifiers, variable);
        if (variable.DeclarationList.IsAwaitUsing)
        {
            _writer.Write("await ");
        }

        EnterNode(variable.DeclarationList);
        _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
        _writer.Write(" ");
        EmitVariableDeclarationEntries(variable.DeclarationList.Declarations);

        ExitNode(variable.DeclarationList);
        _writer.Write(';');
        ExitNode(variable);
        _writer.WriteLine();
    }

    private static bool HasUseStrictDirective(SourceFileSyntax sourceFile)
    {
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is not ExpressionStatementSyntax { Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } literal })
            {
                return false;
            }

            var text = literal.Source.Slice(literal.Span);
            if (text.SequenceEqual("\"use strict\""u8) || text.SequenceEqual("'use strict'"u8))
            {
                return true;
            }
        }

        return false;
    }

    private void WriteHeritageClauses(IReadOnlyList<HeritageClauseSyntax> clauses, int headerEnd = -1)
    {
        foreach (var clause in clauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword || clause.Types.Count == 0)
            {
                continue;
            }

            var extendsPosition = SourceMapRanges.FindToken(
                clause.Source,
                clause.Span.Start,
                clause.Types[0].Span.Start,
                "extends");
            if (_sourceMayHaveComments && headerEnd >= 0 && extendsPosition > headerEnd)
            {
                EmitCommentsInRange(
                    clause.Source,
                    headerEnd,
                    extendsPosition,
                    pendingBlockSpace: false);
            }

            EnterNode(clause);
            _writer.Write(" extends ");
            if (_currentClassPlan?.SuperClassTempName is { } superTempName)
            {
                _writer.Write('(');
                _writer.Write(superTempName);
                _writer.Write(" = ");
                WriteExpression(clause.Types[0].Expression);
                _writer.Write(')');
            }
            else
            {
                WriteExpression(clause.Types[0].Expression);
            }

            // Invalid source with multiple extends types is preserved by the pinned emitter
            // as written (`extends A, B`) while the checker diagnoses TS1174.
            for (var typeIndex = 1; typeIndex < clause.Types.Count; typeIndex++)
            {
                _writer.Write(", ");
                WriteExpression(clause.Types[typeIndex].Expression);
            }

            ExitNode(clause);
        }
    }

    private void WriteMethodDeclaration(MethodDeclarationSyntax method)
    {
        EnterNode(method);
        var legacyDecoratorKeyTemp = GetLegacyDecoratorKeyTemp(method);
        if (ShouldDownlevelAsyncMethod(method))
        {
            if ((method.Modifiers & SyntaxModifiers.Static) != 0)
            {
                _writer.Write("static ");
            }

            WritePropertyName(method.Name, legacyDecoratorKeyTemp);
            WriteDownleveledMethodBody(method.Parameters, method.Body!);
            ExitNode(method);
            _writer.WriteLine();
            return;
        }

        WriteMemberModifiers(method, method.Modifiers);
        if (method.IsGenerator)
        {
            var starPosition = SourceMapRanges.FindLastByte(
                method.Source,
                method.Span.Start,
                method.Name.Span.Start,
                (byte)'*');
            if (starPosition >= 0)
            {
                MapSourcePosition(starPosition);
                _writer.Write('*');
                MapSourcePosition(starPosition + 1);
            }
            else
            {
                _writer.Write('*');
            }
        }

        WritePropertyName(method.Name, legacyDecoratorKeyTemp);
        WriteParameterListAndBody(method.Parameters, method.Body!, method);
    }

    private void WriteAccessor(SyntaxNode node, SyntaxModifiers modifiers, string keyword, NameSyntax name, IReadOnlyList<ParameterSyntax> parameters, BlockSyntax body)
    {
        EnterNode(node);
        WriteMemberModifiers(node, modifiers);
        _writer.Write(keyword);
        _writer.Write(' ');
        WritePropertyName(name, GetLegacyDecoratorKeyTemp(node));
        WriteParameterListAndBody(parameters, body, node);
    }

    private void WriteParameterListAndBody(IReadOnlyList<ParameterSyntax> parameters, BlockSyntax body, SyntaxNode mappedNode)
    {
        WriteParameterListPreservingDecorators(parameters, mappedNode);
        _writer.Write(' ');
        PushCjsShadowScope(parameters);
        EmitFunctionBody(body, parameters: parameters);
        PopCjsShadowScope();
        ExitNode(mappedNode);
        _writer.WriteLine();
    }

    private void WriteMemberModifiers(SyntaxNode node, SyntaxModifiers modifiers)
    {
        var searchStart = node.Span.Start;
        var searchEnd = node switch
        {
            MethodDeclarationSyntax method => method.Name.Span.Start,
            GetAccessorDeclarationSyntax getter => getter.Name.Span.Start,
            SetAccessorDeclarationSyntax setter => setter.Name.Span.Start,
            PropertyDeclarationSyntax property => property.Name.Span.Start,
            _ => node.Span.End,
        };
        if ((modifiers & SyntaxModifiers.Static) != 0)
        {
            searchStart = WriteMappedModifier(node, searchStart, searchEnd, "static");
        }

        if ((modifiers & SyntaxModifiers.Async) != 0)
        {
            WriteMappedModifier(node, searchStart, searchEnd, "async");
        }
    }

    private int WriteMappedModifier(SyntaxNode node, int searchStart, int searchEnd, string keyword)
    {
        var position = _sourceMap is not null
            ? SourceMapRanges.FindToken(node.Source, searchStart, searchEnd, keyword)
            : -1;
        if (position >= 0)
        {
            MapSourcePosition(position);
        }

        _writer.Write(keyword);
        if (position >= 0)
        {
            MapSourcePosition(position + keyword.Length);
        }

        _writer.Write(' ');
        return position >= 0 ? position + keyword.Length : searchStart;
    }

    private void WritePropertyName(NameSyntax name, string? cacheTempName = null)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            EnterNode(computed);
            _writer.Write('[');
            if (cacheTempName is not null)
            {
                _writer.Write(cacheTempName);
                _writer.Write(" = ");
            }
            WriteComputedPropertyNameExpression(computed.Expression);
            _writer.Write(']');
            ExitNode(computed);
            return;
        }

        WriteIdentifier(name);
    }

    private void WriteComputedPropertyNameExpression(ExpressionSyntax expression)
    {
        WriteExpression(expression);
        if (_classStaticBlockAwaitDepth > 0 &&
            expression is IdentifierExpressionSyntax { Value: "await" })
        {
            _writer.Write(' ');
        }
    }

    private void WriteObjectLiteralPropertyName(NameSyntax name)
    {
        WritePropertyName(name);
    }

    private void WriteObjectLiteralPropertyAssignment(PropertyAssignmentSyntax property)
    {
        WriteObjectLiteralPropertyName(property.Name);
        _writer.Write(": ");
        if (!_sourceMayHaveComments ||
            !RangeContainsSlash(property.Source, property.Name.Span.End, property.Initializer.Span.Start))
        {
            WriteExpression(property.Initializer);
            return;
        }

        var colonPosition = SourceMapRanges.FindToken(
            property.Source,
            property.Name.Span.End,
            property.Initializer.Span.Start,
            ":");
        if (colonPosition >= 0 && property.Initializer.Span.Start > colonPosition + 1)
        {
            if (EmitCommentsInRange(
                    property.Source,
                    colonPosition + 1,
                    property.Initializer.Span.Start,
                    pendingBlockSpace: false,
                    spaceBeforeInlineComment: false))
            {
                if (!_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }
            }
        }

        WriteExpression(property.Initializer);
    }

    private static bool RangeContainsSlash(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        return bytes.Slice(lower, upper - lower).IndexOf((byte)'/') >= 0;
    }

    private void WriteEnumDeclaration(
        EnumDeclarationSyntax declaration,
        bool suppressExport = false,
        string? namespaceContainer = null,
        string? commonJsExportName = null,
        bool suppressVariable = false)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Const) != 0 && !_options.PreserveConstEnums)
        {
            return;
        }

        // Mirrors RuntimeSyntaxTransformer's enum source-map ranges in the pinned oracle: the
        // var declaration list and IIFE map to the declaration, while synthesized container
        // references inside each member statement carry no source mapping.
        EnterNode(declaration);
        _enumDeclarationPlans.TryGetValue(declaration, out var plan);
        if (plan?.EmitVariable != false && !suppressVariable)
        {
            if (!suppressExport)
            {
                EmitExportPrefix(declaration.Modifiers, declaration);
            }

            _writer.Write(_blockScopedStatementDepth > 0 && IsTargetAtLeast(2015) ? "let " : "var ");
            WriteIdentifier(declaration.Name);
            MapSourcePosition(SourceMapRanges.GetEnd(declaration));
            _writer.WriteLine(";");
        }
        MapSourcePosition(SourceMapRanges.GetStart(declaration));
        _writer.Write("(function (");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(") {");
        _writer.Indent();
        var values = plan is null
            ? new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal)
            : new Dictionary<string, EnumConstantValue>(plan.InitialValues, StringComparer.Ordinal);
        var memberNames = plan is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(plan.AllMemberNames, StringComparer.Ordinal);
        if (plan is null)
        {
            foreach (var member in declaration.Members)
            {
                memberNames.Add(GetEnumMemberName(member.Name));
            }
        }

        // Merged enum declarations each restart automatic member numbering at zero.
        var previousValue = EnumConstantValue.Unknown;
        var hasPrevious = false;
        foreach (var member in declaration.Members)
        {
            WriteLeadingLineComments(member);
            MapSourcePosition(SourceMapRanges.GetStart(member));
            var memberName = GetEnumMemberName(member.Name);
            var displayName = QuoteJavaScriptString(memberName);
            var memberEnd = SourceMapRanges.GetEnd(member);
            EnumConstantValue value;
            if (plan is not null && plan.MemberValues.TryGetValue(memberName, out var plannedValue))
            {
                value = plannedValue;
            }
            else if (member.Initializer is not null)
            {
                EnumConstantEvaluator.TryEvaluate(
                    member.Initializer,
                    values,
                    out value,
                    declaration.Name.Value,
                    ResolveEnumConstInitializer);
            }
            else if (!hasPrevious)
            {
                value = EnumConstantValue.FromNumber(0);
            }
            else if (previousValue.Kind == EnumConstantValueKind.Number)
            {
                value = EnumConstantValue.FromNumber(previousValue.Number + 1);
            }
            else
            {
                value = EnumConstantValue.Unknown;
            }

            var isString = value.IsString || member.Initializer is not null &&
                EnumConstantEvaluator.IsStringExpression(
                    member.Initializer,
                    values,
                    declaration.Name.Value,
                    ResolveEnumConstInitializer);
            if (isString)
            {
                WriteRawEnumName(declaration);
                _writer.Write('[');
                _writer.Write(displayName);
                _writer.Write("] = ");
                if (value.IsString)
                {
                    _writer.Write(QuoteJavaScriptString(value.Text));
                }
                else
                {
                    WriteEnumInitializerExpression(declaration, member.Initializer!, memberNames);
                }

                MapSourcePosition(memberEnd);
                _writer.Write(';');
                MapSourcePosition(memberEnd);
                _writer.WriteLine();
            }
            else
            {
                WriteRawEnumName(declaration);
                _writer.Write('[');
                WriteRawEnumName(declaration);
                _writer.Write('[');
                _writer.Write(displayName);
                _writer.Write("] = ");
                if (member.Initializer is null)
                {
                    if (value.IsKnown)
                    {
                        _writer.Write(value.ToLiteral());
                    }
                    else
                    {
                        _writer.Write("void 0");
                    }
                }
                else if (value.IsKnown)
                {
                    _writer.Write(value.ToLiteral());
                }
                else
                {
                    WriteEnumInitializerExpression(declaration, member.Initializer, memberNames);
                }

                _writer.Write("] = ");
                _writer.Write(displayName);
                MapSourcePosition(memberEnd);
                _writer.Write(';');
                MapSourcePosition(memberEnd);
                _writer.WriteLine();
            }

            WriteTrailingLineComment(member);
            values[memberName] = value;
            previousValue = value;
            hasPrevious = true;
        }

        _writer.Unindent();
        var closeBracePosition = SourceMapRanges.FindLastByte(
            declaration.Source,
            declaration.Span.Start,
            declaration.Span.End,
            (byte)'}');
        if (closeBracePosition >= 0)
        {
            MapSourcePosition(closeBracePosition);
            _writer.Write('}');
            MapSourcePosition(closeBracePosition + 1);
            _writer.Write(")(");
        }
        else
        {
            _writer.Write("})(");
        }
        if (namespaceContainer is not null)
        {
            WriteIdentifier(declaration.Name);
            _writer.Write(" = ");
            _writer.Write(namespaceContainer);
            _writer.Write('.');
            WriteIdentifier(declaration.Name);
            _writer.Write(" || (");
            _writer.Write(namespaceContainer);
            _writer.Write('.');
            WriteIdentifier(declaration.Name);
            _writer.Write(" = {}));");
            ExitNode(declaration);
            _writer.WriteLine();
        }
        else
        {
            WriteIdentifier(declaration.Name);
            _writer.Write(" || (");
            if (commonJsExportName is not null)
            {
                _writer.Write("exports.");
                if (commonJsExportName == declaration.Name.Value)
                {
                    WriteIdentifier(declaration.Name);
                }
                else
                {
                    _writer.Write(commonJsExportName);
                }

                _writer.Write(" = ");
            }

            WriteIdentifier(declaration.Name);
            _writer.Write(" = {}));");
            ExitNode(declaration);
            _writer.WriteLine();
        }
    }

    private void WriteRawEnumName(EnumDeclarationSyntax declaration) =>
        _writer.WriteUtf8(declaration.Name.Source.Slice(declaration.Name.Span));

    private static string GetEnumMemberName(NameSyntax name) =>
        name is LiteralNameSyntax && name.Kind == SyntaxKind.StringLiteral
            ? DecodeEnumMemberName(name)
            : name.Text;

    private static string DecodeEnumMemberName(NameSyntax name)
    {
        var decoded = JsStringLiteralDecoder.DecodeQuoted(name.Source.Slice(name.Span));
        return decoded.IsValid ? decoded.Value : UnquoteEnumName(name.Text);
    }

    private PreparedEnumExports PrepareEnumDeclarationFeatures(
        IReadOnlyList<StatementSyntax> statements,
        Dictionary<string, ExpressionSyntax>? inheritedConstInitializers = null,
        Dictionary<string, EnumConstantValue>? inheritedQualifiedConstants = null,
        string namespacePrefix = "",
        HashSet<string>? inheritedEnumRoots = null)
    {
        var visibleConstInitializers = inheritedConstInitializers is null
            ? new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal)
            : new Dictionary<string, ExpressionSyntax>(inheritedConstInitializers, StringComparer.Ordinal);
        var qualifiedConstants = inheritedQualifiedConstants is null
            ? new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal)
            : new Dictionary<string, EnumConstantValue>(inheritedQualifiedConstants, StringComparer.Ordinal);
        var exportedConstants = new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal);
        var enumRootPaths = inheritedEnumRoots is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(inheritedEnumRoots, StringComparer.Ordinal);
        var exportedEnumRoots = new HashSet<string>(StringComparer.Ordinal);
        ExpressionSyntax? ResolveVisibleConst(string name) =>
            visibleConstInitializers.TryGetValue(name, out var initializer) ? initializer : null;
        EnumConstantValue? ResolveQualifiedConstant(string path) =>
            qualifiedConstants.TryGetValue(path, out var constant) && constant.IsKnown ? constant : null;

        Dictionary<string, HashSet<string>>? allMemberNames = null;
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            if (statement is EnumDeclarationSyntax enumDeclaration)
            {
                allMemberNames ??= new(StringComparer.Ordinal);
                var name = enumDeclaration.Name.Value;
                if (!allMemberNames.TryGetValue(name, out var members))
                {
                    members = new HashSet<string>(StringComparer.Ordinal);
                    allMemberNames[name] = members;
                }

                foreach (var member in enumDeclaration.Members)
                {
                    members.Add(GetEnumMemberName(member.Name));
                }
            }
        }

        var state = new Dictionary<string, (Dictionary<string, EnumConstantValue> Values, EnumConstantValue Previous, bool HasPrevious)>(StringComparer.Ordinal);
        for (var statementIndex = 0; statementIndex < statements.Count; statementIndex++)
        {
            var statement = statements[statementIndex];
            switch (statement)
            {
                case EnumDeclarationSyntax enumDeclaration:
                {
                    var name = enumDeclaration.Name.Value;
                    enumRootPaths.Add(name);
                    if (namespacePrefix.Length > 0)
                    {
                        var fullRootPath = namespacePrefix + name;
                        enumRootPaths.Add(fullRootPath);
                        if ((enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0)
                        {
                            exportedEnumRoots.Add(fullRootPath);
                        }
                    }

                    var hasPrevious = state.TryGetValue(name, out var previous);
                    var initialValues = hasPrevious
                        ? new Dictionary<string, EnumConstantValue>(previous.Values, StringComparer.Ordinal)
                        : new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal);
                    var values = new Dictionary<string, EnumConstantValue>(initialValues, StringComparer.Ordinal);
                    var previousValue = EnumConstantValue.Unknown;
                    var memberHasPrevious = false;
                    foreach (var member in enumDeclaration.Members)
                    {
                        EnumConstantValue value;
                        if (member.Initializer is not null)
                        {
                            EnumConstantEvaluator.TryEvaluate(
                                member.Initializer,
                                values,
                                out value,
                                name,
                                ResolveVisibleConst,
                                activeConstNames: null,
                                ResolveQualifiedConstant,
                                enumRootPaths);
                        }
                        else if (!memberHasPrevious)
                        {
                            value = EnumConstantValue.FromNumber(0);
                        }
                        else if (previousValue.Kind == EnumConstantValueKind.Number)
                        {
                            value = EnumConstantValue.FromNumber(previousValue.Number + 1);
                        }
                        else
                        {
                            value = EnumConstantValue.Unknown;
                        }

                        var memberName = GetEnumMemberName(member.Name);
                        values[memberName] = value;
                        if (value.IsKnown)
                        {
                            var localPath = name + "." + memberName;
                            qualifiedConstants[localPath] = value;
                            if (namespacePrefix.Length > 0)
                            {
                                var fullPath = namespacePrefix + localPath;
                                qualifiedConstants[fullPath] = value;
                                if ((enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0)
                                {
                                    exportedConstants[fullPath] = value;
                                }
                            }
                        }

                        previousValue = value;
                        memberHasPrevious = true;
                    }

                    _enumDeclarationPlans[enumDeclaration] = new EnumDeclarationPlan(
                        EmitVariable: !hasPrevious,
                        HasPreviousDeclaration: false,
                        PreviousValue: EnumConstantValue.Unknown,
                        InitialValues: initialValues,
                        AllMemberNames: allMemberNames![name],
                        MemberValues: new Dictionary<string, EnumConstantValue>(values, StringComparer.Ordinal));
                    state[name] = (values, previousValue, true);
                    break;
                }
                case VariableStatementSyntax variableStatement:
                    PrepareEnumConstVariableStatement(
                        variableStatement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        exportedConstants,
                        namespacePrefix,
                        ResolveVisibleConst,
                        ResolveQualifiedConstant,
                        enumRootPaths);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration:
                {
                    var nestedExports = PrepareEnumModuleDeclaration(
                        moduleDeclaration,
                        visibleConstInitializers,
                        qualifiedConstants,
                        namespacePrefix,
                        enumRootPaths);
                    foreach (var nestedExport in nestedExports.Constants)
                    {
                        qualifiedConstants[nestedExport.Key] = nestedExport.Value;
                        if (namespacePrefix.Length > 0 &&
                            nestedExport.Key.StartsWith(namespacePrefix, StringComparison.Ordinal))
                        {
                            qualifiedConstants[nestedExport.Key[namespacePrefix.Length..]] = nestedExport.Value;
                        }

                        if (namespacePrefix.Length > 0 &&
                            (moduleDeclaration.Modifiers & SyntaxModifiers.Export) != 0)
                        {
                            exportedConstants[nestedExport.Key] = nestedExport.Value;
                        }
                    }

                    foreach (var nestedRoot in nestedExports.EnumRoots)
                    {
                        enumRootPaths.Add(nestedRoot);
                        if (namespacePrefix.Length > 0 &&
                            nestedRoot.StartsWith(namespacePrefix, StringComparison.Ordinal))
                        {
                            enumRootPaths.Add(nestedRoot[namespacePrefix.Length..]);
                        }

                        if (namespacePrefix.Length > 0 &&
                            (moduleDeclaration.Modifiers & SyntaxModifiers.Export) != 0)
                        {
                            exportedEnumRoots.Add(nestedRoot);
                        }
                    }

                    break;
                }
                case BlockSyntax block:
                    PrepareEnumNestedStatementList(
                        block.Statements,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case FunctionDeclarationSyntax { Body: { } functionBody } functionDeclaration:
                    PrepareEnumFunctionBody(
                        functionDeclaration.Parameters,
                        functionBody,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    PrepareEnumClassDeclarations(
                        classDeclaration,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case IfStatementSyntax ifStatement:
                    PrepareEnumNestedStatement(
                        ifStatement.ThenStatement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    if (ifStatement.ElseStatement is not null)
                    {
                        PrepareEnumNestedStatement(
                            ifStatement.ElseStatement,
                            visibleConstInitializers,
                            qualifiedConstants,
                            enumRootPaths);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    PrepareEnumNestedStatement(
                        whileStatement.Statement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case DoStatementSyntax doStatement:
                    PrepareEnumNestedStatement(
                        doStatement.Statement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case ForStatementSyntax forStatement:
                {
                    var forVisible = new Dictionary<string, ExpressionSyntax>(
                        visibleConstInitializers,
                        StringComparer.Ordinal);
                    var forQualified = new Dictionary<string, EnumConstantValue>(
                        qualifiedConstants,
                        StringComparer.Ordinal);
                    var forEnumRoots = new HashSet<string>(enumRootPaths, StringComparer.Ordinal);
                    if (forStatement.InitializerDeclaration is { } forDeclarationList)
                    {
                        PrepareEnumConstVariableDeclarationList(
                            forDeclarationList,
                            forVisible,
                            forQualified,
                            new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal),
                            string.Empty,
                            name => forVisible.TryGetValue(name, out var initializer) ? initializer : null,
                            path => forQualified.TryGetValue(path, out var constant) && constant.IsKnown
                                ? constant
                                : null,
                            forEnumRoots);
                    }

                    PrepareEnumNestedStatement(forStatement.Statement, forVisible, forQualified, forEnumRoots);
                    break;
                }
                case ForInStatementSyntax forInStatement:
                {
                    var forVisible = new Dictionary<string, ExpressionSyntax>(
                        visibleConstInitializers,
                        StringComparer.Ordinal);
                    ShadowEnumInitializerDeclaration(forVisible, forInStatement.InitializerDeclaration);
                    PrepareEnumNestedStatement(forInStatement.Statement, forVisible, qualifiedConstants, enumRootPaths);
                    break;
                }
                case ForOfStatementSyntax forOfStatement:
                {
                    var forVisible = new Dictionary<string, ExpressionSyntax>(
                        visibleConstInitializers,
                        StringComparer.Ordinal);
                    ShadowEnumInitializerDeclaration(forVisible, forOfStatement.InitializerDeclaration);
                    PrepareEnumNestedStatement(forOfStatement.Statement, forVisible, qualifiedConstants, enumRootPaths);
                    break;
                }
                case LabeledStatementSyntax labeledStatement:
                    PrepareEnumNestedStatement(
                        labeledStatement.Statement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case WithStatementSyntax withStatement:
                    PrepareEnumNestedStatement(
                        withStatement.Statement,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case SwitchStatementSyntax switchStatement:
                    foreach (var clause in switchStatement.Clauses)
                    {
                        PrepareEnumNestedStatementList(
                            clause.Statements,
                            visibleConstInitializers,
                            qualifiedConstants,
                            enumRootPaths);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    PrepareEnumNestedStatementList(
                        tryStatement.TryBlock.Statements,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        PrepareEnumNestedStatementList(
                            catchClause.Block.Statements,
                            visibleConstInitializers,
                            qualifiedConstants,
                            enumRootPaths);
                    }

                    if (tryStatement.FinallyBlock is { } finallyBlock)
                    {
                        PrepareEnumNestedStatementList(
                            finallyBlock.Statements,
                            visibleConstInitializers,
                            qualifiedConstants,
                            enumRootPaths);
                    }

                    break;
            }
        }

        return new PreparedEnumExports(exportedConstants, exportedEnumRoots);
    }

    private void PrepareConstEnumValues(IReadOnlyList<StatementSyntax> statements)
    {
        _constEnumMemberValues ??= new Dictionary<string, Dictionary<string, EnumConstantValue>>(
            StringComparer.Ordinal);
        _constEnumMemberValues.Clear();
        foreach (var (declaration, plan) in _enumDeclarationPlans)
        {
            if ((declaration.Modifiers & SyntaxModifiers.Const) == 0)
            {
                continue;
            }

            var name = declaration.Name.Value;
            if (!_constEnumMemberValues.TryGetValue(name, out var values))
            {
                values = new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal);
                _constEnumMemberValues[name] = values;
            }

            foreach (var pair in plan.MemberValues)
            {
                values[pair.Key] = pair.Value;
            }
        }
    }

    private PreparedEnumExports PrepareEnumModuleDeclaration(
        ModuleDeclarationSyntax declaration,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        string namespacePrefix,
        HashSet<string> enumRootPaths)
    {
        var name = declaration.Name is IdentifierNameSyntax identifier ? identifier.Value : string.Empty;
        var nestedPrefix = name.Length == 0
            ? namespacePrefix
            : namespacePrefix + name + ".";
        if (declaration.ModuleBlock is { } moduleBlock)
        {
            return PrepareEnumDeclarationFeatures(
                moduleBlock.Statements,
                new Dictionary<string, ExpressionSyntax>(visibleConstInitializers, StringComparer.Ordinal),
                new Dictionary<string, EnumConstantValue>(qualifiedConstants, StringComparer.Ordinal),
                nestedPrefix,
                enumRootPaths);
        }

        if (declaration.Body is ModuleDeclarationSyntax nested)
        {
            return PrepareEnumModuleDeclaration(
                nested,
                new Dictionary<string, ExpressionSyntax>(visibleConstInitializers, StringComparer.Ordinal),
                new Dictionary<string, EnumConstantValue>(qualifiedConstants, StringComparer.Ordinal),
                nestedPrefix,
                enumRootPaths);
        }

        return new PreparedEnumExports(
            new Dictionary<string, EnumConstantValue>(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }

    private void PrepareEnumConstVariableStatement(
        VariableStatementSyntax variableStatement,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        Dictionary<string, EnumConstantValue> exportedConstants,
        string namespacePrefix,
        Func<string, ExpressionSyntax?> resolveConstInitializer,
        Func<string, EnumConstantValue?> resolveQualifiedConstant,
        HashSet<string> enumRootPaths)
    {
        PrepareEnumConstVariableDeclarationList(
            variableStatement.DeclarationList,
            visibleConstInitializers,
            qualifiedConstants,
            exportedConstants,
            namespacePrefix,
            resolveConstInitializer,
            resolveQualifiedConstant,
            enumRootPaths,
            (variableStatement.Modifiers & SyntaxModifiers.Export) != 0);
    }

    private void PrepareEnumConstVariableDeclarationList(
        VariableDeclarationListSyntax declarationList,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        Dictionary<string, EnumConstantValue> exportedConstants,
        string namespacePrefix,
        Func<string, ExpressionSyntax?> resolveConstInitializer,
        Func<string, EnumConstantValue?> resolveQualifiedConstant,
        HashSet<string> enumRootPaths,
        bool isExported = false)
    {
        var isConst = declarationList.DeclarationKind == SyntaxKind.ConstKeyword;
        foreach (var declaration in declarationList.Declarations)
        {
            var shadowed = new HashSet<string>(StringComparer.Ordinal);
            CollectEnumBindingNames(declaration.Name, shadowed);
            foreach (var name in shadowed)
            {
                visibleConstInitializers.Remove(name);
            }

            if (!isConst ||
                declaration.Type is not null ||
                declaration.Initializer is not { } initializer ||
                declaration.Name is not IdentifierNameSyntax identifier)
            {
                continue;
            }

            visibleConstInitializers[identifier.Value] = initializer;
            if (namespacePrefix.Length == 0)
            {
                continue;
            }

            if (EnumConstantEvaluator.TryEvaluate(
                    initializer,
                    EmptyEnumConstantMembers.Instance,
                    out var value,
                    currentEnumName: null,
                    resolveConstInitializer,
                    activeConstNames: null,
                    resolveQualifiedConstant,
                    enumRootPaths) &&
                value.IsKnown)
            {
                var path = namespacePrefix + identifier.Value;
                qualifiedConstants[path] = value;
                if (isExported)
                {
                    exportedConstants[path] = value;
                }
            }
        }
    }

    private void PrepareEnumFunctionBody(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax body,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        HashSet<string> enumRootPaths)
    {
        var functionVisible = new Dictionary<string, ExpressionSyntax>(
            visibleConstInitializers,
            StringComparer.Ordinal);
        var shadowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            CollectEnumBindingNames(parameter.Name, shadowed);
        }

        foreach (var name in shadowed)
        {
            functionVisible.Remove(name);
        }

        PrepareEnumDeclarationFeatures(
            body.Statements,
            functionVisible,
            new Dictionary<string, EnumConstantValue>(qualifiedConstants, StringComparer.Ordinal),
            inheritedEnumRoots: new HashSet<string>(enumRootPaths, StringComparer.Ordinal));
    }

    private void PrepareEnumClassDeclarations(
        ClassDeclarationSyntax declaration,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        HashSet<string> enumRootPaths)
    {
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax { Body: { } constructorBody } constructor:
                    PrepareEnumFunctionBody(
                        constructor.Parameters,
                        constructorBody,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case MethodDeclarationSyntax { Body: { } methodBody } method:
                    PrepareEnumFunctionBody(
                        method.Parameters,
                        methodBody,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case GetAccessorDeclarationSyntax { Body: { } getterBody } getter:
                    PrepareEnumFunctionBody(
                        getter.Parameters,
                        getterBody,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case SetAccessorDeclarationSyntax { Body: { } setterBody } setter:
                    PrepareEnumFunctionBody(
                        setter.Parameters,
                        setterBody,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    PrepareEnumNestedStatementList(
                        staticBlock.Body.Statements,
                        visibleConstInitializers,
                        qualifiedConstants,
                        enumRootPaths);
                    break;
            }
        }
    }

    private void PrepareEnumNestedStatement(
        StatementSyntax statement,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        HashSet<string> enumRootPaths)
    {
        if (statement is BlockSyntax block)
        {
            PrepareEnumNestedStatementList(block.Statements, visibleConstInitializers, qualifiedConstants, enumRootPaths);
            return;
        }

        PrepareEnumNestedStatementList([statement], visibleConstInitializers, qualifiedConstants, enumRootPaths);
    }

    private void PrepareEnumNestedStatementList(
        IReadOnlyList<StatementSyntax> statements,
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        Dictionary<string, EnumConstantValue> qualifiedConstants,
        HashSet<string> enumRootPaths)
    {
        PrepareEnumDeclarationFeatures(
            statements,
            new Dictionary<string, ExpressionSyntax>(visibleConstInitializers, StringComparer.Ordinal),
            new Dictionary<string, EnumConstantValue>(qualifiedConstants, StringComparer.Ordinal),
            inheritedEnumRoots: new HashSet<string>(enumRootPaths, StringComparer.Ordinal));
    }

    private static void ShadowEnumInitializerDeclaration(
        Dictionary<string, ExpressionSyntax> visibleConstInitializers,
        VariableDeclarationListSyntax? declarationList)
    {
        if (declarationList is null)
        {
            return;
        }

        var shadowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaration in declarationList.Declarations)
        {
            CollectEnumBindingNames(declaration.Name, shadowed);
        }

        foreach (var name in shadowed)
        {
            visibleConstInitializers.Remove(name);
        }
    }

    private static void CollectEnumBindingNames(NameSyntax name, HashSet<string> names)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                names.Add(identifier.Value);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectEnumBindingNames(element.Name, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CollectEnumBindingNames(element.Name, names);
                }

                break;
        }
    }

    private sealed class EmptyEnumConstantMembers : IReadOnlyDictionary<string, EnumConstantValue>
    {
        public static EmptyEnumConstantMembers Instance { get; } = new();

        public EnumConstantValue this[string key] => throw new KeyNotFoundException();

        public IEnumerable<string> Keys => [];

        public IEnumerable<EnumConstantValue> Values => [];

        public int Count => 0;

        public bool ContainsKey(string key) => false;

        public IEnumerator<KeyValuePair<string, EnumConstantValue>> GetEnumerator() =>
            Enumerable.Empty<KeyValuePair<string, EnumConstantValue>>().GetEnumerator();

        public bool TryGetValue(string key, out EnumConstantValue value)
        {
            value = default;
            return false;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private bool TryWriteConstEnumMemberAccess(PropertyAccessExpressionSyntax access)
    {
        if (!TryGetConstEnumMemberValue(access, out var value))
        {
            return false;
        }

        _writer.Write(value.ToLiteral());
        _writer.Write(" /* ");
        _writer.Write(((IdentifierExpressionSyntax)access.Expression).Value);
        _writer.Write('.');
        _writer.Write(access.Name.Value);
        _writer.Write(" */");
        return true;
    }

    private bool TryGetConstEnumMemberValue(
        PropertyAccessExpressionSyntax access,
        out EnumConstantValue value)
    {
        if (_constEnumMemberValues is { } enumValues &&
            access.Expression is IdentifierExpressionSyntax identifier &&
            enumValues.TryGetValue(identifier.Value, out var members) &&
            members.TryGetValue(access.Name.Value, out value) &&
            value.IsKnown)
        {
            return true;
        }

        value = default;
        return false;
    }

    private bool NeedsExponentiationParenthesesForConstEnum(ExpressionSyntax left)
    {
        if (left is not PropertyAccessExpressionSyntax access ||
            !TryGetConstEnumMemberValue(access, out var value) ||
            value.Kind != EnumConstantValueKind.Number)
        {
            return false;
        }

        var literal = value.ToLiteral();
        return literal.StartsWith('-');
    }

    private void WriteEnumInitializerExpression(
        EnumDeclarationSyntax declaration,
        ExpressionSyntax expression,
        IReadOnlySet<string> memberNames)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier when memberNames.Contains(identifier.Value):
                WriteRawEnumName(declaration);
                _writer.Write('.');
                WriteExpression(identifier);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                _writer.Write('(');
                WriteEnumInitializerExpression(declaration, parenthesized.Expression, memberNames);
                _writer.Write(')');
                break;
            case PrefixUnaryExpressionSyntax prefix:
                _writer.Write(prefix.OperatorToken.GetText());
                if (prefix.OperatorToken is SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or SyntaxKind.AwaitKeyword)
                {
                    _writer.Write(' ');
                }

                WriteEnumInitializerExpression(declaration, prefix.Operand, memberNames);
                break;
            case BinaryExpressionSyntax binary:
                WriteEnumInitializerExpression(declaration, binary.Left, memberNames);
                if (binary.OperatorToken == SyntaxKind.CommaToken)
                {
                    _writer.Write(", ");
                }
                else
                {
                    _writer.Write(' ');
                    _writer.Write(binary.OperatorToken.GetText());
                    _writer.Write(' ');
                }

                WriteEnumInitializerExpression(declaration, binary.Right, memberNames);
                break;
            case PropertyAccessExpressionSyntax access:
                WriteEnumInitializerExpression(declaration, access.Expression, memberNames);
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteEnumInitializerExpression(declaration, element.Expression, memberNames);
                _writer.Write(element.IsOptional ? "?.[" : "[");
                WriteEnumInitializerExpression(declaration, element.ArgumentExpression, memberNames);
                _writer.Write(']');
                break;
            case ConditionalExpressionSyntax conditional:
                WriteEnumInitializerExpression(declaration, conditional.Condition, memberNames);
                _writer.Write(" ? ");
                WriteEnumInitializerExpression(declaration, conditional.WhenTrue, memberNames);
                _writer.Write(" : ");
                WriteEnumInitializerExpression(declaration, conditional.WhenFalse, memberNames);
                break;
            default:
                WriteExpression(expression);
                break;
        }
    }

    private static string UnquoteEnumName(string name) => name.Length >= 2 && (name[0] == '\'' || name[0] == '"') ? name[1..^1] : name;

    private static string QuoteJavaScriptString(string value)
        => EnumConstantEvaluator.QuoteCanonicalString(value);

    private ExpressionSyntax? ResolveEnumConstInitializer(string name) =>
        _enumConstInitializersStorage is not null &&
        _enumConstInitializersStorage.TryGetValue(name, out var initializer)
            ? initializer
            : null;

    private void PrepareEnumConstInitializers(IReadOnlyList<StatementSyntax> statements)
    {
        _enumConstInitializersStorage ??= new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        _enumConstInitializersStorage.Clear();
        Collect(statements);

        void Collect(IReadOnlyList<StatementSyntax> children)
        {
            foreach (var statement in children)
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
                                _enumConstInitializersStorage.TryAdd(identifier.Value, initializer);
                            }
                        }

                        break;
                    case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                        Collect(moduleBlock.Statements);
                        break;
                    case ModuleDeclarationSyntax { Body: StatementSyntax nestedStatement }:
                        Collect([nestedStatement]);
                        break;
                    case BlockSyntax block:
                        Collect(block.Statements);
                        break;
                }
            }
        }
    }

    private void EmitFunctionDeclaration(FunctionDeclarationSyntax function, bool suppressExport = false, string? nameOverride = null)
    {
        EnterNode(function);
        if (!suppressExport)
        {
            EmitExportPrefix(function.Modifiers, function);
        }
        if ((function.Modifiers & SyntaxModifiers.Async) != 0 &&
            ShouldDownlevelAsyncFunctions &&
            function.Body is not null &&
            !function.IsGenerator)
        {
            EmitDownleveledAsyncFunctionDeclaration(function, nameOverride);
            ExitNode(function);
            _writer.WriteLine();
            return;
        }

        var source = function.Source;
        var functionSearchEnd = function.Name.Span.Length > 0
            ? function.Name.Span.Start
            : function.Body?.Span.Start ?? function.Span.End;
        var functionKeywordPosition = SourceMapRanges.FindToken(
            source,
            function.Span.Start,
            functionSearchEnd,
            "function");
        var modifierCommentsStart = function.Span.Start;
        if (!suppressExport && (function.Modifiers & SyntaxModifiers.Export) != 0)
        {
            var exportPosition = SourceMapRanges.FindToken(
                source,
                function.Span.Start,
                functionKeywordPosition >= 0 ? functionKeywordPosition : functionSearchEnd,
                "export");
            if (exportPosition >= 0)
            {
                modifierCommentsStart = exportPosition + 6;
            }

            if ((function.Modifiers & SyntaxModifiers.Default) != 0)
            {
                var defaultPosition = SourceMapRanges.FindToken(
                    source,
                    modifierCommentsStart,
                    functionKeywordPosition >= 0 ? functionKeywordPosition : functionSearchEnd,
                    "default");
                if (defaultPosition >= 0)
                {
                    modifierCommentsStart = defaultPosition + 7;
                }
            }
        }

        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            var asyncPosition = functionKeywordPosition >= 0
                ? SourceMapRanges.FindToken(source, modifierCommentsStart, functionKeywordPosition, "async")
                : -1;
            if (asyncPosition >= 0)
            {
                EmitInlineCommentsInRange(source, modifierCommentsStart, asyncPosition);
                MapSourcePosition(asyncPosition);
            }

            _writer.Write("async");
            if (asyncPosition >= 0)
            {
                MapSourcePosition(asyncPosition + 5);
            }

            _writer.Write(' ');
            if (asyncPosition >= 0 && functionKeywordPosition >= 0)
            {
                EmitInlineCommentsInRange(source, asyncPosition + 5, functionKeywordPosition);
            }
        }
        else if (functionKeywordPosition >= 0)
        {
            EmitInlineCommentsInRange(source, modifierCommentsStart, functionKeywordPosition);
        }

        _writer.Write("function");
        if (function.IsGenerator)
        {
            var keywordPosition = SourceMapRanges.FindToken(
                function.Source,
                function.Span.Start,
                function.Name.Span.Start,
                "function");
            var starPosition = keywordPosition >= 0
                ? SourceMapRanges.FindFirstToken(function.Source, keywordPosition + 8, function.Name.Span.Start, "*")
                : -1;
            if (starPosition >= 0)
            {
                MapSourcePosition(starPosition);
                _writer.Write('*');
                MapSourcePosition(starPosition + 1);
            }
            else
            {
                _writer.Write('*');
            }
        }

        if (nameOverride is not null)
        {
            _writer.Write(' ');
            _writer.Write(nameOverride);
        }
        else if (function.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(function.Name);
        }
        else
        {
            _writer.Write(' ');
        }

        WriteParameterListPreservingDecorators(function.Parameters, function);
        if (function.Body is not null)
        {
            _writer.Write(' ');
            PushCjsShadowScope(function.Parameters);
            _legacyFunctionBodyDepth++;
            try
            {
                EmitFunctionBody(function.Body, parameters: function.Parameters);
            }
            finally
            {
                _legacyFunctionBodyDepth--;
                PopCjsShadowScope();
            }

            ExitNode(function);
            _writer.WriteLine();
        }
        else
        {
            _writer.Write(';');
            ExitNode(function);
            _writer.WriteLine();
        }
    }

    private void EmitBlock(BlockSyntax block, bool writeTrailingNewline = true)
    {
        EnterNode(block);
        MapSourcePosition(block.Span.Start);
        var emptyBlockEnd = block.Span.Length > 0 ? block.Span.End - 1 : block.Span.Start;
        if (block.Statements.Count == 0 &&
            !HasBlockComments(block) &&
            block.Source.GetLinePosition(block.Span.Start).Line == block.Source.GetLinePosition(emptyBlockEnd).Line)
        {
            _writer.Write('{');
            MapSourcePosition(block.Span.Start + 1);
            _writer.Write(' ');
            WriteCloseBraceToken(block);
            ExitNode(block);
            if (writeTrailingNewline)
            {
                _writer.WriteLine();
            }
            return;
        }

        _writer.Write('{');
        MapSourcePosition(block.Span.Start + 1);
        _writer.WriteLine();
        _writer.Indent();
        PushNamespaceShadowScope(GetBlockScopedNames(block.Statements));
        PushCjsShadowScope(GetBlockScopedNames(block.Statements));
        _blockScopedStatementDepth++;
        try
        {
            EmitStatementList(block.Statements, isTopLevel: false);
            if (block.Statements.Count == 0)
            {
                EmitBlockComments(block);
            }
            else
            {
                EmitCommentsInRange(block.Source, block.Statements[^1].Span.End, FindCloseBracePosition(block));
            }
        }
        finally
        {
            _blockScopedStatementDepth--;
            PopCjsShadowScope();
            PopNamespaceShadowScope();
        }

        _writer.Unindent();
        WriteCloseBraceToken(block);
        ExitNode(block);
        if (writeTrailingNewline)
        {
            _writer.WriteLine();
        }
    }

    private void EmitFunctionBody(
        BlockSyntax block,
        bool allowCompact = false,
        IReadOnlyList<ParameterSyntax>? parameters = null)
    {
        ObjectRestTempScope? objectRestScope = null;
        if (_objectRestTransformActive)
        {
            _objectRestScopesByBlock.TryGetValue(block, out var mappedScope);
            objectRestScope = PushObjectRestScope(mappedScope);
            PrepareObjectRestAssignmentsForBlock(block);
        }

        PreparePrivateOperationTempsForScope(block, null, block.Statements);

        EnterNamespaceFunctionBody();
        _blockScopedStatementDepth++;
        IEnumerable<string> namespaceShadowNames = GetFunctionScopedNames(block.Statements);
        if (parameters is { Count: > 0 })
        {
            namespaceShadowNames = parameters
                .SelectMany(static parameter => EnumerateBindingNames(parameter.Name))
                .Concat(namespaceShadowNames);
        }

        PushNamespaceShadowScope(namespaceShadowNames);
        PushCjsShadowScope(GetFunctionScopedNames(block.Statements));
        try
        {
            EmitFunctionBodyCore(block, allowCompact);
        }
        finally
        {
            PopCjsShadowScope();
            PopNamespaceShadowScope();
            _blockScopedStatementDepth--;
            ExitNamespaceFunctionBody();
            PopObjectRestScope(objectRestScope);
        }
    }

    private void EmitFunctionBodyCore(BlockSyntax block, bool allowCompact)
    {
        ObjectRestParameterPlan? objectRestParameterPlan = null;
        var hasObjectRestPrologues = _objectRestTransformActive &&
            _objectRestParameterPlansByBlock.TryGetValue(block, out objectRestParameterPlan) &&
            objectRestParameterPlan.Actions.Count > 0;
        var objectRestHoistedTemps = _objectRestTransformActive ? GetObjectRestHoistedTemps(block) : null;
        var hasObjectRestHoistedTemps = objectRestHoistedTemps is { Count: > 0 };

        // Mirrors internal/printer/printer.go emitFunctionBody in the pinned oracle: even an
        // same-line empty block is printed compactly as `{ }`; a source block spanning lines
        // keeps its braces on separate lines, matching the pinned printer.
        if (block.Statements.Count == 0 &&
            !HasBlockComments(block) &&
            !HasScopeTempPrelude(block) &&
            !hasObjectRestPrologues &&
            !hasObjectRestHoistedTemps)
        {
            var endOffset = block.Span.Length > 0 ? block.Span.End - 1 : block.Span.Start;
            if (block.Source.GetLinePosition(block.Span.Start).Line == block.Source.GetLinePosition(endOffset).Line)
            {
                _writer.Write("{ ");
                WriteCloseBraceToken(block);
            }
            else
            {
                _writer.WriteLine("{");
                _writer.Indent();
                _writer.Unindent();
                WriteCloseBraceToken(block);
            }

            return;
        }

        if ((allowCompact || _forceCompactFunctionBodies || !IsTargetAtLeast(2022) || _classStaticBlockAwaitDepth > 0) &&
            !HasBlockComments(block) &&
            ShouldEmitFunctionBodyOnSingleLine(block))
        {
            _writer.Write("{ ");
            EmitScopeTempDeclarations(block, singleLine: true);
            if (hasObjectRestHoistedTemps)
            {
                EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps, singleLine: true);
            }

            EmitHoistedParameterPrologues(block, singleLine: true);
            if (hasObjectRestPrologues)
            {
                EmitObjectRestParameterPrologues(objectRestParameterPlan, singleLine: true);
            }

            for (var i = 0; i < block.Statements.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(' ');
                }

                EmitSingleLineStatement(block.Statements[i]);
            }

            if (block.Statements.Count > 0)
            {
                _writer.Write(' ');
            }

            WriteCloseBraceToken(block);
            return;
        }

        // Mirrors internal/printer/printer.go emitFunctionBody in the pinned oracle: the opening
        // brace is written verbatim (the body block carries EFNoSourceMap), while the closing brace
        // is emitted as a token and therefore carries start/end mappings.
        _writer.WriteLine("{");
        _writer.Indent();
        EmitScopeTempDeclarations(block);
        if (hasObjectRestHoistedTemps)
        {
            EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps);
        }

        EmitHoistedParameterPrologues(block);
        if (hasObjectRestPrologues)
        {
            EmitObjectRestParameterPrologues(objectRestParameterPlan);
        }

        EmitDeferredClassScopeTempDeclarations(block.Statements);
        EmitStatementList(block.Statements, isTopLevel: false);
        if (block.Statements.Count == 0)
        {
            EmitBlockComments(block);
        }
        else
        {
            EmitCommentsInRange(block.Source, block.Statements[^1].Span.End, FindCloseBracePosition(block));
        }

        _writer.Unindent();
        WriteCloseBraceToken(block);
    }

    private bool ShouldEmitFunctionBodyOnSingleLine(BlockSyntax block)
    {
        if (StatementsContainUsing(block.Statements))
        {
            return false;
        }

        var endOffset = block.Span.Length > 0 ? block.Span.End - 1 : block.Span.Start;
        if (block.Source.GetLinePosition(block.Span.Start).Line != block.Source.GetLinePosition(endOffset).Line)
        {
            return false;
        }

        foreach (var statement in block.Statements)
        {
            if (statement is not (ReturnStatementSyntax or ExpressionStatementSyntax or VariableStatementSyntax or ThrowStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax or EmptyStatementSyntax))
            {
                return false;
            }
        }

        return true;
    }

    private void EmitSingleLineStatement(StatementSyntax statement)
    {
        EnterNode(statement);
        switch (statement)
        {
            case ReturnStatementSyntax returnStatement:
                _writer.Write("return");
                if (returnStatement.Expression is not null)
                {
                    _writer.Write(' ');
                    WriteExpression(returnStatement.Expression, parenthesizePrivateUpdateResult: false);
                }

                _writer.Write(';');
                ExitNode(returnStatement);
                break;
            case ExpressionStatementSyntax expression:
                WriteExpression(expression.Expression, needsValue: false);
                _writer.Write(';');
                ExitNode(expression);
                break;
            case ThrowStatementSyntax throwStatement:
                _writer.Write("throw ");
                WriteExpression(throwStatement.Expression);
                _writer.Write(';');
                ExitNode(throwStatement);
                break;
            case BreakStatementSyntax breakStatement:
                _writer.Write("break");
                if (breakStatement.Label is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(breakStatement.Label);
                }

                _writer.Write(';');
                ExitNode(breakStatement);
                break;
            case ContinueStatementSyntax continueStatement:
                _writer.Write("continue");
                if (continueStatement.Label is not null)
                {
                    _writer.Write(' ');
                    WriteIdentifier(continueStatement.Label);
                }

                _writer.Write(';');
                ExitNode(continueStatement);
                break;
            case EmptyStatementSyntax:
                _writer.Write(';');
                ExitNode(statement);
                break;
            case VariableStatementSyntax variable:
                EmitExportPrefix(variable.Modifiers, variable);
                EnterNode(variable.DeclarationList);
                _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
                _writer.Write(' ');
                EmitVariableDeclarationsInline(variable.DeclarationList.Declarations);
                ExitNode(variable.DeclarationList);
                _writer.Write(';');
                ExitNode(variable);
                break;
            default:
                EmitStatement(statement);
                break;
        }
    }

    private void EmitSwitchStatement(SwitchStatementSyntax statement)
    {
        _writer.Write("switch (");
        WriteExpression(statement.Expression);
        _writer.Write(") ");
        var openBracePosition = FindSwitchOpenBrace(statement);
        if (openBracePosition >= 0)
        {
            MapSourcePosition(openBracePosition);
            _writer.Write('{');
            MapSourcePosition(openBracePosition + 1);
        }
        else
        {
            _writer.Write('{');
        }

        _writer.WriteLine();
        _writer.Indent();
        var switchCloseBracePosition = SourceMapRanges.FindLastByte(
            statement.Source,
            statement.CaseBlock.Span.Start,
            statement.CaseBlock.Span.End,
            (byte)'}');
        for (var clauseIndex = 0; clauseIndex < statement.Clauses.Count; clauseIndex++)
        {
            var clause = statement.Clauses[clauseIndex];
            var clauseCommentsEnd = clauseIndex + 1 < statement.Clauses.Count
                ? statement.Clauses[clauseIndex + 1].Span.Start
                : Math.Max(clause.Span.End, switchCloseBracePosition);
            if (clauseIndex == 0)
            {
                EmitCommentsInRange(statement.Source, statement.CaseBlock.Span.Start + 1, clause.Span.Start);
            }

            EnterNode(clause);
            var colonSearchStart = clause is CaseClauseSyntax caseClauseForColon
                ? SourceMapRanges.GetEnd(caseClauseForColon.Expression)
                : clause.Span.Start;
            var colonPosition = SourceMapRanges.FindToken(clause.Source, colonSearchStart, clause.Span.End, ":");
            var inlineSingleStatement = clause.Statements.Count == 1 &&
                colonPosition >= 0 &&
                clause.Source.GetLinePosition(colonPosition).Line ==
                clause.Source.GetLinePosition(clause.Statements[0].Span.Start).Line;
            var inlineClauseHeaderComment = false;
            var headerCommentsStart = colonPosition >= 0 ? colonPosition + 1 : clause.Span.Start;
            var headerCommentsEnd = clause.Statements.Count > 0
                ? clause.Statements[0].Span.Start
                : clauseCommentsEnd;
            if (colonPosition >= 0 && headerCommentsStart < headerCommentsEnd)
            {
                var colonLine = clause.Source.GetLinePosition(colonPosition).Line;
                foreach (var comment in ScanCommentsInRange(clause.Source, headerCommentsStart, headerCommentsEnd))
                {
                    if (clause.Source.GetLinePosition(comment.Start).Line == colonLine)
                    {
                        inlineClauseHeaderComment = true;
                        break;
                    }
                }
            }

            if (clause is CaseClauseSyntax caseClause)
            {
                _writer.Write("case ");
                WriteExpression(caseClause.Expression);
                if (inlineSingleStatement)
                {
                    _writer.Write(": ");
                }
                else if (inlineClauseHeaderComment)
                {
                    _writer.Write(':');
                }
                else
                {
                    _writer.Write(':');
                    if (clause.Statements.Count == 0 && colonPosition >= 0)
                    {
                        MapSourcePosition(colonPosition + 1);
                    }

                    _writer.WriteLine();
                }
            }
            else
            {
                if (inlineSingleStatement)
                {
                    _writer.Write("default: ");
                }
                else if (inlineClauseHeaderComment)
                {
                    _writer.Write("default:");
                }
                else
                {
                    _writer.WriteLine("default:");
                }
            }

            if (inlineSingleStatement)
            {
                EmitStatement(clause.Statements[0]);
                WriteTrailingLineComment(clause.Statements[0]);
            }
            else
            {
                if (inlineClauseHeaderComment)
                {
                    EmitCommentsInRange(statement.Source, headerCommentsStart, headerCommentsEnd);
                }

                _writer.Indent();
                foreach (var child in clause.Statements)
                {
                    WriteLeadingLineComments(child);
                    EmitStatement(child);
                    WriteTrailingLineComment(child);
                }

                _writer.Unindent();
            }

            var clauseLastEnd = clause.Statements.Count > 0 ? clause.Statements[^1].Span.End : clause.Span.End;
            EmitCommentsInRange(statement.Source, clauseLastEnd, clauseCommentsEnd);
        }

        _writer.Unindent();
        var closeBracePosition = switchCloseBracePosition >= 0
            ? switchCloseBracePosition
            : SourceMapRanges.FindLastByte(
                statement.Source,
                statement.CaseBlock.Span.Start,
                statement.CaseBlock.Span.End,
                (byte)'}');
        if (closeBracePosition >= 0)
        {
            MapSourcePosition(closeBracePosition);
            _writer.Write('}');
            MapSourcePosition(closeBracePosition + 1);
            _writer.WriteLine();
        }
        else
        {
            _writer.WriteLine("}");
        }
    }

    private static int FindSwitchOpenBrace(SwitchStatementSyntax statement)
    {
        var source = statement.Source;
        var position = SourceMapRanges.SkipTrivia(source, SourceMapRanges.GetEnd(statement.Expression));
        if (position < source.Bytes.Length && source.Bytes[position] == (byte)')')
        {
            position = SourceMapRanges.SkipTrivia(source, position + 1);
        }

        return position < source.Bytes.Length && source.Bytes[position] == (byte)'{'
            ? position
            : -1;
    }

    private void EmitTryStatement(TryStatementSyntax statement)
    {
        _writer.Write("try ");
        EmitBlock(statement.TryBlock);
        if (statement.CatchClause is not null)
        {
            if (!TryEmitObjectRestCatchClause(statement.CatchClause))
            {
                EnterNode(statement.CatchClause);
                _writer.Write("catch");
                string? generatedCatchName = null;
                if (statement.CatchClause.VariableDeclaration is not null)
                {
                    _writer.Write(" (");
                    EmitBindingName(statement.CatchClause.VariableDeclaration.Name);
                    MapSourcePosition(SourceMapRanges.GetEnd(statement.CatchClause.VariableDeclaration));
                    _writer.Write(')');
                }
                else if (!IsTargetAtLeast(2019))
                {
                    generatedCatchName = AllocateOptionalCatchName(statement.CatchClause);
                    _writer.Write(" (");
                    _writer.Write(generatedCatchName);
                    _writer.Write(')');
                }

                _writer.Write(' ');
                if (generatedCatchName is not null)
                {
                    (_syntheticCatchScopes ??= new()).Push(new HashSet<string>(StringComparer.Ordinal) { generatedCatchName });
                }

                var catchNames = new List<string>();
                if (statement.CatchClause.VariableDeclaration is { } catchDeclaration)
                {
                    catchNames.AddRange(EnumerateBindingNames(catchDeclaration.Name));
                }

                if (generatedCatchName is not null)
                {
                    catchNames.Add(generatedCatchName);
                }

                PushCjsShadowScope(catchNames);

                try
                {
                    EmitBlock(statement.CatchClause.Block);
                }
                finally
                {
                    PopCjsShadowScope();
                    if (generatedCatchName is not null)
                    {
                        _syntheticCatchScopes?.Pop();
                    }
                }
            }
        }

        if (statement.FinallyBlock is not null)
        {
            _writer.Write("finally ");
            EmitBlock(statement.FinallyBlock);
        }
    }

    private void EmitBindingName(NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                EnterNode(objectPattern);
                if (objectPattern.Elements.Count == 0)
                {
                    var emptyClose = SourceMapRanges.FindLastByte(
                        objectPattern.Source,
                        objectPattern.Span.Start,
                        objectPattern.Span.End,
                        (byte)'}');
                    var emptyGapEnd = emptyClose >= 0 ? emptyClose : objectPattern.Span.End;
                    _writer.Write('{');
                    EmitCommentsInRange(objectPattern.Source, objectPattern.Span.Start + 1, emptyGapEnd);
                    _writer.Write('}');
                    ExitNode(objectPattern);
                    break;
                }

                var objectClosePosition = SourceMapRanges.FindLastByte(
                    objectPattern.Source,
                    objectPattern.Span.Start,
                    objectPattern.Span.End,
                    (byte)'}');
                var objectGapEnd = objectClosePosition >= 0 ? objectClosePosition : objectPattern.Span.End;
                _writer.Write('{');
                EmitCommentsInRange(
                    objectPattern.Source,
                    objectPattern.Span.Start + 1,
                    objectPattern.Elements[0].Span.Start,
                    pendingBlockSpace: false);
                if (!_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }

                var needSpaceBeforeObjectElement = false;
                var needSpaceBeforeObjectClose = false;
                for (var i = 0; i < objectPattern.Elements.Count; i++)
                {
                    if (needSpaceBeforeObjectElement && !_writer.IsAtStartOfLine)
                    {
                        _writer.Write(' ');
                    }

                    var element = objectPattern.Elements[i];
                    if (element.IsRest)
                    {
                        MapSourcePosition(SourceMapRanges.GetStart(element));
                        _writer.Write("...");
                    }

                    if (element.PropertyName is not null)
                    {
                        EmitBindingName(element.PropertyName);
                        _writer.Write(": ");
                    }

                    EmitBindingName(element.Name);
                    if (element.Initializer is not null)
                    {
                        WriteBindingElementInitializer(element);
                    }

                    var isLastElement = i + 1 == objectPattern.Elements.Count;
                    var hasFollowingComma = !isLastElement || objectPattern.TrailingCommaSpan is not null;
                    var nextBoundary = isLastElement
                        ? objectGapEnd
                        : objectPattern.Elements[i + 1].Span.Start;
                    needSpaceBeforeObjectElement = false;
                    needSpaceBeforeObjectClose = false;
                    if (hasFollowingComma)
                    {
                        var commaPosition = SourceMapRanges.FindToken(
                            objectPattern.Source,
                            element.Span.End,
                            nextBoundary,
                            ",");
                        if (commaPosition < 0)
                        {
                            EmitCommentsInRange(
                                objectPattern.Source,
                                element.Span.End,
                                nextBoundary,
                                pendingBlockSpace: false);
                            _writer.Write(',');
                            if (!isLastElement)
                            {
                                needSpaceBeforeObjectElement = true;
                            }
                            else
                            {
                                needSpaceBeforeObjectClose = true;
                            }

                            continue;
                        }

                        EmitCommentsInRange(
                            objectPattern.Source,
                            element.Span.End,
                            commaPosition,
                            pendingBlockSpace: false);
                        _writer.Write(',');
                        var wroteAfterComma = EmitCommentsInRange(
                            objectPattern.Source,
                            commaPosition + 1,
                            nextBoundary,
                            pendingBlockSpace: true);
                        if (!isLastElement)
                        {
                            needSpaceBeforeObjectElement = !wroteAfterComma;
                        }
                        else
                        {
                            needSpaceBeforeObjectClose = !wroteAfterComma;
                        }
                    }
                    else
                    {
                        var wroteTrailingComment = EmitCommentsInRange(
                            objectPattern.Source,
                            element.Span.End,
                            objectGapEnd,
                            pendingBlockSpace: true);
                        needSpaceBeforeObjectClose = !wroteTrailingComment;
                    }
                }

                if (needSpaceBeforeObjectClose && !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }

                _writer.Write('}');
                ExitNode(objectPattern);
                break;
            case ArrayBindingPatternSyntax arrayPattern:
                EnterNode(arrayPattern);
                _writer.Write('[');
                var arrayClosePosition = SourceMapRanges.FindLastByte(
                    arrayPattern.Source,
                    arrayPattern.Span.Start,
                    arrayPattern.Span.End,
                    (byte)']');
                var arrayGapEnd = arrayClosePosition >= 0 ? arrayClosePosition : arrayPattern.Span.End;
                var arrayLeadingComments = EmitCommentsInRange(
                    arrayPattern.Source,
                    arrayPattern.Span.Start + 1,
                    arrayPattern.Elements.Count > 0 ? arrayPattern.Elements[0].Span.Start : arrayGapEnd,
                    pendingBlockSpace: false);
                if (arrayLeadingComments && !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }

                var needSpaceBeforeArrayElement = false;
                for (var i = 0; i < arrayPattern.Elements.Count; i++)
                {
                    if (needSpaceBeforeArrayElement && !_writer.IsAtStartOfLine)
                    {
                        _writer.Write(' ');
                    }

                    var element = arrayPattern.Elements[i];
                    if (element.IsRest)
                    {
                        MapSourcePosition(SourceMapRanges.GetStart(element));
                        _writer.Write("...");
                    }

                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        MapSourcePosition(SourceMapRanges.GetStart(element));
                    }
                    else
                    {
                        EmitBindingName(element.Name);
                        if (element.Initializer is not null)
                        {
                            WriteBindingElementInitializer(element);
                        }
                    }

                    var isLastElement = i + 1 == arrayPattern.Elements.Count;
                    var hasFollowingComma = !isLastElement || arrayPattern.TrailingCommaSpan is not null;
                    var nextBoundary = isLastElement
                        ? arrayGapEnd
                        : arrayPattern.Elements[i + 1].Span.Start;
                    needSpaceBeforeArrayElement = false;
                    if (hasFollowingComma)
                    {
                        var commaPosition = SourceMapRanges.FindToken(
                            arrayPattern.Source,
                            element.Span.End,
                            nextBoundary,
                            ",");
                        if (commaPosition < 0)
                        {
                            EmitCommentsInRange(
                                arrayPattern.Source,
                                element.Span.End,
                                nextBoundary,
                                pendingBlockSpace: false);
                            _writer.Write(',');
                            if (!isLastElement)
                            {
                                needSpaceBeforeArrayElement = true;
                            }

                            continue;
                        }

                        EmitCommentsInRange(
                            arrayPattern.Source,
                            element.Span.End,
                            commaPosition,
                            pendingBlockSpace: false);
                        _writer.Write(',');
                        var wroteAfterComma = EmitCommentsInRange(
                            arrayPattern.Source,
                            commaPosition + 1,
                            nextBoundary,
                            pendingBlockSpace: !isLastElement);
                        if (!isLastElement)
                        {
                            needSpaceBeforeArrayElement = !wroteAfterComma;
                        }
                    }
                    else
                    {
                        EmitCommentsInRange(
                            arrayPattern.Source,
                            element.Span.End,
                            arrayGapEnd,
                            pendingBlockSpace: false);
                    }
                }

                _writer.Write(']');
                ExitNode(arrayPattern);
                break;
            case ComputedPropertyNameSyntax:
                WritePropertyName(name);
                break;
            default:
                WriteIdentifier(name);
                break;
        }
    }

    private void WriteBindingElementInitializer(BindingElementSyntax element)
    {
        var initializer = element.Initializer!;
        if (_sourceMayHaveComments &&
            RangeContainsSlash(element.Source, element.Name.Span.End, initializer.Span.Start))
        {
            var equalsPosition = SourceMapRanges.FindToken(
                element.Source,
                element.Name.Span.End,
                initializer.Span.Start,
                "=");
            if (equalsPosition >= 0)
            {
                _writer.Write(' ');
                EmitCommentsInRange(
                    element.Source,
                    element.Name.Span.End,
                    equalsPosition,
                    pendingBlockSpace: false,
                    spaceBeforeInlineComment: false);
                _writer.Write(" = ");
                if (RangeContainsSlash(element.Source, equalsPosition + 1, initializer.Span.Start) &&
                    EmitCommentsInRange(
                        element.Source,
                        equalsPosition + 1,
                        initializer.Span.Start,
                        pendingBlockSpace: false,
                        spaceBeforeInlineComment: false) &&
                    !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }

                WriteExpression(initializer);
                return;
            }
        }

        _writer.Write(" = ");
        WriteExpression(initializer);
    }

    private void EmitEmbeddedStatement(StatementSyntax statement)
    {
        if (statement is BlockSyntax)
        {
            _writer.Write(' ');
            EmitStatement(statement);
        }
        else
        {
            _writer.WriteLine();
            _writer.Indent();
            WriteLeadingLineComments(statement);
            EmitStatement(statement);
            WriteTrailingLineComment(statement);
            _writer.Unindent();
        }
    }

    private void EmitIfStatement(IfStatementSyntax ifStatement)
    {
        _writer.Write("if (");
        var openParen = SourceMapRanges.FindLastByte(
            ifStatement.Source,
            ifStatement.Span.Start,
            ifStatement.Condition.Span.Start,
            (byte)'(');
        if (openParen >= 0)
        {
            EmitCommentsInRange(ifStatement.Source, openParen + 1, ifStatement.Condition.Span.Start);
        }

        WriteExpression(ifStatement.Condition);
        var closeParen = FindLastByteOutsideComments(
            ifStatement.Source,
            ifStatement.Condition.Span.End,
            ifStatement.ThenStatement.Span.Start,
            (byte)')');
        if (closeParen >= 0)
        {
            EmitCommentsInRange(
                ifStatement.Source,
                ifStatement.Condition.Span.End,
                closeParen,
                pendingBlockSpace: false,
                preserveTrailingBlockCommentLineBreak: false);
        }

        _writer.Write(')');
        EmitEmbeddedStatement(ifStatement.ThenStatement);
        if (ifStatement.ElseStatement is { } elseStatement)
        {
            var thenEnd = ifStatement.ThenStatement.Span.End;
            var elsePosition = SourceMapRanges.FindToken(
                ifStatement.Source,
                thenEnd,
                elseStatement.Span.Start,
                "else");
            if (elsePosition >= 0)
            {
                EmitCommentsInRange(ifStatement.Source, thenEnd, elsePosition);
            }

            if (elseStatement is IfStatementSyntax elseIf)
            {
                _writer.Write("else ");
                // Recursive else-if emission bypasses EmitStatement, so anchor the nested
                // statement at the generated if token before emitting its condition.
                EnterNode(elseIf);
                EmitIfStatement(elseIf);
            }
            else
            {
                _writer.Write("else");
                EmitEmbeddedStatement(elseStatement);
            }
        }
    }

    private void EmitForStatement(ForStatementSyntax statement)
    {
        var shadowNames = statement.InitializerDeclaration is { } initializerList
            ? initializerList.Declarations.SelectMany(static declaration =>
                EnumerateBindingNames(declaration.Name)).ToArray()
            : Array.Empty<string>();
        PushCjsShadowScope(shadowNames);
        try
        {
            _writer.Write("for (");
            if (statement.InitializerDeclaration is not null)
            {
                var list = statement.InitializerDeclaration;
                EnterNode(list);
                _writer.Write(list.DeclarationKind.GetText());
                _writer.Write(" ");
                EmitVariableDeclarationsInline(list.Declarations);
                ExitNode(list);
            }
            else if (statement.InitializerExpression is not null)
            {
                WriteExpression(statement.InitializerExpression);
            }

            _writer.Write(';');
            if (statement.Condition is not null)
            {
                _writer.Write(' ');
                WriteExpression(statement.Condition);
            }

            _writer.Write(';');
            if (statement.Incrementor is not null)
            {
                _writer.Write(' ');
                WriteExpression(statement.Incrementor);
            }

            _writer.Write(')');
            EmitEmbeddedStatement(statement.Statement);
        }
        finally
        {
            PopCjsShadowScope();
        }
    }

    private void EmitDoStatement(DoStatementSyntax statement)
    {
        _writer.Write("do");
        if (statement.Statement is BlockSyntax doBlock)
        {
            _writer.Write(' ');
            EmitBlock(doBlock, writeTrailingNewline: false);
            _writer.Write(" while (");
        }
        else
        {
            EmitEmbeddedStatement(statement.Statement);
            _writer.Write("while (");
        }

        WriteExpression(statement.Condition);
        _writer.Write(");");
        ExitNode(statement);
        _writer.WriteLine();
    }

    private void EmitForInOrOfStatement(
        string keyword,
        VariableDeclarationListSyntax? initializerDeclaration,
        ExpressionSyntax? initializerExpression,
        ExpressionSyntax expression,
        StatementSyntax statement,
        bool isAwait = false,
        SyntaxNode? owner = null)
    {
        _writer.Write("for");
        if (isAwait)
        {
            _writer.Write(' ');
            var awaitPosition = owner is null
                ? -1
                : SourceMapRanges.FindToken(owner.Source, owner.Span.Start, expression.Span.Start, "await");
            if (awaitPosition >= 0)
            {
                MapSourcePosition(awaitPosition);
            }

            _writer.Write("await");
            if (awaitPosition >= 0)
            {
                MapSourcePosition(awaitPosition + 5);
            }
        }

        _writer.Write(" (");
        if (initializerDeclaration is not null)
        {
            EnterNode(initializerDeclaration);
            _writer.Write(initializerDeclaration.DeclarationKind.GetText());
            _writer.Write(' ');
            EmitVariableDeclarationsInline(initializerDeclaration.Declarations);
            ExitNode(initializerDeclaration);
        }
        else if (initializerExpression is not null)
        {
            WriteExpression(initializerExpression);
        }

        _writer.Write(' ');
        _writer.Write(keyword);
        _writer.Write(' ');
        WriteExpression(expression);
        _writer.Write(')');
        var shadowNames = initializerDeclaration is null
            ? Array.Empty<string>()
            : initializerDeclaration.Declarations.SelectMany(static declaration =>
                EnumerateBindingNames(declaration.Name)).ToArray();
        PushCjsShadowScope(shadowNames);
        try
        {
            EmitEmbeddedStatement(statement);
        }
        finally
        {
            PopCjsShadowScope();
        }
    }

    private void EmitVariableDeclarationsInline(IReadOnlyList<VariableDeclarationSyntax> declarations)
    {
        EmitVariableDeclarationEntries(declarations);
    }

    private void EmitParameter(ParameterSyntax parameter)
    {
        EnterNode(parameter);
        if (_hoistedParameterTempNamesStorage is { } hoistedTempNames &&
            hoistedTempNames.TryGetValue(parameter, out var parameterTemp))
        {
            _writer.Write(parameterTemp);
            ExitNode(parameter);
            return;
        }

        if (_objectRestTransformActive &&
            _objectRestParameterRewrites.TryGetValue(parameter, out var rewrite))
        {
            if (parameter.IsRest)
            {
                _writer.Write("...");
            }

            if (rewrite.ReplaceWithTemp)
            {
                _writer.Write(GetObjectRestParameterTemp(parameter));
            }
            else
            {
                EmitBindingName(parameter.Name);
            }

            if (!rewrite.DropInitializer &&
                parameter.Initializer is not null &&
                _hoistedParameterInitializersStorage?.Contains(parameter) != true)
            {
                _writer.Write(" = ");
                WriteExpression(parameter.Initializer);
            }

            ExitNode(parameter);
            return;
        }

        if (parameter.IsRest)
        {
            _writer.Write("...");
        }

        EmitBindingName(parameter.Name);
        if (parameter.Initializer is not null && _hoistedParameterInitializersStorage?.Contains(parameter) != true)
        {
            _writer.Write(" = ");
            WriteExpression(parameter.Initializer);
        }

        ExitNode(parameter);
    }

    private void WriteAssignmentExpression(ExpressionSyntax expression)
    {
        if (expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken })
        {
            _writer.Write('(');
            WriteExpression(expression);
            _writer.Write(')');
            return;
        }

        WriteExpression(expression);
    }

    private void WriteImportEqualsModuleReference(SyntaxNode reference)
    {
        switch (reference)
        {
            case IdentifierNameSyntax identifier:
                WriteIdentifierExpression(new IdentifierExpressionSyntax(identifier.Source, identifier.Span));
                break;
            case QualifiedNameSyntax qualified:
                WriteImportEqualsModuleReference(qualified.Left);
                _writer.Write('.');
                WriteIdentifier(qualified.Right);
                break;
            default:
                _writer.WriteUtf8(reference.Source.Slice(reference.Span));
                break;
        }
    }

    private static bool HasLineBreakBetween(SyntaxNode left, SyntaxNode right)
    {
        var start = left.Span.End;
        var length = right.Span.Start - start;
        if (length <= 0)
        {
            return false;
        }

        foreach (var value in left.Source.Slice(start, length))
        {
            if (value is (byte)'\n' or (byte)'\r')
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasLineBreakBetween(SourceText source, int start, int end)
    {
        if (end <= start)
        {
            return false;
        }

        foreach (var value in source.Slice(start, end - start))
        {
            if (value is (byte)'\n' or (byte)'\r')
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasHighPrecedenceForAssertionParentheses(ExpressionSyntax expression) => expression is
        IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax or
        PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax or NewExpressionSyntax or
        ParenthesizedExpressionSyntax or ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax or
        PrefixUnaryExpressionSyntax or TemplateExpressionSyntax;

    private void WriteExpression(
        ExpressionSyntax expression,
        bool needsValue = true,
        bool parenthesizePrivateUpdateResult = true)
    {
        if (expression is IdentifierExpressionSyntax or LiteralExpressionSyntax &&
            _sourceMap is null &&
            !_sourceMayHaveComments &&
            _legacy2020ExpressionPlansStorage is null &&
            _cjsPlan is null &&
            _namespaceScopesStorage is null &&
            _currentClassPlan is null &&
            _asyncArgumentsCaptureName is null)
        {
            if (expression is LiteralExpressionSyntax literal)
            {
                _writer.WriteUtf8(literal.Source.Slice(literal.Span));
            }
            else
            {
                var identifier = (IdentifierExpressionSyntax)expression;
                _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
            }

            return;
        }

        if (_sourceMayHaveComments)
        {
            TryWritePureAnnotationBefore(expression);
        }

        Legacy2020Ir? legacy2020Plan = null;
        var hasLegacy2020Plan = _legacy2020ExpressionPlansStorage is { } legacyPlans &&
            legacyPlans.TryGetValue(expression, out legacy2020Plan);
        var suppressLegacyStartMapping = hasLegacy2020Plan &&
            expression is BinaryExpressionSyntax { OperatorToken: SyntaxKind.QuestionQuestionToken } &&
            legacy2020Plan is not null &&
            Legacy2020PlanStartsWithAssignment(legacy2020Plan);
        if (!suppressLegacyStartMapping && _sourceMap is not null)
        {
            EnterNode(expression);
        }

        if (hasLegacy2020Plan)
        {
            if (expression is CallExpressionSyntax { IsOptional: true } staticSuperCall &&
                _staticBlockSuperTempName is not null &&
                _staticBlockClassTempName is not null &&
                IsStaticBlockSuperProperty(staticSuperCall.Expression) &&
                TryWriteStaticBlockSuperCall(staticSuperCall))
            {
                if (_sourceMap is not null)
                {
                    ExitNode(expression);
                }

                return;
            }

            WriteLegacy2020Ir(legacy2020Plan!, needsValue);
            if (_sourceMap is not null)
            {
                ExitNode(expression);
            }

            return;
        }

        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                WriteCjsAwareIdentifierExpression(identifier);
                break;
            case LiteralExpressionSyntax literal:
                _writer.WriteUtf8(literal.Source.Slice(literal.Span));
                break;
            case RegularExpressionLiteralSyntax regularExpression:
                _writer.WriteUtf8(regularExpression.Source.Slice(regularExpression.Span));
                break;
            case ThisExpressionSyntax:
                WriteThisExpression();
                break;
            case SuperExpressionSyntax:
                _writer.Write("super");
                break;
            case MetaPropertySyntax metaProperty:
                _writer.WriteUtf8(metaProperty.Source.Slice(metaProperty.Span));
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                WriteObjectLiteral(objectLiteral);
                break;
            case ClassExpressionSyntax classExpression:
                WriteClassExpression(classExpression);
                break;
            case SpreadElementSyntax spread:
                _writer.Write("...");
                WriteExpression(spread.Expression);
                break;
            case OmittedExpressionSyntax:
                break;
            case TemplateExpressionSyntax template:
                WriteTemplateExpression(template);
                break;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                if (TryWriteStaticBlockSuperTaggedTemplate(taggedTemplate))
                {
                    break;
                }

                if (!TryWriteCjsCallCalleeWithMappings(taggedTemplate.Tag))
                {
                    WriteExpressionForContext(taggedTemplate.Tag, parenthesizeLoweredConditional: true);
                }

                _writer.Write(' ');
                WriteExpression(taggedTemplate.Template);
                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                var multilineArray = arrayLiteral.Elements.Count > 0 &&
                    HasLineBreakBetween(arrayLiteral.Source, arrayLiteral.Span.Start + 1, arrayLiteral.Elements[0].Span.Start);
                _writer.Write('[');
                if (multilineArray)
                {
                    _writer.WriteLine();
                    _writer.Indent();
                }

                var closeBracketPosition = multilineArray
                    ? SourceMapRanges.FindLastByte(
                        arrayLiteral.Source,
                        arrayLiteral.Span.Start,
                        arrayLiteral.Span.End,
                        (byte)']')
                    : -1;
                for (var i = 0; i < arrayLiteral.Elements.Count; i++)
                {
                    if (multilineArray)
                    {
                        WriteLeadingLineComments(arrayLiteral.Elements[i]);
                    }

                    WriteExpression(arrayLiteral.Elements[i]);
                    var writeComma = i + 1 < arrayLiteral.Elements.Count ||
                                     arrayLiteral.HasTrailingComma ||
                                     arrayLiteral.Elements[i] is OmittedExpressionSyntax;
                    if (writeComma)
                    {
                        _writer.Write(',');
                    }

                    if (multilineArray)
                    {
                        var gapEnd = i + 1 < arrayLiteral.Elements.Count
                            ? arrayLiteral.Elements[i + 1].Span.Start
                            : closeBracketPosition >= 0 ? closeBracketPosition : arrayLiteral.Span.End;
                        EmitCommentsInRange(arrayLiteral.Source, arrayLiteral.Elements[i].Span.End, gapEnd);
                        if (i + 1 < arrayLiteral.Elements.Count)
                        {
                            if (!_writer.IsAtStartOfLine)
                            {
                                if (HasLineBreakBetween(
                                        arrayLiteral.Source,
                                        arrayLiteral.Elements[i].Span.End,
                                        arrayLiteral.Elements[i + 1].Span.Start))
                                {
                                    _writer.WriteLine();
                                }
                                else
                                {
                                    _writer.Write(' ');
                                }
                            }
                        }
                        else if (!_writer.IsAtStartOfLine)
                        {
                            _writer.WriteLine();
                        }
                    }
                    else if (i + 1 < arrayLiteral.Elements.Count)
                    {
                        _writer.Write(' ');
                    }
                }

                if (multilineArray)
                {
                    _writer.Unindent();
                }

                _writer.Write(']');
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                var parenthesisDepth = 1;
                var deepestParenthesizedExpression = parenthesized.Expression;
                while (deepestParenthesizedExpression is ParenthesizedExpressionSyntax nestedParenthesized)
                {
                    parenthesisDepth++;
                    deepestParenthesizedExpression = nestedParenthesized.Expression;
                }

                if (parenthesisDepth > 256 &&
                    deepestParenthesizedExpression is not (AsExpressionSyntax or TypeAssertionExpressionSyntax))
                {
                    for (var i = 0; i < parenthesisDepth; i++)
                    {
                        _writer.Write('(');
                    }

                    WriteExpression(deepestParenthesizedExpression, needsValue, parenthesizePrivateUpdateResult);
                    for (var i = 0; i < parenthesisDepth; i++)
                    {
                        _writer.Write(')');
                    }

                    break;
                }

                var assertionBase = parenthesized.Expression;
                while (assertionBase is AsExpressionSyntax asAssertion)
                {
                    assertionBase = asAssertion.Expression;
                }

                while (assertionBase is TypeAssertionExpressionSyntax angleAssertion)
                {
                    assertionBase = angleAssertion.Expression;
                }

                if (!ReferenceEquals(assertionBase, parenthesized.Expression) &&
                    HasHighPrecedenceForAssertionParentheses(assertionBase))
                {
                    WriteExpression(assertionBase, needsValue, parenthesizePrivateUpdateResult);
                }
                else
                {
                    var suppressSuperAssignmentParens =
                        parenthesized.Expression is AssignmentExpressionSyntax superAssignment &&
                        IsStaticBlockSuperProperty(superAssignment.Left) &&
                        _staticBlockSuperTempName is not null;
                    var suppressPrivateDestructuringParens =
                        parenthesized.Expression is AssignmentExpressionSyntax privateDestructuringAssignment &&
                        privateDestructuringAssignment.OperatorToken == SyntaxKind.EqualsToken &&
                        privateDestructuringAssignment.Left is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax;
                    var previousSuppressSuperAssignmentParens = _suppressStaticBlockSuperAssignmentParens;
                    var previousSuppressPrivateDestructuringParens = _suppressPrivateDestructuringAssignmentParens;
                    if (suppressSuperAssignmentParens)
                    {
                        _suppressStaticBlockSuperAssignmentParens = true;
                    }

                    if (suppressPrivateDestructuringParens)
                    {
                        _suppressPrivateDestructuringAssignmentParens = true;
                    }

                    try
                    {
                        _writer.Write('(');
                        WriteExpression(parenthesized.Expression, needsValue, parenthesizePrivateUpdateResult: false);
                    }
                    finally
                    {
                        _suppressStaticBlockSuperAssignmentParens = previousSuppressSuperAssignmentParens;
                        _suppressPrivateDestructuringAssignmentParens = previousSuppressPrivateDestructuringParens;
                    }

                    var closeParen = FindLastByteOutsideComments(
                        parenthesized.Source,
                        parenthesized.Expression.Span.End,
                        parenthesized.Span.End,
                        (byte)')');
                    if (closeParen >= 0)
                    {
                        EmitCommentsInRange(
                            parenthesized.Source,
                            parenthesized.Expression.Span.End,
                            closeParen,
                            pendingBlockSpace: false,
                            preserveTrailingBlockCommentLineBreak: false);
                    }

                    _writer.Write(')');
                }

                break;
            case PrefixUnaryExpressionSyntax prefix:
                if (TryWritePrivateOperationUpdate(prefix, parenthesizePrivateUpdateResult))
                {
                    break;
                }

                if (TryWriteStaticBlockSuperUpdate(prefix, parenthesizePrivateUpdateResult))
                {
                    break;
                }

                if (TryWriteDeepPrefixUnaryChain(prefix))
                {
                    break;
                }

                var downlevelAwait = prefix.OperatorToken == SyntaxKind.AwaitKeyword && ShouldDownlevelAwaitExpression();
                _writer.Write(downlevelAwait ? "yield" : prefix.OperatorToken.GetText());
                if (downlevelAwait ||
                    prefix.OperatorToken is SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or SyntaxKind.AwaitKeyword)
                {
                    _writer.Write(' ');
                }

                WriteExpressionForContext(prefix.Operand, parenthesizeLoweredConditional: true);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                if (TryWritePrivateOperationUpdate(postfix, parenthesizePrivateUpdateResult))
                {
                    break;
                }

                if (TryWriteStaticBlockSuperUpdate(postfix, parenthesizePrivateUpdateResult))
                {
                    break;
                }

                WriteExpressionForContext(postfix.Operand, parenthesizeLoweredConditional: true);
                _writer.Write(postfix.OperatorToken.GetText());
                break;
            case BinaryExpressionSyntax binary:
                WriteBinaryExpression(binary, needsValue, parenthesizePrivateUpdateResult);
                break;
            case ConditionalExpressionSyntax conditional:
                WriteExpressionForContext(conditional.Condition, parenthesizeLoweredConditional: true);
                WriteTrailingLineComment(conditional.Condition);
                var conditionEnd = SourceMapRanges.GetEnd(conditional.Condition);
                var questionPos = SourceMapRanges.FindToken(
                    conditional.Source,
                    conditionEnd,
                    conditional.WhenTrue.Span.Start,
                    "?");
                var colonPos = SourceMapRanges.FindToken(
                    conditional.Source,
                    SourceMapRanges.GetEnd(conditional.WhenTrue),
                    conditional.WhenFalse.Span.Start,
                    ":");
                var lineBreakBeforeQuestion = questionPos >= 0 &&
                    !ConditionIsLoweredNullish(conditional.Condition) &&
                    HasLineBreakBetween(conditional.Source, conditionEnd, questionPos);
                var lineBreakAfterQuestion = questionPos >= 0 &&
                    HasLineBreakBetween(conditional.Source, questionPos + 1, conditional.WhenTrue.Span.Start);
                var lineBreakBeforeColon = colonPos >= 0 &&
                    HasLineBreakBetween(conditional.Source, SourceMapRanges.GetEnd(conditional.WhenTrue), colonPos);
                var lineBreakAfterColon = colonPos >= 0 &&
                    HasLineBreakBetween(conditional.Source, colonPos + 1, conditional.WhenFalse.Span.Start);
                if (lineBreakBeforeQuestion)
                {
                    _writer.WriteLine();
                    _writer.Indent();
                }
                else
                {
                    _writer.Write(' ');
                }

                if (questionPos >= 0)
                {
                    MapSourcePosition(questionPos);
                    _writer.Write('?');
                    MapSourcePosition(questionPos + 1);
                }
                else
                {
                    _writer.Write('?');
                }

                if (lineBreakAfterQuestion)
                {
                    _writer.Indent();
                }

                var wroteQuestionComments = questionPos >= 0 &&
                    EmitCommentsInRange(conditional.Source, questionPos + 1, conditional.WhenTrue.Span.Start);
                if (lineBreakAfterQuestion)
                {
                    if (!_writer.IsAtStartOfLine)
                    {
                        _writer.WriteLine();
                    }
                }
                else if (!wroteQuestionComments)
                {
                    _writer.Write(' ');
                }

                WriteExpression(conditional.WhenTrue);
                WriteTrailingLineComment(conditional.WhenTrue);
                if (lineBreakAfterQuestion)
                {
                    _writer.Unindent();
                }

                if (lineBreakBeforeQuestion)
                {
                    _writer.Unindent();
                }

                if (lineBreakBeforeColon)
                {
                    _writer.WriteLine();
                    _writer.Indent();
                }
                else
                {
                    _writer.Write(' ');
                }

                if (colonPos >= 0)
                {
                    MapSourcePosition(colonPos);
                    _writer.Write(':');
                    MapSourcePosition(colonPos + 1);
                }
                else
                {
                    _writer.Write(':');
                }

                if (lineBreakAfterColon)
                {
                    _writer.Indent();
                }

                var wroteColonComments = colonPos >= 0 &&
                    EmitCommentsInRange(conditional.Source, colonPos + 1, conditional.WhenFalse.Span.Start);
                if (lineBreakAfterColon)
                {
                    if (!_writer.IsAtStartOfLine)
                    {
                        _writer.WriteLine();
                    }
                }
                else if (!wroteColonComments)
                {
                    _writer.Write(' ');
                }

                WriteExpression(conditional.WhenFalse);
                if (lineBreakAfterColon)
                {
                    _writer.Unindent();
                }

                if (lineBreakBeforeColon)
                {
                    _writer.Unindent();
                }

                break;
            case CallExpressionSyntax call:
                if (TryWritePrivateMethodCall(call))
                {
                    break;
                }

                if (TryWriteStaticBlockSuperCall(call))
                {
                    break;
                }

                if (!_isCommonJs && TryWriteDeepCallChain(call))
                {
                    break;
                }

                if (TryWriteDownleveledDynamicImport(call))
                {
                    break;
                }

                if (!TryWriteCjsCallCalleeWithMappings(call.Expression))
                {
                    WriteExpressionForContext(call.Expression, parenthesizeLoweredConditional: true);
                }

                WriteCallOpening(call);
                WriteExpressionList(call.Arguments, call, rewriteDynamicImportLiteral: IsDynamicImportCall(call));
                _writer.Write(')');
                break;
            case PropertyAccessExpressionSyntax access:
                if (TryWriteStaticBlockSuperPropertyAccess(access))
                {
                    break;
                }

                if (TryWriteConstEnumMemberAccess(access))
                {
                    break;
                }

                if (TryWriteDeepPropertyAccessChain(access))
                {
                    break;
                }

                if (!TryWritePrivateFieldAccess(access))
                {
                    WriteExpressionForContext(access.Expression, parenthesizeLoweredConditional: true);
                    WritePropertyAccessTail(access);
                }

                break;
            case ElementAccessExpressionSyntax element:
                if (TryWriteStaticBlockSuperElementAccess(element))
                {
                    break;
                }

                WriteExpressionForContext(element.Expression, parenthesizeLoweredConditional: true);
                WriteElementAccessOpening(element);
                WriteExpression(element.ArgumentExpression);
                _writer.Write(']');
                break;
            case NewExpressionSyntax newExpression:
                _writer.Write("new ");
                WriteExpressionForContext(newExpression.Expression, parenthesizeLoweredConditional: true);
                _writer.Write('(');
                WriteExpressionList(newExpression.Arguments, newExpression);
                _writer.Write(')');
                break;
            case AssignmentExpressionSyntax assignment:
                if (TryWriteStaticBlockSuperAssignment(assignment, needsValue) ||
                    TryWriteStaticBlockSuperDestructuringAssignment(assignment))
                {
                    break;
                }

                if (_objectRestTransformActive && IsObjectRestDestructuringAssignment(assignment))
                {
                    WriteObjectRestAssignment(assignment, needsValue);
                }
                else if (!TryWritePrivateDestructuringAssignment(assignment, needsValue) &&
                    !TryWritePrivateFieldAssignment(assignment) &&
                    !TryWriteLoweredLogicalAssignment(assignment))
                {
                    var operatorText = assignment.OperatorToken.GetText();
                    var operatorPosition = FindOperatorPosition(
                        assignment.Source,
                        assignment.Left.Span.End,
                        assignment.Right.Span.Start,
                        operatorText);
                    var lineBreakBeforeOperator = operatorPosition >= 0 &&
                        HasLineBreakBetween(assignment.Source, assignment.Left.Span.End, operatorPosition);
                    var lineBreakAfterOperator = operatorPosition >= 0 &&
                        HasLineBreakBetween(assignment.Source, operatorPosition + operatorText.Length, assignment.Right.Span.Start);
                    WriteExpression(assignment.Left);
                    if (lineBreakBeforeOperator)
                    {
                        _writer.WriteLine();
                        _writer.Indent();
                    }
                    else
                    {
                        _writer.Write(' ');
                    }

                    _writer.Write(operatorText);
                    if (lineBreakAfterOperator)
                    {
                        _writer.WriteLine();
                        _writer.Indent();
                    }
                    else
                    {
                        _writer.Write(' ');
                    }

                    WriteExpression(assignment.Right);
                    if (lineBreakAfterOperator)
                    {
                        _writer.Unindent();
                    }

                    if (lineBreakBeforeOperator)
                    {
                        _writer.Unindent();
                    }
                }

                break;
            case ArrowFunctionSyntax arrow:
                if (ShouldDownlevelAsyncArrow(arrow))
                {
                    WriteDownleveledAsyncArrow(arrow);
                    break;
                }

                if ((arrow.Modifiers & SyntaxModifiers.Async) != 0)
                {
                    var searchEnd = arrow.Parameters.Count > 0
                        ? arrow.Parameters[0].Span.Start
                        : arrow.Body.Span.Start;
                    WriteMappedModifier(arrow, arrow.Span.Start, searchEnd, "async");
                }

                if (ArrowParametersUseParentheses(arrow))
                {
                    WriteParameterListPreservingDecorators(arrow.Parameters, arrow);
                }
                else if (arrow.Parameters.Count == 1)
                {
                    EmitParameter(arrow.Parameters[0]);
                }
                else
                {
                    WriteParameterListPreservingDecorators(arrow.Parameters, arrow);
                }

                _writer.Write(' ');
                var arrowTokenPosition = FindArrowTokenPosition(arrow);
                WriteArrowToken(arrow);
                _writer.Write(' ');
                IReadOnlyList<SourceComment> leadingBodyComments = [];
                if (arrowTokenPosition >= 0 && arrow.Body is ExpressionSyntax arrowBodyExpression)
                {
                    leadingBodyComments = ScanCommentsInRange(
                        arrow.Source,
                        arrowTokenPosition + 2,
                        arrowBodyExpression.Span.Start);
                    if (leadingBodyComments.Count > 0)
                    {
                        _writer.WriteLine();
                        foreach (var comment in leadingBodyComments)
                        {
                            if (WriteSourceComment(arrow.Source, comment))
                            {
                                _writer.WriteLine();
                            }
                        }
                    }
                }

                PushCjsShadowScope(arrow.Parameters);
                PushNamespaceShadowScope(arrow.Parameters.SelectMany(static parameter => EnumerateBindingNames(parameter.Name)));
                EnterNamespaceFunctionBody();
                try
                {
                    if (arrow.Body is BlockSyntax body)
                    {
                        EmitFunctionBody(body, allowCompact: true, parameters: arrow.Parameters);
                    }
                    else
                    {
                        var arrowExpression = (ExpressionSyntax)arrow.Body;
                        PreparePrivateOperationTempsForArrow(arrow, arrowExpression);
                        ObjectRestParameterPlan? objectRestPlan = null;
                        var hasObjectRestPrologues = _objectRestTransformActive &&
                            _objectRestParameterPlansByArrow.TryGetValue(arrow, out objectRestPlan) &&
                            objectRestPlan.Actions.Count > 0;
                        if (_objectRestTransformActive)
                        {
                            PrepareObjectRestAssignmentsForArrow(arrow, arrowExpression);
                        }

                        var objectRestHoistedTemps = _objectRestTransformActive &&
                            _objectRestHoistedTempsByArrow.TryGetValue(arrow, out var arrowHoisted)
                                ? arrowHoisted
                                : null;
                        var hasObjectRestHoistedTemps = objectRestHoistedTemps is { Count: > 0 };
                        if (hasObjectRestPrologues || hasObjectRestHoistedTemps)
                        {
                            _writer.WriteLine("{");
                            _writer.Indent();
                            ObjectRestTempScope? arrowScope = null;
                            if (_objectRestTransformActive)
                            {
                                _objectRestScopesByArrow.TryGetValue(arrow, out var mappedScope);
                                arrowScope = PushObjectRestScope(mappedScope);
                            }

                            try
                            {
                                EmitScopeTempDeclarations(arrow);
                                if (hasObjectRestHoistedTemps)
                                {
                                    EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps);
                                }

                                EmitHoistedParameterPrologues(arrow);
                                if (hasObjectRestPrologues)
                                {
                                    EmitObjectRestParameterPrologues(objectRestPlan);
                                }

                                _writer.Write("return ");
                                WriteArrowExpressionBody(arrowExpression);
                                _writer.WriteLine(";");
                            }
                            finally
                            {
                                PopObjectRestScope(arrowScope);
                            }

                            _writer.Unindent();
                            _writer.Write('}');
                        }
                        else if (HasScopeLegacyTemps(arrow))
                        {
                            ObjectRestTempScope? arrowScope = null;
                            if (_objectRestTransformActive)
                            {
                                _objectRestScopesByArrow.TryGetValue(arrow, out var mappedScope);
                                arrowScope = PushObjectRestScope(mappedScope);
                            }

                            try
                            {
                                var startLine = arrowExpression.Source.GetLinePosition(arrowExpression.Span.Start).Line;
                                var endOffset = arrowExpression.Span.Length > 0
                                    ? arrowExpression.Span.End - 1
                                    : arrowExpression.Span.Start;
                                var endLine = arrowExpression.Source.GetLinePosition(Math.Max(0, endOffset)).Line;
                                var compact = startLine == endLine && leadingBodyComments.Count == 0;
                                if (compact)
                                {
                                    _writer.Write("{ ");
                                    EmitScopeTempDeclarations(arrow, singleLine: true);
                                    EmitHoistedParameterPrologues(arrow, singleLine: true);
                                    MapSourcePosition(SourceMapRanges.GetStart(arrowExpression));
                                    _writer.Write("return ");
                                    WriteArrowExpressionBody(arrowExpression);
                                    var expressionEnd = SourceMapRanges.GetEnd(arrowExpression);
                                    _writer.Write(';');
                                    MapSourcePosition(expressionEnd);
                                    _writer.Write(' ');
                                    MapSourcePosition(expressionEnd);
                                    _writer.Write('}');
                                    MapSourcePosition(expressionEnd + 1);
                                }
                                else
                                {
                                    _writer.WriteLine("{");
                                    _writer.Indent();
                                    EmitScopeTempDeclarations(arrow);
                                    EmitHoistedParameterPrologues(arrow);
                                    MapSourcePosition(SourceMapRanges.GetStart(arrowExpression));
                                    _writer.Write("return ");
                                    WriteArrowExpressionBody(arrowExpression);
                                    _writer.WriteLine(";");
                                    _writer.Unindent();
                                    _writer.Write('}');
                                }
                            }
                            finally
                            {
                                PopObjectRestScope(arrowScope);
                            }
                        }
                        else
                        {
                            ObjectRestTempScope? arrowScope = null;
                            if (_objectRestTransformActive)
                            {
                                _objectRestScopesByArrow.TryGetValue(arrow, out var mappedScope);
                                arrowScope = PushObjectRestScope(mappedScope);
                            }

                            try
                            {
                                WriteArrowExpressionBody(arrowExpression);
                            }
                            finally
                            {
                                PopObjectRestScope(arrowScope);
                            }
                        }
                    }
                }
                finally
                {
                    ExitNamespaceFunctionBody();
                    PopNamespaceShadowScope();
                }

                PopCjsShadowScope();

                break;
            case AsExpressionSyntax assertion:
                WriteExpression(assertion.Expression, needsValue);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                WriteExpression(typeAssertion.Expression, needsValue);
                break;
            case NonNullExpressionSyntax nonNull:
                WriteExpression(nonNull.Expression, needsValue);
                break;
            case InstantiationExpressionSyntax instantiation:
                if (IsTargetAtLeast(2020) && IsOptionalChainParticipant(instantiation.Expression))
                {
                    _writer.Write('(');
                    WriteExpression(instantiation.Expression);
                    _writer.Write(')');
                }
                else
                {
                    WriteExpressionForContext(instantiation.Expression, parenthesizeLoweredConditional: true);
                }

                break;
            case YieldExpressionSyntax yield:
                _writer.Write(yield.IsStar ? "yield*" : "yield");
                if (yield.Expression is not null)
                {
                    _writer.Write(' ');
                    WriteExpression(yield.Expression);
                }

                break;
            case FunctionExpressionSyntax functionExpression:
                if (ShouldDownlevelAsyncFunction(functionExpression.Declaration))
                {
                    WriteDownleveledAsyncFunctionExpression(functionExpression.Declaration);
                }
                else
                {
                    WriteFunctionExpression(functionExpression.Declaration);
                }

                break;
            case JsxElementSyntax jsxElement:
                if (!_jsxTransformEnabled)
                {
                    WriteNamespacePreservedJsxElement(jsxElement);
                }
                else
                {
                    WriteJsxElement(jsxElement);
                }

                break;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                if (!_jsxTransformEnabled)
                {
                    WriteNamespacePreservedJsxSelfClosing(jsxSelfClosing);
                }
                else
                {
                    WriteJsxSelfClosing(jsxSelfClosing);
                }

                break;
            case JsxFragmentSyntax jsxFragment:
                if (!_jsxTransformEnabled)
                {
                    WriteNamespacePreservedJsxFragment(jsxFragment);
                }
                else
                {
                    WriteJsxFragment(jsxFragment);
                }

                break;
            case JsxExpressionSyntax jsxExpression:
                if (jsxExpression.Expression is not null)
                {
                    WriteExpression(jsxExpression.Expression);
                }

                break;
            case JsxTextSyntax jsxText:
                _writer.WriteUtf8(jsxText.Source.Slice(jsxText.Span));
                break;
            default:
                _writer.Write(expression.Text);
                break;
        }

        if (_sourceMap is not null)
        {
            ExitNode(expression);
        }
    }

    private bool TryWritePureAnnotationBefore(ExpressionSyntax expression)
    {
        if (!_sourceMayHaveComments)
        {
            return false;
        }

        var bytes = expression.Source.Bytes;
        var position = Math.Clamp(expression.Span.Start, 0, bytes.Length);
        while (position > 0 && bytes[position - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            position--;
        }

        if (position < 2 || bytes[position - 2] != (byte)'*' || bytes[position - 1] != (byte)'/')
        {
            return false;
        }

        var search = position - 2;
        while (search >= 2 && !(bytes[search - 2] == (byte)'/' && bytes[search - 1] == (byte)'*'))
        {
            search--;
        }

        if (search < 2)
        {
            return false;
        }

        var start = search - 2;
        if (_emittedLeadingComments.Contains(start))
        {
            return false;
        }

        var comment = expression.Source.ToString(start, position - start);
        if (!comment.Contains("@__PURE__", StringComparison.Ordinal) &&
            !comment.Contains("#__PURE__", StringComparison.Ordinal))
        {
            return false;
        }

        _emittedLeadingComments.Add(start);
        var newlineBefore = false;
        for (var before = start; before > 0 && bytes[before - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'; before--)
        {
            if (bytes[before - 1] is (byte)'\r' or (byte)'\n')
            {
                newlineBefore = true;
                break;
            }
        }

        var newlineAfter = HasLineBreakBetween(expression.Source, position, expression.Span.Start);
        if (newlineBefore)
        {
            _writer.WriteLine();
        }

        _writer.Write(comment);
        if (newlineAfter)
        {
            _writer.WriteLine();
        }
        else
        {
            _writer.Write(' ');
        }

        return true;
    }

    private static int FindPropertyAccessDot(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        for (var position = lower; position < upper; position++)
        {
            if (bytes[position] == (byte)'/' && position + 1 < upper)
            {
                if (bytes[position + 1] == (byte)'/')
                {
                    position += 2;
                    while (position < upper && bytes[position] is not (byte)'\r' and not (byte)'\n')
                    {
                        position++;
                    }

                    continue;
                }

                if (bytes[position + 1] == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < upper &&
                           !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position++;
                    continue;
                }
            }

            if (bytes[position] == (byte)'.')
            {
                return position;
            }
        }

        return -1;
    }

    private static int FindOperatorPosition(SourceText source, int start, int end, string tokenText)
    {
        if (tokenText.Length == 0)
        {
            return -1;
        }

        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        for (var position = lower; position + tokenText.Length <= upper; position++)
        {
            var matches = true;
            for (var offset = 0; offset < tokenText.Length; offset++)
            {
                if (bytes[position + offset] != (byte)tokenText[offset])
                {
                    matches = false;
                    break;
                }
            }

            if (matches)
            {
                return position;
            }
        }

        return -1;
    }

    private void WriteObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        if (TryWriteLoweredObjectSpreadLiteral(literal))
        {
            return;
        }

        if (literal.Properties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        var hasMethodMembers = false;
        var allPropertyAssignments = true;
        var properties = literal.Properties;
        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            if (property is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax)
            {
                hasMethodMembers = true;
                break;
            }

            allPropertyAssignments &= property is PropertyAssignmentSyntax;
        }

        if (hasMethodMembers)
        {
            WriteObjectLiteralWithMembers(literal);
            return;
        }

        var endOffset = literal.Span.Length > 0 ? literal.Span.End - 1 : literal.Span.Start;
        if (SourceRangeSpansMultipleLines(literal.Source, literal.Span.Start, endOffset))
        {
            WriteMultilineObjectLiteral(literal);
            return;
        }

        _writer.Write("{ ");
        var trailingComma = HasTrailingCommaAfterItem(literal, literal.Properties[^1]);
        if (_sourceMap is null && !_sourceMayHaveComments && allPropertyAssignments)
        {
            for (var i = 0; i < properties.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var property = (PropertyAssignmentSyntax)properties[i];
                if (property.Name is ComputedPropertyNameSyntax)
                {
                    WritePropertyName(property.Name);
                }
                else
                {
                    WriteIdentifier(property.Name);
                }

                _writer.Write(": ");
                WriteExpression(property.Initializer);
            }

            if (trailingComma)
            {
                _writer.Write(',');
            }

            _writer.Write(" }");
            return;
        }

        for (var i = 0; i < literal.Properties.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            switch (literal.Properties[i])
            {
                case PropertyAssignmentSyntax property:
                    WriteObjectLiteralPropertyAssignment(property);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    if (_cjsPlan?.IsActive == true && !IsCjsShadowed(shorthand.Name.Value) &&
                        _cjsPlan.IdentifierReplacements.TryGetValue(shorthand.Name.Value, out var replacement))
                    {
                        _writer.Write(shorthand.Name.Value);
                        _writer.Write(": ");
                        _writer.Write(replacement);
                    }
                    else if (TryGetNamespaceQualifiedReference(shorthand.Name.Value, out var namespacePrefix))
                    {
                        _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                        _writer.Write(": ");
                        _writer.Write(namespacePrefix);
                        _writer.Write('.');
                        _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                    }
                    else
                    {
                        WriteIdentifier(shorthand.Name);
                        if (shorthand.Initializer is not null)
                        {
                            _writer.Write(" = ");
                            WriteExpression(shorthand.Initializer);
                        }
                    }

                    break;
                case SpreadAssignmentSyntax spread:
                    EnterNode(spread);
                    _writer.Write("...");
                    WriteExpression(spread.Expression);
                    ExitNode(spread);
                    break;
            }
        }

        if (trailingComma)
        {
            _writer.Write(',');
        }

        _writer.Write(" }");
    }

    // Mirrors the object-rest/spread transformer chunking in
    // internal/transformers/estransforms/objectrestspread.go:visitObjectLiteralExpression.
    // Each spread and each adjacent run of ordinary properties becomes an Object.assign step.
    private bool TryWriteLoweredObjectSpreadLiteral(ObjectLiteralExpressionSyntax literal)
    {
        if (!_objectRestTransformActive)
        {
            return false;
        }

        var properties = literal.Properties;
        var hasSpread = false;
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i] is SpreadAssignmentSyntax)
            {
                hasSpread = true;
                break;
            }
        }

        if (!hasSpread)
        {
            return false;
        }

        List<(int Start, int Count, SpreadAssignmentSyntax? Spread)> groups = [];
        var chunkStart = 0;
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i] is not SpreadAssignmentSyntax spread)
            {
                continue;
            }

            if (chunkStart < i)
            {
                groups.Add((chunkStart, i - chunkStart, null));
            }

            groups.Add((i, 1, spread));
            chunkStart = i + 1;
        }

        if (chunkStart < properties.Count)
        {
            groups.Add((chunkStart, properties.Count - chunkStart, null));
        }

        if (groups[0].Spread is not null)
        {
            groups.Insert(0, (0, 0, null));
        }

        for (var i = 1; i < groups.Count; i++)
        {
            _writer.Write("Object.assign(");
        }

        WriteLoweredObjectSpreadGroup(literal, groups[0]);
        for (var i = 1; i < groups.Count; i++)
        {
            _writer.Write(", ");
            WriteLoweredObjectSpreadGroup(literal, groups[i]);
            _writer.Write(')');
        }

        return true;
    }

    private void WriteLoweredObjectSpreadGroup(
        ObjectLiteralExpressionSyntax literal,
        (int Start, int Count, SpreadAssignmentSyntax? Spread) group)
    {
        if (group.Spread is { } spread)
        {
            EnterNode(spread);
            WriteExpression(spread.Expression);
            ExitNode(spread);
            return;
        }

        if (group.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var i = 0; i < group.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteLoweredObjectSpreadProperty(literal.Properties[group.Start + i]);
        }

        _writer.Write(" }");
    }

    private void WriteLoweredObjectSpreadProperty(ObjectLiteralElementSyntax property)
    {
        switch (property)
        {
            case PropertyAssignmentSyntax assignment:
                WriteObjectLiteralPropertyAssignment(assignment);
                break;
            case ShorthandPropertyAssignmentSyntax shorthand:
                if (_cjsPlan?.IsActive == true && !IsCjsShadowed(shorthand.Name.Value) &&
                    _cjsPlan.IdentifierReplacements.TryGetValue(shorthand.Name.Value, out var replacement))
                {
                    _writer.Write(shorthand.Name.Value);
                    _writer.Write(": ");
                    _writer.Write(replacement);
                }
                else if (TryGetNamespaceQualifiedReference(shorthand.Name.Value, out var namespacePrefix))
                {
                    _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                    _writer.Write(": ");
                    _writer.Write(namespacePrefix);
                    _writer.Write('.');
                    _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                }
                else
                {
                    WriteIdentifier(shorthand.Name);
                }

                if (shorthand.Initializer is not null)
                {
                    _writer.Write(" = ");
                    WriteExpression(shorthand.Initializer);
                }

                break;
            case MethodDeclarationSyntax method when ShouldDownlevelAsyncMethod(method):
                WritePropertyName(method.Name);
                WriteDownleveledMethodBody(method.Parameters, method.Body!);
                break;
            case MethodDeclarationSyntax method:
                WriteMemberModifiers(method, method.Modifiers);
                if (method.IsGenerator)
                {
                    _writer.Write('*');
                }

                WritePropertyName(method.Name);
                WriteObjectMethodBody(method.Parameters, method.Body);
                break;
            case GetAccessorDeclarationSyntax getter:
                WriteMemberModifiers(getter, getter.Modifiers);
                _writer.Write("get ");
                WritePropertyName(getter.Name);
                WriteObjectMethodBody(getter.Parameters, getter.Body);
                break;
            case SetAccessorDeclarationSyntax setter:
                WriteMemberModifiers(setter, setter.Modifiers);
                _writer.Write("set ");
                WritePropertyName(setter.Name);
                WriteObjectMethodBody(setter.Parameters, setter.Body);
                break;
            case SpreadAssignmentSyntax spread:
                EnterNode(spread);
                _writer.Write("...");
                WriteExpression(spread.Expression);
                ExitNode(spread);
                break;
        }
    }

    private static bool SourceRangeSpansMultipleLines(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var lower = Math.Clamp(start, 0, bytes.Length);
        var upper = Math.Clamp(end, lower, bytes.Length);
        var relative = bytes.Slice(lower, upper - lower).IndexOfAny(SourceLineBreakBytes);
        if (relative < 0)
        {
            return false;
        }

        for (var position = lower + relative; position < upper; position++)
        {
            var value = bytes[position];
            if (value == (byte)'\n')
            {
                return true;
            }

            if (value == (byte)'\r')
            {
                if (position + 1 < bytes.Length && bytes[position + 1] == (byte)'\n')
                {
                    return position + 2 <= upper;
                }

                return true;
            }

            if (value == 0xE2 &&
                position + 2 < upper &&
                bytes[position + 1] == 0x80 &&
                bytes[position + 2] is 0xA8 or 0xA9)
            {
                return true;
            }
        }

        return false;
    }

    private static readonly byte[] SourceLineBreakByteArray = [(byte)'\r', (byte)'\n', 0xE2];
    private static readonly SearchValues<byte> SourceLineBreakBytes = SearchValues.Create(SourceLineBreakByteArray);

    private void WriteMultilineObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        _writer.WriteLine("{");
        _writer.Indent();
        var trailingComma = HasTrailingCommaAfterItem(literal, literal.Properties[^1]);
        var closeBracePosition = SourceMapRanges.FindLastByte(
            literal.Source,
            literal.Span.Start,
            literal.Span.End,
            (byte)'}');
        for (var i = 0; i < literal.Properties.Count; i++)
        {
            var element = literal.Properties[i];
            WriteLeadingLineComments(element);
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    WriteObjectLiteralPropertyAssignment(property);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    if (_cjsPlan?.IsActive == true && !IsCjsShadowed(shorthand.Name.Value) &&
                        _cjsPlan.IdentifierReplacements.TryGetValue(shorthand.Name.Value, out var replacement))
                    {
                        _writer.Write(shorthand.Name.Value);
                        _writer.Write(": ");
                        _writer.Write(replacement);
                    }
                    else if (TryGetNamespaceQualifiedReference(shorthand.Name.Value, out var namespacePrefix))
                    {
                        _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                        _writer.Write(": ");
                        _writer.Write(namespacePrefix);
                        _writer.Write('.');
                        _writer.WriteUtf8(shorthand.Name.Source.Slice(shorthand.Name.Span));
                    }
                    else
                    {
                        WriteIdentifier(shorthand.Name);
                        if (shorthand.Initializer is not null)
                        {
                            _writer.Write(" = ");
                            WriteExpression(shorthand.Initializer);
                        }
                    }

                    break;
                case SpreadAssignmentSyntax spread:
                    EnterNode(spread);
                    _writer.Write("...");
                    WriteExpression(spread.Expression);
                    ExitNode(spread);
                    break;
            }

            if (i + 1 < literal.Properties.Count || trailingComma)
            {
                _writer.Write(',');
            }

            var gapEnd = i + 1 < literal.Properties.Count
                ? literal.Properties[i + 1].Span.Start
                : closeBracePosition >= 0 ? closeBracePosition : literal.Span.End;
            EmitCommentsInRange(literal.Source, element.Span.End, gapEnd);
            if (!_writer.IsAtStartOfLine)
            {
                _writer.WriteLine();
            }
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private static bool HasTrailingCommaAfterItem(SyntaxNode container, SyntaxNode lastItem)
    {
        var bytes = container.Source.Bytes;
        var position = Math.Clamp(lastItem.Span.End, 0, bytes.Length);
        var end = Math.Clamp(container.Span.End, position, bytes.Length);
        while (position < end && bytes[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
        {
            position++;
        }

        return position < end && bytes[position] == (byte)',';
    }

    private void WriteObjectLiteralWithMembers(ObjectLiteralExpressionSyntax literal)
    {
        var emittedProperties = new List<ObjectLiteralElementSyntax>(literal.Properties.Count);
        foreach (var property in literal.Properties)
        {
            if (property is not MethodDeclarationSyntax { Body: null })
            {
                emittedProperties.Add(property);
            }
        }

        if (emittedProperties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.WriteLine("{");
        _writer.Indent();
        var trailingComma = HasTrailingCommaAfterItem(literal, emittedProperties[^1]);
        var closeBracePosition = SourceMapRanges.FindLastByte(
            literal.Source,
            literal.Span.Start,
            literal.Span.End,
            (byte)'}');
        for (var i = 0; i < emittedProperties.Count; i++)
        {
            var property = emittedProperties[i];
            WriteLeadingLineComments(property);
            EnterNode(property);
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    WriteObjectLiteralPropertyAssignment(assignment);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    WriteIdentifier(shorthand.Name);
                    if (shorthand.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        WriteExpression(shorthand.Initializer);
                    }

                    break;
                case SpreadAssignmentSyntax spread:
                    _writer.Write("...");
                    WriteExpression(spread.Expression);
                    break;
                case MethodDeclarationSyntax method when ShouldDownlevelAsyncMethod(method):
                    WritePropertyName(method.Name);
                    WriteDownleveledMethodBody(method.Parameters, method.Body!);
                    break;
                case MethodDeclarationSyntax method:
                    WriteMemberModifiers(method, method.Modifiers);
                    if (method.IsGenerator)
                    {
                        _writer.Write('*');
                    }

                    WritePropertyName(method.Name);
                    WriteObjectMethodBody(method.Parameters, method.Body);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    WriteMemberModifiers(getter, getter.Modifiers);
                    _writer.Write("get ");
                    WritePropertyName(getter.Name);
                    WriteObjectMethodBody(getter.Parameters, getter.Body);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    WriteMemberModifiers(setter, setter.Modifiers);
                    _writer.Write("set ");
                    WritePropertyName(setter.Name);
                    WriteObjectMethodBody(setter.Parameters, setter.Body);
                    break;
            }

            if (i + 1 < emittedProperties.Count || trailingComma)
            {
                _writer.Write(',');
            }

            var gapEnd = i + 1 < emittedProperties.Count
                ? emittedProperties[i + 1].Span.Start
                : closeBracePosition >= 0 ? closeBracePosition : literal.Span.End;
            EmitCommentsInRange(literal.Source, property.Span.End, gapEnd);
            if (!_writer.IsAtStartOfLine)
            {
                _writer.WriteLine();
            }
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private void WriteObjectMethodBody(IReadOnlyList<ParameterSyntax> parameters, BlockSyntax? body)
    {
        WriteParameterListPreservingDecorators(parameters);
        _writer.Write(' ');
        PushCjsShadowScope(parameters);
        if (body is not null)
        {
            EmitFunctionBody(body, parameters: parameters);
        }
        else
        {
            _writer.Write("{ }");
        }

        PopCjsShadowScope();
    }

    private void WriteTemplateExpression(TemplateExpressionSyntax template)
    {
        _writer.WriteUtf8(template.Head.Source.Slice(template.Head.Span));
        var interpolationStart = template.Head.Span.End;
        foreach (var span in template.Spans)
        {
            EmitCommentsInRange(
                template.Source,
                interpolationStart,
                span.Expression.Span.Start,
                pendingBlockSpace: false);
            WriteExpression(span.Expression);
            EmitCommentsInRange(
                template.Source,
                span.Expression.Span.End,
                span.Literal.Span.Start,
                pendingBlockSpace: false);
            MapSourcePosition(SourceMapRanges.GetStart(span.Literal));
            _writer.WriteUtf8(span.Literal.Source.Slice(span.Literal.Span));
            interpolationStart = span.Literal.Span.End;
        }
    }

    private bool TryWriteDeepCallChain(CallExpressionSyntax call)
    {
        var nodeCount = 1;
        var probe = call;
        while (probe.Expression is CallExpressionSyntax nested)
        {
            nodeCount++;
            probe = nested;
        }

        if (nodeCount <= 256)
        {
            return false;
        }

        var nodes = new List<CallExpressionSyntax>(nodeCount);
        var current = call;
        while (true)
        {
            nodes.Add(current);
            if (current.Expression is CallExpressionSyntax nested)
            {
                current = nested;
                continue;
            }

            break;
        }

        WriteExpressionForContext(nodes[^1].Expression, parenthesizeLoweredConditional: true);
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            WriteCallOpening(node);
            WriteExpressionList(
                node.Arguments,
                node,
                rewriteDynamicImportLiteral: IsDynamicImportCall(node));
            _writer.Write(')');
        }

        return true;
    }

    private bool TryWriteDeepPropertyAccessChain(PropertyAccessExpressionSyntax access)
    {
        if (IsPrivateName(access.Name))
        {
            return false;
        }

        var nodeCount = 1;
        var probe = access;
        while (probe.Expression is PropertyAccessExpressionSyntax nested && !IsPrivateName(nested.Name))
        {
            nodeCount++;
            probe = nested;
        }

        if (nodeCount <= 256)
        {
            return false;
        }

        var nodes = new List<PropertyAccessExpressionSyntax>(nodeCount);
        var current = access;
        while (true)
        {
            nodes.Add(current);
            if (current.Expression is PropertyAccessExpressionSyntax nested && !IsPrivateName(nested.Name))
            {
                current = nested;
                continue;
            }

            break;
        }

        WriteExpressionForContext(nodes[^1].Expression, parenthesizeLoweredConditional: true);
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            WritePropertyAccessTail(nodes[i]);
        }

        return true;
    }

    private void WritePropertyAccessTail(PropertyAccessExpressionSyntax access)
    {
        var dotPosition = FindPropertyAccessDot(
            access.Source,
            access.Expression.Span.End,
            access.Name.Span.Start);
        var selectorStart = access.IsOptional && dotPosition > access.Expression.Span.End
            ? dotPosition - 1
            : dotPosition;
        var lineBreakBeforeDot = selectorStart >= 0 &&
            HasLineBreakBetween(access.Source, access.Expression.Span.End, selectorStart);
        var lineBreakAfterDot = dotPosition >= 0 &&
            HasLineBreakBetween(access.Source, dotPosition + 1, access.Name.Span.Start);
        if (lineBreakBeforeDot)
        {
            _writer.WriteLine();
            _writer.Indent();
            EmitCommentsInRange(access.Source, access.Expression.Span.End, selectorStart);
        }

        if (access.IsOptional && selectorStart >= 0)
        {
            MapSourcePosition(selectorStart);
            _writer.Write("?.");
            MapSourcePosition(selectorStart + 2);
        }
        else
        {
            _writer.Write(access.IsOptional ? "?." : ".");
        }

        if (lineBreakAfterDot)
        {
            _writer.WriteLine();
            _writer.Indent();
            EmitCommentsInRange(access.Source, dotPosition + 1, access.Name.Span.Start);
        }

        WriteIdentifier(access.Name);
        if (lineBreakAfterDot)
        {
            _writer.Unindent();
        }

        if (lineBreakBeforeDot)
        {
            _writer.Unindent();
        }
    }

    private void WriteCallOpening(CallExpressionSyntax call)
    {
        if (!call.IsOptional)
        {
            _writer.Write('(');
            return;
        }

        var questionDotPosition = _sourceMap is not null
            ? SourceMapRanges.FindToken(call.Source, call.Expression.Span.End, call.Span.End, "?.")
            : -1;
        if (questionDotPosition >= 0)
        {
            MapSourcePosition(questionDotPosition);
        }

        _writer.Write("?.");
        if (questionDotPosition >= 0)
        {
            MapSourcePosition(questionDotPosition + 2);
        }

        _writer.Write('(');
    }

    private void WriteElementAccessOpening(ElementAccessExpressionSyntax element)
    {
        if (!element.IsOptional)
        {
            _writer.Write('[');
            return;
        }

        var questionDotPosition = _sourceMap is not null
            ? SourceMapRanges.FindToken(element.Source, element.Expression.Span.End, element.Span.End, "?.")
            : -1;
        if (questionDotPosition >= 0)
        {
            MapSourcePosition(questionDotPosition);
        }

        _writer.Write("?.");
        if (questionDotPosition >= 0)
        {
            MapSourcePosition(questionDotPosition + 2);
        }

        var bracketSearchStart = questionDotPosition >= 0
            ? questionDotPosition + 2
            : element.Expression.Span.End;
        var openBracketPosition = _sourceMap is not null
            ? SourceMapRanges.FindToken(element.Source, bracketSearchStart, element.Span.End, "[")
            : -1;
        if (openBracketPosition >= 0)
        {
            MapSourcePosition(openBracketPosition);
        }

        _writer.Write('[');
        if (openBracketPosition >= 0)
        {
            MapSourcePosition(openBracketPosition + 1);
        }
    }

    private bool TryWriteDeepPrefixUnaryChain(PrefixUnaryExpressionSyntax prefix)
    {
        var operators = new List<SyntaxKind>();
        ExpressionSyntax current = prefix;
        while (current is PrefixUnaryExpressionSyntax currentPrefix &&
               currentPrefix.OperatorToken != SyntaxKind.AwaitKeyword)
        {
            operators.Add(currentPrefix.OperatorToken);
            current = currentPrefix.Operand;
        }

        if (operators.Count <= 256)
        {
            return false;
        }

        foreach (var operatorToken in operators)
        {
            _writer.Write(operatorToken.GetText());
            if (operatorToken is SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword)
            {
                _writer.Write(' ');
            }
        }

        WriteExpressionForContext(current, parenthesizeLoweredConditional: true);
        return true;
    }

    private void WriteBinaryExpression(
        BinaryExpressionSyntax binary,
        bool needsValue,
        bool parenthesizePrivateUpdateResult = true)
    {
        if (TryWritePrivateFieldIn(binary))
        {
            return;
        }

        var nodeCount = 1;
        var probe = binary;
        while (probe.Left is BinaryExpressionSyntax nested)
        {
            nodeCount++;
            probe = nested;
        }

        if (nodeCount <= 256)
        {
            var isComma = binary.OperatorToken == SyntaxKind.CommaToken;
            var wrapNegativeConstEnum = binary.OperatorToken == SyntaxKind.AsteriskAsteriskToken &&
                NeedsExponentiationParenthesesForConstEnum(binary.Left);
            if (wrapNegativeConstEnum) _writer.Write('(');
            WriteExpressionForContext(
                binary.Left,
                parenthesizeLoweredConditional: !isComma,
                needsValue: !isComma,
                parenthesizePrivateUpdateResult: isComma ? false : true);
            if (wrapNegativeConstEnum) _writer.Write(')');
            WriteBinaryExpressionTail(binary, needsValue, isComma ? false : true);
            return;
        }

        var nodes = new List<BinaryExpressionSyntax>(nodeCount);
        var current = binary;
        while (true)
        {
            nodes.Add(current);
            if (current.Left is BinaryExpressionSyntax nested)
            {
                current = nested;
                continue;
            }

            break;
        }

        var baseNode = nodes[^1];
        var baseIsComma = baseNode.OperatorToken == SyntaxKind.CommaToken;
        var wrapBaseNegativeConstEnum = baseNode.OperatorToken == SyntaxKind.AsteriskAsteriskToken &&
            NeedsExponentiationParenthesesForConstEnum(baseNode.Left);
        if (wrapBaseNegativeConstEnum) _writer.Write('(');
        WriteExpressionForContext(
            baseNode.Left,
            parenthesizeLoweredConditional: !baseIsComma,
            needsValue: !baseIsComma,
            parenthesizePrivateUpdateResult: baseIsComma ? false : true);
        if (wrapBaseNegativeConstEnum) _writer.Write(')');
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var nodeNeedsValue = i == 0
                ? needsValue
                : nodes[i - 1].OperatorToken != SyntaxKind.CommaToken;
            var nodeIsComma = nodes[i].OperatorToken == SyntaxKind.CommaToken;
            WriteBinaryExpressionTail(
                nodes[i],
                nodeNeedsValue,
                nodeIsComma ? false : true);
        }
    }

    private void WriteBinaryExpressionTail(
        BinaryExpressionSyntax binary,
        bool needsValue,
        bool parenthesizePrivateUpdateResult = true)
    {
        if (binary.OperatorToken == SyntaxKind.CommaToken)
        {
            var commaPosition = SourceMapRanges.FindToken(
                binary.Source,
                binary.Left.Span.End,
                binary.Right.Span.Start,
                ",");
            if (commaPosition < 0)
            {
                // Recovery-synthesized comma (for example adjacent JSX expressions) has no
                // source token; keep the legacy layout tied to the line break in the span gap.
                if (HasLineBreakBetween(binary.Left, binary.Right))
                {
                    _writer.WriteLine();
                    _writer.Indent();
                    _writer.Write(',');
                    _writer.WriteLine();
                    _writer.Indent();
                    WriteExpressionForContext(
                        binary.Right,
                        parenthesizeLoweredConditional: false,
                        needsValue: needsValue,
                        parenthesizePrivateUpdateResult: parenthesizePrivateUpdateResult);
                    _writer.Unindent();
                    _writer.Unindent();
                    return;
                }

                _writer.Write(", ");
                WriteExpressionForContext(
                    binary.Right,
                    parenthesizeLoweredConditional: false,
                    needsValue: needsValue,
                    parenthesizePrivateUpdateResult: parenthesizePrivateUpdateResult);
                return;
            }

            var lineBreakBeforeComma = commaPosition >= 0 &&
                HasLineBreakBetween(binary.Source, binary.Left.Span.End, commaPosition);
            var lineBreakAfterComma = HasLineBreakBetween(binary.Source, commaPosition + 1, binary.Right.Span.Start);
            if (lineBreakBeforeComma)
            {
                _writer.WriteLine();
                _writer.Indent();
                _writer.Write(',');
                if (lineBreakAfterComma)
                {
                    _writer.WriteLine();
                    _writer.Indent();
                }
                else
                {
                    _writer.Write(' ');
                }

                WriteExpressionForContext(
                    binary.Right,
                    parenthesizeLoweredConditional: false,
                    needsValue: needsValue,
                    parenthesizePrivateUpdateResult: parenthesizePrivateUpdateResult);
                if (lineBreakAfterComma)
                {
                    _writer.Unindent();
                }

                _writer.Unindent();
                return;
            }

            _writer.Write(',');
            if (lineBreakAfterComma)
            {
                _writer.WriteLine();
                _writer.Indent();
            }
            else
            {
                _writer.Write(' ');
            }

            WriteExpressionForContext(
                binary.Right,
                parenthesizeLoweredConditional: false,
                needsValue: needsValue,
                parenthesizePrivateUpdateResult: parenthesizePrivateUpdateResult);
            if (lineBreakAfterComma)
            {
                _writer.Unindent();
            }

            return;
        }

        if (HasLineBreakBetween(binary.Left, binary.Right))
        {
            var operatorText = binary.OperatorToken.GetText();
            var operatorPosition = SourceMapRanges.FindToken(
                binary.Source,
                binary.Left.Span.End,
                binary.Right.Span.Start,
                operatorText);
            var lineBreakBeforeOperator = operatorPosition >= 0 &&
                HasLineBreakBetween(binary.Source, binary.Left.Span.End, operatorPosition);
            var lineBreakAfterOperator = operatorPosition >= 0 &&
                HasLineBreakBetween(binary.Source, operatorPosition + operatorText.Length, binary.Right.Span.Start);
            if (lineBreakBeforeOperator)
            {
                _writer.Indent();
                EmitCommentsInRange(binary.Source, binary.Left.Span.End, operatorPosition);
                if (!_writer.IsAtStartOfLine)
                {
                    _writer.WriteLine();
                }

                _writer.Write(operatorText);
                WriteBinaryRightOperand(
                    binary,
                    operatorPosition + operatorText.Length,
                    lineBreakAfterOperator);
                _writer.Unindent();
            }
            else
            {
                _writer.Write(' ');
                _writer.Write(operatorText);
                WriteBinaryRightOperand(
                    binary,
                    operatorPosition >= 0 ? operatorPosition + operatorText.Length : -1,
                    lineBreakAfterOperator);
            }

            return;
        }

        _writer.Write(' ');
        _writer.Write(binary.OperatorToken.GetText());
        _writer.Write(' ');
        WriteExpressionForContext(
            binary.Right,
            parenthesizeLoweredConditional: true,
            needsValue: true);
    }

    private void WriteBinaryRightOperand(
        BinaryExpressionSyntax binary,
        int operatorEnd,
        bool lineBreakAfterOperator)
    {
        if (!lineBreakAfterOperator)
        {
            _writer.Write(' ');
            if (operatorEnd >= 0)
            {
                EmitCommentsInRange(binary.Source, operatorEnd, binary.Right.Span.Start);
            }

            WriteExpressionForContext(binary.Right, parenthesizeLoweredConditional: true);
            return;
        }

        var hasInlineComment = false;
        if (operatorEnd >= 0)
        {
            foreach (var comment in ScanCommentsInRange(binary.Source, operatorEnd, binary.Right.Span.Start))
            {
                if (_emittedLeadingComments.Contains(comment.Start))
                {
                    continue;
                }

                hasInlineComment = !HasLineBreakBetween(binary.Source, operatorEnd, comment.Start);
                break;
            }
        }

        if (hasInlineComment && operatorEnd >= 0)
        {
            EmitCommentsInRange(
                binary.Source,
                operatorEnd,
                binary.Right.Span.Start,
                pendingBlockSpace: false);
            if (!_writer.IsAtStartOfLine)
            {
                _writer.WriteLine();
            }

            _writer.Indent();
            WriteExpressionForContext(binary.Right, parenthesizeLoweredConditional: true);
            _writer.Unindent();
        }
        else
        {
            _writer.WriteLine();
            _writer.Indent();
            if (operatorEnd >= 0)
            {
                EmitCommentsInRange(binary.Source, operatorEnd, binary.Right.Span.Start);
                if (!_writer.IsAtStartOfLine)
                {
                    _writer.WriteLine();
                }
            }

            WriteExpressionForContext(binary.Right, parenthesizeLoweredConditional: true);
            _writer.Unindent();
        }
    }

    private void WriteFunctionExpression(FunctionDeclarationSyntax function)
    {
        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            var searchEnd = function.Name.Span.Length > 0
                ? function.Name.Span.Start
                : function.Body?.Span.Start ?? function.Span.End;
            WriteMappedModifier(function, function.Span.Start, searchEnd, "async");
        }

        _writer.Write("function");
        if (function.IsGenerator)
        {
            var searchEnd = function.Name.Span.Length > 0
                ? function.Name.Span.Start
                : function.Body?.Span.Start ?? function.Span.End;
            var keywordPosition = SourceMapRanges.FindToken(
                function.Source,
                function.Span.Start,
                searchEnd,
                "function");
            var starPosition = keywordPosition >= 0
                ? SourceMapRanges.FindFirstToken(function.Source, keywordPosition + 8, searchEnd, "*")
                : -1;
            if (starPosition >= 0)
            {
                MapSourcePosition(starPosition);
                _writer.Write('*');
                MapSourcePosition(starPosition + 1);
            }
            else
            {
                _writer.Write('*');
            }
        }

        if (function.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(function.Name);
        }
        else
        {
            _writer.Write(' ');
        }

        WriteParameterListPreservingDecorators(function.Parameters, function);
        _writer.Write(' ');
        PushCjsShadowScope(function.Parameters);
        try
        {
            if (function.Body is not null)
            {
                _legacyFunctionBodyDepth++;
                try
                {
                    EmitFunctionBody(function.Body, allowCompact: true, parameters: function.Parameters);
                }
                finally
                {
                    _legacyFunctionBodyDepth--;
                }
            }
            else
            {
                _writer.Write("{ }");
            }
        }
        finally
        {
            PopCjsShadowScope();
        }
    }

    private void WriteExpressionList(IReadOnlyList<ExpressionSyntax> expressions)
    {
        for (var i = 0; i < expressions.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteExpression(expressions[i]);
        }
    }

    private void WriteExpressionList(
        IReadOnlyList<ExpressionSyntax> expressions,
        SyntaxNode container,
        bool rewriteDynamicImportLiteral = false)
    {
        if (expressions.Count == 0)
        {
            return;
        }

        var source = container.Source;
        var calleeEnd = container switch
        {
            CallExpressionSyntax call => call.Expression.Span.End,
            NewExpressionSyntax newExpression => newExpression.Expression.Span.End,
            _ => container.Span.Start,
        };
        var firstArgumentStart = expressions[0].Span.Start;
        var openParen = FindLastByteOutsideComments(source, calleeEnd, firstArgumentStart, (byte)'(');
        if (openParen >= 0)
        {
            EmitCommentsInRange(
                source,
                openParen + 1,
                firstArgumentStart,
                spaceBeforeInlineComment: false);
        }

        for (var i = 0; i < expressions.Count; i++)
        {
            if (i == 0 && rewriteDynamicImportLiteral)
            {
                WriteDynamicImportArgument(expressions[i], rewriteRelativeImportLiteral: true);
            }
            else
            {
                WriteExpression(expressions[i]);
            }

            if (i + 1 < expressions.Count)
            {
                _writer.Write(',');
                var wroteComment = EmitCommentsInSiblingGap(
                    source,
                    expressions[i].Span.End,
                    expressions[i + 1].Span.Start);
                if (!wroteComment && !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }
            }
            else
            {
                var closeParen = FindLastByteOutsideComments(
                    source,
                    expressions[i].Span.End,
                    container.Span.End,
                    (byte)')');
                if (closeParen >= 0)
                {
                    EmitCommentsInRange(
                        source,
                        expressions[i].Span.End,
                        closeParen,
                        pendingBlockSpace: false,
                        preserveTrailingBlockCommentLineBreak: false);
                }
            }
        }
    }

    private static bool ArrowParametersUseParentheses(ArrowFunctionSyntax arrow)
    {
        if (arrow.TypeParameters.Count > 0)
        {
            return true;
        }

        // Preserve oracle formatting: async arrow functions with a single parameter
        // always print a parenthesized parameter list, even when the source omitted it.
        if ((arrow.Modifiers & SyntaxModifiers.Async) != 0 && arrow.Parameters.Count > 0)
        {
            return true;
        }

        var bytes = arrow.Source.Bytes;
        var start = Math.Clamp(arrow.Span.Start, 0, bytes.Length);
        if ((arrow.Modifiers & SyntaxModifiers.Async) != 0 && start + 5 <= bytes.Length)
        {
            start += 5;
            while (start < bytes.Length && bytes[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                start++;
            }
        }

        return start < bytes.Length && bytes[start] == (byte)'(';
    }

    private void EmitExportPrefix(SyntaxModifiers modifiers, SyntaxNode? node = null)
    {
        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            if (!_isCommonJs && (_namespaceScopesStorage is null || _namespaceScopesStorage.Count == 0))
            {
                _emittedEsmModuleIndicator = true;
            }

            if (_sourceMap is not null && node is not null)
            {
                var exportPosition = SourceMapRanges.FindToken(node.Source, node.Span.Start, node.Span.End, "export");
                _writer.Write("export");
                if (exportPosition >= 0)
                {
                    MapSourcePosition(exportPosition + 6);
                }

                _writer.Write(' ');
            }
            else
            {
                _writer.Write("export ");
            }

            if ((modifiers & SyntaxModifiers.Default) != 0)
            {
                if (_sourceMap is not null && node is not null)
                {
                    var defaultPosition = SourceMapRanges.FindToken(node.Source, node.Span.Start, node.Span.End, "default");
                    if (defaultPosition >= 0)
                    {
                        MapSourcePosition(defaultPosition);
                    }

                    _writer.Write("default");
                    if (defaultPosition >= 0)
                    {
                        MapSourcePosition(defaultPosition + 7);
                    }

                    _writer.Write(' ');
                }
                else
                {
                    _writer.Write("default ");
                }
            }
        }
    }

    private static bool IsTypeOnlyImport(ImportDeclarationSyntax import) =>
        import.IsTypeOnly || import.DefaultImport is null && import.NamespaceImport is null && import.NamedImports.Count > 0 && import.NamedImports.All(static item => item.IsTypeOnly);

    private void EmitImportDeclaration(ImportDeclarationSyntax import)
    {
        var bareSideEffect = import.DefaultImport is null &&
            import.NamespaceImport is null &&
            import.NamedImports.Count == 0 &&
            !import.HasNamedImportsClause;
        var allowElision = !_semanticElisionSuppressed &&
            !_jsxAutomaticMode &&
            !HasConfiguredJsxValueReferences() &&
            !(_options.ExperimentalDecorators && _options.EmitDecoratorMetadata);
        var usedNames = allowElision ? GetValueImportUsageNames() : null;
        var emitDefault = import.DefaultImport is not null &&
            (usedNames is null || usedNames.Contains(import.DefaultImport.Value));
        var emitNamespace = import.NamespaceImport is not null &&
            (usedNames is null || usedNames.Contains(import.NamespaceImport.Value));
        var valueImports = import.NamedImports
            .Where(specifier => !specifier.IsTypeOnly &&
                (usedNames is null || usedNames.Contains(specifier.LocalName.Value)))
            .ToArray();
        var preserveEmptyNamedClause = _semanticElisionSuppressed &&
            valueImports.Length == 0 &&
            (import.HasNamedImportsClause || import.NamedImports.Count > 0);
        var emitEmptyClause = false;
        if (!bareSideEffect && !emitDefault && !emitNamespace && valueImports.Length == 0)
        {
            if (!_semanticElisionSuppressed)
            {
                return;
            }

            // Verbatim module syntax preserves the declaration's side effect even when all
            // named specifiers were type-only (or the source wrote `import {}`): the oracle
            // prints an empty named clause rather than dropping the module reference.
            emitEmptyClause = true;
        }

        var source = import.Source;
        var modulePosition = _sourceMap is null
            ? -1
            : SourceMapRanges.FindText(source, import.Span.Start, import.Span.End, import.ModuleSpecifier);
        var searchEnd = modulePosition >= 0 ? modulePosition : import.Span.End;
        var importKeywordPosition = _sourceMap is null
            ? -1
            : SourceMapRanges.FindToken(source, import.Span.Start, searchEnd, "import");
        var clauseStart = importKeywordPosition >= 0
            ? SourceMapRanges.SkipTrivia(source, importKeywordPosition + 6, searchEnd)
            : -1;
        var openBracePosition = -1;
        var clauseEnd = -1;
        if (_sourceMap is not null)
        {
            if (import.NamedImports.Count > 0 || import.HasNamedImportsClause)
            {
                openBracePosition = clauseStart >= 0
                    ? SourceMapRanges.FindByteForward(source, clauseStart, searchEnd, (byte)'{')
                    : -1;
                var closeBracePosition = openBracePosition >= 0
                    ? SourceMapRanges.FindByteForward(source, openBracePosition + 1, searchEnd, (byte)'}')
                    : -1;
                if (closeBracePosition >= 0)
                {
                    clauseEnd = closeBracePosition + 1;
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

        if (bareSideEffect)
        {
            WriteMappedEsmModuleSpecifier(modulePosition, import.ModuleSpecifier);
            EmitImportAttributesSyntax(import.ImportAttributes);
            _writer.Write(';');
            ExitNode(import);
            _writer.WriteLine();
            _emittedEsmModuleIndicator = true;
            return;
        }

        if (emitEmptyClause)
        {
            _writer.Write("{}");
            if (clauseEnd >= 0)
            {
                MapSourcePosition(clauseEnd);
            }

            _writer.Write(" from ");
            WriteMappedEsmModuleSpecifier(modulePosition, import.ModuleSpecifier);
            EmitImportAttributesSyntax(import.ImportAttributes);
            _writer.Write(';');
            ExitNode(import);
            _writer.WriteLine();
            _emittedEsmModuleIndicator = true;
            return;
        }

        var hasClause = false;
        if (emitDefault)
        {
            WriteIdentifier(import.DefaultImport!);
            hasClause = true;
        }

        if (emitNamespace)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

            if (_sourceMap is not null)
            {
                var starPosition = SourceMapRanges.FindByteForward(
                    source,
                    Math.Max(0, clauseStart),
                    import.NamespaceImport!.Span.Start,
                    (byte)'*');
                if (starPosition >= 0)
                {
                    MapSourcePosition(starPosition);
                }
            }

            _writer.Write("* as ");
            WriteIdentifier(import.NamespaceImport!);
            hasClause = true;
        }

        if (valueImports.Length > 0 || preserveEmptyNamedClause)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

            if (openBracePosition >= 0)
            {
                MapSourcePosition(openBracePosition);
            }

            if (valueImports.Length == 0)
            {
                _writer.Write("{}");
            }
            else
            {
                _writer.Write("{ ");
                for (var i = 0; i < valueImports.Length; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteIdentifier(valueImports[i].ImportedName);
                    if (!valueImports[i].LocalName.Source.SpanEquals(valueImports[i].LocalName.Span, valueImports[i].ImportedName.Span))
                    {
                        _writer.Write(" as ");
                        WriteIdentifier(valueImports[i].LocalName);
                    }
                }

                if (import.NamedImports.Count > 0 &&
                    HasTrailingCommaAfterItem(import, import.NamedImports[^1]))
                {
                    _writer.Write(',');
                }

                _writer.Write(" }");
            }
        }

        if (clauseEnd >= 0)
        {
            MapSourcePosition(clauseEnd);
        }

        _writer.Write(" from ");
        WriteMappedEsmModuleSpecifier(modulePosition, import.ModuleSpecifier);
        EmitImportAttributesSyntax(import.ImportAttributes);
        _writer.Write(';');
        ExitNode(import);
        _writer.WriteLine();
        _emittedEsmModuleIndicator = true;
    }

    private void EmitExportDeclaration(ExportDeclarationSyntax export)
    {
        if (export.IsTypeOnly)
        {
            return;
        }

        var source = export.Source;
        var modulePosition = export.ModuleSpecifier is null || _sourceMap is null
            ? -1
            : SourceMapRanges.FindText(source, export.Span.Start, export.Span.End, export.ModuleSpecifier);
        var searchEnd = modulePosition >= 0 ? modulePosition : export.Span.End;

        if (export.NamespaceExport is not null)
        {
            _writer.Write("export ");
            if (_sourceMap is not null)
            {
                var starPosition = SourceMapRanges.FindByteForward(source, export.Span.Start, searchEnd, (byte)'*');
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
                WriteMappedEsmModuleSpecifier(modulePosition, export.ModuleSpecifier);
            }

            EmitImportAttributesSyntax(export.ImportAttributes);
            _writer.Write(';');
            ExitNode(export);
            _writer.WriteLine();
            _emittedEsmModuleIndicator = true;
            return;
        }

        var openBracePosition = SourceMapRanges.FindByteForward(source, export.Span.Start, searchEnd, (byte)'{');
        var closeBracePosition = openBracePosition >= 0
            ? SourceMapRanges.FindLastByte(source, openBracePosition + 1, searchEnd, (byte)'}')
            : -1;

        if (export.NamedExports.Count == 0)
        {
            if (export.ModuleSpecifier is null || IsStarExportClause(export, searchEnd))
            {
                _writer.Write("export ");
                if (openBracePosition >= 0)
                {
                    MapSourcePosition(openBracePosition);
                }

                if (export.ModuleSpecifier is null)
                {
                    _writer.Write("{}");
                    if (closeBracePosition >= 0)
                    {
                        MapSourcePosition(closeBracePosition + 1);
                    }
                }
                else
                {
                    _writer.Write("* from ");
                    WriteMappedEsmModuleSpecifier(modulePosition, export.ModuleSpecifier);
                }

                EmitImportAttributesSyntax(export.ImportAttributes);
                _writer.Write(';');
                ExitNode(export);
                _writer.WriteLine();
                _emittedEsmModuleIndicator = true;
                return;
            }

            // `export {} from "x"` only survives verbatim module syntax; default elision
            // drops the empty re-export declaration entirely.
            if (!_semanticElisionSuppressed)
            {
                return;
            }

            _writer.Write("export ");
            if (openBracePosition >= 0)
            {
                MapSourcePosition(openBracePosition);
            }

            _writer.Write("{}");
            if (closeBracePosition >= 0)
            {
                MapSourcePosition(closeBracePosition + 1);
            }

            _writer.Write(" from ");
            WriteMappedEsmModuleSpecifier(modulePosition, export.ModuleSpecifier);
            EmitImportAttributesSyntax(export.ImportAttributes);
            _writer.Write(';');
            ExitNode(export);
            _writer.WriteLine();
            _emittedEsmModuleIndicator = true;
            return;
        }

        var valueExports = export.NamedExports.Where(specifier => ShouldEmitExportSpecifier(export, specifier)).ToArray();
        if (valueExports.Length == 0)
        {
            if (_semanticElisionSuppressed && export.ModuleSpecifier is not null)
            {
                _writer.Write("export ");
                if (openBracePosition >= 0)
                {
                    MapSourcePosition(openBracePosition);
                }

                _writer.Write("{}");
                if (closeBracePosition >= 0)
                {
                    MapSourcePosition(closeBracePosition + 1);
                }

                _writer.Write(" from ");
                WriteMappedEsmModuleSpecifier(modulePosition, export.ModuleSpecifier);
                EmitImportAttributesSyntax(export.ImportAttributes);
                _writer.Write(';');
                ExitNode(export);
                _writer.WriteLine();
                _emittedEsmModuleIndicator = true;
            }

            return;
        }

        _writer.Write("export ");
        if (openBracePosition >= 0)
        {
            MapSourcePosition(openBracePosition);
        }

        _writer.Write("{ ");
        if (openBracePosition >= 0)
        {
            EmitCommentsInRange(export.Source, openBracePosition + 1, valueExports[0].LocalName.Span.Start);
        }

        for (var i = 0; i < valueExports.Length; i++)
        {
            WriteIdentifier(valueExports[i].LocalName);
            if (!valueExports[i].LocalName.Source.SpanEquals(valueExports[i].ExportedName.Span, valueExports[i].LocalName.Span))
            {
                _writer.Write(" as ");
                WriteIdentifier(valueExports[i].ExportedName);
            }

            if (i + 1 < valueExports.Length)
            {
                _writer.Write(',');
                var wroteComment = EmitCommentsInSiblingGap(
                    export.Source,
                    valueExports[i].Span.End,
                    valueExports[i + 1].LocalName.Span.Start);
                if (!wroteComment && !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }
            }
        }

        if (ReferenceEquals(export.NamedExports[^1], valueExports[^1]) &&
            HasTrailingCommaAfterItem(export, valueExports[^1]))
        {
            _writer.Write(',');
        }

        if (closeBracePosition >= 0)
        {
            EmitCommentsInRange(export.Source, valueExports[^1].Span.End, closeBracePosition);
        }

        _writer.Write(_writer.IsAtStartOfLine ? "}" : " }");
        if (closeBracePosition >= 0)
        {
            MapSourcePosition(closeBracePosition + 1);
        }

        if (export.ModuleSpecifier is not null)
        {
            _writer.Write(" from ");
            WriteMappedEsmModuleSpecifier(modulePosition, export.ModuleSpecifier);
        }

        EmitImportAttributesSyntax(export.ImportAttributes);
        _writer.Write(';');
        ExitNode(export);
        _writer.WriteLine();
        _emittedEsmModuleIndicator = true;
    }

    private void EmitImportAttributesSyntax(ImportAttributesSyntax? attributes)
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

    private void WriteIdentifier(SyntaxNode identifier)
    {
        var map = _sourceMap is not null && _sourceFile is not null && identifier.Span.Length > 0;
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

    private void WriteCjsAwareIdentifierExpression(IdentifierExpressionSyntax identifier)
    {
        var replacement = string.Empty;
        if (_cjsPlan?.IsActive == true &&
            !IsCjsShadowed(identifier.Value) &&
            !TryGetNamespaceQualifiedReference(identifier.Value, out _) &&
            _cjsPlan.IdentifierReplacements.TryGetValue(identifier.Value, out var mappedReplacement))
        {
            replacement = mappedReplacement;
        }

        if (replacement != "exports." + identifier.Value)
        {
            WriteIdentifierExpression(identifier);
            return;
        }

        var generatedLine = _writer.CurrentLine;
        var generatedColumn = _writer.NextWriteColumn;
        WriteIdentifierExpression(identifier);
        MapSourcePositionAt(
            generatedLine,
            generatedColumn + "exports.".Length,
            SourceMapRanges.GetStart(identifier));
    }

    private bool TryWriteCjsCallCalleeWithMappings(ExpressionSyntax expression)
    {
        if (_cjsPlan?.IsActive != true ||
            expression is not IdentifierExpressionSyntax identifier ||
            IsCjsShadowed(identifier.Value) ||
            !_cjsPlan.IdentifierReplacements.TryGetValue(identifier.Value, out var replacement) ||
            !replacement.Contains('.'))
        {
            return false;
        }

        _writer.Write("(0, ");
        var generatedLine = _writer.CurrentLine;
        var generatedColumn = _writer.NextWriteColumn;
        EnterNode(identifier);
        _writer.Write(replacement);
        if (replacement == "exports." + identifier.Value)
        {
            MapSourcePositionAt(
                generatedLine,
                generatedColumn + "exports.".Length,
                SourceMapRanges.GetStart(identifier));
        }

        ExitNode(identifier);
        _writer.Write(')');
        return true;
    }

    private void EnterNode(SyntaxNode node)
    {
        if (_sourceMap is not null)
        {
            MapSourcePosition(SourceMapRanges.GetStart(node));
        }
    }

    private void ExitNode(SyntaxNode node)
    {
        if (_sourceMap is not null)
        {
            MapSourcePosition(SourceMapRanges.GetEnd(node));
        }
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

    private void MapSourcePositionAt(int generatedLine, int generatedColumn, int position)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var linePosition = _sourceFile.Source.GetLinePosition(position);
        _sourceMap.AddMapping(
            generatedLine,
            generatedColumn,
            _sourceIndex,
            linePosition.Line,
            linePosition.Character);
    }

    private void MapDeferredSourcePositionAt(int generatedLine, int generatedColumn, int position)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var linePosition = _sourceFile.Source.GetLinePosition(position);
        _sourceMap.AddDeferredMapping(
            generatedLine,
            generatedColumn,
            _sourceIndex,
            linePosition.Line,
            linePosition.Character);
    }

    private void MapDeferredSourcePosition(int generatedLine, int generatedColumn, int position)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var linePosition = _sourceFile.Source.GetLinePosition(position);
        _sourceMap.AddDeferredMapping(
            generatedLine,
            generatedColumn,
            _sourceIndex,
            linePosition.Line,
            linePosition.Character);
    }

    private void WriteCloseBraceToken(BlockSyntax block)
    {
        var closeBracePosition = FindCloseBracePosition(block);
        MapSourcePosition(closeBracePosition);
        _writer.Write('}');
        MapSourcePosition(closeBracePosition + 1);
    }

    private static int FindCloseBracePosition(BlockSyntax block)
    {
        var bytes = block.Source.Bytes;
        var start = Math.Clamp(block.Span.Start, 0, bytes.Length);
        var end = Math.Clamp(block.Span.End, start, bytes.Length);
        for (var position = end - 1; position >= start; position--)
        {
            if (bytes[position] == (byte)'}')
            {
                return position;
            }
        }

        return end;
    }

    private static bool HasBlockComments(BlockSyntax block)
    {
        var bytes = block.Source.Bytes;
        var position = Math.Clamp(block.Span.Start + 1, 0, bytes.Length);
        var end = FindCloseBracePosition(block);
        while (position + 1 < end)
        {
            if (bytes[position] == (byte)'/' && bytes[position + 1] is (byte)'/' or (byte)'*')
            {
                return true;
            }

            position++;
        }

        return false;
    }

    private void EmitBlockComments(BlockSyntax block)
    {
        if (!_sourceMayHaveComments)
        {
            return;
        }

        var bytes = block.Source.Bytes;
        var start = Math.Clamp(block.Span.Start + 1, 0, bytes.Length);
        var end = FindCloseBracePosition(block);
        foreach (var comment in ScanCommentsInRange(block.Source, start, end))
        {
            if (!WriteSourceComment(block.Source, comment))
            {
                continue;
            }

            _writer.WriteLine();
        }
    }

    private void WriteTrailingLineComment(SyntaxNode statement, bool skipSemicolon = false)
    {
        if (_options.RemoveComments || !_sourceMayHaveComments)
        {
            return;
        }

        while (statement is LabeledStatementSyntax labeled)
        {
            statement = labeled.Statement;
        }

        var bytes = statement.Source.Bytes;
        var position = statement.Span.End;
        while (position < bytes.Length && bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        if (skipSemicolon && position < bytes.Length && bytes[position] == (byte)';')
        {
            position++;
            while (position < bytes.Length && bytes[position] is (byte)' ' or (byte)'\t')
            {
                position++;
            }
        }

        if (position + 1 >= bytes.Length || bytes[position] != '/' || bytes[position + 1] != '/')
        {
            return;
        }

        if (_emittedLeadingComments.Contains(position))
        {
            return;
        }

        _emittedLeadingComments.Add(position);

        var end = position + 2;
        while (end < bytes.Length && bytes[end] is not (byte)'\r' and not (byte)'\n')
        {
            end++;
        }

        var comment = statement.Source.ToString(position, end - position);
        if (_sourceMap is not null && _sourceFile is not null)
        {
            var generated = _writer.ToString();
            int generatedLine;
            int previousLineLength;
            if (generated.Length > 0 && generated[^1] == '\n')
            {
                generatedLine = _writer.CurrentLine - 1;
                var lineEnd = generated.Length - 1;
                var lineStart = lineEnd > 0 ? generated.LastIndexOf('\n', lineEnd - 1) + 1 : 0;
                previousLineLength = lineEnd - lineStart;
            }
            else
            {
                generatedLine = _writer.CurrentLine;
                previousLineLength = _writer.NextWriteColumn;
            }

            var commentStartColumn = previousLineLength + 1;
            MapDeferredSourcePosition(generatedLine, commentStartColumn, position);
            MapDeferredSourcePosition(generatedLine, commentStartColumn + comment.Length, end);
        }

        _writer.AppendBeforeTrailingNewLine(" " + comment);
    }

    private void WriteLeadingLineComments(SyntaxNode node, bool referenceDirectivesOnly = false)
    {
        if (_options.RemoveComments || !_sourceMayHaveComments)
        {
            return;
        }

        var bytes = node.Source.Bytes;
        var cursor = Math.Clamp(node.Span.Start, 0, bytes.Length);
        List<(int Start, int End)>? comments = null;
        while (cursor > 0)
        {
            var probe = cursor;
            while (probe > 0 && bytes[probe - 1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                probe--;
            }

            if (probe == 0)
            {
                break;
            }

            cursor = probe;
            if (probe >= 2 && bytes[probe - 2] == (byte)'*' && bytes[probe - 1] == (byte)'/')
            {
                if (referenceDirectivesOnly)
                {
                    break;
                }

                var blockStart = -1;
                if (!TryFindBlockCommentStart(node.Source, probe, out blockStart))
                {
                    var search = probe - 2;
                    while (search >= 2 && !(bytes[search - 2] == (byte)'/' && bytes[search - 1] == (byte)'*'))
                    {
                        search--;
                    }

                    if (search >= 2)
                    {
                        blockStart = search - 2;
                    }
                }

                if (blockStart >= 0 && IsBlockCommentStartOutsideLineComment(bytes, blockStart))
                {
                    if (!_emittedLeadingComments.Add(blockStart))
                    {
                        break;
                    }

                    (comments ??= []).Add((blockStart, probe));
                    cursor = blockStart;
                    continue;
                }
            }

            var lineStart = cursor;
            while (lineStart > 0 && bytes[lineStart - 1] != (byte)'\n')
            {
                lineStart--;
            }

            var start = lineStart;
            while (start < cursor && bytes[start] is (byte)' ' or (byte)'\t' or (byte)'\r')
            {
                start++;
            }

            if (cursor - start < 2 || bytes[start] != (byte)'/' || bytes[start + 1] != (byte)'/')
            {
                break;
            }

            if (referenceDirectivesOnly && !IsTripleSlashDirective(bytes, start, cursor))
            {
                break;
            }

            if (!_emittedLeadingComments.Add(start))
            {
                break;
            }

            var commentEnd = cursor;
            while (commentEnd < bytes.Length && bytes[commentEnd] is not (byte)'\r' and not (byte)'\n')
            {
                commentEnd++;
            }

            (comments ??= []).Add((start, commentEnd));
            cursor = lineStart;
        }

        if (comments is null)
        {
            return;
        }

        for (var i = comments.Count - 1; i >= 0; i--)
        {
            var (commentStart, commentEnd) = comments[i];
            MapSourcePosition(commentStart);
            if (commentStart + 1 < bytes.Length && bytes[commentStart + 1] == (byte)'/')
            {
                _writer.Write(node.Source.ToString(commentStart, commentEnd - commentStart)
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n'));
            }
            else
            {
                WriteMultilineBlockComment(node.Source, commentStart, commentEnd);
            }

            MapSourcePosition(commentEnd);
            _writer.WriteLine();
        }
    }

    private static bool IsBlockCommentStartOutsideLineComment(ReadOnlySpan<byte> bytes, int blockStart)
    {
        var lineStart = blockStart;
        while (lineStart > 0 && bytes[lineStart - 1] is not (byte)'\r' and not (byte)'\n')
        {
            lineStart--;
        }

        while (lineStart < blockStart && bytes[lineStart] is (byte)' ' or (byte)'\t')
        {
            lineStart++;
        }

        // `// /** ... */` is a single line comment whose text happens to end in `*/`.
        return !(lineStart + 1 < blockStart && bytes[lineStart] == (byte)'/' && bytes[lineStart + 1] == (byte)'/');
    }

    private static bool IsTripleSlashDirective(ReadOnlySpan<byte> bytes, int start, int end)
    {
        if (start + 3 >= end || bytes[start] != (byte)'/' || bytes[start + 1] != (byte)'/' || bytes[start + 2] != (byte)'/')
        {
            return false;
        }

        var position = start + 3;
        while (position < end && bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        return position < end && bytes[position] == (byte)'<';
    }
}

public sealed record JavaScriptEmitResult(string JavaScript, string SourceMap, string SourceMapFileName);
