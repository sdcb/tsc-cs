using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

public sealed class Parser
{
    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly Scanner _scanner;
    private Token _current;
    private int _lastEnd;

    public Parser(SourceText source, DiagnosticBag diagnostics)
    {
        _source = source;
        _diagnostics = diagnostics;
        _scanner = new Scanner(source, diagnostics);
        _scanner.NextToken();
        _current = _scanner.Token;
    }

    public static SourceFileSyntax ParseSourceFile(SourceText source, DiagnosticBag diagnostics) =>
        new Parser(source, diagnostics).ParseSourceFileCore();

    private SourceFileSyntax ParseSourceFileCore()
    {
        var statements = new List<StatementSyntax>();
        var isExternalModule = false;
        var hasAnyExport = false;

        while (!At(SyntaxKind.EndOfFileToken))
        {
            var startPosition = _current.Start;
            var statement = ParseStatement();
            statements.Add(statement);
            isExternalModule |= ContainsImportOrExport(statement);
            hasAnyExport |= HasExport(statement);
            if (_current.Start == startPosition && !At(SyntaxKind.EndOfFileToken))
            {
                NextToken();
            }
        }

        return new SourceFileSyntax(_source, statements, isExternalModule, hasAnyExport);
    }

    private StatementSyntax ParseStatement()
    {
        var start = _current.Start;
        var modifiers = ParseModifiers();

        if (At(SyntaxKind.ImportKeyword) && modifiers == SyntaxModifiers.None)
        {
            return ParseImportDeclaration();
        }

        if (At(SyntaxKind.ExportKeyword))
        {
            modifiers |= ConsumeModifier(SyntaxModifiers.Export);
        }

        if (At(SyntaxKind.DefaultKeyword))
        {
            modifiers |= ConsumeModifier(SyntaxModifiers.Default);
        }

        if ((modifiers & SyntaxModifiers.Export) != 0 && (At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.AsteriskToken) || At(SyntaxKind.TypeKeyword) && PeekKind(1) == SyntaxKind.OpenBraceToken))
        {
            return ParseExportDeclaration(start);
        }

        if (At(SyntaxKind.InterfaceKeyword))
        {
            return ParseInterfaceDeclaration(start, modifiers);
        }

        if (At(SyntaxKind.TypeKeyword))
        {
            return ParseTypeAliasDeclaration(start, modifiers);
        }

        if (At(SyntaxKind.FunctionKeyword) || At(SyntaxKind.AsyncKeyword) && PeekKind(1) == SyntaxKind.FunctionKeyword)
        {
            if (At(SyntaxKind.AsyncKeyword))
            {
                modifiers |= ConsumeModifier(SyntaxModifiers.Async);
            }

            return ParseFunctionDeclaration(start, modifiers);
        }

        if (At(SyntaxKind.ConstKeyword) || At(SyntaxKind.LetKeyword) || At(SyntaxKind.VarKeyword))
        {
            return ParseVariableStatement(start, modifiers, consumeSemicolon: true);
        }

        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseBlock();
        }

        if (At(SyntaxKind.ReturnKeyword))
        {
            return ParseReturnStatement();
        }

        if (At(SyntaxKind.IfKeyword))
        {
            return ParseIfStatement();
        }

        if (At(SyntaxKind.WhileKeyword))
        {
            return ParseWhileStatement();
        }

        if (At(SyntaxKind.ForKeyword))
        {
            return ParseForStatement();
        }

        if (At(SyntaxKind.DoKeyword))
        {
            return ParseDoStatement();
        }

        if (At(SyntaxKind.ThrowKeyword))
        {
            return ParseThrowStatement();
        }

        if (At(SyntaxKind.BreakKeyword))
        {
            return ParseBreakOrContinue(SyntaxKind.BreakStatement);
        }

        if (At(SyntaxKind.ContinueKeyword))
        {
            return ParseBreakOrContinue(SyntaxKind.ContinueStatement);
        }

        if (At(SyntaxKind.SemicolonToken))
        {
            var token = ConsumeToken();
            return new EmptyStatementSyntax(_source, token.Span);
        }

        var expression = ParseExpression();
        MatchSemicolon();
        return new ExpressionStatementSyntax(_source, SpanFrom(start), expression);
    }

    private SyntaxModifiers ParseModifiers()
    {
        var modifiers = SyntaxModifiers.None;
        while (true)
        {
            var modifier = _current.Kind switch
            {
                SyntaxKind.ExportKeyword => SyntaxModifiers.Export,
                SyntaxKind.DefaultKeyword => SyntaxModifiers.Default,
                SyntaxKind.DeclareKeyword => SyntaxModifiers.Declare,
                SyntaxKind.AbstractKeyword => SyntaxModifiers.Abstract,
                SyntaxKind.PublicKeyword => SyntaxModifiers.Public,
                SyntaxKind.PrivateKeyword => SyntaxModifiers.Private,
                SyntaxKind.ProtectedKeyword => SyntaxModifiers.Protected,
                SyntaxKind.ReadonlyKeyword => SyntaxModifiers.Readonly,
                SyntaxKind.StaticKeyword => SyntaxModifiers.Static,
                _ => SyntaxModifiers.None,
            };

            if (modifier == SyntaxModifiers.None)
            {
                break;
            }

            modifiers |= ConsumeModifier(modifier);
        }

        return modifiers;
    }

    private SyntaxModifiers ConsumeModifier(SyntaxModifiers modifier)
    {
        NextToken();
        return modifier;
    }

    private InterfaceDeclarationSyntax ParseInterfaceDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.InterfaceKeyword, 1005, "'interface' expected.");
        var name = ParseIdentifierName("interface name");
        var typeParameters = ParseTypeParameters();
        var extendsTypes = new List<TypeSyntax>();
        if (At(SyntaxKind.ExtendsKeyword))
        {
            NextToken();
            do
            {
                extendsTypes.Add(ParseType());
            }
            while (Take(SyntaxKind.CommaToken));
        }

        var members = ParseTypeMembers(SyntaxKind.OpenBraceToken, SyntaxKind.CloseBraceToken);
        return new InterfaceDeclarationSyntax(_source, SpanFrom(start), modifiers, name, typeParameters, extendsTypes, members);
    }

    private TypeAliasDeclarationSyntax ParseTypeAliasDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.TypeKeyword, 1005, "'type' expected.");
        var name = ParseIdentifierName("type alias name");
        var typeParameters = ParseTypeParameters();
        Expect(SyntaxKind.EqualsToken, 1005, "'=' expected.");
        var type = ParseType();
        MatchSemicolon();
        return new TypeAliasDeclarationSyntax(_source, SpanFrom(start), modifiers, name, typeParameters, type);
    }

    private IReadOnlyList<TypeParameterSyntax> ParseTypeParameters()
    {
        var result = new List<TypeParameterSyntax>();
        if (!At(SyntaxKind.LessThanToken))
        {
            return result;
        }

        NextToken();
        while (!At(SyntaxKind.GreaterThanToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var start = _current.Start;
            var name = ParseIdentifierName("type parameter name");
            TypeSyntax? constraint = null;
            TypeSyntax? @default = null;
            if (Take(SyntaxKind.ExtendsKeyword))
            {
                constraint = ParseType();
            }

            if (Take(SyntaxKind.EqualsToken))
            {
                @default = ParseType();
            }

            result.Add(new TypeParameterSyntax(_source, SpanFrom(start), name, constraint, @default));
            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        ExpectGreaterThan();
        return result;
    }

    private FunctionDeclarationSyntax ParseFunctionDeclaration(int start, SyntaxModifiers modifiers)
    {
        Expect(SyntaxKind.FunctionKeyword, 1005, "'function' expected.");
        var isGenerator = Take(SyntaxKind.AsteriskToken);
        var name = At(SyntaxKind.OpenParenToken) ? MissingIdentifier("function name") : ParseIdentifierName("function name");
        var typeParameters = ParseTypeParameters();
        var parameters = ParseParameters();
        TypeSyntax? returnType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            returnType = ParseType();
        }

        BlockSyntax? body = null;
        if (At(SyntaxKind.OpenBraceToken))
        {
            body = ParseBlock();
        }
        else
        {
            MatchSemicolon();
        }

        return new FunctionDeclarationSyntax(_source, SpanFrom(start), modifiers, isGenerator, name, typeParameters, parameters, returnType, body);
    }

    private IReadOnlyList<ParameterSyntax> ParseParameters()
    {
        var result = new List<ParameterSyntax>();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        while (!At(SyntaxKind.CloseParenToken) && !At(SyntaxKind.EndOfFileToken))
        {
            result.Add(ParseParameter());
            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return result;
    }

    private ParameterSyntax ParseParameter()
    {
        var start = _current.Start;
        var modifiers = ParseModifiers();
        var isRest = Take(SyntaxKind.DotDotDotToken);
        var name = ParseIdentifierName("parameter name");
        var isOptional = Take(SyntaxKind.QuestionToken);
        TypeSyntax? type = null;
        ExpressionSyntax? initializer = null;
        if (Take(SyntaxKind.ColonToken))
        {
            type = ParseType();
        }

        if (Take(SyntaxKind.EqualsToken))
        {
            initializer = ParseAssignmentExpression();
        }

        return new ParameterSyntax(_source, SpanFrom(start), modifiers, isRest, name, isOptional, type, initializer);
    }

    private VariableStatementSyntax ParseVariableStatement(int start, SyntaxModifiers modifiers, bool consumeSemicolon)
    {
        var declarationList = ParseVariableDeclarationList();
        if (consumeSemicolon)
        {
            MatchSemicolon();
        }

        return new VariableStatementSyntax(_source, SpanFrom(start), modifiers, declarationList);
    }

    private VariableDeclarationListSyntax ParseVariableDeclarationList()
    {
        var start = _current.Start;
        var declarationKind = _current.Kind;
        NextToken();
        var declarations = new List<VariableDeclarationSyntax>();
        do
        {
            var declStart = _current.Start;
            var name = ParseIdentifierName("variable name");
            var hasExclamation = Take(SyntaxKind.ExclamationToken);
            TypeSyntax? type = null;
            ExpressionSyntax? initializer = null;
            if (Take(SyntaxKind.ColonToken))
            {
                type = ParseType();
            }

            if (Take(SyntaxKind.EqualsToken))
            {
                initializer = ParseAssignmentExpression();
            }

            declarations.Add(new VariableDeclarationSyntax(_source, SpanFrom(declStart), name, hasExclamation, type, initializer));
        }
        while (Take(SyntaxKind.CommaToken));

        return new VariableDeclarationListSyntax(_source, SpanFrom(start), declarationKind, declarations);
    }

    private BlockSyntax ParseBlock()
    {
        var start = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        var statements = new List<StatementSyntax>();
        while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var previous = _current.Start;
            statements.Add(ParseStatement());
            if (_current.Start == previous && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                NextToken();
            }
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new BlockSyntax(_source, SpanFrom(start), statements);
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        var start = _current.Start;
        Expect(SyntaxKind.ReturnKeyword, 1005, "'return' expected.");
        ExpressionSyntax? expression = null;
        if (!At(SyntaxKind.SemicolonToken) && !At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken) && !_current.PrecedingLineBreak)
        {
            expression = ParseExpression();
        }

        MatchSemicolon();
        return new ReturnStatementSyntax(_source, SpanFrom(start), expression);
    }

    private IfStatementSyntax ParseIfStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        var thenStatement = ParseStatement();
        StatementSyntax? elseStatement = null;
        if (Take(SyntaxKind.ElseKeyword))
        {
            elseStatement = ParseStatement();
        }

        return new IfStatementSyntax(_source, SpanFrom(start), condition, thenStatement, elseStatement);
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new WhileStatementSyntax(_source, SpanFrom(start), condition, ParseStatement());
    }

    private ForStatementSyntax ParseForStatement()
    {
        var start = _current.Start;
        NextToken();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        VariableDeclarationListSyntax? initializerDeclaration = null;
        ExpressionSyntax? initializerExpression = null;
        if (At(SyntaxKind.ConstKeyword) || At(SyntaxKind.LetKeyword) || At(SyntaxKind.VarKeyword))
        {
            initializerDeclaration = ParseVariableDeclarationList();
        }
        else if (!At(SyntaxKind.SemicolonToken))
        {
            initializerExpression = ParseExpression();
        }

        Expect(SyntaxKind.SemicolonToken, 1005, "';' expected.");
        ExpressionSyntax? condition = null;
        if (!At(SyntaxKind.SemicolonToken))
        {
            condition = ParseExpression();
        }

        Expect(SyntaxKind.SemicolonToken, 1005, "';' expected.");
        ExpressionSyntax? incrementor = null;
        if (!At(SyntaxKind.CloseParenToken))
        {
            incrementor = ParseExpression();
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return new ForStatementSyntax(_source, SpanFrom(start), initializerDeclaration, initializerExpression, condition, incrementor, ParseStatement());
    }

    private DoStatementSyntax ParseDoStatement()
    {
        var start = _current.Start;
        NextToken();
        var statement = ParseStatement();
        Expect(SyntaxKind.WhileKeyword, 1005, "'while' expected.");
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        var condition = ParseExpression();
        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        MatchSemicolon();
        return new DoStatementSyntax(_source, SpanFrom(start), statement, condition);
    }

    private ThrowStatementSyntax ParseThrowStatement()
    {
        var start = _current.Start;
        NextToken();
        var expression = ParseExpression();
        MatchSemicolon();
        return new ThrowStatementSyntax(_source, SpanFrom(start), expression);
    }

    private StatementSyntax ParseBreakOrContinue(SyntaxKind kind)
    {
        var start = _current.Start;
        NextToken();
        IdentifierNameSyntax? label = null;
        if (!_current.PrecedingLineBreak && At(SyntaxKind.Identifier))
        {
            label = ParseIdentifierName("label");
        }

        MatchSemicolon();
        var span = SpanFrom(start);
        return kind == SyntaxKind.BreakStatement
            ? new BreakStatementSyntax(_source, span, label)
            : new ContinueStatementSyntax(_source, span, label);
    }

    private ImportDeclarationSyntax ParseImportDeclaration()
    {
        var start = _current.Start;
        NextToken();
        var isTypeOnly = Take(SyntaxKind.TypeKeyword);
        var namedImports = new List<ImportSpecifierSyntax>();
        IdentifierNameSyntax? defaultImport = null;
        IdentifierNameSyntax? namespaceImport = null;

        if (!At(SyntaxKind.StringLiteral))
        {
            if (At(SyntaxKind.Identifier))
            {
                defaultImport = ParseIdentifierName("default import name");
                Take(SyntaxKind.CommaToken);
            }

            if (Take(SyntaxKind.AsteriskToken))
            {
                Expect(SyntaxKind.AsKeyword, 1005, "'as' expected.");
                namespaceImport = ParseIdentifierName("namespace import name");
            }
            else if (Take(SyntaxKind.OpenBraceToken))
            {
                while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
                {
                    var specifierStart = _current.Start;
                    var specifierTypeOnly = Take(SyntaxKind.TypeKeyword);
                    var imported = ParseIdentifierName("imported name");
                    var local = imported;
                    if (Take(SyntaxKind.AsKeyword))
                    {
                        local = ParseIdentifierName("local import name");
                    }

                    namedImports.Add(new ImportSpecifierSyntax(_source, SpanFrom(specifierStart), specifierTypeOnly, imported, local));
                    if (!Take(SyntaxKind.CommaToken))
                    {
                        break;
                    }
                }

                Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
            }

            Expect(SyntaxKind.FromKeyword, 1005, "'from' expected.");
        }

        var module = Expect(SyntaxKind.StringLiteral, 1005, "Module specifier expected.");
        MatchSemicolon();
        return new ImportDeclarationSyntax(_source, SpanFrom(start), isTypeOnly, namedImports, defaultImport, namespaceImport, _source.ToString(module.Span));
    }

    private ExportDeclarationSyntax ParseExportDeclaration(int start)
    {
        var isTypeOnly = Take(SyntaxKind.TypeKeyword);
        var namedExports = new List<ExportSpecifierSyntax>();
        if (Take(SyntaxKind.AsteriskToken))
        {
            if (Take(SyntaxKind.AsKeyword))
            {
                ParseIdentifierName("namespace export name");
            }
        }
        else
        {
            Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
            while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var specifierStart = _current.Start;
                var local = ParseIdentifierName("export name");
                var exported = local;
                if (Take(SyntaxKind.AsKeyword))
                {
                    exported = ParseIdentifierName("export alias");
                }

                namedExports.Add(new ExportSpecifierSyntax(_source, SpanFrom(specifierStart), local, exported));
                if (!Take(SyntaxKind.CommaToken))
                {
                    break;
                }
            }

            Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        }

        string? moduleSpecifier = null;
        if (Take(SyntaxKind.FromKeyword))
        {
            moduleSpecifier = _source.ToString(Expect(SyntaxKind.StringLiteral, 1005, "Module specifier expected.").Span);
        }

        MatchSemicolon();
        return new ExportDeclarationSyntax(_source, SpanFrom(start), isTypeOnly, namedExports, moduleSpecifier);
    }

    private TypeSyntax ParseType()
    {
        var checkType = ParseUnionType();
        if (!Take(SyntaxKind.ExtendsKeyword))
        {
            return checkType;
        }

        var extendsType = ParseUnionType();
        Expect(SyntaxKind.QuestionToken, 1005, "'?' expected.");
        var trueType = ParseType();
        Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
        var falseType = ParseType();
        return new ConditionalTypeSyntax(_source, TextSpan.FromBounds(checkType.Span.Start, falseType.Span.End), checkType, extendsType, trueType, falseType);
    }

    private TypeSyntax ParseUnionType()
    {
        var leading = Take(SyntaxKind.BarToken);
        var first = ParseIntersectionType();
        if (!At(SyntaxKind.BarToken))
        {
            return first;
        }

        var types = new List<TypeSyntax> { first };
        while (Take(SyntaxKind.BarToken))
        {
            types.Add(ParseIntersectionType());
        }

        return new UnionTypeSyntax(_source, TextSpan.FromBounds(leading ? first.Span.Start : first.Span.Start, types[^1].Span.End), types);
    }

    private TypeSyntax ParseIntersectionType()
    {
        var first = ParseTypeOperator();
        if (!At(SyntaxKind.AmpersandToken))
        {
            return first;
        }

        var types = new List<TypeSyntax> { first };
        while (Take(SyntaxKind.AmpersandToken))
        {
            types.Add(ParseTypeOperator());
        }

        return new IntersectionTypeSyntax(_source, TextSpan.FromBounds(first.Span.Start, types[^1].Span.End), types);
    }

    private TypeSyntax ParseTypeOperator()
    {
        var start = _current.Start;
        if (At(SyntaxKind.KeyOfKeyword) || At(SyntaxKind.UniqueKeyword) || At(SyntaxKind.ReadonlyKeyword))
        {
            var operatorKind = _current.Kind;
            NextToken();
            var operand = ParseTypeOperator();
            if (operatorKind == SyntaxKind.KeyOfKeyword)
            {
                return new KeyOfTypeSyntax(_source, TextSpan.FromBounds(start, operand.Span.End), operand);
            }

            return new TypeOperatorSyntax(_source, TextSpan.FromBounds(start, operand.Span.End), operatorKind, operand);
        }

        if (Take(SyntaxKind.InferKeyword))
        {
            var name = ParseIdentifierName("inferred type name");
            TypeSyntax? constraint = null;
            if (Take(SyntaxKind.ExtendsKeyword))
            {
                constraint = ParseUnionType();
            }

            return new InferTypeSyntax(_source, SpanFrom(start), name, constraint);
        }

        return ParsePostfixType();
    }

    private TypeSyntax ParsePostfixType()
    {
        var type = ParsePrimaryType();
        while (At(SyntaxKind.OpenBracketToken))
        {
            NextToken();
            if (Take(SyntaxKind.CloseBracketToken))
            {
                type = new ArrayTypeSyntax(_source, TextSpan.FromBounds(type.Span.Start, _lastEnd), type);
            }
            else
            {
                var index = ParseType();
                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                type = new IndexedAccessTypeSyntax(_source, TextSpan.FromBounds(type.Span.Start, _lastEnd), type, index);
            }
        }

        return type;
    }

    private TypeSyntax ParsePrimaryType()
    {
        var start = _current.Start;
        if (_current.Kind is SyntaxKind.AnyKeyword or SyntaxKind.UnknownKeyword or SyntaxKind.NumberKeyword or SyntaxKind.StringKeyword or
            SyntaxKind.BooleanKeyword or SyntaxKind.VoidKeyword or SyntaxKind.UndefinedKeyword or SyntaxKind.NullKeyword or SyntaxKind.NeverKeyword or
            SyntaxKind.ObjectKeyword or SyntaxKind.BigIntKeyword or SyntaxKind.SymbolKeyword)
        {
            var keyword = _current.Kind;
            var token = ConsumeToken();
            return new KeywordTypeSyntax(_source, token.Span, keyword);
        }

        if (At(SyntaxKind.StringLiteral) || At(SyntaxKind.NumericLiteral) || At(SyntaxKind.BigIntLiteral) || At(SyntaxKind.TrueKeyword) || At(SyntaxKind.FalseKeyword))
        {
            var literal = ParseLiteralExpression(allowNull: true);
            return new LiteralTypeSyntax(_source, literal.Span, literal);
        }

        if (At(SyntaxKind.ThisKeyword))
        {
            var token = ConsumeToken();
            return new ThisTypeSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.TypeOfKeyword))
        {
            NextToken();
            var name = ParseIdentifierName("entity name");
            return new TypeQuerySyntax(_source, SpanFrom(start), name);
        }

        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseObjectOrMappedType();
        }

        if (At(SyntaxKind.OpenBracketToken))
        {
            NextToken();
            var elements = new List<TypeSyntax>();
            while (!At(SyntaxKind.CloseBracketToken) && !At(SyntaxKind.EndOfFileToken))
            {
                var elementStart = _current.Start;
                var rest = Take(SyntaxKind.DotDotDotToken);
                var element = ParseType();
                if (Take(SyntaxKind.QuestionToken))
                {
                    element = new OptionalTypeSyntax(_source, SpanFrom(elementStart), element);
                }

                if (rest)
                {
                    element = new RestTypeSyntax(_source, SpanFrom(elementStart), element);
                }

                elements.Add(element);
                if (!Take(SyntaxKind.CommaToken))
                {
                    break;
                }
            }

            Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
            return new TupleTypeSyntax(_source, SpanFrom(start), elements);
        }

        if (At(SyntaxKind.OpenParenToken))
        {
            NextToken();
            var inner = ParseType();
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            return new ParenthesizedTypeSyntax(_source, SpanFrom(start), inner);
        }

        if (At(SyntaxKind.Identifier) || _current.Kind.IsKeyword())
        {
            var name = ParseIdentifierName("type name");
            var typeArguments = ParseTypeArguments();
            return new TypeReferenceSyntax(_source, SpanFrom(start), name, typeArguments);
        }

        var missing = AddMissingToken(SyntaxKind.Identifier, "Type expected.");
        return new KeywordTypeSyntax(_source, missing.Span, SyntaxKind.AnyKeyword);
    }

    private IReadOnlyList<TypeSyntax> ParseTypeArguments()
    {
        var result = new List<TypeSyntax>();
        if (!Take(SyntaxKind.LessThanToken))
        {
            return result;
        }

        while (!At(SyntaxKind.GreaterThanToken) && !At(SyntaxKind.GreaterThanGreaterThanToken) && !At(SyntaxKind.EndOfFileToken))
        {
            result.Add(ParseType());
            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        ExpectGreaterThan();
        return result;
    }

    private TypeSyntax ParseObjectOrMappedType()
    {
        var start = _current.Start;
        Expect(SyntaxKind.OpenBraceToken, 1005, "'{' expected.");
        if (At(SyntaxKind.OpenBracketToken) && PeekKind(1) == SyntaxKind.Identifier && PeekKind(2) == SyntaxKind.InKeyword ||
            At(SyntaxKind.ReadonlyKeyword) && PeekKind(1) == SyntaxKind.OpenBracketToken && PeekKind(2) == SyntaxKind.Identifier && PeekKind(3) == SyntaxKind.InKeyword ||
            At(SyntaxKind.PlusToken) && PeekKind(1) == SyntaxKind.ReadonlyKeyword || At(SyntaxKind.MinusToken) && PeekKind(1) == SyntaxKind.ReadonlyKeyword)
        {
            return ParseMappedType(start);
        }

        var members = ParseTypeMembersAfterOpenBrace();
        return new ObjectTypeSyntax(_source, SpanFrom(start), members);
    }

    private MappedTypeSyntax ParseMappedType(int start)
    {
        var modifiers = SyntaxModifiers.None;
        if (At(SyntaxKind.ReadonlyKeyword))
        {
            modifiers |= SyntaxModifiers.Readonly;
            NextToken();
        }
        else if (At(SyntaxKind.PlusToken) || At(SyntaxKind.MinusToken))
        {
            NextToken();
            Expect(SyntaxKind.ReadonlyKeyword, 1005, "'readonly' expected.");
            modifiers |= SyntaxModifiers.Readonly;
        }

        Expect(SyntaxKind.OpenBracketToken, 1005, "'[' expected.");
        var parameterName = ParseIdentifierName("mapped type parameter");
        Expect(SyntaxKind.InKeyword, 1005, "'in' expected.");
        var constraint = ParseType();
        TypeSyntax? nameType = null;
        if (Take(SyntaxKind.AsKeyword))
        {
            nameType = ParseType();
        }

        Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
        SyntaxKind? questionToken = null;
        if (At(SyntaxKind.PlusToken) || At(SyntaxKind.MinusToken))
        {
            NextToken();
        }

        if (At(SyntaxKind.QuestionToken))
        {
            questionToken = _current.Kind;
            NextToken();
        }

        TypeSyntax? valueType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            valueType = ParseType();
        }

        MatchSemicolonOrComma();
        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new MappedTypeSyntax(_source, SpanFrom(start), modifiers, parameterName, constraint, nameType, questionToken, valueType);
    }

    private IReadOnlyList<TypeElementSyntax> ParseTypeMembers(SyntaxKind openToken, SyntaxKind closeToken)
    {
        Expect(openToken, 1005, $"'{(openToken == SyntaxKind.OpenBraceToken ? "{" : openToken.GetText())}' expected.");
        return ParseTypeMembersAfterOpenBrace(closeToken);
    }

    private IReadOnlyList<TypeElementSyntax> ParseTypeMembersAfterOpenBrace(SyntaxKind closeToken = SyntaxKind.CloseBraceToken)
    {
        var members = new List<TypeElementSyntax>();
        while (!At(closeToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var start = _current.Start;
            var modifiers = ParseModifiers();
            if (At(SyntaxKind.OpenBracketToken))
            {
                NextToken();
                var parameterName = ParseIdentifierName("index signature parameter");
                Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
                var keyType = ParseType();
                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
                var valueType = ParseType();
                MatchSemicolonOrComma();
                members.Add(new IndexSignatureSyntax(_source, SpanFrom(start), modifiers, parameterName, keyType, valueType));
                continue;
            }

            var name = ParsePropertyName();
            var optional = Take(SyntaxKind.QuestionToken);
            TypeSyntax? type = null;
            if (Take(SyntaxKind.ColonToken))
            {
                type = ParseType();
            }
            else if (At(SyntaxKind.OpenParenToken))
            {
                // Method signatures are represented as a property with a function type only in later slices.
                var parameters = ParseParameters();
                TypeSyntax? returnType = null;
                if (Take(SyntaxKind.ColonToken))
                {
                    returnType = ParseType();
                }

                type = new FunctionTypeSyntax(_source, SpanFrom(name.Span.Start), [], parameters, returnType);
            }

            MatchSemicolonOrComma();
            members.Add(new PropertySignatureSyntax(_source, SpanFrom(start), modifiers, name, optional, type));
        }

        Expect(closeToken, 1005, closeToken == SyntaxKind.CloseBraceToken ? "'}' expected." : "Unterminated type declaration.");
        return members;
    }

    private IdentifierNameSyntax ParsePropertyName()
    {
        if (At(SyntaxKind.StringLiteral) || At(SyntaxKind.NumericLiteral) || At(SyntaxKind.Identifier) || _current.Kind.IsKeyword())
        {
            var token = ConsumeToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        return MissingIdentifier("property name");
    }

    private ExpressionSyntax ParseExpression()
    {
        var expression = ParseAssignmentExpression();
        while (Take(SyntaxKind.CommaToken))
        {
            var right = ParseAssignmentExpression();
            expression = new BinaryExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, right.Span.End), expression, SyntaxKind.CommaToken, right);
        }

        return expression;
    }

    private ExpressionSyntax ParseAssignmentExpression()
    {
        var arrow = TryParseArrowFunction();
        if (arrow is not null)
        {
            return arrow;
        }

        var left = ParseConditionalExpression();
        if (!IsAssignmentOperator(_current.Kind))
        {
            return left;
        }

        var operatorToken = _current.Kind;
        NextToken();
        var right = ParseAssignmentExpression();
        return new AssignmentExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, right.Span.End), left, operatorToken, right);
    }

    private ArrowFunctionSyntax? TryParseArrowFunction()
    {
        var start = _current.Start;
        if (At(SyntaxKind.Identifier) && PeekKind(1) == SyntaxKind.EqualsGreaterThanToken)
        {
            var parameter = new ParameterSyntax(_source, _current.Span, SyntaxModifiers.None, false, ParseIdentifierName("parameter"), false, null, null);
            NextToken();
            return ParseArrowBody(start, SyntaxModifiers.None, [parameter]);
        }

        if (!At(SyntaxKind.OpenParenToken))
        {
            return null;
        }

        if (!LooksLikeArrowFunction())
        {
            return null;
        }

        var parameters = ParseParameters();
        TypeSyntax? returnType = null;
        if (Take(SyntaxKind.ColonToken))
        {
            returnType = ParseType();
        }

        Expect(SyntaxKind.EqualsGreaterThanToken, 1005, "'=>' expected.");
        return ParseArrowBody(start, SyntaxModifiers.None, parameters, returnType);
    }

    private bool LooksLikeArrowFunction()
    {
        var state = CaptureState();
        var depth = 0;
        try
        {
            while (!At(SyntaxKind.EndOfFileToken))
            {
                if (At(SyntaxKind.OpenParenToken) || At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenBraceToken))
                {
                    depth++;
                    NextToken();
                    continue;
                }

                if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.CloseBraceToken))
                {
                    depth--;
                    NextToken();
                    if (depth != 0)
                    {
                        continue;
                    }

                    if (At(SyntaxKind.EqualsGreaterThanToken))
                    {
                        return true;
                    }

                    if (!Take(SyntaxKind.ColonToken))
                    {
                        return false;
                    }

                    var returnTypeDepth = 0;
                    while (!At(SyntaxKind.EndOfFileToken))
                    {
                        if (At(SyntaxKind.EqualsGreaterThanToken) && returnTypeDepth == 0)
                        {
                            return true;
                        }

                        if (returnTypeDepth == 0 && At(SyntaxKind.SemicolonToken) || returnTypeDepth == 0 && At(SyntaxKind.EqualsToken) || returnTypeDepth == 0 && At(SyntaxKind.CommaToken))
                        {
                            return false;
                        }

                        if (At(SyntaxKind.OpenParenToken) || At(SyntaxKind.OpenBracketToken) || At(SyntaxKind.OpenBraceToken) || At(SyntaxKind.LessThanToken))
                        {
                            returnTypeDepth++;
                        }
                        else if (At(SyntaxKind.CloseParenToken) || At(SyntaxKind.CloseBracketToken) || At(SyntaxKind.CloseBraceToken) || At(SyntaxKind.GreaterThanToken))
                        {
                            returnTypeDepth--;
                        }

                        NextToken();
                    }

                    return false;
                }

                if (depth == 0)
                {
                    return false;
                }

                NextToken();
            }

            return false;
        }
        finally
        {
            RestoreState(state);
        }
    }

    private ArrowFunctionSyntax ParseArrowBody(int start, SyntaxModifiers modifiers, IReadOnlyList<ParameterSyntax> parameters, TypeSyntax? returnType = null)
    {
        SyntaxNode body = At(SyntaxKind.OpenBraceToken) ? ParseBlock() : ParseAssignmentExpression();
        return new ArrowFunctionSyntax(_source, SpanFrom(start), modifiers, parameters, returnType, body);
    }

    private ExpressionSyntax ParseConditionalExpression()
    {
        var condition = ParseBinaryExpression(1);
        if (!Take(SyntaxKind.QuestionToken))
        {
            return condition;
        }

        var whenTrue = ParseAssignmentExpression();
        Expect(SyntaxKind.ColonToken, 1005, "':' expected.");
        var whenFalse = ParseAssignmentExpression();
        return new ConditionalExpressionSyntax(_source, TextSpan.FromBounds(condition.Span.Start, whenFalse.Span.End), condition, whenTrue, whenFalse);
    }

    private ExpressionSyntax ParseBinaryExpression(int minimumPrecedence)
    {
        var left = ParseUnaryExpression();
        while (true)
        {
            if (At(SyntaxKind.AsKeyword) || At(SyntaxKind.SatisfiesKeyword))
            {
                if (9 < minimumPrecedence)
                {
                    break;
                }

                var satisfies = At(SyntaxKind.SatisfiesKeyword);
                NextToken();
                var type = ParseType();
                left = new AsExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, type.Span.End), left, type, satisfies);
                continue;
            }

            var precedence = GetBinaryPrecedence(_current.Kind);
            if (precedence < minimumPrecedence)
            {
                break;
            }

            var operatorToken = _current.Kind;
            NextToken();
            var rightPrecedence = operatorToken == SyntaxKind.AsteriskAsteriskToken ? precedence : precedence + 1;
            var right = ParseBinaryExpression(rightPrecedence);
            left = new BinaryExpressionSyntax(_source, TextSpan.FromBounds(left.Span.Start, right.Span.End), left, operatorToken, right);
        }

        return left;
    }

    private ExpressionSyntax ParseUnaryExpression()
    {
        var start = _current.Start;
        if (_current.Kind is SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken or SyntaxKind.ExclamationToken or
            SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken or SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or SyntaxKind.AwaitKeyword)
        {
            var operatorToken = _current.Kind;
            NextToken();
            var operand = ParseUnaryExpression();
            return new PrefixUnaryExpressionSyntax(_source, SpanFrom(start), operatorToken, operand);
        }

        if (Take(SyntaxKind.NewKeyword))
        {
            var expression = ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: false);
            var typeArguments = new List<TypeSyntax>();
            if (At(SyntaxKind.LessThanToken))
            {
                typeArguments.AddRange(ParseTypeArguments());
            }

            IReadOnlyList<ExpressionSyntax> arguments = [];
            if (At(SyntaxKind.OpenParenToken))
            {
                arguments = ParseArguments();
            }

            return new NewExpressionSyntax(_source, SpanFrom(start), expression, typeArguments, arguments);
        }

        return ParsePostfixExpression(ParsePrimaryExpression(), allowCalls: true);
    }

    private ExpressionSyntax ParsePostfixExpression(ExpressionSyntax expression, bool allowCalls)
    {
        while (true)
        {
            if (allowCalls && At(SyntaxKind.OpenParenToken))
            {
                var arguments = ParseArguments();
                expression = new CallExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, [], arguments);
                continue;
            }

            var optional = At(SyntaxKind.QuestionDotToken);
            if (optional || At(SyntaxKind.DotToken))
            {
                NextToken();
                var name = At(SyntaxKind.PrivateIdentifier) ? ParsePrivateIdentifierName() : ParseIdentifierName("property name");
                expression = new PropertyAccessExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, name.Span.End), expression, name, optional);
                continue;
            }

            if (optional || At(SyntaxKind.OpenBracketToken))
            {
                if (optional)
                {
                    NextToken();
                }
                else
                {
                    NextToken();
                }

                var argument = ParseExpression();
                Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
                expression = new ElementAccessExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, argument, optional);
                continue;
            }

            if (At(SyntaxKind.PlusPlusToken) || At(SyntaxKind.MinusMinusToken))
            {
                var operatorToken = _current.Kind;
                NextToken();
                expression = new PostfixUnaryExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression, operatorToken);
                continue;
            }

            if (At(SyntaxKind.ExclamationToken) && !_current.PrecedingLineBreak)
            {
                NextToken();
                expression = new NonNullExpressionSyntax(_source, TextSpan.FromBounds(expression.Span.Start, _lastEnd), expression);
                continue;
            }

            break;
        }

        return expression;
    }

    private ExpressionSyntax ParsePrimaryExpression()
    {
        var start = _current.Start;
        if (At(SyntaxKind.Identifier))
        {
            var token = ConsumeToken();
            return new IdentifierExpressionSyntax(_source, token.Span);
        }

        if (At(SyntaxKind.ThisKeyword))
        {
            return new ThisExpressionSyntax(_source, ConsumeToken().Span);
        }

        if (At(SyntaxKind.SuperKeyword))
        {
            return new SuperExpressionSyntax(_source, ConsumeToken().Span);
        }

        if (At(SyntaxKind.StringLiteral) || At(SyntaxKind.NumericLiteral) || At(SyntaxKind.BigIntLiteral) || At(SyntaxKind.NoSubstitutionTemplateLiteral) ||
            At(SyntaxKind.TrueKeyword) || At(SyntaxKind.FalseKeyword) || At(SyntaxKind.NullKeyword))
        {
            return ParseLiteralExpression(allowNull: true);
        }

        if (At(SyntaxKind.OpenParenToken))
        {
            NextToken();
            var inner = ParseExpression();
            Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
            return new ParenthesizedExpressionSyntax(_source, SpanFrom(start), inner);
        }

        if (At(SyntaxKind.OpenBracketToken))
        {
            return ParseArrayLiteral();
        }

        if (At(SyntaxKind.OpenBraceToken))
        {
            return ParseObjectLiteral();
        }

        if (At(SyntaxKind.FunctionKeyword))
        {
            return ParseFunctionExpression();
        }

        var missing = AddMissingToken(SyntaxKind.Identifier, "Expression expected.");
        return new IdentifierExpressionSyntax(_source, missing.Span);
    }

    private ExpressionSyntax ParseLiteralExpression(bool allowNull)
    {
        var token = ConsumeToken();
        var kind = token.Kind switch
        {
            SyntaxKind.StringLiteral or SyntaxKind.NoSubstitutionTemplateLiteral => SyntaxKind.StringLiteralExpression,
            SyntaxKind.NumericLiteral => SyntaxKind.NumericLiteralExpression,
            SyntaxKind.BigIntLiteral => SyntaxKind.BigIntLiteralExpression,
            SyntaxKind.TrueKeyword => SyntaxKind.TrueLiteralExpression,
            SyntaxKind.FalseKeyword => SyntaxKind.FalseLiteralExpression,
            SyntaxKind.NullKeyword when allowNull => SyntaxKind.NullLiteralExpression,
            _ => SyntaxKind.StringLiteralExpression,
        };
        return new LiteralExpressionSyntax(_source, token.Span, kind, _source.ToString(token.Span));
    }

    private ArrayLiteralExpressionSyntax ParseArrayLiteral()
    {
        var start = _current.Start;
        NextToken();
        var elements = new List<ExpressionSyntax>();
        var trailingComma = false;
        while (!At(SyntaxKind.CloseBracketToken) && !At(SyntaxKind.EndOfFileToken))
        {
            elements.Add(ParseAssignmentExpression());
            if (!Take(SyntaxKind.CommaToken))
            {
                trailingComma = false;
                break;
            }

            trailingComma = true;
        }

        Expect(SyntaxKind.CloseBracketToken, 1005, "']' expected.");
        return new ArrayLiteralExpressionSyntax(_source, SpanFrom(start), elements, trailingComma);
    }

    private ObjectLiteralExpressionSyntax ParseObjectLiteral()
    {
        var start = _current.Start;
        NextToken();
        var properties = new List<ObjectLiteralElementSyntax>();
        while (!At(SyntaxKind.CloseBraceToken) && !At(SyntaxKind.EndOfFileToken))
        {
            var propertyStart = _current.Start;
            var name = ParsePropertyName();
            if (Take(SyntaxKind.ColonToken))
            {
                var initializer = ParseAssignmentExpression();
                properties.Add(new PropertyAssignmentSyntax(_source, SpanFrom(propertyStart), name, initializer));
            }
            else
            {
                properties.Add(new ShorthandPropertyAssignmentSyntax(_source, SpanFrom(propertyStart), name));
            }

            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        Expect(SyntaxKind.CloseBraceToken, 1005, "'}' expected.");
        return new ObjectLiteralExpressionSyntax(_source, SpanFrom(start), properties);
    }

    private ExpressionSyntax ParseFunctionExpression()
    {
        // Reuse the declaration grammar while keeping a dedicated function symbol on the caller side later.
        var start = _current.Start;
        var declaration = ParseFunctionDeclaration(start, SyntaxModifiers.None);
        return new FunctionExpressionSyntax(_source, declaration.Span, declaration);
    }

    private IReadOnlyList<ExpressionSyntax> ParseArguments()
    {
        var result = new List<ExpressionSyntax>();
        Expect(SyntaxKind.OpenParenToken, 1005, "'(' expected.");
        while (!At(SyntaxKind.CloseParenToken) && !At(SyntaxKind.EndOfFileToken))
        {
            result.Add(ParseAssignmentExpression());
            if (!Take(SyntaxKind.CommaToken))
            {
                break;
            }
        }

        Expect(SyntaxKind.CloseParenToken, 1005, "')' expected.");
        return result;
    }

    private IdentifierNameSyntax ParseIdentifierName(string expected)
    {
        if (At(SyntaxKind.Identifier) || _current.Kind.IsKeyword())
        {
            var token = ConsumeToken();
            return new IdentifierNameSyntax(_source, token.Span, token.Kind != SyntaxKind.Identifier);
        }

        return MissingIdentifier(expected);
    }

    private IdentifierNameSyntax ParsePrivateIdentifierName()
    {
        if (At(SyntaxKind.PrivateIdentifier))
        {
            return new IdentifierNameSyntax(_source, ConsumeToken().Span, isKeyword: false);
        }

        return MissingIdentifier("private identifier");
    }

    private IdentifierNameSyntax MissingIdentifier(string expected)
    {
        var token = AddMissingToken(SyntaxKind.Identifier, $"{expected} expected.");
        return new IdentifierNameSyntax(_source, token.Span);
    }

    private Token AddMissingToken(SyntaxKind kind, string message)
    {
        var position = _current.Start;
        _diagnostics.ReportError(_source, new TextSpan(position, 0), 1003, message);
        return new Token(kind, position, position, position, false);
    }

    private Token Expect(SyntaxKind kind, int code, string message)
    {
        if (At(kind))
        {
            return ConsumeToken();
        }

        var position = _current.Start;
        _diagnostics.ReportError(_source, new TextSpan(position, 0), code, message);
        return new Token(kind, position, position, position, false);
    }

    private void ExpectGreaterThan()
    {
        if (At(SyntaxKind.GreaterThanToken))
        {
            ConsumeToken();
            return;
        }

        if (At(SyntaxKind.GreaterThanGreaterThanToken))
        {
            // Split the first '>' and leave the second one as the current token.
            var token = _current;
            _current = new Token(SyntaxKind.GreaterThanToken, token.FullStart + 1, token.Start + 1, token.End, token.PrecedingLineBreak);
            _lastEnd = token.Start + 1;
            return;
        }

        Expect(SyntaxKind.GreaterThanToken, 1005, "'>' expected.");
    }

    private bool Take(SyntaxKind kind)
    {
        if (!At(kind))
        {
            return false;
        }

        NextToken();
        return true;
    }

    private Token ConsumeToken()
    {
        var token = _current;
        _lastEnd = token.End;
        NextToken();
        return token;
    }

    private void MatchSemicolon()
    {
        if (At(SyntaxKind.SemicolonToken))
        {
            ConsumeToken();
        }
    }

    private void MatchSemicolonOrComma()
    {
        if (At(SyntaxKind.SemicolonToken) || At(SyntaxKind.CommaToken))
        {
            ConsumeToken();
        }
    }

    private void NextToken()
    {
        _scanner.NextToken();
        _current = _scanner.Token;
    }

    private bool At(SyntaxKind kind) => _current.Kind == kind;

    private SyntaxKind PeekKind(int offset)
    {
        var state = CaptureState();
        for (var i = 0; i < offset; i++)
        {
            _scanner.NextToken();
            _current = _scanner.Token;
            if (_current.Kind == SyntaxKind.EndOfFileToken)
            {
                break;
            }
        }

        var kind = _current.Kind;
        RestoreState(state);
        return kind;
    }

    private ParserState CaptureState() => new(_scanner.CaptureState(), _current, _lastEnd);

    private void RestoreState(ParserState state)
    {
        _scanner.RestoreState(state.ScannerState);
        _current = state.Current;
        _lastEnd = state.LastEnd;
    }

    private TextSpan SpanFrom(int start) => TextSpan.FromBounds(start, Math.Max(start, _lastEnd));

    private static bool ContainsImportOrExport(SyntaxNode node) => node switch
    {
        ImportDeclarationSyntax or ExportDeclarationSyntax or ExportAssignmentSyntax => true,
        InterfaceDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        TypeAliasDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        VariableStatementSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        FunctionDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        _ => false,
    };

    private static bool HasExport(SyntaxNode node) => node switch
    {
        ExportDeclarationSyntax or ExportAssignmentSyntax => true,
        InterfaceDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        TypeAliasDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        VariableStatementSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        FunctionDeclarationSyntax declaration => (declaration.Modifiers & SyntaxModifiers.Export) != 0,
        _ => false,
    };

    private static bool IsAssignmentOperator(SyntaxKind kind) => kind is
        SyntaxKind.EqualsToken or SyntaxKind.PlusEqualsToken or SyntaxKind.MinusEqualsToken or SyntaxKind.AsteriskEqualsToken or
        SyntaxKind.AsteriskAsteriskEqualsToken or SyntaxKind.SlashEqualsToken or SyntaxKind.PercentEqualsToken or
        SyntaxKind.LessThanLessThanEqualsToken or SyntaxKind.GreaterThanGreaterThanEqualsToken or SyntaxKind.GreaterThanGreaterThanGreaterThanEqualsToken or
        SyntaxKind.AmpersandEqualsToken or SyntaxKind.BarEqualsToken or SyntaxKind.CaretEqualsToken or
        SyntaxKind.AmpersandAmpersandEqualsToken or SyntaxKind.BarBarEqualsToken or SyntaxKind.QuestionQuestionEqualsToken;

    private static int GetBinaryPrecedence(SyntaxKind kind) => kind switch
    {
        SyntaxKind.QuestionQuestionToken => 1,
        SyntaxKind.BarBarToken => 2,
        SyntaxKind.AmpersandAmpersandToken => 3,
        SyntaxKind.BarToken => 4,
        SyntaxKind.CaretToken => 5,
        SyntaxKind.AmpersandToken => 6,
        SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken => 7,
        SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword => 8,
        SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken => 9,
        SyntaxKind.PlusToken or SyntaxKind.MinusToken => 10,
        SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken => 11,
        SyntaxKind.AsteriskAsteriskToken => 12,
        _ => -1,
    };

    private readonly record struct ParserState(ScannerState ScannerState, Token Current, int LastEnd);

}

