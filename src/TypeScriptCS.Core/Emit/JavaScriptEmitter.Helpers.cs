using System.Buffers;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

internal enum EmitHelperKind
{
    CreateBinding,
    SetModuleDefault,
    ImportStar,
    ExportStar,
    ImportDefault,
    RunInitializers,
    EsDecorate,
    PropKey,
    SetFunctionName,
    Decorate,
    Metadata,
    Param,
    ClassPrivateFieldGet,
    ClassPrivateFieldSet,
    ClassPrivateFieldIn,
    AddDisposableResource,
    DisposeResources,
    Awaiter,
    Rest,
}

public sealed partial class JavaScriptEmitter
{
    private readonly record struct PreAnalyzeFeatures(
        bool HasClassSyntax,
        bool HasDecoratorSyntax,
        bool HasJsxSyntax,
        bool HasUsingSyntax,
        bool HasAsyncSyntax,
        bool HasImportSyntax,
        bool HasOptionalChainSyntax,
        bool HasNullishCoalescingSyntax,
        bool HasLogicalAssignmentSyntax,
        bool HasNamespaceDeclaration,
        bool NeedsReservedIdentifiers,
        bool HasCommentSyntax,
        bool HasEnumSyntax);

    private static readonly List<EmitHelperKind> EmptyRequestedHelpers = [];
    private List<EmitHelperKind>? _requestedHelpersStorage;
    private ulong _requestedHelperMask;
    private bool _usesExternalHelpers;
    private string? _externalHelpersModuleName;
    private Dictionary<string, string>? _esmHelperReferences;
    private HashSet<string>? _reservedLiteralValues;

    private void RequestHelper(EmitHelperKind helper)
    {
        var bit = 1UL << (int)helper;
        if ((_requestedHelperMask & bit) == 0)
        {
            _requestedHelperMask |= bit;
            (_requestedHelpersStorage ??= []).Add(helper);
        }
    }

    // Mirrors createExternalHelpersImportDeclarationIfNeeded and emitIdentifierReference in the
    // pinned typescript-go oracle: unscoped helpers are imported from "tslib" for external
    // modules and referenced through the CommonJS module temp or an ESM named import.
    private string GetHelperReference(EmitHelperKind helper)
    {
        var importName = EmitHelperTexts.GetImportName(helper);
        if (!_usesExternalHelpers)
        {
            return importName;
        }

        if (_isCommonJs)
        {
            var moduleName = _externalHelpersModuleName
                ?? throw new InvalidOperationException("External helpers module name was not allocated.");
            return moduleName + "." + importName;
        }

        return _esmHelperReferences is not null &&
               _esmHelperReferences.TryGetValue(importName, out var reference)
            ? reference
            : importName;
    }

    private void WriteHelperReference(EmitHelperKind helper) => _writer.Write(GetHelperReference(helper));

    private void FinalizeExternalHelpers(SourceFileSyntax sourceFile)
    {
        _usesExternalHelpers = _options.ImportHelpers &&
            sourceFile.IsExternalModule &&
            (_requestedHelpersStorage is { Count: > 0 } || _needsAwaiterHelper);
        if (!_usesExternalHelpers)
        {
            return;
        }

        if (_isCommonJs)
        {
            _externalHelpersModuleName ??= AllocateFileLevelSuffixedName("tslib");
            return;
        }

        var importNames = new SortedSet<string>(StringComparer.Ordinal);
        if (_requestedHelpersStorage is { } requestedHelpers)
        {
            foreach (var helper in requestedHelpers)
            {
                var importName = EmitHelperTexts.GetImportName(helper);
                if (importName.Length > 0)
                {
                    importNames.Add(importName);
                }
            }
        }

        if (_needsAwaiterHelper)
        {
            importNames.Add(EmitHelperTexts.GetImportName(EmitHelperKind.Awaiter));
        }

        _esmHelperReferences = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var importName in importNames)
        {
            if (IsFileLevelNameAvailable(importName))
            {
                _reservedIdentifiers.Add(importName);
                _esmHelperReferences[importName] = importName;
            }
            else
            {
                _esmHelperReferences[importName] = AllocateFileLevelSuffixedName(importName);
            }
        }
    }

    private void PrepareCommonJsExternalHelpersModuleName(
        SourceFileSyntax sourceFile,
        HashSet<string> usedImportNames,
        bool allowUnusedImportElision)
    {
        if (!_options.ImportHelpers ||
            !sourceFile.IsExternalModule ||
            _externalHelpersModuleName is not null ||
            !WillRequestCommonJsModuleHelper(sourceFile, usedImportNames, allowUnusedImportElision))
        {
            return;
        }

        _externalHelpersModuleName = AllocateFileLevelSuffixedName("tslib");
    }

    // Pre-scan the CommonJS module transform so the tslib temp is allocated before user import
    // temps, matching statement-order name generation in the printer (for example, tslib_1 for
    // helpers and tslib_2 for a user import from "tslib").
    private bool WillRequestCommonJsModuleHelper(
        SourceFileSyntax sourceFile,
        HashSet<string> usedImportNames,
        bool allowUnusedImportElision)
    {
        if (_requestedHelpersStorage is { Count: > 0 } || _needsAwaiterHelper)
        {
            return true;
        }

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportDeclarationSyntax import when !IsTypeOnlyImport(import):
                    var namedValues = import.NamedImports.Where(static specifier => !specifier.IsTypeOnly).ToArray();
                    var hasDefault = import.DefaultImport is not null;
                    var hasNamespace = import.NamespaceImport is not null;
                    if (!hasDefault && !hasNamespace && namedValues.Length == 0)
                    {
                        break;
                    }

                    var localNames = new List<string>(1 + namedValues.Length);
                    if (import.DefaultImport is not null) localNames.Add(import.DefaultImport.Value);
                    if (import.NamespaceImport is not null) localNames.Add(import.NamespaceImport.Value);
                    localNames.AddRange(namedValues.Select(static specifier => specifier.LocalName.Value));
                    if (allowUnusedImportElision && !localNames.Any(usedImportNames.Contains))
                    {
                        break;
                    }

                    var defaultReferenceCount = namedValues.Count(static specifier => IsDefaultModuleExportName(specifier.ImportedName));
                    var needsStar = hasNamespace ||
                        (hasDefault && namedValues.Length > 0) ||
                        (defaultReferenceCount > 0 && defaultReferenceCount != namedValues.Length);
                    var needsDefault = !needsStar && (hasDefault || defaultReferenceCount > 0);
                    if (needsStar || needsDefault)
                    {
                        return true;
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration
                    when !exportDeclaration.IsTypeOnly && exportDeclaration.ModuleSpecifier is not null:
                    if (exportDeclaration.NamespaceExport is not null ||
                        exportDeclaration.NamedExports.Count == 0 ||
                        exportDeclaration.NamedExports.Any(static specifier =>
                            !specifier.IsTypeOnly && IsDefaultModuleExportName(specifier.LocalName)))
                    {
                        return true;
                    }

                    break;
            }
        }

        var scan = new LegacyTransformScan();
        scan.VisitStatements(sourceFile.Statements);
        return scan.NeedsDynamicImport || (ShouldDownlevelAsyncFunctions && scan.NeedsAwaiter);
    }

    // Mirrors makeUniqueName(baseName, optimistic: false) in the pinned name generator: always
    // start at baseName_1 and advance past identifiers or literal values present in the file.
    private string AllocateFileLevelSuffixedName(string baseName)
    {
        var suffix = 1;
        while (true)
        {
            var candidate = baseName + "_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (IsFileLevelNameAvailable(candidate))
            {
                _reservedIdentifiers.Add(candidate);
                return candidate;
            }
        }
    }

    private bool IsFileLevelNameAvailable(string name)
    {
        if (_reservedIdentifiersStorage?.Contains(name) == true)
        {
            return false;
        }

        if (_sourceFile is null)
        {
            return true;
        }

        _reservedLiteralValues ??= CollectReservedLiteralValues(_sourceFile);
        return !_reservedLiteralValues.Contains(name);
    }

    private static HashSet<string> CollectReservedLiteralValues(SourceFileSyntax sourceFile)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        var scanner = new Scanner(sourceFile.Source, new DiagnosticBag());
        var bytes = sourceFile.Source.Bytes;
        scanner.NextToken();
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            var token = scanner.Token;
            if (token.Span.Length > 0 && token.Span.Start >= 0 && token.Span.End <= bytes.Length)
            {
                if (token.Kind == SyntaxKind.StringLiteral)
                {
                    var decoded = JsStringLiteralDecoder.DecodeQuoted(bytes.Slice(token.Span.Start, token.Span.Length));
                    if (decoded.IsValid)
                    {
                        values.Add(decoded.Value);
                    }
                }
                else if (token.Kind == SyntaxKind.NoSubstitutionTemplateLiteral)
                {
                    var decoded = JsStringLiteralDecoder.DecodeTemplate(bytes.Slice(token.Span.Start, token.Span.Length));
                    if (decoded.IsValid)
                    {
                        values.Add(decoded.Value);
                    }
                }
            }

            scanner.NextToken();
        }

        return values;
    }

    private void EmitExternalHelpersRequireIfNeeded()
    {
        if (!_usesExternalHelpers || !_isCommonJs || _externalHelpersModuleName is null)
        {
            return;
        }

        _writer.Write("const ");
        _writer.Write(_externalHelpersModuleName);
        _writer.WriteLine(" = require(\"tslib\");");
    }

    private void EmitExternalHelpersImportIfNeeded()
    {
        if (!_usesExternalHelpers || _isCommonJs || _esmHelperReferences is null || _esmHelperReferences.Count == 0)
        {
            return;
        }

        var importNames = _esmHelperReferences.Keys
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        _writer.Write("import { ");
        for (var i = 0; i < importNames.Length; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var importName = importNames[i];
            var reference = _esmHelperReferences[importName];
            _writer.Write(importName);
            if (!string.Equals(reference, importName, StringComparison.Ordinal))
            {
                _writer.Write(" as ");
                _writer.Write(reference);
            }
        }

        _writer.WriteLine(" } from \"tslib\";");
    }

    private void PreAnalyzeSourceFile(SourceFileSyntax sourceFile)
    {
        var resetState = _hasPreparedSource;
        _hasPreparedSource = true;
        if (resetState)
        {
            _requestedHelpersStorage?.Clear();
            _emittedLeadingCommentsStorage?.Clear();
            _emittedNamespaceDeclarationsStorage?.Clear();
            _enumDeclarationPlansStorage?.Clear();
        }

        _requestedHelperMask = 0;
        _usesExternalHelpers = false;
        _externalHelpersModuleName = null;
        _esmHelperReferences = null;
        _valueImportUsageNames = null;
        _reservedLiteralValues = null;
        _sourceFile = sourceFile;

        var features = ScanPreAnalyzeFeatures(sourceFile);
        _sourceMayHaveComments = features.HasCommentSyntax && !_options.RemoveComments;
        _hasEnumSyntax = features.HasEnumSyntax;
        _hasNamespaceOrEnumSyntax = features.HasNamespaceDeclaration || features.HasEnumSyntax;
        if (_hasEnumSyntax)
        {
            PrepareEnumConstInitializers(sourceFile.Statements);
        }
        else
        {
            _enumConstInitializersStorage?.Clear();
        }
        features = PrepareObjectRestFeatures(sourceFile, features);
        if (features.HasNamespaceDeclaration)
        {
            PrepareNamespaceFeatures(sourceFile);
        }
        else if (resetState)
        {
            ResetNamespaceFeatures();
        }

        PrepareClassFeatures(sourceFile, features, resetState);
        if (features.HasDecoratorSyntax)
        {
            PrepareDecoratorFeatures(sourceFile);
        }
        else
        {
            ResetDecoratorFeatures();
        }

        if (features.HasJsxSyntax)
        {
            PrepareJsxFeatures(sourceFile);
        }
        else
        {
            ResetJsxFeaturesWithoutJsx();
        }

        if (features.HasUsingSyntax)
        {
            PrepareUsingFeatures(sourceFile);
        }
        else if (resetState)
        {
            ResetUsingFeatures();
        }

        if (_objectRestTransformActive)
        {
            PrepareObjectRestExportedVariables(sourceFile);
        }

        PrepareCommonJsModule(sourceFile);
        if ((features.HasAsyncSyntax && ShouldDownlevelAsyncFunctions) ||
            (features.HasImportSyntax && _isCommonJs))
        {
            PrepareLegacyTransforms(sourceFile);
        }
        else
        {
            _legacyFunctionBodyDepth = 0;
        }

        PrepareOptionalChainNullish(sourceFile, features);

        if (!IsTargetAtLeast(2021) && features.HasLogicalAssignmentSyntax)
        {
            PrepareLogicalAssignments(sourceFile);
        }
        else if (!IsTargetAtLeast(2021) && resetState)
        {
            ResetLogicalAssignmentFeatures();
        }

        FinalizeExternalHelpers(sourceFile);
    }

    private PreAnalyzeFeatures ScanPreAnalyzeFeatures(SourceFileSyntax sourceFile)
    {
        // These are deliberately byte-level prefilters. False positives merely run the
        // existing feature analysis; valid keywords and punctuators use raw ASCII bytes,
        // so skipping a scan cannot miss the corresponding syntax.
        var bytes = sourceFile.Source.Bytes;
        var hasClass = ContainsAsciiWord(bytes, "class"u8);
        var hasDecorator = false;
        var hasJsx = false;
        var hasUsing = !_isTargetEsNext && ContainsAsciiWord(bytes, "using"u8);
        var hasAsync = ShouldDownlevelAsyncFunctions && ContainsAsciiWord(bytes, "async"u8);
        var hasImport = _isCommonJs && ContainsAsciiWord(bytes, "import"u8);
        var hasOptionalChain = false;
        var hasNullishCoalescing = false;
        var hasLogicalAssignment = false;
        var mayHaveNamespace = ContainsAsciiWord(bytes, "namespace"u8) || ContainsAsciiWord(bytes, "module"u8);
        var hasCommentSyntax = false;
        var hasEnum = ContainsAsciiWord(bytes, "enum"u8);

        var index = 0;
        while (index < bytes.Length)
        {
            var relative = bytes[index..].IndexOfAny(PreAnalyzeSymbolTriggerBytes);
            if (relative < 0)
            {
                break;
            }

            index += relative;
            switch (bytes[index])
            {
                case (byte)'@':
                    hasDecorator = true;
                    break;
                case (byte)'<':
                    hasJsx = true;
                    break;
                case (byte)'?':
                    if (index + 1 < bytes.Length && bytes[index + 1] == (byte)'.')
                    {
                        hasOptionalChain = true;
                    }

                    if (index + 1 < bytes.Length && bytes[index + 1] == (byte)'?')
                    {
                        hasNullishCoalescing = true;
                    }

                    if (index + 2 < bytes.Length &&
                        bytes[index + 1] == (byte)'?' &&
                        bytes[index + 2] == (byte)'=')
                    {
                        hasLogicalAssignment = true;
                    }

                    break;
                case (byte)'&':
                    if (index + 2 < bytes.Length &&
                        bytes[index + 1] == (byte)'&' &&
                        bytes[index + 2] == (byte)'=')
                    {
                        hasLogicalAssignment = true;
                    }

                    break;
                case (byte)'|':
                    if (index + 2 < bytes.Length &&
                        bytes[index + 1] == (byte)'|' &&
                        bytes[index + 2] == (byte)'=')
                    {
                        hasLogicalAssignment = true;
                    }

                    break;
                case (byte)'/':
                    if (index + 1 < bytes.Length && bytes[index + 1] is (byte)'/' or (byte)'*')
                    {
                        hasCommentSyntax = true;
                    }

                    break;
            }

            index++;
        }

        var hasNamespace = mayHaveNamespace && HasTopLevelModuleDeclaration(sourceFile);
        var needsReservedIdentifiers =
            hasClass ||
            hasDecorator ||
            (_options.ImportHelpers && sourceFile.IsExternalModule) ||
            hasUsing && !_isTargetEsNext ||
            _isCommonJs && sourceFile.IsExternalModule ||
            hasOptionalChain && !IsTargetAtLeast(2020) ||
            hasNullishCoalescing && !IsTargetAtLeast(2020) ||
            hasLogicalAssignment && !IsTargetAtLeast(2021) ||
            hasAsync && ShouldDownlevelAsyncFunctions;
        return new PreAnalyzeFeatures(
            hasClass,
            hasDecorator,
            hasJsx,
            hasUsing,
            hasAsync,
            hasImport,
            hasOptionalChain,
            hasNullishCoalescing,
            hasLogicalAssignment,
            hasNamespace,
            needsReservedIdentifiers,
            hasCommentSyntax,
            hasEnum);
    }

    private static readonly SearchValues<byte> PreAnalyzeSymbolTriggerBytes =
        SearchValues.Create("@<?&|/"u8);

    private static bool ContainsAsciiWord(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> word)
    {
        var searchStart = 0;
        var lastStart = bytes.Length - word.Length;
        while (searchStart <= lastStart)
        {
            var relative = bytes[searchStart..].IndexOf(word);
            if (relative < 0)
            {
                return false;
            }

            var index = searchStart + relative;
            var after = index + word.Length;
            if ((index == 0 || !IsAsciiIdentifierPart(bytes[index - 1])) &&
                (after == bytes.Length || !IsAsciiIdentifierPart(bytes[after])))
            {
                return true;
            }

            searchStart = index + 1;
        }

        return false;
    }

    private static bool IsAsciiIdentifierPart(byte value) =>
        value is >= (byte)'a' and <= (byte)'z' or
            >= (byte)'A' and <= (byte)'Z' or
            >= (byte)'0' and <= (byte)'9' or
            (byte)'_' or (byte)'$';

    private static bool HasTopLevelModuleDeclaration(SourceFileSyntax sourceFile)
    {
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is ModuleDeclarationSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private void ResetNamespaceFeatures()
    {
        _namespaceBlocksStorage?.Clear();
        _namespaceSymbolsStorage?.Clear();
        _namespaceScopesStorage?.Clear();
        _namespaceShadowScopesStorage?.Clear();
        _reservedGeneratedNamespaceNamesStorage?.Clear();
        _topLevelValueNamesStorage?.Clear();
        _namespaceFunctionBodyDepth = 0;
    }

    private void ResetDecoratorFeatures()
    {
        _legacyDecorators = _options.ExperimentalDecorators;
        _standardDecoratorsTransform = !_legacyDecorators &&
            !(_isTargetEsNext && _effectiveUseDefineForClassFields);
        _preserveDecorators = !_legacyDecorators && !_standardDecoratorsTransform;
        _legacyDefaultCounter = 0;
        _standardOuterThisIndex = 0;
    }

    private void ResetJsxFeaturesWithoutJsx()
    {
        _jsxTransformEnabled = false;
        _jsxAutomaticMode = false;
        _jsxDevMode = false;
        _jsxAutoImport = false;
        _jsxUsesJsx = false;
        _jsxUsesJsxs = false;
        _jsxUsesJsxDev = false;
        _jsxUsesFragment = false;
        _jsxUsesCreateElement = false;
        _jsxUsesFileName = false;
        _jsxCjsModuleAutomatic = false;
        _jsxCjsBaseTempName = null;
        _jsxCjsRuntimeTempName = null;
        _jsxFactoryEntity = "React.createElement";
        _jsxFragmentFactoryEntity = "React.Fragment";
        _jsxImportBase = "react";
        _jsxRuntimePath = "react/jsx-runtime";
        _jsxImportGroupOrderStorage?.Clear();

        var mode = _jsxMode;
        _jsxAutomaticMode = mode is "react-jsx" or "react-jsxdev";
        _jsxTransformEnabled = mode is "react" or "react-jsx" or "react-jsxdev";
    }

    private void ResetUsingFeatures()
    {
        _hasUsingTransform = false;
        _hasUsingInSource = false;
    }

    private void ResetLogicalAssignmentFeatures()
    {
        _logicalCaptureTempsStorage?.Clear();
        _logicalAssignmentTempDeclarationsStorage?.Clear();
        _pendingNullishAssignmentsStorage?.Clear();
        _pendingLogicalCapturesStorage?.Clear();
        _pendingLogicalCaptureSetStorage?.Clear();
        _logicalPendingScopesStorage?.Clear();
        _scopedLogicalTempDeclarationsStorage?.Clear();
        _logicalFunctionScope = null;
    }

    private void EmitRequestedHelpers()
    {
        if (_usesExternalHelpers ||
            _options.NoEmitHelpers ||
            (_requestedHelpersStorage is not { Count: > 0 } && !_needsAwaiterHelper))
        {
            return;
        }

        EmitDetachedLeadingFileComments();

        var requestedHelpers = _requestedHelpersStorage ?? EmptyRequestedHelpers;
        var entries = requestedHelpers
            .Select((helper, index) => (helper, index, priority: GetHelperPriority(helper)))
            .ToList();
        if (_needsAwaiterHelper)
        {
            entries.Add((EmitHelperKind.Awaiter, requestedHelpers.Count, GetHelperPriority(EmitHelperKind.Awaiter)));
        }

        var ordered = entries
            .OrderBy(static item => item.priority)
            .ThenBy(static item => item.index);
        foreach (var (helper, _, _) in ordered)
        {
            _writer.WriteLine(helper == EmitHelperKind.Awaiter
                ? AwaiterHelperText
                : EmitHelperTexts.Get(helper));
        }
    }

    // TypeScript prints a detached comment group at the top of a file before
    // the synthesized helper prologue. Comments directly adjacent to the first
    // statement belong to that statement (and are emitted with it, or dropped
    // with an erased declaration), so only groups separated by a blank line are
    // printed here.
    private void EmitDetachedLeadingFileComments()
    {
        if (!_sourceMayHaveComments || _sourceFile is null || _sourceFile.Statements.Count == 0)
        {
            return;
        }

        var source = _sourceFile.Source;
        var bytes = source.Bytes;
        var statementStart = Math.Clamp(_sourceFile.Statements[0].Span.Start, 0, bytes.Length);
        var comments = new List<(int Start, int End)>();
        var position = 0;
        while (position < statementStart)
        {
            while (position < statementStart && bytes[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
            }

            if (position + 1 >= statementStart || bytes[position] != (byte)'/' || bytes[position + 1] is not ((byte)'/' or (byte)'*'))
            {
                return;
            }

            var commentStart = position;
            if (bytes[position + 1] == (byte)'/')
            {
                position += 2;
                while (position < statementStart && bytes[position] is not (byte)'\r' and not (byte)'\n')
                {
                    position++;
                }
            }
            else
            {
                position += 2;
                while (position + 1 < statementStart && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                {
                    position++;
                }

                position = Math.Min(statementStart, position + 2);
            }

            var commentEnd = position;
            comments.Add((commentStart, commentEnd));

            // Count line breaks between this comment and the next content.
            var probe = position;
            var lineBreaks = 0;
            while (probe < statementStart && bytes[probe] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                if (bytes[probe] == (byte)'\n')
                {
                    lineBreaks++;
                }
                else if (bytes[probe] == (byte)'\r' && (probe + 1 >= statementStart || bytes[probe + 1] != (byte)'\n'))
                {
                    lineBreaks++;
                }

                probe++;
            }

            if (lineBreaks >= 2)
            {
                foreach (var (start, end) in comments)
                {
                    if (_emittedLeadingComments.Add(start))
                    {
                        MapSourcePosition(start);
                        _writer.Write(source.ToString(start, end - start)
                            .Replace("\r\n", "\n", StringComparison.Ordinal)
                            .Replace('\r', '\n'));
                        MapSourcePosition(end);
                        _writer.WriteLine();
                    }
                }

                return;
            }

            if (probe == position)
            {
                return;
            }
        }
    }

    // When instance field initializers synthesize a constructor, TypeScript
    // prints a detached comment group from the top of the class body before
    // the constructor's super call and field initializers. Adjacent comments
    // belong to erased members and are dropped with them.
    private void EmitDetachedLeadingClassComments(SyntaxNode classNode)
    {
        if (!_sourceMayHaveComments)
        {
            return;
        }

        IReadOnlyList<ClassElementSyntax>? members = classNode switch
        {
            ClassDeclarationSyntax declaration => declaration.Members,
            ClassExpressionSyntax expression => expression.Members,
            _ => null,
        };
        if (members is not { Count: > 0 })
        {
            return;
        }

        var source = classNode.Source;
        var bytes = source.Bytes;
        var firstMemberStart = Math.Clamp(members[0].Span.Start, 0, bytes.Length);
        var openBrace = FindLastByteOutsideComments(
            source,
            classNode.Span.Start,
            firstMemberStart,
            (byte)'{');
        if (openBrace < 0)
        {
            return;
        }

        var comments = ScanCommentsInRange(source, openBrace + 1, firstMemberStart);
        if (comments.Count == 0)
        {
            return;
        }

        var group = new List<SourceComment>();
        for (var index = 0; index < comments.Count; index++)
        {
            var comment = comments[index];
            group.Add(comment);
            var nextStart = index + 1 < comments.Count
                ? comments[index + 1].Start
                : firstMemberStart;
            if (CountLineBreaks(bytes, comment.End, nextStart) < 2)
            {
                continue;
            }

            foreach (var item in group)
            {
                if (!_emittedLeadingComments.Add(item.Start))
                {
                    continue;
                }

                MapSourcePosition(item.Start);
                if (item.IsLine)
                {
                    _writer.Write(source.ToString(item.Start, item.End - item.Start)
                        .Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Replace('\r', '\n'));
                }
                else
                {
                    WriteMultilineBlockComment(source, item.Start, item.End);
                }

                MapSourcePosition(item.End);
                _writer.WriteLine();
            }

            return;
        }
    }

    private static int CountLineBreaks(ReadOnlySpan<byte> bytes, int start, int end)
    {
        var lineBreaks = 0;
        for (var position = Math.Clamp(start, 0, bytes.Length);
             position < Math.Min(end, bytes.Length);
             position++)
        {
            if (bytes[position] == (byte)'\n')
            {
                lineBreaks++;
            }
            else if (bytes[position] == (byte)'\r' &&
                     (position + 1 >= bytes.Length || bytes[position + 1] != (byte)'\n'))
            {
                lineBreaks++;
            }
        }

        return lineBreaks;
    }

    private static int GetHelperPriority(EmitHelperKind helper) => helper switch
    {
        EmitHelperKind.CreateBinding => 1,
        EmitHelperKind.SetModuleDefault => 1,
        EmitHelperKind.ImportStar => 2,
        EmitHelperKind.ExportStar => 2,
        EmitHelperKind.EsDecorate => 2,
        EmitHelperKind.RunInitializers => 2,
        EmitHelperKind.Decorate => 2,
        EmitHelperKind.Metadata => 3,
        EmitHelperKind.Param => 4,
        EmitHelperKind.Awaiter => 5,
        _ => 100,
    };
}

// Helper bodies mirror the pinned typescript-go printer helper table at
// 89d5d5b2849a0db0957065889ca58536fa6d2e4a (internal/printer/helpers.go).
internal static class EmitHelperTexts
{
    public static string GetImportName(EmitHelperKind helper) => helper switch
    {
        EmitHelperKind.Decorate => "__decorate",
        EmitHelperKind.Metadata => "__metadata",
        EmitHelperKind.Param => "__param",
        EmitHelperKind.AddDisposableResource => "__addDisposableResource",
        EmitHelperKind.DisposeResources => "__disposeResources",
        EmitHelperKind.ClassPrivateFieldGet => "__classPrivateFieldGet",
        EmitHelperKind.ClassPrivateFieldSet => "__classPrivateFieldSet",
        EmitHelperKind.ClassPrivateFieldIn => "__classPrivateFieldIn",
        EmitHelperKind.EsDecorate => "__esDecorate",
        EmitHelperKind.RunInitializers => "__runInitializers",
        EmitHelperKind.PropKey => "__propKey",
        EmitHelperKind.SetFunctionName => "__setFunctionName",
        EmitHelperKind.CreateBinding => "__createBinding",
        EmitHelperKind.SetModuleDefault => "__setModuleDefault",
        EmitHelperKind.ImportStar => "__importStar",
        EmitHelperKind.ImportDefault => "__importDefault",
        EmitHelperKind.ExportStar => "__exportStar",
        EmitHelperKind.Awaiter => "__awaiter",
        EmitHelperKind.Rest => "__rest",
        _ => string.Empty,
    };

    public static string Get(EmitHelperKind helper) => helper switch
    {
        EmitHelperKind.Decorate => Decorate,
        EmitHelperKind.Metadata => Metadata,
        EmitHelperKind.Param => Param,
        EmitHelperKind.AddDisposableResource => AddDisposableResource,
        EmitHelperKind.DisposeResources => DisposeResources,
        EmitHelperKind.ClassPrivateFieldGet => ClassPrivateFieldGet,
        EmitHelperKind.ClassPrivateFieldSet => ClassPrivateFieldSet,
        EmitHelperKind.ClassPrivateFieldIn => ClassPrivateFieldIn,
        EmitHelperKind.EsDecorate => EsDecorate,
        EmitHelperKind.RunInitializers => RunInitializers,
        EmitHelperKind.PropKey => PropKey,
        EmitHelperKind.SetFunctionName => SetFunctionName,
        EmitHelperKind.CreateBinding => CreateBinding,
        EmitHelperKind.SetModuleDefault => SetModuleDefault,
        EmitHelperKind.ImportStar => ImportStar,
        EmitHelperKind.ImportDefault => ImportDefault,
        EmitHelperKind.ExportStar => ExportStar,
        EmitHelperKind.Rest => Rest,
        _ => string.Empty,
    };

    private const string Decorate = "var __decorate = (this && this.__decorate) || function (decorators, target, key, desc) {\n" +
        "    var c = arguments.length, r = c < 3 ? target : desc === null ? desc = Object.getOwnPropertyDescriptor(target, key) : desc, d;\n" +
        "    if (typeof Reflect === \"object\" && typeof Reflect.decorate === \"function\") r = Reflect.decorate(decorators, target, key, desc);\n" +
        "    else for (var i = decorators.length - 1; i >= 0; i--) if (d = decorators[i]) r = (c < 3 ? d(r) : c > 3 ? d(target, key, r) : d(target, key)) || r;\n" +
        "    return c > 3 && r && Object.defineProperty(target, key, r), r;\n" +
        "};";

    private const string Metadata = "var __metadata = (this && this.__metadata) || function (k, v) {\n" +
        "    if (typeof Reflect === \"object\" && typeof Reflect.metadata === \"function\") return Reflect.metadata(k, v);\n" +
        "};";

    private const string Param = "var __param = (this && this.__param) || function (paramIndex, decorator) {\n" +
        "    return function (target, key) { decorator(target, key, paramIndex); }\n" +
        "};";

    private const string AddDisposableResource = "var __addDisposableResource = (this && this.__addDisposableResource) || function (env, value, async) {\n" +
        "    if (value !== null && value !== void 0) {\n" +
        "        if (typeof value !== \"object\" && typeof value !== \"function\") throw new TypeError(\"Object expected.\");\n" +
        "        var dispose, inner;\n" +
        "        if (async) {\n" +
        "            if (!Symbol.asyncDispose) throw new TypeError(\"Symbol.asyncDispose is not defined.\");\n" +
        "            dispose = value[Symbol.asyncDispose];\n" +
        "        }\n" +
        "        if (dispose === void 0) {\n" +
        "            if (!Symbol.dispose) throw new TypeError(\"Symbol.dispose is not defined.\");\n" +
        "            dispose = value[Symbol.dispose];\n" +
        "            if (async) inner = dispose;\n" +
        "        }\n" +
        "        if (typeof dispose !== \"function\") throw new TypeError(\"Object not disposable.\");\n" +
        "        if (inner) dispose = function() { try { inner.call(this); } catch (e) { return Promise.reject(e); } };\n" +
        "        env.stack.push({ value: value, dispose: dispose, async: async });\n" +
        "    }\n" +
        "    else if (async) {\n" +
        "        env.stack.push({ async: true });\n" +
        "    }\n" +
        "    return value;\n" +
        "};";

    private const string DisposeResources = "var __disposeResources = (this && this.__disposeResources) || (function (SuppressedError) {\n" +
        "    return function (env) {\n" +
        "        function fail(e) {\n" +
        "            env.error = env.hasError ? new SuppressedError(e, env.error, \"An error was suppressed during disposal.\") : e;\n" +
        "            env.hasError = true;\n" +
        "        }\n" +
        "        var r, s = 0;\n" +
        "        function next() {\n" +
        "            while (r = env.stack.pop()) {\n" +
        "                try {\n" +
        "                    if (!r.async && s === 1) return s = 0, env.stack.push(r), Promise.resolve().then(next);\n" +
        "                    if (r.dispose) {\n" +
        "                        var result = r.dispose.call(r.value);\n" +
        "                        if (r.async) return s |= 2, Promise.resolve(result).then(next, function(e) { fail(e); return next(); });\n" +
        "                    }\n" +
        "                    else s |= 1;\n" +
        "                }\n" +
        "                catch (e) {\n" +
        "                    fail(e);\n" +
        "                }\n" +
        "            }\n" +
        "            if (s === 1) return env.hasError ? Promise.reject(env.error) : Promise.resolve();\n" +
        "            if (env.hasError) throw env.error;\n" +
        "        }\n" +
        "        return next();\n" +
        "    };\n" +
        "})(typeof SuppressedError === \"function\" ? SuppressedError : function (error, suppressed, message) {\n" +
        "    var e = new Error(message);\n" +
        "    return e.name = \"SuppressedError\", e.error = error, e.suppressed = suppressed, e;\n" +
        "});";

    private const string ClassPrivateFieldGet = "var __classPrivateFieldGet = (this && this.__classPrivateFieldGet) || function (receiver, state, kind, f) {\n" +
        "    if (kind === \"a\" && !f) throw new TypeError(\"Private accessor was defined without a getter\");\n" +
        "    if (typeof state === \"function\" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError(\"Cannot read private member from an object whose class did not declare it\");\n" +
        "    return kind === \"m\" ? f : kind === \"a\" ? f.call(receiver) : f ? f.value : state.get(receiver);\n" +
        "};";

    private const string ClassPrivateFieldSet = "var __classPrivateFieldSet = (this && this.__classPrivateFieldSet) || function (receiver, state, value, kind, f) {\n" +
        "    if (kind === \"m\") throw new TypeError(\"Private method is not writable\");\n" +
        "    if (kind === \"a\" && !f) throw new TypeError(\"Private accessor was defined without a setter\");\n" +
        "    if (typeof state === \"function\" ? receiver !== state || !f : !state.has(receiver)) throw new TypeError(\"Cannot write private member to an object whose class did not declare it\");\n" +
        "    return (kind === \"a\" ? f.call(receiver, value) : f ? f.value = value : state.set(receiver, value)), value;\n" +
        "};";

    private const string ClassPrivateFieldIn = "var __classPrivateFieldIn = (this && this.__classPrivateFieldIn) || function(state, receiver) {\n" +
        "    if (receiver === null || (typeof receiver !== \"object\" && typeof receiver !== \"function\")) throw new TypeError(\"Cannot use 'in' operator on non-object\");\n" +
        "    return typeof state === \"function\" ? receiver === state : state.has(receiver);\n" +
        "};";

    private const string EsDecorate = "var __esDecorate = (this && this.__esDecorate) || function (ctor, descriptorIn, decorators, contextIn, initializers, extraInitializers) {\n" +
        "    function accept(f) { if (f !== void 0 && typeof f !== \"function\") throw new TypeError(\"Function expected\"); return f; }\n" +
        "    var kind = contextIn.kind, key = kind === \"getter\" ? \"get\" : kind === \"setter\" ? \"set\" : \"value\";\n" +
        "    var target = !descriptorIn && ctor ? contextIn[\"static\"] ? ctor : ctor.prototype : null;\n" +
        "    var descriptor = descriptorIn || (target ? Object.getOwnPropertyDescriptor(target, contextIn.name) : {});\n" +
        "    var _, done = false;\n" +
        "    for (var i = decorators.length - 1; i >= 0; i--) {\n" +
        "        var context = {};\n" +
        "        for (var p in contextIn) context[p] = p === \"access\" ? {} : contextIn[p];\n" +
        "        for (var p in contextIn.access) context.access[p] = contextIn.access[p];\n" +
        "        context.addInitializer = function (f) { if (done) throw new TypeError(\"Cannot add initializers after decoration has completed\"); extraInitializers.push(accept(f || null)); };\n" +
        "        var result = (0, decorators[i])(kind === \"accessor\" ? { get: descriptor.get, set: descriptor.set } : descriptor[key], context);\n" +
        "        if (kind === \"accessor\") {\n" +
        "            if (result === void 0) continue;\n" +
        "            if (result === null || typeof result !== \"object\") throw new TypeError(\"Object expected\");\n" +
        "            if (_ = accept(result.get)) descriptor.get = _;\n" +
        "            if (_ = accept(result.set)) descriptor.set = _;\n" +
        "            if (_ = accept(result.init)) initializers.unshift(_);\n" +
        "        }\n" +
        "        else if (_ = accept(result)) {\n" +
        "            if (kind === \"field\") initializers.unshift(_);\n" +
        "            else descriptor[key] = _;\n" +
        "        }\n" +
        "    }\n" +
        "    if (target) Object.defineProperty(target, contextIn.name, descriptor);\n" +
        "    done = true;\n" +
        "};";

    private const string RunInitializers = "var __runInitializers = (this && this.__runInitializers) || function (thisArg, initializers, value) {\n" +
        "    var useValue = arguments.length > 2;\n" +
        "    for (var i = 0; i < initializers.length; i++) {\n" +
        "        value = useValue ? initializers[i].call(thisArg, value) : initializers[i].call(thisArg);\n" +
        "    }\n" +
        "    return useValue ? value : void 0;\n" +
        "};";

    private const string PropKey = "var __propKey = (this && this.__propKey) || function (x) {\n" +
        "    return typeof x === \"symbol\" ? x : \"\".concat(x);\n" +
        "};";

    private const string SetFunctionName = "var __setFunctionName = (this && this.__setFunctionName) || function (f, name, prefix) {\n" +
        "    if (typeof name === \"symbol\") name = name.description ? \"[\".concat(name.description, \"]\") : \"\";\n" +
        "    return Object.defineProperty(f, \"name\", { configurable: true, value: prefix ? \"\".concat(prefix, \" \", name) : name });\n" +
        "};";

    private const string CreateBinding = "var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {\n" +
        "    if (k2 === undefined) k2 = k;\n" +
        "    var desc = Object.getOwnPropertyDescriptor(m, k);\n" +
        "    if (!desc || (\"get\" in desc ? !m.__esModule : desc.writable || desc.configurable)) {\n" +
        "      desc = { enumerable: true, get: function() { return m[k]; } };\n" +
        "    }\n" +
        "    Object.defineProperty(o, k2, desc);\n" +
        "}) : (function(o, m, k, k2) {\n" +
        "    if (k2 === undefined) k2 = k;\n" +
        "    o[k2] = m[k];\n" +
        "}));";

    private const string SetModuleDefault = "var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {\n" +
        "    Object.defineProperty(o, \"default\", { enumerable: true, value: v });\n" +
        "}) : function(o, v) {\n" +
        "    o[\"default\"] = v;\n" +
        "});";

    private const string ImportStar = "var __importStar = (this && this.__importStar) || (function () {\n" +
        "    var ownKeys = function(o) {\n" +
        "        ownKeys = Object.getOwnPropertyNames || function (o) {\n" +
        "            var ar = [];\n" +
        "            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;\n" +
        "            return ar;\n" +
        "        };\n" +
        "        return ownKeys(o);\n" +
        "    };\n" +
        "    return function (mod) {\n" +
        "        if (mod && mod.__esModule) return mod;\n" +
        "        var result = {};\n" +
        "        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== \"default\") __createBinding(result, mod, k[i]);\n" +
        "        __setModuleDefault(result, mod);\n" +
        "        return result;\n" +
        "    };\n" +
        "})();";

    private const string ImportDefault = "var __importDefault = (this && this.__importDefault) || function (mod) {\n" +
        "    return (mod && mod.__esModule) ? mod : { \"default\": mod };\n" +
        "};";

    private const string ExportStar = "var __exportStar = (this && this.__exportStar) || function(m, exports) {\n" +
        "    for (var p in m) if (p !== \"default\" && !Object.prototype.hasOwnProperty.call(exports, p)) __createBinding(exports, m, p);\n" +
        "};";

    private const string Rest = "var __rest = (this && this.__rest) || function (s, e) {\n" +
        "    var t = {};\n" +
        "    for (var p in s) if (Object.prototype.hasOwnProperty.call(s, p) && e.indexOf(p) < 0)\n" +
        "        t[p] = s[p];\n" +
        "    if (s != null && typeof Object.getOwnPropertySymbols === \"function\")\n" +
        "        for (var i = 0, p = Object.getOwnPropertySymbols(s); i < p.length; i++) {\n" +
        "            if (e.indexOf(p[i]) < 0 && Object.prototype.propertyIsEnumerable.call(s, p[i]))\n" +
        "                t[p[i]] = s[p[i]];\n" +
        "        }\n" +
        "    return t;\n" +
        "};";
}
