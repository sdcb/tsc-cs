using TypeScriptCS.Syntax;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Diagnostics;
using System.Text;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record CjsExportName(string Text, bool IsStringLiteral);

    private sealed record CjsImportValue(string LocalName, NameSyntax ImportedName, string Replacement, bool IsDefaultReference);

    private sealed record CjsAttachedExport(string ExportName, bool ExportNameIsStringLiteral, string? SimpleExpression, string? GetterExpression);

    private sealed class CjsImportInfo
    {
        public required ImportDeclarationSyntax Import { get; init; }

        public bool IsSideEffect { get; init; }

        public string? ModuleTempName { get; set; }

        public string? HelperName { get; set; }

        public string? NamespaceLocal { get; set; }

        public bool NamespaceIsDirectConst { get; set; }

        public string? DefaultLocal { get; set; }

        public List<CjsImportValue> NamedValues { get; } = [];

        public Dictionary<string, List<CjsExportName>> ExportAliasesByBinding { get; } = new(StringComparer.Ordinal);
    }

    private sealed class CjsReexportInfo
    {
        public required ExportDeclarationSyntax Declaration { get; init; }

        public string? ModuleTempName { get; set; }
    }

    private sealed class CjsModulePlan
    {
        public bool IsActive { get; init; }

        public bool HasExportEquals { get; set; }

        public ExpressionSyntax? ExportEqualsExpression { get; set; }

        public ExportAssignmentSyntax? ExportEqualsAssignment { get; set; }

        public List<CjsExportName> ExportedNames { get; } = [];

        public HashSet<string> ExportedNameSet { get; } = new(StringComparer.Ordinal);

        public List<(CjsExportName ExportName, string LocalName)> ExportedFunctions { get; } = [];

        public Dictionary<ImportDeclarationSyntax, CjsImportInfo> Imports { get; } = [];

        public Dictionary<SyntaxNode, List<CjsAttachedExport>> AttachedExports { get; } = [];

        public Dictionary<string, string> IdentifierReplacements { get; } = new(StringComparer.Ordinal);

        public Dictionary<VariableStatementSyntax, HashSet<string>> DirectExportedVariables { get; } = [];

        public Dictionary<ClassDeclarationSyntax, string> GeneratedClassNames { get; } = [];

        public Dictionary<FunctionDeclarationSyntax, string> GeneratedFunctionNames { get; } = [];

        public Dictionary<StatementSyntax, CjsReexportInfo> Reexports { get; } = [];

        public HashSet<StatementSyntax> SkipStatements { get; } = [];

        public Dictionary<ImportEqualsDeclarationSyntax, bool> ExportImportEquals { get; } = [];
    }

    private sealed class CjsBindingRecord
    {
        public required string LocalName { get; init; }

        public required SyntaxKind Kind { get; init; }

        public VariableDeclarationSyntax? VariableDeclaration { get; init; }

        public ClassDeclarationSyntax? ClassDeclaration { get; init; }

        public FunctionDeclarationSyntax? FunctionDeclaration { get; init; }
    }

    private CjsModulePlan? _cjsPlan;
    private readonly Stack<HashSet<string>> _cjsShadowScopes = new();
    private readonly Dictionary<string, CjsBindingRecord> _cjsBindings = new(StringComparer.Ordinal);

    private void PrepareCommonJsModule(SourceFileSyntax sourceFile)
    {
        _cjsPlan = new CjsModulePlan { IsActive = _options.IsCommonJs && sourceFile.IsExternalModule };
        _cjsBindings.Clear();
        if (!_cjsPlan.IsActive)
        {
            return;
        }

        var plan = _cjsPlan;
        var declarationsByName = new Dictionary<string, CjsBindingRecord>(StringComparer.Ordinal);
        var importBindingToInfo = new Dictionary<string, (ImportDeclarationSyntax Import, string BindingKey)>(StringComparer.Ordinal);

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case FunctionDeclarationSyntax function when function.Name.Span.Length > 0:
                    declarationsByName[function.Name.Value] = new CjsBindingRecord
                    {
                        LocalName = function.Name.Value,
                        Kind = SyntaxKind.FunctionDeclaration,
                        FunctionDeclaration = function,
                    };
                    break;
                case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                    declarationsByName[classDeclaration.Name.Value] = new CjsBindingRecord
                    {
                        LocalName = classDeclaration.Name.Value,
                        Kind = SyntaxKind.ClassDeclaration,
                        ClassDeclaration = classDeclaration,
                    };
                    break;
                case VariableStatementSyntax variable:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            declarationsByName[identifier.Value] = new CjsBindingRecord
                            {
                                LocalName = identifier.Value,
                                Kind = SyntaxKind.VariableDeclaration,
                                VariableDeclaration = declaration,
                            };
                        }
                    }

                    break;
            }
        }

        _cjsBindings.Clear();
        foreach (var pair in declarationsByName)
        {
            _cjsBindings[pair.Key] = pair.Value;
        }

        var usedImportNames = GetValueIdentifierNamesOutsideImports(sourceFile);
        var allowUnusedImportElision = !_jsxTransformEnabled;
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is not ImportDeclarationSyntax import || IsTypeOnlyImport(import))
            {
                continue;
            }

            var namedValues = import.NamedImports.Where(static specifier => !specifier.IsTypeOnly).ToArray();
            var hasDefault = import.DefaultImport is not null;
            var hasNamespace = import.NamespaceImport is not null;
            if (!hasDefault && !hasNamespace && namedValues.Length == 0)
            {
                plan.Imports[import] = new CjsImportInfo { Import = import, IsSideEffect = true };
                continue;
            }

            var localNames = new List<string>(1 + namedValues.Length);
            if (import.DefaultImport is not null) localNames.Add(import.DefaultImport.Value);
            if (import.NamespaceImport is not null) localNames.Add(import.NamespaceImport.Value);
            localNames.AddRange(namedValues.Select(static specifier => specifier.LocalName.Value));
            if (allowUnusedImportElision && !localNames.Any(usedImportNames.Contains))
            {
                continue;
            }

            var info = new CjsImportInfo { Import = import };
            var defaultReferenceCount = namedValues.Count(static specifier => IsDefaultModuleExportName(specifier.ImportedName));
            var needsStar = hasNamespace || (hasDefault && namedValues.Length > 0) ||
                (defaultReferenceCount > 0 && defaultReferenceCount != namedValues.Length);
            var needsDefault = !needsStar && (hasDefault || defaultReferenceCount > 0);
            if (needsStar)
            {
                RequestImportStarHelpers();
                info.HelperName = "__importStar";
            }
            else if (needsDefault)
            {
                RequestHelper(EmitHelperKind.ImportDefault);
                info.HelperName = "__importDefault";
            }

            if (hasNamespace && !hasDefault && namedValues.Length == 0)
            {
                info.NamespaceLocal = import.NamespaceImport!.Value;
                info.NamespaceIsDirectConst = true;
                importBindingToInfo[import.NamespaceImport.Value] = (import, "<namespace>");
            }
            else
            {
                info.ModuleTempName = AllocateModuleTempName(import.ModuleSpecifier);
                if (hasNamespace)
                {
                    info.NamespaceLocal = import.NamespaceImport!.Value;
                    importBindingToInfo[import.NamespaceImport.Value] = (import, "<namespace>");
                }
            }

            var tempName = info.ModuleTempName ?? info.NamespaceLocal!;
            if (hasDefault)
            {
                info.DefaultLocal = import.DefaultImport!.Value;
                plan.IdentifierReplacements[import.DefaultImport.Value] = tempName + ".default";
                importBindingToInfo[import.DefaultImport.Value] = (import, "<default>");
            }

            foreach (var specifier in namedValues)
            {
                var importedText = GetModuleExportNameText(specifier.ImportedName);
                var isDefault = IsDefaultModuleExportName(specifier.ImportedName);
                var replacement = isDefault
                    ? tempName + ".default"
                    : CreateModulePropertyAccess(tempName, importedText, specifier.ImportedName);
                var localName = specifier.LocalName.Value;
                info.NamedValues.Add(new CjsImportValue(localName, specifier.ImportedName, replacement, isDefault));
                plan.IdentifierReplacements[localName] = replacement;
                importBindingToInfo[localName] = (import, localName);
            }

            plan.Imports[import] = info;
        }

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportEqualsDeclarationSyntax importEquals:
                    if (importEquals.ModuleReference is ExternalModuleReferenceSyntax)
                    {
                        var exported = (importEquals.Modifiers & SyntaxModifiers.Export) != 0;
                        plan.ExportImportEquals[importEquals] = exported;
                        if (exported)
                        {
                            AddExportedName(plan, new CjsExportName(importEquals.Name.Value, false));
                            plan.IdentifierReplacements[importEquals.Name.Value] = "exports." + importEquals.Name.Value;
                        }
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    if (exportDeclaration.IsTypeOnly)
                    {
                        plan.SkipStatements.Add(exportDeclaration);
                        break;
                    }

                    if (exportDeclaration.ModuleSpecifier is not null)
                    {
                        PrepareReexport(exportDeclaration, plan);
                        break;
                    }

                    plan.SkipStatements.Add(exportDeclaration);
                    foreach (var specifier in exportDeclaration.NamedExports)
                    {
                        if (specifier.IsTypeOnly) continue;
                        var localName = specifier.LocalName.Value;
                        var exportName = ToExportName(specifier.ExportedName);
                        if (importBindingToInfo.TryGetValue(localName, out var importBinding))
                        {
                            AddExportedName(plan, exportName);
                            var importInfo = plan.Imports[importBinding.Import];
                            if (!importInfo.ExportAliasesByBinding.TryGetValue(importBinding.BindingKey, out var aliases))
                            {
                                aliases = [];
                                importInfo.ExportAliasesByBinding[importBinding.BindingKey] = aliases;
                            }

                            aliases.Add(exportName);
                            continue;
                        }

                        if (_cjsBindings.TryGetValue(localName, out var binding))
                        {
                            if (binding.FunctionDeclaration is not null)
                            {
                                AddExportedFunction(plan, exportName, binding.FunctionDeclaration.Name.Value);
                                continue;
                            }

                            AddExportedName(plan, exportName);
                            var simpleExpression = plan.IdentifierReplacements.TryGetValue(localName, out var replacement)
                                ? replacement
                                : localName;
                            if (binding.ClassDeclaration is not null)
                            {
                                AttachExport(plan, binding.ClassDeclaration, new CjsAttachedExport(exportName.Text, exportName.IsStringLiteral, simpleExpression, null));
                            }
                            else if (binding.VariableDeclaration is not null)
                            {
                                var variableStatement = variableStatementByDeclaration(binding.VariableDeclaration);
                                if (variableStatement is not null)
                                {
                                    AttachExport(plan, variableStatement, new CjsAttachedExport(exportName.Text, exportName.IsStringLiteral, simpleExpression, null));
                                }
                            }

                            continue;
                        }

                        AddExportedName(plan, exportName);
                    }

                    break;
                case ExportAssignmentSyntax assignment:
                    if (assignment.IsExportEquals)
                    {
                        plan.HasExportEquals = true;
                        plan.ExportEqualsExpression = assignment.Expression;
                        plan.ExportEqualsAssignment = assignment;
                        plan.SkipStatements.Add(assignment);
                    }

                    break;
                case VariableStatementSyntax variable when (variable.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                               (variable.Modifiers & SyntaxModifiers.Declare) == 0:
                    if (!plan.DirectExportedVariables.TryGetValue(variable, out var directNames))
                    {
                        directNames = new HashSet<string>(StringComparer.Ordinal);
                        plan.DirectExportedVariables[variable] = directNames;
                    }

                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            directNames.Add(identifier.Value);
                            AddExportedName(plan, new CjsExportName(identifier.Value, false));
                            plan.IdentifierReplacements[identifier.Value] = "exports." + identifier.Value;
                        }
                    }

                    break;
                case ClassDeclarationSyntax classDeclaration when (classDeclaration.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                                  (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                {
                    var isDefault = (classDeclaration.Modifiers & SyntaxModifiers.Default) != 0;
                    var localName = classDeclaration.Name?.Value ?? AllocateDefaultName();
                    plan.GeneratedClassNames[classDeclaration] = localName;
                    if (isDefault)
                    {
                        AttachExport(plan, classDeclaration, new CjsAttachedExport("default", false, localName, null));
                    }
                    else
                    {
                        AddExportedName(plan, new CjsExportName(localName, false));
                        AttachExport(plan, classDeclaration, new CjsAttachedExport(localName, false, localName, null));
                    }

                    break;
                }
                case FunctionDeclarationSyntax function when (function.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                               (function.Modifiers & SyntaxModifiers.Declare) == 0:
                {
                    var isDefault = (function.Modifiers & SyntaxModifiers.Default) != 0;
                    var localName = function.Name.Span.Length > 0 ? function.Name.Value : AllocateDefaultName();
                    plan.GeneratedFunctionNames[function] = localName;
                    AddExportedFunction(plan, new CjsExportName(isDefault ? "default" : localName, false), localName);
                    break;
                }
                case EnumDeclarationSyntax enumDeclaration when (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                                 (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                    AddExportedName(plan, new CjsExportName(enumDeclaration.Name.Value, false));
                    AttachExport(plan, enumDeclaration, new CjsAttachedExport(enumDeclaration.Name.Value, false, enumDeclaration.Name.Value, null));
                    break;
            }
        }

        VariableStatementSyntax? variableStatementByDeclaration(VariableDeclarationSyntax declaration)
        {
            foreach (var statement in sourceFile.Statements)
            {
                if (statement is VariableStatementSyntax variable && variable.DeclarationList.Declarations.Contains(declaration))
                {
                    return variable;
                }
            }

            return null;
        }
    }

    private void PrepareReexport(ExportDeclarationSyntax exportDeclaration, CjsModulePlan plan)
    {
        var info = new CjsReexportInfo { Declaration = exportDeclaration };
        if (exportDeclaration.NamespaceExport is not null)
        {
            RequestImportStarHelpers();
            AddExportedName(plan, ToExportName(exportDeclaration.NamespaceExport));
        }
        else if (exportDeclaration.NamedExports.Count == 0)
        {
            RequestHelper(EmitHelperKind.CreateBinding);
            RequestHelper(EmitHelperKind.ExportStar);
        }
        else
        {
            var valueSpecifiers = exportDeclaration.NamedExports.Where(static specifier => !specifier.IsTypeOnly).ToArray();
            if (valueSpecifiers.Length == 0)
            {
                plan.SkipStatements.Add(exportDeclaration);
                return;
            }

            info.ModuleTempName = AllocateModuleTempName(exportDeclaration.ModuleSpecifier!);
            foreach (var specifier in valueSpecifiers)
            {
                AddExportedName(plan, ToExportName(specifier.ExportedName));
                if (IsDefaultModuleExportName(specifier.LocalName))
                {
                    RequestHelper(EmitHelperKind.ImportDefault);
                }
            }
        }

        plan.Reexports[exportDeclaration] = info;
    }

    private void RequestImportStarHelpers()
    {
        RequestHelper(EmitHelperKind.CreateBinding);
        RequestHelper(EmitHelperKind.SetModuleDefault);
        RequestHelper(EmitHelperKind.ImportStar);
    }

    private void AddExportedName(CjsModulePlan plan, CjsExportName name)
    {
        if (plan.ExportedNameSet.Add(name.Text))
        {
            plan.ExportedNames.Add(name);
        }
    }

    private static void AddExportedFunction(CjsModulePlan plan, CjsExportName exportName, string localName)
    {
        if (plan.ExportedFunctions.Any(item => item.ExportName.Text == exportName.Text))
        {
            return;
        }

        plan.ExportedFunctions.Add((exportName, localName));
    }

    private static void AttachExport(CjsModulePlan plan, SyntaxNode statement, CjsAttachedExport export)
    {
        if (!plan.AttachedExports.TryGetValue(statement, out var exports))
        {
            exports = [];
            plan.AttachedExports[statement] = exports;
        }

        exports.Add(export);
    }

    private static CjsExportName ToExportName(NameSyntax name) => name is LiteralNameSyntax
        ? new CjsExportName(UnquoteString(name.Value), true)
        : new CjsExportName(name.Value, false);

    private static bool IsDefaultModuleExportName(NameSyntax name) => GetModuleExportNameText(name) == "default";

    private static string GetModuleExportNameText(NameSyntax name) => name is LiteralNameSyntax
        ? UnquoteString(name.Value)
        : name.Value;

    private static string UnquoteString(string value) => value.Length >= 2 && (value[0] == '\'' || value[0] == '"') ? value[1..^1] : value;

    private static string NormalizeModuleSpecifier(string specifier)
    {
        var decoded = JsStringLiteralDecoder.DecodeQuoted(Encoding.UTF8.GetBytes(specifier));
        return QuoteJavaScriptStringStatic(decoded.IsValid ? decoded.Value : UnquoteString(specifier));
    }

    private static string CreateModulePropertyAccess(string target, string propertyName, NameSyntax originalName)
    {
        if (originalName is IdentifierNameSyntax && IsValidIdentifierText(propertyName))
        {
            return target + "." + propertyName;
        }

        return target + "[" + QuoteJavaScriptStringStatic(propertyName) + "]";
    }

    private static bool IsValidIdentifierText(string text)
    {
        if (text.Length == 0 || (!char.IsLetter(text[0]) && text[0] is not ('_' or '$')))
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!char.IsLetterOrDigit(character) && character is not ('_' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    private static string QuoteJavaScriptStringStatic(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private string AllocateModuleTempName(string moduleSpecifier)
    {
        var raw = UnquoteString(moduleSpecifier);
        var lastSlash = raw.LastIndexOfAny(['/', '\\']);
        var baseName = lastSlash >= 0 ? raw[(lastSlash + 1)..] : raw;
        var sanitized = SanitizeIdentifier(baseName);
        var suffix = 1;
        while (true)
        {
            var candidate = sanitized + "_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private string AllocateDefaultName()
    {
        var suffix = 1;
        while (true)
        {
            var candidate = "default_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private void EmitCommonJsPrologue()
    {
        if (_cjsPlan is null || !_cjsPlan.IsActive)
        {
            return;
        }

        var plan = _cjsPlan;
        if (!plan.HasExportEquals)
        {
            _writer.WriteLine("Object.defineProperty(exports, \"__esModule\", { value: true });");
        }

        if (plan.ExportedNames.Count > 0)
        {
            const int chunkSize = 50;
            for (var start = 0; start < plan.ExportedNames.Count; start += chunkSize)
            {
                var end = Math.Min(start + chunkSize, plan.ExportedNames.Count);
                var right = "void 0";
                for (var i = start; i < end; i++)
                {
                    right = GetExportAccess(plan.ExportedNames[i]) + " = " + right;
                }

                _writer.WriteLine(right + ";");
            }
        }

        foreach (var (exportName, localName) in plan.ExportedFunctions)
        {
            _writer.Write(GetExportAccess(exportName));
            _writer.Write(" = ");
            _writer.Write(localName);
            _writer.WriteLine(";");
        }
    }

    private static string GetExportAccess(CjsExportName name) => name.IsStringLiteral
        ? "exports[" + QuoteJavaScriptStringStatic(name.Text) + "]"
        : "exports." + name.Text;

    private void EmitCommonJsTopLevelStatement(StatementSyntax statement)
    {
        var plan = _cjsPlan!;
        if (plan.SkipStatements.Contains(statement))
        {
            return;
        }

        switch (statement)
        {
            case ImportDeclarationSyntax import:
                if (plan.Imports.TryGetValue(import, out var importInfo))
                {
                    EmitCommonJsImport(importInfo);
                }

                break;
            case ImportEqualsDeclarationSyntax importEquals:
                EmitCommonJsImportEquals(importEquals, plan);
                break;
            case ExportDeclarationSyntax exportDeclaration:
                EmitCommonJsReexport(exportDeclaration, plan);
                break;
            case ExportAssignmentSyntax assignment:
                if (!assignment.IsExportEquals)
                {
                    _writer.Write("exports.default = ");
                    WriteExpression(assignment.Expression);
                    _writer.WriteLine(";");
                }

                break;
            case VariableStatementSyntax variable when plan.DirectExportedVariables.ContainsKey(variable):
                EmitCommonJsExportedVariableStatement(variable, plan);
                break;
            case FunctionDeclarationSyntax function when plan.GeneratedFunctionNames.TryGetValue(function, out var functionName):
                EmitFunctionDeclaration(function, suppressExport: true, nameOverride: functionName);
                EmitAttachedExports(plan, function);
                break;
            case ClassDeclarationSyntax classDeclaration when plan.GeneratedClassNames.TryGetValue(classDeclaration, out var className):
                WriteClassDeclaration(classDeclaration, suppressExport: true, nameOverride: className);
                EmitAttachedExports(plan, classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration when (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0:
                WriteEnumDeclaration(enumDeclaration, suppressExport: true);
                EmitAttachedExports(plan, enumDeclaration);
                break;
            default:
                EmitStatement(statement);
                EmitAttachedExports(plan, statement);
                break;
        }
    }

    private void EmitCommonJsImport(CjsImportInfo info)
    {
        var specifier = NormalizeModuleSpecifier(info.Import.ModuleSpecifier);
        if (info.IsSideEffect)
        {
            _writer.Write("require(");
            _writer.Write(specifier);
            _writer.WriteLine(");");
            return;
        }

        var requireCall = "require(" + specifier + ")";
        var initializer = info.HelperName is not null ? info.HelperName + "(" + requireCall + ")" : requireCall;
        _writer.Write("const ");
        if (info.NamespaceIsDirectConst)
        {
            _writer.Write(info.NamespaceLocal!);
            _writer.Write(" = ");
            _writer.Write(initializer);
        }
        else
        {
            _writer.Write(info.ModuleTempName!);
            _writer.Write(" = ");
            _writer.Write(initializer);
            if (info.NamespaceLocal is not null)
            {
                _writer.Write(", ");
                _writer.Write(info.NamespaceLocal);
                _writer.Write(" = ");
                _writer.Write(info.ModuleTempName!);
            }
        }

        _writer.WriteLine(";");

        if (info.DefaultLocal is not null)
        {
            EmitImportExportAliases(info, "<default>", info.ModuleTempName! + ".default", getter: false);
        }

        if (info.NamespaceLocal is not null)
        {
            EmitImportExportAliases(info, "<namespace>", info.NamespaceLocal, getter: false);
        }

        foreach (var namedValue in info.NamedValues)
        {
            EmitImportExportAliases(info, namedValue.LocalName, namedValue.Replacement, getter: true);
        }
    }

    private void EmitImportExportAliases(CjsImportInfo info, string bindingKey, string valueExpression, bool getter)
    {
        if (!info.ExportAliasesByBinding.TryGetValue(bindingKey, out var aliases))
        {
            return;
        }

        foreach (var alias in aliases)
        {
            if (getter)
            {
                EmitExportGetter(alias, valueExpression);
            }
            else
            {
                _writer.Write(GetExportAccess(alias));
                _writer.Write(" = ");
                _writer.Write(valueExpression);
                _writer.WriteLine(";");
            }
        }
    }

    private void EmitCommonJsImportEquals(ImportEqualsDeclarationSyntax importEquals, CjsModulePlan plan)
    {
        if (importEquals.IsTypeOnly)
        {
            return;
        }

        if (importEquals.ModuleReference is ExternalModuleReferenceSyntax external)
        {
            var exported = plan.ExportImportEquals.TryGetValue(importEquals, out var isExported) && isExported;
            if (exported)
            {
                _writer.Write("exports.");
                WriteIdentifier(importEquals.Name);
                _writer.Write(" = require(");
            }
            else
            {
                _writer.Write("const ");
                WriteIdentifier(importEquals.Name);
                _writer.Write(" = require(");
            }

            _writer.WriteUtf8(external.Expression.Source.Slice(external.Expression.Span));
            _writer.WriteLine(");");
            EmitAttachedExports(plan, importEquals);
            return;
        }

        _writer.Write("const ");
        WriteIdentifier(importEquals.Name);
        _writer.Write(" = ");
        _writer.WriteUtf8(importEquals.ModuleReference.Source.Slice(importEquals.ModuleReference.Span));
        _writer.WriteLine(";");
    }

    private void EmitCommonJsReexport(ExportDeclarationSyntax exportDeclaration, CjsModulePlan plan)
    {
        if (!plan.Reexports.TryGetValue(exportDeclaration, out var info))
        {
            return;
        }

        var specifier = NormalizeModuleSpecifier(exportDeclaration.ModuleSpecifier!);
        if (exportDeclaration.NamespaceExport is not null)
        {
            _writer.Write(GetExportAccess(ToExportName(exportDeclaration.NamespaceExport)));
            _writer.Write(" = __importStar(require(");
            _writer.Write(specifier);
            _writer.WriteLine("));");
            return;
        }

        if (exportDeclaration.NamedExports.Count == 0)
        {
            _writer.Write("__exportStar(require(");
            _writer.Write(specifier);
            _writer.WriteLine("), exports);");
            return;
        }

        _writer.Write("var ");
        _writer.Write(info.ModuleTempName!);
        _writer.Write(" = require(");
        _writer.Write(specifier);
        _writer.WriteLine(");");
        foreach (var exportSpecifier in exportDeclaration.NamedExports)
        {
            if (exportSpecifier.IsTypeOnly) continue;
            var importedName = GetModuleExportNameText(exportSpecifier.LocalName);
            var value = IsDefaultModuleExportName(exportSpecifier.LocalName)
                ? "__importDefault(" + info.ModuleTempName! + ").default"
                : CreateModulePropertyAccess(info.ModuleTempName!, importedName, exportSpecifier.LocalName);
            EmitExportGetter(ToExportName(exportSpecifier.ExportedName), value);
        }
    }

    private void EmitExportGetter(CjsExportName exportName, string valueExpression)
    {
        _writer.Write("Object.defineProperty(exports, ");
        _writer.Write(QuoteJavaScriptStringStatic(exportName.Text));
        _writer.Write(", { enumerable: true, get: function () { return ");
        _writer.Write(valueExpression);
        _writer.WriteLine("; } });");
    }

    private void EmitCommonJsExportedVariableStatement(VariableStatementSyntax variable, CjsModulePlan plan)
    {
        foreach (var declaration in variable.DeclarationList.Declarations)
        {
            if (declaration.Name is not IdentifierNameSyntax identifier)
            {
                continue;
            }

            var name = identifier.Value;
            var isPreservedExpression = declaration.Initializer is ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax;
            if (isPreservedExpression)
            {
                _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
                _writer.Write(' ');
                _writer.Write(name);
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer!);
                _writer.WriteLine(";");
                _writer.Write("exports.");
                _writer.Write(name);
                _writer.Write(" = ");
                _writer.Write(name);
                _writer.WriteLine(";");
            }
            else if (declaration.Initializer is not null)
            {
                _writer.Write("exports.");
                _writer.Write(name);
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer);
                _writer.WriteLine(";");
            }
        }

        EmitAttachedExports(plan, variable);
    }

    private void EmitAttachedExports(CjsModulePlan plan, SyntaxNode statement)
    {
        if (!plan.AttachedExports.TryGetValue(statement, out var exports))
        {
            return;
        }

        foreach (var export in exports)
        {
            var exportName = new CjsExportName(export.ExportName, export.ExportNameIsStringLiteral);
            if (export.GetterExpression is not null)
            {
                EmitExportGetter(exportName, export.GetterExpression);
            }
            else if (export.SimpleExpression is not null)
            {
                _writer.Write(GetExportAccess(exportName));
                _writer.Write(" = ");
                _writer.Write(export.SimpleExpression);
                _writer.WriteLine(";");
            }
        }
    }

    private void PushCjsShadowScope(IReadOnlyList<ParameterSyntax> parameters)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter.Name is IdentifierNameSyntax identifier)
            {
                names.Add(identifier.Value);
            }
        }

        _cjsShadowScopes.Push(names);
    }

    private void PopCjsShadowScope()
    {
        if (_cjsShadowScopes.Count > 0)
        {
            _cjsShadowScopes.Pop();
        }
    }

    private bool IsCjsShadowed(string name)
    {
        foreach (var scope in _cjsShadowScopes)
        {
            if (scope.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryWriteCjsMappedIdentifier(string name)
    {
        if (_cjsPlan?.IsActive == true && !IsCjsShadowed(name) && _cjsPlan.IdentifierReplacements.TryGetValue(name, out var replacement))
        {
            _writer.Write(replacement);
            return true;
        }

        return false;
    }

    private bool TryWriteCjsCallCallee(ExpressionSyntax expression)
    {
        if (_cjsPlan?.IsActive == true &&
            expression is IdentifierExpressionSyntax identifier &&
            !IsCjsShadowed(identifier.Value) &&
            _cjsPlan.IdentifierReplacements.TryGetValue(identifier.Value, out var replacement) &&
            replacement.Contains('.'))
        {
            _writer.Write("(0, ");
            _writer.Write(replacement);
            _writer.Write(')');
            return true;
        }

        return false;
    }

    private static HashSet<string> GetValueIdentifierNamesOutsideImports(SourceFileSyntax sourceFile)
    {
        var importSpans = sourceFile.Statements
            .OfType<ImportDeclarationSyntax>()
            .Select(static import => import.Span)
            .ToArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var scanner = new Scanner(sourceFile.Source, new DiagnosticBag());
        var bytes = sourceFile.Source.Bytes;
        scanner.NextToken();
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            var token = scanner.Token;
            if (token.Span.Length > 0 &&
                bytes[token.Span.Start] is (byte)'_' or (byte)'$' or >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z')
            {
                var isPartOfImport = false;
                foreach (var span in importSpans)
                {
                    if (token.Start >= span.Start && token.End <= span.End)
                    {
                        isPartOfImport = true;
                        break;
                    }
                }

                if (!isPartOfImport)
                {
                    names.Add(sourceFile.Source.ToString(token.Span));
                }
            }

            scanner.NextToken();
        }

        return names;
    }

    private void EmitCjsExportEqualsIfNeeded()
    {
        if (_cjsPlan is { IsActive: true, HasExportEquals: true, ExportEqualsExpression: not null, ExportEqualsAssignment: { } assignment })
        {
            EnterNode(assignment);
            _writer.Write("module.exports = ");
            WriteExpression(_cjsPlan.ExportEqualsExpression);
            _writer.Write(';');
            ExitNode(assignment);
            _writer.WriteLine();
        }
    }
}
