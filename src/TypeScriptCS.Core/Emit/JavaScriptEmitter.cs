using System.Text;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed class JavaScriptEmitter
{
    private readonly CodeWriter _writer = new();
    private readonly JavaScriptEmitOptions _options;
    private SourceMapBuilder? _sourceMap;
    private SourceFileSyntax? _sourceFile;
    private int _sourceIndex;

    public JavaScriptEmitter()
        : this(new JavaScriptEmitOptions())
    {
    }

    public JavaScriptEmitter(JavaScriptEmitOptions options)
    {
        _options = options;
    }

    public string Emit(SourceFileSyntax sourceFile)
    {
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        var emittedRuntimeStatement = false;
        if (sourceFile.IsExternalModule && _options.IsCommonJs)
        {
            _writer.WriteLine("\"use strict\";");
            _writer.WriteLine("Object.defineProperty(exports, \"__esModule\", { value: true });");
            emittedRuntimeStatement = true;
        }
        else if (!sourceFile.IsExternalModule && !HasUseStrictDirective(sourceFile))
        {
            _writer.WriteLine("\"use strict\";");
            emittedRuntimeStatement = true;
        }

        foreach (var statement in sourceFile.Statements)
        {
            if (statement is InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax)
            {
                continue;
            }

            if (statement is ImportDeclarationSyntax import && IsTypeOnlyImport(import))
            {
                continue;
            }

            if (statement is ExportDeclarationSyntax export && export.IsTypeOnly)
            {
                continue;
            }

            EmitStatement(statement);
            WriteTrailingLineComment(statement);
            emittedRuntimeStatement = true;
        }

        if (!emittedRuntimeStatement && sourceFile.IsExternalModule && !_options.IsCommonJs)
        {
            _writer.WriteLine("export {};");
        }

        return _writer.ToString();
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
        _sourceIndex = _sourceMap.AddSource(sourceFileNameInMap, includeSourcesContent ? sourceContent : null);
        var javaScript = Emit(sourceFile);
        var sourceMap = _sourceMap.ToJson(generatedFileName, includeSourcesContent);
        var generatedBaseName = Path.GetFileName(generatedFileName);
        javaScript += $"//# sourceMappingURL={generatedBaseName}.map\n";
        return new JavaScriptEmitResult(javaScript, sourceMap, generatedBaseName + ".map");
    }

    public void EmitStatement(StatementSyntax statement)
    {
        Mark(statement);
        switch (statement)
        {
            case BlockSyntax block:
                EmitBlock(block);
                break;
            case VariableStatementSyntax variable:
                EmitVariableStatement(variable);
                break;
            case FunctionDeclarationSyntax function:
                EmitFunctionDeclaration(function);
                break;
            case ClassDeclarationSyntax classDeclaration:
                WriteClassDeclaration(classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                WriteEnumDeclaration(enumDeclaration);
                break;
            case ModuleDeclarationSyntax moduleDeclaration:
                EmitNamespaceDeclaration(moduleDeclaration);
                break;
            case ExpressionStatementSyntax expression:
                _writer.Write(string.Empty);
                WriteExpression(expression.Expression);
                _writer.WriteLine(";");
                break;
            case ReturnStatementSyntax returnStatement:
                _writer.Write("return");
                if (returnStatement.Expression is not null)
                {
                    _writer.Write(" ");
                    WriteExpression(returnStatement.Expression);
                }

                _writer.WriteLine(";");
                break;
            case IfStatementSyntax ifStatement:
                _writer.Write("if (");
                WriteExpression(ifStatement.Condition);
                _writer.Write(") ");
                EmitEmbeddedStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null)
                {
                    _writer.Write(" else ");
                    EmitEmbeddedStatement(ifStatement.ElseStatement);
                }

                break;
            case WhileStatementSyntax whileStatement:
                _writer.Write("while (");
                WriteExpression(whileStatement.Condition);
                _writer.Write(") ");
                EmitEmbeddedStatement(whileStatement.Statement);
                break;
            case ForStatementSyntax forStatement:
                EmitForStatement(forStatement);
                break;
            case ForInStatementSyntax forInStatement:
                EmitForInOrOfStatement("in", forInStatement.InitializerDeclaration, forInStatement.InitializerExpression, forInStatement.Expression, forInStatement.Statement);
                break;
            case ForOfStatementSyntax forOfStatement:
                EmitForInOrOfStatement("of", forOfStatement.InitializerDeclaration, forOfStatement.InitializerExpression, forOfStatement.Expression, forOfStatement.Statement, forOfStatement.IsAwait);
                break;
            case DoStatementSyntax doStatement:
                _writer.Write("do ");
                EmitEmbeddedStatement(doStatement.Statement);
                _writer.Write(" while (");
                WriteExpression(doStatement.Condition);
                _writer.WriteLine(");");
                break;
            case ThrowStatementSyntax throwStatement:
                _writer.Write("throw ");
                WriteExpression(throwStatement.Expression);
                _writer.WriteLine(";");
                break;
            case BreakStatementSyntax breakStatement:
                _writer.Write("break");
                if (breakStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(breakStatement.Label);
                }

                _writer.WriteLine(";");
                break;
            case ContinueStatementSyntax continueStatement:
                _writer.Write("continue");
                if (continueStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(continueStatement.Label);
                }

                _writer.WriteLine(";");
                break;
            case EmptyStatementSyntax:
                _writer.WriteLine(";");
                break;
            case ImportDeclarationSyntax import:
                EmitImportDeclaration(import);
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

    private void EmitVariableStatement(VariableStatementSyntax variable)
    {
        EmitExportPrefix(variable.Modifiers);
        _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
        _writer.Write(" ");
        for (var i = 0; i < variable.DeclarationList.Declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var declaration = variable.DeclarationList.Declarations[i];
            WriteIdentifier(declaration.Name);
            if (declaration.Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer);
            }
        }

        _writer.WriteLine(";");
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

    private void WriteClassDeclaration(ClassDeclarationSyntax declaration, bool suppressExport = false)
    {
        if (!suppressExport)
        {
            EmitExportPrefix(declaration.Modifiers);
        }
        _writer.Write("class");
        if (declaration.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }

        WriteHeritageClauses(declaration.HeritageClauses);
        WriteClassBody(declaration.Members, declaration.HeritageClauses.Any(static clause => clause.Token == SyntaxKind.ExtendsKeyword));
        _writer.WriteLine();
    }

    private void WriteClassExpression(ClassExpressionSyntax expression)
    {
        _writer.Write("class");
        if (expression.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(expression.Name);
        }

        WriteHeritageClauses(expression.HeritageClauses);
        WriteClassBody(expression.Members, expression.HeritageClauses.Any(static clause => clause.Token == SyntaxKind.ExtendsKeyword));
    }

    private void WriteHeritageClauses(IReadOnlyList<HeritageClauseSyntax> clauses)
    {
        foreach (var clause in clauses)
        {
            if (clause.Token != SyntaxKind.ExtendsKeyword || clause.Types.Count == 0)
            {
                continue;
            }

            _writer.Write(" extends ");
            WriteExpression(clause.Types[0].Expression);
        }
    }

    private void WriteClassBody(IReadOnlyList<ClassElementSyntax> members, bool isDerived)
    {
        _writer.WriteLine(" {");
        _writer.Indent();
        var fields = members.OfType<PropertyDeclarationSyntax>().Where(static member => member.Initializer is not null).ToArray();
        var constructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static member => member.Body is not null);
        if (constructor is null && fields.Length > 0)
        {
            WriteSyntheticConstructor(fields, isDerived);
        }

        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax:
                case SemicolonClassElementSyntax:
                case ClassIndexSignatureSyntax:
                    break;
                case ConstructorDeclarationSyntax constructorDeclaration when constructorDeclaration.Body is not null:
                    WriteConstructor(constructorDeclaration, fields, isDerived);
                    break;
                case MethodDeclarationSyntax method when method.Body is not null:
                    WriteMethodDeclaration(method);
                    break;
                case GetAccessorDeclarationSyntax getter when getter.Body is not null:
                    WriteAccessor(getter.Modifiers, "get", getter.Name, getter.Parameters, getter.Body);
                    break;
                case SetAccessorDeclarationSyntax setter when setter.Body is not null:
                    WriteAccessor(setter.Modifiers, "set", setter.Name, setter.Parameters, setter.Body);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    _writer.Write("static ");
                    EmitBlock(staticBlock.Body);
                    break;
            }
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private void WriteSyntheticConstructor(IReadOnlyList<PropertyDeclarationSyntax> fields, bool isDerived)
    {
        _writer.Write("constructor(");
        if (isDerived)
        {
            _writer.Write("...args");
        }

        _writer.WriteLine(") {");
        _writer.Indent();
        if (isDerived)
        {
            _writer.WriteLine("super(...args);");
        }

        foreach (var field in fields)
        {
            WriteFieldInitializer(field);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void WriteConstructor(ConstructorDeclarationSyntax constructor, IReadOnlyList<PropertyDeclarationSyntax> fields, bool isDerived)
    {
        _writer.Write("constructor(");
        for (var i = 0; i < constructor.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            EmitParameter(constructor.Parameters[i]);
        }

        _writer.WriteLine(") {");
        _writer.Indent();
        var body = constructor.Body!;
        var firstStatement = body.Statements.FirstOrDefault();
        var hasSuperCall = isDerived && firstStatement is ExpressionStatementSyntax { Expression: CallExpressionSyntax { Expression: SuperExpressionSyntax } };
        if (hasSuperCall)
        {
            EmitStatement(firstStatement!);
        }

        foreach (var parameter in constructor.Parameters)
        {
            if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) == 0)
            {
                continue;
            }

            _writer.Write("this.");
            WriteIdentifier(parameter.Name);
            _writer.Write(" = ");
            WriteIdentifier(parameter.Name);
            _writer.WriteLine(";");
        }

        foreach (var field in fields)
        {
            WriteFieldInitializer(field);
        }

        var start = hasSuperCall ? 1 : 0;
        for (var i = start; i < body.Statements.Count; i++)
        {
            EmitStatement(body.Statements[i]);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void WriteFieldInitializer(PropertyDeclarationSyntax field)
    {
        _writer.Write("this");
        if (field.Name is ComputedPropertyNameSyntax computed)
        {
            _writer.Write('[');
            WriteExpression(computed.Expression);
            _writer.Write(']');
        }
        else
        {
            _writer.Write('.');
            WriteIdentifier(field.Name);
        }

        _writer.Write(" = ");
        WriteExpression(field.Initializer!);
        _writer.WriteLine(";");
    }

    private void WriteMethodDeclaration(MethodDeclarationSyntax method)
    {
        WriteMemberModifiers(method.Modifiers);
        if (method.IsGenerator)
        {
            _writer.Write('*');
        }

        WritePropertyName(method.Name);
        WriteParameterListAndBody(method.Parameters, method.Body!);
    }

    private void WriteAccessor(SyntaxModifiers modifiers, string keyword, NameSyntax name, IReadOnlyList<ParameterSyntax> parameters, BlockSyntax body)
    {
        WriteMemberModifiers(modifiers);
        _writer.Write(keyword);
        _writer.Write(' ');
        WritePropertyName(name);
        WriteParameterListAndBody(parameters, body);
    }

    private void WriteParameterListAndBody(IReadOnlyList<ParameterSyntax> parameters, BlockSyntax body)
    {
        _writer.Write('(');
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            EmitParameter(parameters[i]);
        }

        _writer.Write(") ");
        EmitBlock(body);
    }

    private void WriteMemberModifiers(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Static) != 0)
        {
            _writer.Write("static ");
        }

        if ((modifiers & SyntaxModifiers.Async) != 0)
        {
            _writer.Write("async ");
        }
    }

    private void WritePropertyName(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            _writer.Write('[');
            WriteExpression(computed.Expression);
            _writer.Write(']');
            return;
        }

        WriteIdentifier(name);
    }

    private void WriteEnumDeclaration(EnumDeclarationSyntax declaration, bool suppressExport = false)
    {
        if (!suppressExport)
        {
            EmitExportPrefix(declaration.Modifiers);
        }
        _writer.Write("var ");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(";");
        _writer.Write("(function (");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(") {");
        _writer.Indent();
        var nextValue = 0;
        var numeric = true;
        foreach (var member in declaration.Members)
        {
            var displayName = QuoteJavaScriptString(member.Name is LiteralNameSyntax && member.Name.Kind == SyntaxKind.StringLiteral
                ? UnquoteEnumName(member.Name.Text)
                : member.Name.Text);
            if (member.Initializer is not null)
            {
                numeric = TryGetNumericEnumValue(member.Initializer, out nextValue);
            }

            if (numeric)
            {
                WriteIdentifier(declaration.Name);
                _writer.Write('[');
                WriteIdentifier(declaration.Name);
                _writer.Write('[');
                _writer.Write(displayName);
                _writer.Write("] = ");
                if (member.Initializer is null)
                {
                    _writer.Write(nextValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else
                {
                    WriteExpression(member.Initializer);
                }

                _writer.Write("] = ");
                _writer.Write(displayName);
                _writer.WriteLine(";");
                nextValue++;
            }
            else
            {
                WriteIdentifier(declaration.Name);
                _writer.Write('[');
                _writer.Write(displayName);
                _writer.Write("] = ");
                WriteExpression(member.Initializer!);
                _writer.WriteLine(";");
            }
        }

        _writer.Unindent();
        _writer.Write("}(");
        WriteIdentifier(declaration.Name);
        _writer.Write(" || (");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(" = {})));");
    }

    private static string UnquoteEnumName(string name) => name.Length >= 2 && (name[0] == '\'' || name[0] == '"') ? name[1..^1] : name;

    private static string QuoteJavaScriptString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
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

    private static bool TryGetNumericEnumValue(ExpressionSyntax expression, out int value)
    {
        if (expression is LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } literal &&
            int.TryParse(literal.Source.Slice(literal.Span), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (expression is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.MinusToken, Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } operand } &&
            int.TryParse(operand.Source.Slice(operand.Span), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            value = -value;
            return true;
        }

        value = 0;
        return false;
    }

    private void EmitNamespaceDeclaration(ModuleDeclarationSyntax declaration, bool suppressExport = false)
    {
        if ((declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            declaration.Name is not IdentifierNameSyntax name ||
            declaration.Body is not ModuleBlockSyntax block ||
            !block.Statements.Any(HasRuntimeNamespaceStatement))
        {
            return;
        }

        if (!suppressExport)
        {
            EmitExportPrefix(declaration.Modifiers);
        }

        _writer.Write("var ");
        WriteIdentifier(name);
        _writer.WriteLine(";");
        _writer.Write("(function (");
        WriteIdentifier(name);
        _writer.WriteLine(") {");
        _writer.Indent();
        foreach (var statement in block.Statements)
        {
            EmitNamespaceStatement(name, statement);
        }

        _writer.Unindent();
        _writer.Write("})(");
        WriteIdentifier(name);
        _writer.Write(" || (");
        WriteIdentifier(name);
        _writer.WriteLine(" = {}));");
    }

    private static bool HasRuntimeNamespaceStatement(StatementSyntax statement) => statement switch
    {
        VariableStatementSyntax variable => (variable.Modifiers & SyntaxModifiers.Declare) == 0 && variable.DeclarationList.Declarations.Any(static item => item.Initializer is not null),
        FunctionDeclarationSyntax function => (function.Modifiers & SyntaxModifiers.Declare) == 0 && function.Body is not null,
        ClassDeclarationSyntax classDeclaration => (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0,
        EnumDeclarationSyntax enumDeclaration => (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 && enumDeclaration.Members.Count > 0,
        ModuleDeclarationSyntax module => module.Body is ModuleBlockSyntax block && block.Statements.Any(HasRuntimeNamespaceStatement),
        _ => false,
    };

    private void EmitNamespaceStatement(IdentifierNameSyntax namespaceName, StatementSyntax statement)
    {
        var exported = (statement switch
        {
            VariableStatementSyntax variable => variable.Modifiers,
            FunctionDeclarationSyntax function => function.Modifiers,
            ClassDeclarationSyntax classDeclaration => classDeclaration.Modifiers,
            EnumDeclarationSyntax enumDeclaration => enumDeclaration.Modifiers,
            ModuleDeclarationSyntax moduleDeclaration => moduleDeclaration.Modifiers,
            _ => SyntaxModifiers.None,
        } & SyntaxModifiers.Export) != 0;

        switch (statement)
        {
            case VariableStatementSyntax variable:
                if (!exported)
                {
                    EmitVariableStatement(variable);
                    break;
                }

                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is null)
                    {
                        continue;
                    }

                    WriteNamespaceMember(namespaceName, declaration.Name);
                    _writer.Write(" = ");
                    WriteExpression(declaration.Initializer);
                    _writer.WriteLine(";");
                }

                break;
            case FunctionDeclarationSyntax function when function.Body is not null:
                EmitFunctionDeclaration(function, suppressExport: true);
                if (exported)
                {
                    WriteNamespaceMember(namespaceName, function.Name);
                    _writer.Write(" = ");
                    WriteIdentifier(function.Name);
                    _writer.WriteLine(";");
                }

                break;
            case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                WriteClassDeclaration(classDeclaration, suppressExport: true);
                if (exported)
                {
                    WriteNamespaceMember(namespaceName, classDeclaration.Name);
                    _writer.Write(" = ");
                    WriteIdentifier(classDeclaration.Name);
                    _writer.WriteLine(";");
                }

                break;
            case EnumDeclarationSyntax enumDeclaration:
                WriteEnumDeclaration(enumDeclaration, suppressExport: true);
                if (exported)
                {
                    WriteNamespaceMember(namespaceName, enumDeclaration.Name);
                    _writer.Write(" = ");
                    WriteIdentifier(enumDeclaration.Name);
                    _writer.WriteLine(";");
                }

                break;
            case ModuleDeclarationSyntax nested when nested.Name is IdentifierNameSyntax nestedName:
                EmitNamespaceDeclaration(nested, suppressExport: true);
                if (exported)
                {
                    WriteNamespaceMember(namespaceName, nestedName);
                    _writer.Write(" = ");
                    WriteIdentifier(nestedName);
                    _writer.WriteLine(";");
                }

                break;
        }
    }

    private void WriteNamespaceMember(IdentifierNameSyntax namespaceName, NameSyntax memberName)
    {
        WriteIdentifier(namespaceName);
        _writer.Write('.');
        WriteIdentifier(memberName);
    }

    private void EmitFunctionDeclaration(FunctionDeclarationSyntax function, bool suppressExport = false)
    {
        if (!suppressExport)
        {
            EmitExportPrefix(function.Modifiers);
        }
        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            _writer.Write("async ");
        }

        _writer.Write("function");
        if (function.IsGenerator)
        {
            _writer.Write('*');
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

        _writer.Write('(');
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            EmitParameter(function.Parameters[i]);
        }

        _writer.Write(')');
        if (function.Body is not null)
        {
            _writer.Write(' ');
            EmitBlock(function.Body);
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void EmitBlock(BlockSyntax block)
    {
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var statement in block.Statements)
        {
            EmitStatement(statement);
            WriteTrailingLineComment(statement);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitEmbeddedStatement(StatementSyntax statement)
    {
        if (statement is BlockSyntax)
        {
            EmitStatement(statement);
        }
        else
        {
            _writer.WriteLine();
            _writer.Indent();
            EmitStatement(statement);
            _writer.Unindent();
        }
    }

    private void EmitForStatement(ForStatementSyntax statement)
    {
        _writer.Write("for (");
        if (statement.InitializerDeclaration is not null)
        {
            var list = statement.InitializerDeclaration;
            _writer.Write(list.DeclarationKind.GetText());
            _writer.Write(" ");
            EmitVariableDeclarationsInline(list.Declarations);
        }
        else if (statement.InitializerExpression is not null)
        {
            WriteExpression(statement.InitializerExpression);
        }

        _writer.Write("; ");
        if (statement.Condition is not null)
        {
            WriteExpression(statement.Condition);
        }

        _writer.Write("; ");
        if (statement.Incrementor is not null)
        {
            WriteExpression(statement.Incrementor);
        }

        _writer.Write(") ");
        EmitEmbeddedStatement(statement.Statement);
    }

    private void EmitForInOrOfStatement(
        string keyword,
        VariableDeclarationListSyntax? initializerDeclaration,
        ExpressionSyntax? initializerExpression,
        ExpressionSyntax expression,
        StatementSyntax statement,
        bool isAwait = false)
    {
        _writer.Write("for");
        if (isAwait)
        {
            _writer.Write(" await");
        }

        _writer.Write(" (");
        if (initializerDeclaration is not null)
        {
            _writer.Write(initializerDeclaration.DeclarationKind.GetText());
            _writer.Write(' ');
            EmitVariableDeclarationsInline(initializerDeclaration.Declarations);
        }
        else if (initializerExpression is not null)
        {
            WriteExpression(initializerExpression);
        }

        _writer.Write(' ');
        _writer.Write(keyword);
        _writer.Write(' ');
        WriteExpression(expression);
        _writer.Write(") ");
        EmitEmbeddedStatement(statement);
    }

    private void EmitVariableDeclarationsInline(IReadOnlyList<VariableDeclarationSyntax> declarations)
    {
        for (var i = 0; i < declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteIdentifier(declarations[i].Name);
            if (declarations[i].Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(declarations[i].Initializer!);
            }
        }
    }

    private void EmitParameter(ParameterSyntax parameter)
    {
        if (parameter.IsRest)
        {
            _writer.Write("...");
        }

        WriteIdentifier(parameter.Name);
        if (parameter.Initializer is not null)
        {
            _writer.Write(" = ");
            WriteExpression(parameter.Initializer);
        }
    }

    private void WriteExpression(ExpressionSyntax expression)
    {
        Mark(expression);
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
                break;
            case LiteralExpressionSyntax literal:
                _writer.WriteUtf8(literal.Source.Slice(literal.Span));
                break;
            case RegularExpressionLiteralSyntax regularExpression:
                _writer.WriteUtf8(regularExpression.Source.Slice(regularExpression.Span));
                break;
            case ThisExpressionSyntax:
                _writer.Write("this");
                break;
            case SuperExpressionSyntax:
                _writer.Write("super");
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
                WriteExpression(taggedTemplate.Tag);
                WriteExpression(taggedTemplate.Template);
                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                _writer.Write('[');
                for (var i = 0; i < arrayLiteral.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteExpression(arrayLiteral.Elements[i]);
                }

                _writer.Write(']');
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                _writer.Write('(');
                WriteExpression(parenthesized.Expression);
                _writer.Write(')');
                break;
            case PrefixUnaryExpressionSyntax prefix:
                _writer.Write(prefix.OperatorToken.GetText());
                if (prefix.OperatorToken is SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or SyntaxKind.AwaitKeyword)
                {
                    _writer.Write(' ');
                }

                WriteExpression(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                WriteExpression(postfix.Operand);
                _writer.Write(postfix.OperatorToken.GetText());
                break;
            case BinaryExpressionSyntax binary:
                WriteExpression(binary.Left);
                _writer.Write(' ');
                _writer.Write(binary.OperatorToken.GetText());
                _writer.Write(' ');
                WriteExpression(binary.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                WriteExpression(conditional.Condition);
                _writer.Write(" ? ");
                WriteExpression(conditional.WhenTrue);
                _writer.Write(" : ");
                WriteExpression(conditional.WhenFalse);
                break;
            case CallExpressionSyntax call:
                WriteExpression(call.Expression);
                _writer.Write(call.IsOptional ? "?.(" : "(");
                WriteExpressionList(call.Arguments);
                _writer.Write(')');
                break;
            case PropertyAccessExpressionSyntax access:
                WriteExpression(access.Expression);
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteExpression(element.Expression);
                _writer.Write(element.IsOptional ? "?.[" : "[");
                WriteExpression(element.ArgumentExpression);
                _writer.Write(']');
                break;
            case NewExpressionSyntax newExpression:
                _writer.Write("new ");
                WriteExpression(newExpression.Expression);
                _writer.Write('(');
                WriteExpressionList(newExpression.Arguments);
                _writer.Write(')');
                break;
            case AssignmentExpressionSyntax assignment:
                WriteExpression(assignment.Left);
                _writer.Write(' ');
                _writer.Write(assignment.OperatorToken.GetText());
                _writer.Write(' ');
                WriteExpression(assignment.Right);
                break;
            case ArrowFunctionSyntax arrow:
                if ((arrow.Modifiers & SyntaxModifiers.Async) != 0)
                {
                    _writer.Write("async ");
                }

                _writer.Write('(');
                for (var i = 0; i < arrow.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    EmitParameter(arrow.Parameters[i]);
                }

                _writer.Write(") => ");
                if (arrow.Body is BlockSyntax body)
                {
                    EmitBlock(body);
                }
                else
                {
                    WriteExpression((ExpressionSyntax)arrow.Body);
                }

                break;
            case AsExpressionSyntax assertion:
                WriteExpression(assertion.Expression);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                WriteExpression(typeAssertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                WriteExpression(nonNull.Expression);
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
                WriteFunctionExpression(functionExpression.Declaration);
                break;
            default:
                _writer.Write(expression.Text);
                break;
        }
    }

    private void WriteObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        if (literal.Properties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var i = 0; i < literal.Properties.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            switch (literal.Properties[i])
            {
                case PropertyAssignmentSyntax property:
                    WriteIdentifier(property.Name);
                    _writer.Write(": ");
                    WriteExpression(property.Initializer);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    WriteIdentifier(shorthand.Name);
                    break;
                case SpreadAssignmentSyntax spread:
                    _writer.Write("...");
                    WriteExpression(spread.Expression);
                    break;
            }
        }

        _writer.Write(" }");
    }

    private void WriteTemplateExpression(TemplateExpressionSyntax template)
    {
        _writer.WriteUtf8(template.Head.Source.Slice(template.Head.Span));
        foreach (var span in template.Spans)
        {
            WriteExpression(span.Expression);
            _writer.WriteUtf8(span.Literal.Source.Slice(span.Literal.Span));
        }
    }

    private void WriteFunctionExpression(FunctionDeclarationSyntax function)
    {
        _writer.Write("function");
        if (function.IsGenerator)
        {
            _writer.Write('*');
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

        _writer.Write('(');
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            EmitParameter(function.Parameters[i]);
        }

        if (function.Body is not null && function.Body.Statements is [ReturnStatementSyntax returnStatement])
        {
            _writer.Write(") { ");
            _writer.Write("return");
            if (returnStatement.Expression is not null)
            {
                _writer.Write(' ');
                WriteExpression(returnStatement.Expression);
            }

            _writer.Write("; }");
            return;
        }

        _writer.Write(") ");
        _writer.WriteLine("{");
        _writer.Indent();
        if (function.Body is not null)
        {
            foreach (var statement in function.Body.Statements)
            {
                EmitStatement(statement);
            }
        }

        _writer.Unindent();
        _writer.Write('}');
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

    private void EmitExportPrefix(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            _writer.Write("export ");
            if ((modifiers & SyntaxModifiers.Default) != 0)
            {
                _writer.Write("default ");
            }
        }
    }

    private static bool IsTypeOnlyImport(ImportDeclarationSyntax import) =>
        import.IsTypeOnly || import.DefaultImport is null && import.NamespaceImport is null && import.NamedImports.Count > 0 && import.NamedImports.All(static item => item.IsTypeOnly);

    private void EmitImportDeclaration(ImportDeclarationSyntax import)
    {
        _writer.Write("import ");
        var hasClause = false;
        if (import.DefaultImport is not null)
        {
            WriteIdentifier(import.DefaultImport);
            hasClause = true;
        }

        if (import.NamespaceImport is not null)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

            _writer.Write("* as ");
            WriteIdentifier(import.NamespaceImport);
            hasClause = true;
        }

        var valueImports = import.NamedImports.Where(static item => !item.IsTypeOnly).ToArray();
        if (valueImports.Length > 0)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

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

            _writer.Write(" }");
        }

        _writer.Write(" from ");
        _writer.Write(import.ModuleSpecifier);
        _writer.WriteLine(";");
    }

    private void EmitExportDeclaration(ExportDeclarationSyntax export)
    {
        if (export.IsTypeOnly)
        {
            return;
        }

        _writer.Write("export { ");
        for (var i = 0; i < export.NamedExports.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteIdentifier(export.NamedExports[i].LocalName);
            if (!export.NamedExports[i].LocalName.Source.SpanEquals(export.NamedExports[i].ExportedName.Span, export.NamedExports[i].LocalName.Span))
            {
                _writer.Write(" as ");
                WriteIdentifier(export.NamedExports[i].ExportedName);
            }
        }

        _writer.Write(" }");
        if (export.ModuleSpecifier is not null)
        {
            _writer.Write(" from ");
            _writer.Write(export.ModuleSpecifier);
        }

        _writer.WriteLine(";");
    }

    private void WriteIdentifier(SyntaxNode identifier) => _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));

    private void Mark(SyntaxNode node, string? name = null)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var position = _sourceFile.Source.GetLinePosition(node.Span.Start);
        _sourceMap.AddMapping(
            _writer.CurrentLine,
            _writer.NextWriteColumn,
            _sourceIndex,
            position.Line,
            position.Character,
            name);
    }

    private void WriteTrailingLineComment(StatementSyntax statement)
    {
        var bytes = statement.Source.Bytes;
        var position = statement.Span.End;
        while (position < bytes.Length && bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        if (position + 1 >= bytes.Length || bytes[position] != '/' || bytes[position + 1] != '/')
        {
            return;
        }

        var end = position + 2;
        while (end < bytes.Length && bytes[end] is not (byte)'\r' and not (byte)'\n')
        {
            end++;
        }

        _writer.AppendBeforeTrailingNewLine(" " + statement.Source.ToString(position, end - position));
    }
}

public sealed record JavaScriptEmitResult(string JavaScript, string SourceMap, string SourceMapFileName);
