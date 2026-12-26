using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

// Namespace emission mirrors internal/transformers/tstransforms/runtimesyntax.go and
// internal/printer/factory.go (GetNamespaceMemberName / NewGeneratedNameForNode) in the
// pinned typescript-go oracle:
//   - exported members are referenced through the merged namespace's local container name
//   - a namespace IIFE parameter is renamed with a unique suffix when a local binding in
//     the module declaration's subtree collides with the namespace name
//   - qualified references keep the oracle's granular source-map positions
public sealed partial class JavaScriptEmitter
{
    private sealed class NamespaceSymbol
    {
        public NamespaceSymbol(string name, NamespaceSymbol? parent)
        {
            Name = name;
            Parent = parent;
        }

        public string Name { get; }

        public NamespaceSymbol? Parent { get; }

        public Dictionary<string, NamespaceMember> ExportedMembers { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, NamespaceSymbol> Children { get; } = new(StringComparer.Ordinal);

        public List<NamespaceBlock> Blocks { get; } = [];
    }

    private sealed class NamespaceMember
    {
        public NamespaceMember(string name, NamespaceSymbol owner)
        {
            Name = name;
            Owner = owner;
        }

        public string Name { get; }

        public NamespaceSymbol Owner { get; }

        public HashSet<NamespaceBlock> DeclaredBlocks { get; } = [];
    }

    private sealed class NamespaceBlock
    {
        public NamespaceBlock(ModuleDeclarationSyntax declaration, ModuleBlockSyntax block, NamespaceSymbol symbol)
        {
            Declaration = declaration;
            Block = block;
            Symbol = symbol;
        }

        public ModuleDeclarationSyntax Declaration { get; }

        public ModuleBlockSyntax Block { get; }

        public NamespaceSymbol Symbol { get; }

        public string ContainerName { get; set; } = string.Empty;

        public bool PreferVarDeclaration { get; set; }

        public HashSet<string> LocalBindings { get; } = new(StringComparer.Ordinal);
    }

    private sealed class NamespaceEmitScope
    {
        public NamespaceEmitScope(NamespaceBlock block, NamespaceEmitScope? parent)
        {
            Block = block;
            Parent = parent;
        }

        public NamespaceBlock Block { get; }

        public NamespaceEmitScope? Parent { get; }
    }

    private Dictionary<ModuleDeclarationSyntax, NamespaceBlock>? _namespaceBlocksStorage;
    private List<NamespaceSymbol>? _namespaceSymbolsStorage;
    private Stack<NamespaceEmitScope>? _namespaceScopesStorage;
    private Stack<HashSet<string>>? _namespaceShadowScopesStorage;
    private HashSet<string>? _reservedGeneratedNamespaceNamesStorage;
    private HashSet<string>? _topLevelValueNamesStorage;
    private Dictionary<ModuleDeclarationSyntax, NamespaceBlock> _namespaceBlocks => _namespaceBlocksStorage ??= [];
    private List<NamespaceSymbol> _namespaceSymbols => _namespaceSymbolsStorage ??= [];
    private Stack<NamespaceEmitScope> _namespaceScopes => _namespaceScopesStorage ??= new();
    private Stack<HashSet<string>> _namespaceShadowScopes => _namespaceShadowScopesStorage ??= new();
    private HashSet<string> _reservedGeneratedNamespaceNames => _reservedGeneratedNamespaceNamesStorage ??= new(StringComparer.Ordinal);
    private HashSet<string> _topLevelValueNames => _topLevelValueNamesStorage ??= new(StringComparer.Ordinal);
    private int _namespaceFunctionBodyDepth;

    private void PrepareNamespaceFeatures(SourceFileSyntax sourceFile)
    {
        _namespaceBlocksStorage?.Clear();
        _namespaceSymbolsStorage?.Clear();
        _namespaceScopesStorage?.Clear();
        _namespaceShadowScopesStorage?.Clear();
        _reservedGeneratedNamespaceNamesStorage?.Clear();
        _topLevelValueNamesStorage?.Clear();
        _namespaceFunctionBodyDepth = 0;

        CollectTopLevelValueNames(sourceFile, _topLevelValueNames);

        var rootNamespaces = new Dictionary<string, NamespaceSymbol>(StringComparer.Ordinal);
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is ModuleDeclarationSyntax module)
            {
                CollectNamespaceDeclaration(module, parent: null, enclosingBlock: null, exported: false, rootNamespaces);
            }
        }

        foreach (var symbol in _namespaceSymbols)
        {
            foreach (var block in symbol.Blocks)
            {
                block.ContainerName = ComputeNamespaceContainerName(block);
            }
        }
    }

    private void CollectNamespaceDeclaration(
        ModuleDeclarationSyntax declaration,
        NamespaceSymbol? parent,
        NamespaceBlock? enclosingBlock,
        bool exported,
        Dictionary<string, NamespaceSymbol> rootNamespaces,
        bool preferVarDeclaration = false)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            declaration.Keyword == SyntaxKind.GlobalKeyword ||
            declaration.Name is not IdentifierNameSyntax { Span.Length: > 0 } name)
        {
            return;
        }

        var dottedBody = declaration.Body as ModuleDeclarationSyntax;
        var block = declaration.Body as ModuleBlockSyntax ??
            (dottedBody is not null
                ? new ModuleBlockSyntax(declaration.Source, declaration.Span, [dottedBody])
                : null);
        if (block is null)
        {
            return;
        }

        var siblings = parent?.Children ?? rootNamespaces;
        if (!siblings.TryGetValue(name.Value, out var symbol))
        {
            symbol = new NamespaceSymbol(name.Value, parent);
            siblings.Add(name.Value, symbol);
            _namespaceSymbols.Add(symbol);
        }

        var namespaceBlock = new NamespaceBlock(declaration, block, symbol)
        {
            PreferVarDeclaration = preferVarDeclaration,
        };
        symbol.Blocks.Add(namespaceBlock);
        _namespaceBlocks[declaration] = namespaceBlock;

        if (parent is not null && enclosingBlock is not null && exported)
        {
            RegisterNamespaceMember(parent, name.Value, enclosingBlock);
        }

        foreach (var statement in block.Statements)
        {
            if ((statement is ModuleDeclarationSyntax nested) &&
                nested.Keyword != SyntaxKind.GlobalKeyword &&
                nested.Name is IdentifierNameSyntax nestedName &&
                nested.Body is ModuleBlockSyntax)
            {
                var nestedExported = (nested.Modifiers & SyntaxModifiers.Export) != 0;
                var nestedDeclared = (nested.Modifiers & SyntaxModifiers.Declare) != 0;
                if (!nestedDeclared)
                {
                    // Nested namespaces are emitted as a local `let S;` declaration inside
                    // the enclosing IIFE, regardless of whether they are exported.
                    namespaceBlock.LocalBindings.Add(nestedName.Value);
                    CollectNamespaceDeclaration(
                        nested,
                        symbol,
                        namespaceBlock,
                        dottedBody is not null || nestedExported,
                        rootNamespaces,
                        preferVarDeclaration: dottedBody is not null);
                }

                continue;
            }

            if ((statement is not StatementSyntax) || ShouldSkipAmbientStatement(statement))
            {
                continue;
            }

            var statementExported = IsExportedDeclaration(statement);
            switch (statement)
            {
                case VariableStatementSyntax variable:
                    foreach (var variableDeclaration in variable.DeclarationList.Declarations)
                    {
                        if (statementExported)
                        {
                            foreach (var bindingName in EnumerateBindingNames(variableDeclaration.Name))
                            {
                                RegisterNamespaceMember(symbol, bindingName, namespaceBlock);
                            }
                        }
                        else
                        {
                            AddBindingNames(variableDeclaration.Name, namespaceBlock.LocalBindings);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function when function.Body is not null:
                    if (statementExported)
                    {
                        RegisterNamespaceMember(symbol, function.Name.Value, namespaceBlock);
                        namespaceBlock.LocalBindings.Add(function.Name.Value);
                    }
                    else
                    {
                        namespaceBlock.LocalBindings.Add(function.Name.Value);
                    }

                    break;
                case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                    if (statementExported)
                    {
                        RegisterNamespaceMember(symbol, classDeclaration.Name.Value, namespaceBlock);
                        namespaceBlock.LocalBindings.Add(classDeclaration.Name.Value);
                    }
                    else
                    {
                        namespaceBlock.LocalBindings.Add(classDeclaration.Name.Value);
                    }

                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    if (statementExported)
                    {
                        RegisterNamespaceMember(symbol, enumDeclaration.Name.Value, namespaceBlock);
                        namespaceBlock.LocalBindings.Add(enumDeclaration.Name.Value);
                    }
                    else
                    {
                        namespaceBlock.LocalBindings.Add(enumDeclaration.Name.Value);
                    }

                    break;
            }
        }
    }

    private static bool IsExportedDeclaration(StatementSyntax statement) => statement switch
    {
        VariableStatementSyntax variable => (variable.Modifiers & SyntaxModifiers.Export) != 0,
        FunctionDeclarationSyntax function => (function.Modifiers & SyntaxModifiers.Export) != 0,
        ClassDeclarationSyntax classDeclaration => (classDeclaration.Modifiers & SyntaxModifiers.Export) != 0,
        EnumDeclarationSyntax enumDeclaration => (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0,
        ModuleDeclarationSyntax module => (module.Modifiers & SyntaxModifiers.Export) != 0,
        _ => false,
    };

    private static bool IsExportedNamespaceStatement(StatementSyntax statement, NamespaceBlock blockInfo)
    {
        if (IsExportedDeclaration(statement))
        {
            return true;
        }

        return statement is ModuleDeclarationSyntax module &&
               module.Name is IdentifierNameSyntax name &&
               blockInfo.Symbol.ExportedMembers.TryGetValue(name.Value, out var member) &&
               member.DeclaredBlocks.Contains(blockInfo);
    }

    private static void RegisterNamespaceMember(NamespaceSymbol symbol, string name, NamespaceBlock block)
    {
        if (!symbol.ExportedMembers.TryGetValue(name, out var member))
        {
            member = new NamespaceMember(name, symbol);
            symbol.ExportedMembers.Add(name, member);
        }

        member.DeclaredBlocks.Add(block);
    }

    private static IEnumerable<string> EnumerateBindingNames(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                yield return identifier.Value;
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    foreach (var boundName in EnumerateBindingNames(element.Name))
                    {
                        yield return boundName;
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    foreach (var boundName in EnumerateBindingNames(element.Name))
                    {
                        yield return boundName;
                    }
                }

                break;
        }
    }

    private static void AddBindingNames(NameSyntax name, HashSet<string> names)
    {
        foreach (var bindingName in EnumerateBindingNames(name))
        {
            names.Add(bindingName);
        }
    }

    private string ComputeNamespaceContainerName(NamespaceBlock block)
    {
        var baseName = ((IdentifierNameSyntax)block.Declaration.Name).Value;
        var subtreeNames = new HashSet<string>(StringComparer.Ordinal);
        CollectValueBindingsInNamespaceSubtree(block.Declaration.Body, subtreeNames);

        // Mirrors NameGenerator.generateNameForModuleOrEnum: keep the namespace name when it
        // is unique within the module declaration's subtree, otherwise fall back to name_1...
        if (!subtreeNames.Contains(baseName))
        {
            return baseName;
        }

        for (var index = 1; ; index++)
        {
            var candidate = baseName + "_" + index;
            if (!subtreeNames.Contains(candidate) &&
                !_topLevelValueNames.Contains(candidate) &&
                !_reservedGeneratedNamespaceNames.Contains(candidate))
            {
                _reservedGeneratedNamespaceNames.Add(candidate);
                return candidate;
            }
        }
    }

    private static void CollectTopLevelValueNames(SourceFileSyntax sourceFile, HashSet<string> names)
    {
        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variable:
                    if ((variable.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        foreach (var declaration in variable.DeclarationList.Declarations)
                        {
                            AddBindingNames(declaration.Name, names);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    if ((function.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        names.Add(function.Name.Value);
                    }

                    break;
                case ClassDeclarationSyntax { Name: { } className } classDeclaration:
                    if ((classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        names.Add(className.Value);
                    }

                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    if ((enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        names.Add(enumDeclaration.Name.Value);
                    }

                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName } module:
                    if ((module.Modifiers & SyntaxModifiers.Declare) == 0 &&
                        module.Keyword != SyntaxKind.GlobalKeyword)
                    {
                        names.Add(namespaceName.Value);
                    }

                    break;
                case ImportDeclarationSyntax import:
                    if (import.DefaultImport is not null)
                    {
                        names.Add(import.DefaultImport.Value);
                    }

                    if (import.NamespaceImport is not null)
                    {
                        names.Add(import.NamespaceImport.Value);
                    }

                    if (!import.IsTypeOnly)
                    {
                        foreach (var specifier in import.NamedImports)
                        {
                            if (!specifier.IsTypeOnly)
                            {
                                names.Add(specifier.LocalName.Value);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static void CollectValueBindingsInNamespaceSubtree(SyntaxNode? node, HashSet<string> names)
    {
        switch (node)
        {
            case null:
                return;
            case ModuleDeclarationSyntax module:
                if ((module.Modifiers & SyntaxModifiers.Declare) != 0)
                {
                    return;
                }

                if (module.Name is IdentifierNameSyntax { Span.Length: > 0 } moduleName)
                {
                    names.Add(moduleName.Value);
                }

                CollectValueBindingsInNamespaceSubtree(module.Body, names);
                return;
            case ModuleBlockSyntax moduleBlock:
                foreach (var statement in moduleBlock.Statements)
                {
                    CollectValueBindingsInNamespaceSubtree(statement, names);
                }

                return;
            case BlockSyntax block:
                foreach (var statement in block.Statements)
                {
                    CollectValueBindingsInNamespaceSubtree(statement, names);
                }

                return;
            case VariableStatementSyntax variable:
                if ((variable.Modifiers & SyntaxModifiers.Declare) != 0)
                {
                    return;
                }

                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    AddBindingNames(declaration.Name, names);
                    CollectValueBindingsInNamespaceSubtree(declaration.Initializer, names);
                }

                return;
            case FunctionDeclarationSyntax function:
                if ((function.Modifiers & SyntaxModifiers.Declare) != 0)
                {
                    return;
                }

                if (function.Name.Span.Length > 0)
                {
                    names.Add(function.Name.Value);
                }

                CollectParameterBindings(function.Parameters, names);
                CollectValueBindingsInNamespaceSubtree(function.Body, names);
                return;
            case ClassDeclarationSyntax classDeclaration:
                if ((classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0)
                {
                    return;
                }

                if (classDeclaration.Name is not null)
                {
                    names.Add(classDeclaration.Name.Value);
                }

                CollectClassMemberBindings(classDeclaration.Members, names);
                return;
            case ClassExpressionSyntax classExpression:
                if (classExpression.Name is not null)
                {
                    names.Add(classExpression.Name.Value);
                }

                CollectClassMemberBindings(classExpression.Members, names);
                return;
            case EnumDeclarationSyntax enumDeclaration:
                if ((enumDeclaration.Modifiers & SyntaxModifiers.Declare) != 0)
                {
                    return;
                }

                names.Add(enumDeclaration.Name.Value);
                foreach (var member in enumDeclaration.Members)
                {
                    CollectValueBindingsInNamespaceSubtree(member.Initializer, names);
                }

                return;
            case ExpressionStatementSyntax expressionStatement:
                CollectValueBindingsInNamespaceSubtree(expressionStatement.Expression, names);
                return;
            case ReturnStatementSyntax returnStatement:
                CollectValueBindingsInNamespaceSubtree(returnStatement.Expression, names);
                return;
            case ThrowStatementSyntax throwStatement:
                CollectValueBindingsInNamespaceSubtree(throwStatement.Expression, names);
                return;
            case IfStatementSyntax ifStatement:
                CollectValueBindingsInNamespaceSubtree(ifStatement.Condition, names);
                CollectValueBindingsInNamespaceSubtree(ifStatement.ThenStatement, names);
                CollectValueBindingsInNamespaceSubtree(ifStatement.ElseStatement, names);
                return;
            case WhileStatementSyntax whileStatement:
                CollectValueBindingsInNamespaceSubtree(whileStatement.Condition, names);
                CollectValueBindingsInNamespaceSubtree(whileStatement.Statement, names);
                return;
            case DoStatementSyntax doStatement:
                CollectValueBindingsInNamespaceSubtree(doStatement.Statement, names);
                CollectValueBindingsInNamespaceSubtree(doStatement.Condition, names);
                return;
            case ForStatementSyntax forStatement:
                CollectVariableListBindings(forStatement.InitializerDeclaration, names);
                CollectValueBindingsInNamespaceSubtree(forStatement.InitializerExpression, names);
                CollectValueBindingsInNamespaceSubtree(forStatement.Condition, names);
                CollectValueBindingsInNamespaceSubtree(forStatement.Incrementor, names);
                CollectValueBindingsInNamespaceSubtree(forStatement.Statement, names);
                return;
            case ForInStatementSyntax forIn:
                CollectVariableListBindings(forIn.InitializerDeclaration, names);
                CollectValueBindingsInNamespaceSubtree(forIn.InitializerExpression, names);
                CollectValueBindingsInNamespaceSubtree(forIn.Expression, names);
                CollectValueBindingsInNamespaceSubtree(forIn.Statement, names);
                return;
            case ForOfStatementSyntax forOf:
                CollectVariableListBindings(forOf.InitializerDeclaration, names);
                CollectValueBindingsInNamespaceSubtree(forOf.InitializerExpression, names);
                CollectValueBindingsInNamespaceSubtree(forOf.Expression, names);
                CollectValueBindingsInNamespaceSubtree(forOf.Statement, names);
                return;
            case SwitchStatementSyntax switchStatement:
                CollectValueBindingsInNamespaceSubtree(switchStatement.Expression, names);
                foreach (var clause in switchStatement.CaseBlock.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        CollectValueBindingsInNamespaceSubtree(caseClause.Expression, names);
                    }

                    foreach (var child in clause.Statements)
                    {
                        CollectValueBindingsInNamespaceSubtree(child, names);
                    }
                }

                return;
            case TryStatementSyntax tryStatement:
                CollectValueBindingsInNamespaceSubtree(tryStatement.TryBlock, names);
                if (tryStatement.CatchClause is not null)
                {
                    if (tryStatement.CatchClause.VariableDeclaration is { } catchVariable)
                    {
                        AddBindingNames(catchVariable.Name, names);
                    }

                    CollectValueBindingsInNamespaceSubtree(tryStatement.CatchClause.Block, names);
                }

                CollectValueBindingsInNamespaceSubtree(tryStatement.FinallyBlock, names);
                return;
            case LabeledStatementSyntax labeled:
                CollectValueBindingsInNamespaceSubtree(labeled.Statement, names);
                return;
            case WithStatementSyntax withStatement:
                CollectValueBindingsInNamespaceSubtree(withStatement.Expression, names);
                CollectValueBindingsInNamespaceSubtree(withStatement.Statement, names);
                return;
            case ArrowFunctionSyntax arrow:
                CollectParameterBindings(arrow.Parameters, names);
                CollectValueBindingsInNamespaceSubtree(arrow.Body, names);
                return;
            case FunctionExpressionSyntax functionExpression:
                if (functionExpression.Declaration.Name.Span.Length > 0)
                {
                    names.Add(functionExpression.Declaration.Name.Value);
                }

                CollectParameterBindings(functionExpression.Declaration.Parameters, names);
                CollectValueBindingsInNamespaceSubtree(functionExpression.Declaration.Body, names);
                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax propertyAssignment:
                            CollectValueBindingsInNamespaceSubtree(propertyAssignment.Initializer, names);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            CollectValueBindingsInNamespaceSubtree(shorthand.Initializer, names);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CollectValueBindingsInNamespaceSubtree(spread.Expression, names);
                            break;
                        case MethodDeclarationSyntax method:
                            CollectParameterBindings(method.Parameters, names);
                            CollectValueBindingsInNamespaceSubtree(method.Body, names);
                            break;
                        case GetAccessorDeclarationSyntax getter:
                            CollectParameterBindings(getter.Parameters, names);
                            CollectValueBindingsInNamespaceSubtree(getter.Body, names);
                            break;
                        case SetAccessorDeclarationSyntax setter:
                            CollectParameterBindings(setter.Parameters, names);
                            CollectValueBindingsInNamespaceSubtree(setter.Body, names);
                            break;
                    }
                }

                return;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CollectValueBindingsInNamespaceSubtree(element, names);
                }

                return;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectValueBindingsInNamespaceSubtree(parenthesized.Expression, names);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                CollectValueBindingsInNamespaceSubtree(prefix.Operand, names);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                CollectValueBindingsInNamespaceSubtree(postfix.Operand, names);
                return;
            case BinaryExpressionSyntax binary:
                CollectValueBindingsInNamespaceSubtree(binary.Left, names);
                CollectValueBindingsInNamespaceSubtree(binary.Right, names);
                return;
            case ConditionalExpressionSyntax conditional:
                CollectValueBindingsInNamespaceSubtree(conditional.Condition, names);
                CollectValueBindingsInNamespaceSubtree(conditional.WhenTrue, names);
                CollectValueBindingsInNamespaceSubtree(conditional.WhenFalse, names);
                return;
            case CallExpressionSyntax call:
                CollectValueBindingsInNamespaceSubtree(call.Expression, names);
                foreach (var argument in call.Arguments)
                {
                    CollectValueBindingsInNamespaceSubtree(argument, names);
                }

                return;
            case NewExpressionSyntax newExpression:
                CollectValueBindingsInNamespaceSubtree(newExpression.Expression, names);
                foreach (var argument in newExpression.Arguments)
                {
                    CollectValueBindingsInNamespaceSubtree(argument, names);
                }

                return;
            case PropertyAccessExpressionSyntax access:
                CollectValueBindingsInNamespaceSubtree(access.Expression, names);
                return;
            case ElementAccessExpressionSyntax element:
                CollectValueBindingsInNamespaceSubtree(element.Expression, names);
                CollectValueBindingsInNamespaceSubtree(element.ArgumentExpression, names);
                return;
            case AssignmentExpressionSyntax assignment:
                CollectValueBindingsInNamespaceSubtree(assignment.Left, names);
                CollectValueBindingsInNamespaceSubtree(assignment.Right, names);
                return;
            case SpreadElementSyntax spreadElement:
                CollectValueBindingsInNamespaceSubtree(spreadElement.Expression, names);
                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    CollectValueBindingsInNamespaceSubtree(span.Expression, names);
                }

                return;
            case TaggedTemplateExpressionSyntax tagged:
                CollectValueBindingsInNamespaceSubtree(tagged.Tag, names);
                CollectValueBindingsInNamespaceSubtree(tagged.Template, names);
                return;
            case AsExpressionSyntax asExpression:
                CollectValueBindingsInNamespaceSubtree(asExpression.Expression, names);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                CollectValueBindingsInNamespaceSubtree(typeAssertion.Expression, names);
                return;
            case NonNullExpressionSyntax nonNull:
                CollectValueBindingsInNamespaceSubtree(nonNull.Expression, names);
                return;
            case InstantiationExpressionSyntax instantiation:
                CollectValueBindingsInNamespaceSubtree(instantiation.Expression, names);
                return;
            case YieldExpressionSyntax yieldExpression:
                CollectValueBindingsInNamespaceSubtree(yieldExpression.Expression, names);
                return;
            case JsxElementSyntax jsxElement:
                foreach (var child in jsxElement.Children)
                {
                    CollectValueBindingsInNamespaceSubtree(child, names);
                }

                return;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                foreach (var property in jsxSelfClosing.Attributes.Properties)
                {
                    switch (property)
                    {
                        case JsxAttributeSyntax attribute:
                            CollectValueBindingsInNamespaceSubtree(attribute.Initializer, names);
                            break;
                        case JsxSpreadAttributeSyntax spread:
                            CollectValueBindingsInNamespaceSubtree(spread.Expression, names);
                            break;
                    }
                }

                return;
            case JsxExpressionSyntax jsxExpression:
                CollectValueBindingsInNamespaceSubtree(jsxExpression.Expression, names);
                return;
        }
    }

    private static void CollectVariableListBindings(VariableDeclarationListSyntax? list, HashSet<string> names)
    {
        if (list is null)
        {
            return;
        }

        foreach (var declaration in list.Declarations)
        {
            AddBindingNames(declaration.Name, names);
            CollectValueBindingsInNamespaceSubtree(declaration.Initializer, names);
        }
    }

    private static void CollectParameterBindings(IReadOnlyList<ParameterSyntax> parameters, HashSet<string> names)
    {
        foreach (var parameter in parameters)
        {
            AddBindingNames(parameter.Name, names);
            CollectValueBindingsInNamespaceSubtree(parameter.Initializer, names);
        }
    }

    private static void CollectClassMemberBindings(IReadOnlyList<ClassElementSyntax> members, HashSet<string> names)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    CollectValueBindingsInNamespaceSubtree(property.Initializer, names);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    CollectParameterBindings(constructor.Parameters, names);
                    CollectValueBindingsInNamespaceSubtree(constructor.Body, names);
                    break;
                case MethodDeclarationSyntax method:
                    CollectParameterBindings(method.Parameters, names);
                    CollectValueBindingsInNamespaceSubtree(method.Body, names);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    CollectParameterBindings(getter.Parameters, names);
                    CollectValueBindingsInNamespaceSubtree(getter.Body, names);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    CollectParameterBindings(setter.Parameters, names);
                    CollectValueBindingsInNamespaceSubtree(setter.Body, names);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    CollectValueBindingsInNamespaceSubtree(staticBlock.Body, names);
                    break;
            }
        }
    }

    private bool ShouldEmitNamespaceDeclaration(ModuleDeclarationSyntax declaration)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            declaration.Keyword == SyntaxKind.GlobalKeyword ||
            declaration.Name is not IdentifierNameSyntax { Span.Length: > 0 })
        {
            return false;
        }

        return declaration.Body switch
        {
            ModuleBlockSyntax block => block.Statements.Any(HasRuntimeNamespaceStatement),
            ModuleDeclarationSyntax nested => HasRuntimeNamespaceStatement(nested),
            _ => false,
        };
    }

    private static bool HasRuntimeNamespaceStatement(StatementSyntax statement) => statement switch
    {
        InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax => false,
        // Provenance: pinned typescript-go internal/ast/utilities.go
        // GetModuleInstanceState treats any non-ambient variable statement as instantiated,
        // including uninitialized let/var declarations.
        VariableStatementSyntax variable => (variable.Modifiers & SyntaxModifiers.Declare) == 0,
        FunctionDeclarationSyntax function => (function.Modifiers & SyntaxModifiers.Declare) == 0 && function.Body is not null,
        ClassDeclarationSyntax classDeclaration => (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0,
        EnumDeclarationSyntax enumDeclaration => (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 && enumDeclaration.Members.Count > 0,
        ModuleDeclarationSyntax module when (module.Modifiers & SyntaxModifiers.Declare) == 0 &&
            module.Keyword != SyntaxKind.GlobalKeyword =>
            module.Body is ModuleBlockSyntax block
                ? block.Statements.Any(HasRuntimeNamespaceStatement)
                : module.Body is ModuleDeclarationSyntax nested && HasRuntimeNamespaceStatement(nested),
        ExpressionStatementSyntax => true,
        ImportDeclarationSyntax => false,
        ImportEqualsDeclarationSyntax => false,
        _ => false,
    };

    private void EmitNamespaceDeclaration(
        ModuleDeclarationSyntax declaration,
        bool suppressExport = false,
        string? parentNamespace = null,
        HashSet<string>? nestedDeclarations = null,
        bool nestedScope = false)
    {
        if (!ShouldEmitNamespaceDeclaration(declaration) ||
            declaration.Name is not IdentifierNameSyntax name ||
            !_namespaceBlocks.TryGetValue(declaration, out var blockInfo))
        {
            return;
        }

        var block = blockInfo.Block;

        var exportToCommonJs = !nestedScope && parentNamespace is null &&
                               _cjsPlan?.IsActive == true &&
                               (declaration.Modifiers & SyntaxModifiers.Export) != 0;
        var closeBracePosition = SourceMapRanges.FindLastByte(
            declaration.Source,
            declaration.Span.Start,
            declaration.Span.End,
            (byte)'}');
        var namespaceEnd = closeBracePosition >= 0 ? closeBracePosition + 1 : declaration.Span.End;
        var declared = nestedScope
            ? nestedDeclarations!.Contains(name.Value)
            : _emittedNamespaceDeclarations.Contains(name.Value);
        var previouslyDeclared = declared;
        if (!declared)
        {
            if (!suppressExport && !exportToCommonJs)
            {
                EmitExportPrefix(declaration.Modifiers, declaration);
            }

            if (nestedScope)
            {
                EnterNode(declaration);
            }

            _writer.Write(nestedScope && !blockInfo.PreferVarDeclaration ? "let " : "var ");
            WriteIdentifier(name);
            _writer.Write(';');
            MapSourcePosition(namespaceEnd);
            _writer.WriteLine();
            if (nestedScope)
            {
                nestedDeclarations!.Add(name.Value);
            }
            else
            {
                _emittedNamespaceDeclarations.Add(name.Value);
            }
        }

        var emitScope = new NamespaceEmitScope(blockInfo, _namespaceScopes.Count > 0 ? _namespaceScopes.Peek() : null);
        _namespaceScopes.Push(emitScope);
        try
        {
            EnterNode(declaration);
            _writer.Write("(function (");
            if (blockInfo.ContainerName == name.Value)
            {
                WriteIdentifier(name);
            }
            else
            {
                MapSourcePosition(name.Span.Start);
                _writer.Write(blockInfo.ContainerName);
                MapSourcePosition(name.Span.End);
            }

            _writer.WriteLine(") {");
            _writer.Indent();
            EmitScopeTempDeclarations(block);
            var childNestedDeclarations = new HashSet<string>(StringComparer.Ordinal);
            _blockScopedStatementDepth++;
            foreach (var statement in block.Statements)
            {
                EmitNamespaceBlockStatement(statement, blockInfo, childNestedDeclarations);
            }

            _blockScopedStatementDepth--;

            EmitNamespaceTrailingComments(block);
            _writer.Unindent();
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

            if (parentNamespace is not null)
            {
                WriteIdentifier(name);
                _writer.Write(" = ");
                WriteNamespaceParentMember(parentNamespace, name);
                _writer.Write(" || (");
                WriteNamespaceParentMember(parentNamespace, name);
                _writer.Write(" = {}));");
            }
            else
            {
                WriteIdentifier(name);
                _writer.Write(" || (");
                if (exportToCommonJs && !previouslyDeclared)
                {
                    _writer.Write("exports.");
                    WriteIdentifier(name);
                    _writer.Write(" = ");
                    WriteIdentifier(name);
                    _writer.Write(" = {}));");
                }
                else
                {
                    WriteIdentifier(name);
                    _writer.Write(" = {}));");
                }
            }

            MapSourcePosition(namespaceEnd);
            _writer.WriteLine();
        }
        finally
        {
            _namespaceScopes.Pop();
        }
    }

    private void WriteNamespaceParentMember(string parentNamespace, IdentifierNameSyntax memberName)
    {
        // The synthesized parent property access `M.S` carries the nested namespace name's
        // source-map range; its member identifier emits its own start/end mappings too.
        MapSourcePosition(memberName.Span.Start);
        _writer.Write(parentNamespace);
        _writer.Write('.');
        WriteIdentifier(memberName);
    }

    private void EmitNamespaceBlockStatement(
        StatementSyntax statement,
        NamespaceBlock blockInfo,
        HashSet<string> nestedDeclarations)
    {
        if (statement is InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax)
        {
            WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
            return;
        }

        if (statement is ModuleDeclarationSyntax nestedModule)
        {
            if (!ShouldEmitNamespaceDeclaration(nestedModule))
            {
                WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
                return;
            }
        }
        else if (ShouldSkipAmbientStatement(statement))
        {
            WriteLeadingLineComments(statement, referenceDirectivesOnly: true);
            return;
        }

        WriteLeadingLineComments(statement);
        EmitNamespaceStatement(statement, blockInfo, nestedDeclarations);
        WriteTrailingLineComment(statement);
    }

    private void EmitNamespaceStatement(
        StatementSyntax statement,
        NamespaceBlock blockInfo,
        HashSet<string> nestedDeclarations)
    {
        var exported = IsExportedNamespaceStatement(statement, blockInfo);
        switch (statement)
        {
            case ModuleDeclarationSyntax nested when nested.Name is IdentifierNameSyntax:
                EmitNamespaceDeclaration(
                    nested,
                    suppressExport: true,
                    parentNamespace: exported ? blockInfo.ContainerName : null,
                    nestedDeclarations: nestedDeclarations,
                    nestedScope: true);
                break;
            case VariableStatementSyntax variable when exported:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is null)
                    {
                        continue;
                    }

                    WriteNamespaceMember(blockInfo.ContainerName, declaration.Name);
                    _writer.Write(" = ");
                    WriteExpression(declaration.Initializer);
                    _writer.WriteLine(";");
                }

                break;
            case FunctionDeclarationSyntax function when exported && function.Body is not null:
                EmitFunctionDeclaration(function, suppressExport: true);
                EmitNamespaceExportAssignment(blockInfo, function.Name, function.Span.End);
                break;
            case ClassDeclarationSyntax classDeclaration when exported && classDeclaration.Name is not null:
                WriteClassDeclaration(classDeclaration, suppressExport: true);
                EmitNamespaceExportAssignment(blockInfo, classDeclaration.Name, classDeclaration.Span.End);
                break;
            case EnumDeclarationSyntax enumDeclaration when exported:
                WriteEnumDeclaration(
                    enumDeclaration,
                    suppressExport: true,
                    namespaceContainer: blockInfo.ContainerName,
                    suppressVariable: nestedDeclarations.Contains(enumDeclaration.Name.Value));
                break;
            default:
                EmitStatement(statement);
                break;
        }

        RecordNestedNamespaceRuntimeDeclaration(statement, exported, nestedDeclarations);
    }

    private void RecordTopLevelRuntimeDeclaration(StatementSyntax statement)
    {
        if (!_hasNamespaceOrEnumSyntax || _blockScopedStatementDepth != 0)
        {
            return;
        }

        switch (statement)
        {
            case VariableStatementSyntax variable when (variable.Modifiers & SyntaxModifiers.Declare) == 0:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Name is IdentifierNameSyntax identifier)
                    {
                        _emittedNamespaceDeclarations.Add(identifier.Value);
                    }
                }

                break;
            case FunctionDeclarationSyntax { Body: not null } function when
                (function.Modifiers & SyntaxModifiers.Declare) == 0 &&
                function.Name.Value.Length > 0:
                _emittedNamespaceDeclarations.Add(function.Name.Value);
                break;
            case ClassDeclarationSyntax classDeclaration when
                (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                classDeclaration.Name is not null:
                _emittedNamespaceDeclarations.Add(classDeclaration.Name.Value);
                break;
            case EnumDeclarationSyntax enumDeclaration when
                (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                ((enumDeclaration.Modifiers & SyntaxModifiers.Const) == 0 || _options.PreserveConstEnums):
                _emittedNamespaceDeclarations.Add(enumDeclaration.Name.Value);
                break;
        }
    }

    private void RecordNestedNamespaceRuntimeDeclaration(
        StatementSyntax statement,
        bool exported,
        HashSet<string> nestedDeclarations)
    {
        switch (statement)
        {
            case VariableStatementSyntax variable when !exported && (variable.Modifiers & SyntaxModifiers.Declare) == 0:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Name is IdentifierNameSyntax identifier)
                    {
                        nestedDeclarations.Add(identifier.Value);
                    }
                }

                break;
            case FunctionDeclarationSyntax { Body: not null } function when
                (function.Modifiers & SyntaxModifiers.Declare) == 0 &&
                function.Name.Value.Length > 0:
                nestedDeclarations.Add(function.Name.Value);
                break;
            case ClassDeclarationSyntax classDeclaration when
                (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                classDeclaration.Name is not null:
                nestedDeclarations.Add(classDeclaration.Name.Value);
                break;
            case EnumDeclarationSyntax enumDeclaration when
                (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                ((enumDeclaration.Modifiers & SyntaxModifiers.Const) == 0 || _options.PreserveConstEnums):
                nestedDeclarations.Add(enumDeclaration.Name.Value);
                break;
            case ModuleDeclarationSyntax module when module.Name is IdentifierNameSyntax identifier:
                nestedDeclarations.Add(identifier.Value);
                break;
        }
    }

    private void WriteNamespaceMember(string namespaceContainer, NameSyntax memberName)
    {
        // Exported variable assignments map the synthesized property access start to the
        // declared variable's identifier; the member name itself does not emit an inner map.
        MapSourcePosition(SourceMapRanges.GetStart(memberName));
        _writer.Write(namespaceContainer);
        _writer.Write('.');
        _writer.WriteUtf8(memberName.Source.Slice(memberName.Span));
        MapSourcePosition(SourceMapRanges.GetEnd(memberName));
    }

    private void EmitNamespaceExportAssignment(NamespaceBlock blockInfo, NameSyntax memberName, int declarationEnd)
    {
        MapSourcePosition(SourceMapRanges.GetStart(memberName));
        _writer.Write(blockInfo.ContainerName);
        _writer.Write('.');
        WriteIdentifier(memberName);
        _writer.Write(" = ");
        _writer.WriteUtf8(memberName.Source.Slice(memberName.Span));
        MapSourcePosition(declarationEnd);
        _writer.Write(';');
        MapSourcePosition(declarationEnd);
        _writer.WriteLine();
    }

    private void EmitNamespaceTrailingComments(ModuleBlockSyntax block)
    {
        var source = block.Source;
        var bytes = source.Bytes;
        var closeBrace = SourceMapRanges.FindLastByte(source, block.Span.Start, block.Span.End, (byte)'}');
        var end = closeBrace >= 0 ? closeBrace : block.Span.End;
        var position = block.Span.Start;
        if (block.Statements.Count > 0)
        {
            var last = block.Statements[^1];
            position = last.Span.End;
            // Skip a same-line // comment already emitted by WriteTrailingLineComment.
            var probe = position;
            while (probe < end && bytes[probe] is (byte)' ' or (byte)'\t')
            {
                probe++;
            }

            if (probe + 1 < end && bytes[probe] == (byte)'/' && bytes[probe + 1] == (byte)'/')
            {
                while (probe < end && bytes[probe] is not (byte)'\r' and not (byte)'\n')
                {
                    probe++;
                }

                position = probe;
            }
        }
        else
        {
            var open = SourceMapRanges.FindFirstToken(source, block.Span.Start, block.Span.End, "{");
            position = open >= 0 ? open + 1 : block.Span.Start;
        }

        EmitCommentsInNamespaceRange(source, position, end);
    }

    private void EmitCommentsInNamespaceRange(SourceText source, int start, int end)
    {
        var bytes = source.Bytes;
        var position = Math.Clamp(start, 0, bytes.Length);
        var limit = Math.Clamp(end, position, bytes.Length);
        while (position < limit)
        {
            if (bytes[position] == (byte)'/' && position + 1 < limit)
            {
                if (bytes[position + 1] == (byte)'/')
                {
                    var commentStart = position;
                    position += 2;
                    while (position < limit && bytes[position] is not (byte)'\r' and not (byte)'\n')
                    {
                        position++;
                    }

                    var comment = source.ToString(commentStart, position - commentStart).TrimEnd();
                    EmitMappedNamespaceComment(source, commentStart, comment.Length);
                    _emittedLeadingComments.Add(commentStart);
                    continue;
                }

                if (bytes[position + 1] == (byte)'*')
                {
                    var commentStart = position;
                    position += 2;
                    while (position + 1 < limit && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position = Math.Min(limit, position + 2);
                    var comment = source.ToString(commentStart, position - commentStart);
                    EmitMappedNamespaceComment(source, commentStart, comment.Length);
                    _emittedLeadingComments.Add(commentStart);
                    continue;
                }
            }

            position++;
        }
    }

    private void EmitMappedNamespaceComment(SourceText source, int commentStart, int length)
    {
        MapSourcePosition(commentStart);
        _writer.Write(source.ToString(commentStart, length));
        MapSourcePosition(commentStart + length);
        _writer.WriteLine();
    }

    private bool IsNamespaceQualificationSuppressed => _namespaceFunctionBodyDepth > 0;

    private void EnterNamespaceFunctionBody() => _namespaceFunctionBodyDepth++;

    private void ExitNamespaceFunctionBody()
    {
        if (_namespaceFunctionBodyDepth > 0)
        {
            _namespaceFunctionBodyDepth--;
        }
    }

    private void PushNamespaceShadowScope(IEnumerable<string> names)
    {
        if (_namespaceScopesStorage is not { Count: > 0 })
        {
            return;
        }

        _namespaceShadowScopes.Push(new HashSet<string>(names, StringComparer.Ordinal));
    }

    private static IEnumerable<string> GetBlockScopedNames(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax { DeclarationList.DeclarationKind: SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword } variable
                    when (variable.Modifiers & SyntaxModifiers.Export) == 0:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        foreach (var bindingName in EnumerateBindingNames(declaration.Name))
                        {
                            yield return bindingName;
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    yield return function.Name.Value;
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    yield return className.Value;
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    yield return enumDeclaration.Name.Value;
                    break;
            }
        }
    }

    private static IEnumerable<string> GetFunctionScopedNames(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variable:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        foreach (var bindingName in EnumerateBindingNames(declaration.Name))
                        {
                            yield return bindingName;
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    yield return function.Name.Value;
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    yield return className.Value;
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    yield return enumDeclaration.Name.Value;
                    break;
            }
        }
    }

    private void PopNamespaceShadowScope()
    {
        if (_namespaceShadowScopesStorage is { Count: > 0 } shadowScopes)
        {
            shadowScopes.Pop();
        }
    }

    private bool TryGetNamespaceQualifiedReference(string name, out string prefix)
    {
        if (_namespaceScopesStorage is not { Count: > 0 } namespaceScopes)
        {
            prefix = string.Empty;
            return false;
        }

        if (IsCjsShadowed(name))
        {
            prefix = string.Empty;
            return false;
        }

        if (_namespaceShadowScopesStorage is { } shadowScopes)
        {
            foreach (var shadowScope in shadowScopes)
            {
                if (shadowScope.Contains(name))
                {
                    prefix = string.Empty;
                    return false;
                }
            }
        }

        foreach (var scope in namespaceScopes)
        {
            if (scope.Block.LocalBindings.Contains(name))
            {
                prefix = string.Empty;
                return false;
            }

            if (scope.Block.Symbol.ExportedMembers.ContainsKey(name))
            {
                prefix = scope.Block.ContainerName;
                return true;
            }
        }

        prefix = string.Empty;
        return false;
    }

    private void WriteNamespacePreservedJsxElement(JsxElementSyntax element)
    {
        WriteNamespacePreservedOpening(element.OpeningElement);
        WriteJsxPreservedChildren(element.Children);
        WriteNamespacePreservedClosing(element.ClosingElement);
    }

    private void WriteNamespacePreservedJsxFragment(JsxFragmentSyntax fragment)
    {
        EnterNode(fragment.OpeningFragment);
        _writer.Write("<>");
        ExitNode(fragment.OpeningFragment);
        WriteJsxPreservedChildren(fragment.Children);
        EnterNode(fragment.ClosingFragment);
        _writer.Write("</>");
        ExitNode(fragment.ClosingFragment);
    }

    private void WriteNamespacePreservedJsxSelfClosing(JsxSelfClosingElementSyntax element)
    {
        WriteNamespacePreservedTag(element.TagName, element.Attributes);
        if (element.Attributes.Properties.Count == 0)
        {
            _writer.Write(' ');
            MapEmptyJsxAttributes(element.Attributes, element.TagName, element.TypeArguments);
        }

        _writer.Write("/>");
    }

    private void WriteNamespacePreservedOpening(JsxOpeningElementSyntax opening)
    {
        EnterNode(opening);
        WriteNamespacePreservedTag(opening.TagName, opening.Attributes);
        if (opening.Attributes.Properties.Count == 0)
        {
            MapEmptyJsxAttributes(opening.Attributes, opening.TagName, opening.TypeArguments);
        }

        _writer.Write('>');
        ExitNode(opening);
    }

    private void WriteNamespacePreservedClosing(JsxClosingElementSyntax closing)
    {
        EnterNode(closing);
        _writer.Write("</");
        WriteNamespacePreservedTagName(closing.TagName);
        _writer.Write('>');
        ExitNode(closing);
    }

    private void WriteNamespacePreservedTag(ExpressionSyntax tagName, JsxAttributesSyntax attributes)
    {
        _writer.Write('<');
        WriteNamespacePreservedTagName(tagName);
        for (var index = 0; index < attributes.Properties.Count; index++)
        {
            var property = attributes.Properties[index];
            _writer.Write(' ');
            if (index == 0)
            {
                MapSourcePosition(attributes.Span.Start);
            }

            switch (property)
            {
                case JsxAttributeSyntax attribute:
                    _writer.WriteUtf8(attribute.Name.Source.Slice(attribute.Name.Span));
                    if (attribute.Initializer is not null)
                    {
                        _writer.Write('=');
                        WriteJsxPreservedAttributeValue(attribute.Initializer);
                    }

                    break;
                case JsxSpreadAttributeSyntax spread:
                    _writer.Write("{...");
                    WriteExpression(spread.Expression);
                    _writer.Write('}');
                    break;
            }
        }

        if (attributes.Properties.Count > 0)
        {
            MapSourcePosition(attributes.Span.End);
        }
    }

    private void MapEmptyJsxAttributes(
        JsxAttributesSyntax attributes,
        ExpressionSyntax tagName,
        IReadOnlyList<TypeSyntax> typeArguments)
    {
        // Go's JsxAttributes node is positioned at the slash token's full start (including
        // trivia). enterNode skips trivia to `/`, while exitNode uses the full start.
        var exitPosition = typeArguments.Count > 0
            ? SourceMapRanges.GetEnd(typeArguments[^1])
            : SourceMapRanges.GetEnd(tagName);
        MapSourcePosition(attributes.Span.Start);
        MapSourcePosition(exitPosition);
    }

    private void WriteNamespacePreservedTagName(ExpressionSyntax tagName)
    {
        switch (tagName)
        {
            case IdentifierNameSyntax identifier:
                WriteNamespacePreservedTagIdentifier(identifier);
                break;
            case PropertyAccessExpressionSyntax access:
                MapSourcePosition(access.Span.Start);
                WriteNamespacePreservedTagName(access.Expression);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                MapSourcePosition(access.Span.End);
                break;
            default:
                _writer.WriteUtf8(tagName.Source.Slice(tagName.Span));
                break;
        }
    }

    private void WriteNamespacePreservedTagIdentifier(IdentifierNameSyntax identifier)
    {
        if (TryWriteCjsMappedIdentifier(identifier.Value))
        {
            return;
        }

        if (!_suppressClassAliasSubstitution &&
            _currentClassPlan?.SubstituteClassReferences == true &&
            _currentClassPlan.ConstructorTempName is not null &&
            identifier.Value == _currentClassPlan.ClassName)
        {
            _writer.Write(_currentClassPlan.ConstructorTempName);
            return;
        }

        MapSourcePosition(identifier.Span.Start);
        if (TryGetNamespaceQualifiedReference(identifier.Value, out var prefix))
        {
            _writer.Write(prefix);
            _writer.Write('.');
        }

        _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
        MapSourcePosition(identifier.Span.End);
    }
}
