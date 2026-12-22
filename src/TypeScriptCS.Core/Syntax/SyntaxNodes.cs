using TypeScriptCS.Text;

namespace TypeScriptCS.Syntax;

[Flags]
public enum SyntaxModifiers
{
    None = 0,
    Export = 1 << 0,
    Default = 1 << 1,
    Declare = 1 << 2,
    Abstract = 1 << 3,
    Async = 1 << 4,
    Public = 1 << 5,
    Private = 1 << 6,
    Protected = 1 << 7,
    Readonly = 1 << 8,
    Static = 1 << 9,
}

public abstract class SyntaxNode
{
    protected SyntaxNode(SyntaxKind kind, SourceText source, TextSpan span)
    {
        Kind = kind;
        Source = source;
        Span = span;
    }

    public SyntaxKind Kind { get; }

    public SourceText Source { get; }

    public TextSpan Span { get; }

    public string Text => Source.ToString(Span);
}

public sealed class IdentifierNameSyntax(SourceText source, TextSpan span, bool isKeyword = false)
    : SyntaxNode(SyntaxKind.IdentifierName, source, span)
{
    public bool IsKeyword { get; } = isKeyword;
    public string Value => Text;
}

public abstract class StatementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public abstract class ExpressionSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public abstract class TypeSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public abstract class TypeElementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public sealed class SourceFileSyntax(
    SourceText source,
    IReadOnlyList<StatementSyntax> statements,
    bool isExternalModule,
    bool hasAnyExport)
    : SyntaxNode(SyntaxKind.SourceFile, source, new TextSpan(0, source.Length))
{
    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
    public bool IsExternalModule { get; } = isExternalModule;
    public bool HasAnyExport { get; } = hasAnyExport;
}

public sealed class TypeParameterSyntax(
    SourceText source,
    TextSpan span,
    IdentifierNameSyntax name,
    TypeSyntax? constraint,
    TypeSyntax? @default)
    : SyntaxNode(SyntaxKind.TypeParameter, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public TypeSyntax? Constraint { get; } = constraint;
    public TypeSyntax? Default { get; } = @default;
}

public sealed class InterfaceDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<TypeSyntax> extends,
    IReadOnlyList<TypeElementSyntax> members)
    : StatementSyntax(SyntaxKind.InterfaceDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<TypeSyntax> Extends { get; } = extends;
    public IReadOnlyList<TypeElementSyntax> Members { get; } = members;
}

public sealed class TypeAliasDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    TypeSyntax type)
    : StatementSyntax(SyntaxKind.TypeAliasDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public TypeSyntax Type { get; } = type;
}

public sealed class VariableStatementSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    VariableDeclarationListSyntax declarationList)
    : StatementSyntax(SyntaxKind.VariableStatement, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public VariableDeclarationListSyntax DeclarationList { get; } = declarationList;
}

public sealed class VariableDeclarationListSyntax(
    SourceText source,
    TextSpan span,
    SyntaxKind declarationKind,
    IReadOnlyList<VariableDeclarationSyntax> declarations)
    : SyntaxNode(SyntaxKind.VariableDeclarationList, source, span)
{
    public SyntaxKind DeclarationKind { get; } = declarationKind;
    public IReadOnlyList<VariableDeclarationSyntax> Declarations { get; } = declarations;
}

public sealed class VariableDeclarationSyntax(
    SourceText source,
    TextSpan span,
    IdentifierNameSyntax name,
    bool hasExclamation,
    TypeSyntax? type,
    ExpressionSyntax? initializer)
    : SyntaxNode(SyntaxKind.VariableDeclaration, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public bool HasExclamation { get; } = hasExclamation;
    public TypeSyntax? Type { get; } = type;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class ParameterSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isRest,
    IdentifierNameSyntax name,
    bool isOptional,
    TypeSyntax? type,
    ExpressionSyntax? initializer)
    : SyntaxNode(SyntaxKind.Parameter, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public bool IsRest { get; } = isRest;
    public IdentifierNameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public TypeSyntax? Type { get; } = type;
    public ExpressionSyntax? Initializer { get; } = initializer;
}

public sealed class FunctionDeclarationSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    bool isGenerator,
    IdentifierNameSyntax name,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    BlockSyntax? body)
    : StatementSyntax(SyntaxKind.FunctionDeclaration, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public bool IsGenerator { get; } = isGenerator;
    public IdentifierNameSyntax Name { get; } = name;
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public BlockSyntax? Body { get; } = body;
}

public sealed class BlockSyntax(SourceText source, TextSpan span, IReadOnlyList<StatementSyntax> statements)
    : StatementSyntax(SyntaxKind.Block, source, span)
{
    public IReadOnlyList<StatementSyntax> Statements { get; } = statements;
}

public sealed class ExpressionStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : StatementSyntax(SyntaxKind.ExpressionStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class ReturnStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax? expression)
    : StatementSyntax(SyntaxKind.ReturnStatement, source, span)
{
    public ExpressionSyntax? Expression { get; } = expression;
}

public sealed class IfStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, StatementSyntax thenStatement, StatementSyntax? elseStatement)
    : StatementSyntax(SyntaxKind.IfStatement, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public StatementSyntax ThenStatement { get; } = thenStatement;
    public StatementSyntax? ElseStatement { get; } = elseStatement;
}

public sealed class WhileStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, StatementSyntax statement)
    : StatementSyntax(SyntaxKind.WhileStatement, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class ForStatementSyntax(
    SourceText source,
    TextSpan span,
    VariableDeclarationListSyntax? initializerDeclaration,
    ExpressionSyntax? initializerExpression,
    ExpressionSyntax? condition,
    ExpressionSyntax? incrementor,
    StatementSyntax statement)
    : StatementSyntax(SyntaxKind.ForStatement, source, span)
{
    public VariableDeclarationListSyntax? InitializerDeclaration { get; } = initializerDeclaration;
    public ExpressionSyntax? InitializerExpression { get; } = initializerExpression;
    public ExpressionSyntax? Condition { get; } = condition;
    public ExpressionSyntax? Incrementor { get; } = incrementor;
    public StatementSyntax Statement { get; } = statement;
}

public sealed class DoStatementSyntax(SourceText source, TextSpan span, StatementSyntax statement, ExpressionSyntax condition)
    : StatementSyntax(SyntaxKind.DoStatement, source, span)
{
    public StatementSyntax Statement { get; } = statement;
    public ExpressionSyntax Condition { get; } = condition;
}

public sealed class ThrowStatementSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : StatementSyntax(SyntaxKind.ThrowStatement, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class BreakStatementSyntax(SourceText source, TextSpan span, IdentifierNameSyntax? label)
    : StatementSyntax(SyntaxKind.BreakStatement, source, span)
{
    public IdentifierNameSyntax? Label { get; } = label;
}

public sealed class ContinueStatementSyntax(SourceText source, TextSpan span, IdentifierNameSyntax? label)
    : StatementSyntax(SyntaxKind.ContinueStatement, source, span)
{
    public IdentifierNameSyntax? Label { get; } = label;
}

public sealed class EmptyStatementSyntax(SourceText source, TextSpan span)
    : StatementSyntax(SyntaxKind.EmptyStatement, source, span);

public sealed class ImportSpecifierSyntax(SourceText source, TextSpan span, bool isTypeOnly, IdentifierNameSyntax importedName, IdentifierNameSyntax localName)
    : SyntaxNode(SyntaxKind.ImportSpecifier, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IdentifierNameSyntax ImportedName { get; } = importedName;
    public IdentifierNameSyntax LocalName { get; } = localName;
}

public sealed class ImportDeclarationSyntax(
    SourceText source,
    TextSpan span,
    bool isTypeOnly,
    IReadOnlyList<ImportSpecifierSyntax> namedImports,
    IdentifierNameSyntax? defaultImport,
    IdentifierNameSyntax? namespaceImport,
    string moduleSpecifier)
    : StatementSyntax(SyntaxKind.ImportDeclaration, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IReadOnlyList<ImportSpecifierSyntax> NamedImports { get; } = namedImports;
    public IdentifierNameSyntax? DefaultImport { get; } = defaultImport;
    public IdentifierNameSyntax? NamespaceImport { get; } = namespaceImport;
    public string ModuleSpecifier { get; } = moduleSpecifier;
}

public sealed class ExportSpecifierSyntax(SourceText source, TextSpan span, IdentifierNameSyntax localName, IdentifierNameSyntax exportedName)
    : SyntaxNode(SyntaxKind.ExportSpecifier, source, span)
{
    public IdentifierNameSyntax LocalName { get; } = localName;
    public IdentifierNameSyntax ExportedName { get; } = exportedName;
}

public sealed class ExportDeclarationSyntax(
    SourceText source,
    TextSpan span,
    bool isTypeOnly,
    IReadOnlyList<ExportSpecifierSyntax> namedExports,
    string? moduleSpecifier)
    : StatementSyntax(SyntaxKind.ExportDeclaration, source, span)
{
    public bool IsTypeOnly { get; } = isTypeOnly;
    public IReadOnlyList<ExportSpecifierSyntax> NamedExports { get; } = namedExports;
    public string? ModuleSpecifier { get; } = moduleSpecifier;
}

public sealed class ExportAssignmentSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : StatementSyntax(SyntaxKind.ExportAssignment, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

// Type syntax.

public sealed class KeywordTypeSyntax(SourceText source, TextSpan span, SyntaxKind keyword)
    : TypeSyntax(KeywordToTypeKind(keyword), source, span)
{
    public SyntaxKind Keyword => Kind switch
    {
        SyntaxKind.AnyType => SyntaxKind.AnyKeyword,
        SyntaxKind.UnknownType => SyntaxKind.UnknownKeyword,
        SyntaxKind.NumberType => SyntaxKind.NumberKeyword,
        SyntaxKind.StringType => SyntaxKind.StringKeyword,
        SyntaxKind.BooleanType => SyntaxKind.BooleanKeyword,
        SyntaxKind.VoidType => SyntaxKind.VoidKeyword,
        SyntaxKind.UndefinedType => SyntaxKind.UndefinedKeyword,
        SyntaxKind.NullType => SyntaxKind.NullKeyword,
        SyntaxKind.NeverType => SyntaxKind.NeverKeyword,
        SyntaxKind.ObjectKeywordType => SyntaxKind.ObjectKeyword,
        SyntaxKind.BigIntType => SyntaxKind.BigIntKeyword,
        SyntaxKind.SymbolType => SyntaxKind.SymbolKeyword,
        _ => keyword,
    };

    private static SyntaxKind KeywordToTypeKind(SyntaxKind keyword) => keyword switch
    {
        SyntaxKind.AnyKeyword => SyntaxKind.AnyType,
        SyntaxKind.UnknownKeyword => SyntaxKind.UnknownType,
        SyntaxKind.NumberKeyword => SyntaxKind.NumberType,
        SyntaxKind.StringKeyword => SyntaxKind.StringType,
        SyntaxKind.BooleanKeyword => SyntaxKind.BooleanType,
        SyntaxKind.VoidKeyword => SyntaxKind.VoidType,
        SyntaxKind.UndefinedKeyword => SyntaxKind.UndefinedType,
        SyntaxKind.NullKeyword => SyntaxKind.NullType,
        SyntaxKind.NeverKeyword => SyntaxKind.NeverType,
        SyntaxKind.ObjectKeyword => SyntaxKind.ObjectKeywordType,
        SyntaxKind.BigIntKeyword => SyntaxKind.BigIntType,
        SyntaxKind.SymbolKeyword => SyntaxKind.SymbolType,
        _ => keyword,
    };
}

public sealed class TypeReferenceSyntax(SourceText source, TextSpan span, IdentifierNameSyntax typeName, IReadOnlyList<TypeSyntax> typeArguments)
    : TypeSyntax(SyntaxKind.TypeReference, source, span)
{
    public IdentifierNameSyntax TypeName { get; } = typeName;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
}

public sealed class ArrayTypeSyntax(SourceText source, TextSpan span, TypeSyntax elementType, bool isReadonly = false, SyntaxKind? operatorKeyword = null)
    : TypeSyntax(SyntaxKind.ArrayType, source, span)
{
    public TypeSyntax ElementType { get; } = elementType;
    public bool IsReadonly { get; } = isReadonly;
    public SyntaxKind? OperatorKeyword { get; } = operatorKeyword;
}

public sealed class TupleTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> elements, bool isReadonly = false)
    : TypeSyntax(SyntaxKind.TupleType, source, span)
{
    public IReadOnlyList<TypeSyntax> Elements { get; } = elements;
    public bool IsReadonly { get; } = isReadonly;
}

public sealed class UnionTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> types)
    : TypeSyntax(SyntaxKind.UnionType, source, span)
{
    public IReadOnlyList<TypeSyntax> Types { get; } = types;
}

public sealed class IntersectionTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeSyntax> types)
    : TypeSyntax(SyntaxKind.IntersectionType, source, span)
{
    public IReadOnlyList<TypeSyntax> Types { get; } = types;
}

public sealed class ParenthesizedTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.ParenthesizedType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class LiteralTypeSyntax(SourceText source, TextSpan span, ExpressionSyntax literal)
    : TypeSyntax(SyntaxKind.LiteralType, source, span)
{
    public ExpressionSyntax Literal { get; } = literal;
}

public sealed class ObjectTypeSyntax(SourceText source, TextSpan span, IReadOnlyList<TypeElementSyntax> members)
    : TypeSyntax(SyntaxKind.ObjectType, source, span)
{
    public IReadOnlyList<TypeElementSyntax> Members { get; } = members;
}

public sealed class PropertySignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax name,
    bool isOptional,
    TypeSyntax? type)
    : TypeElementSyntax(SyntaxKind.PropertySignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
    public TypeSyntax? Type { get; } = type;
}

public sealed class IndexSignatureSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax parameterName,
    TypeSyntax keyType,
    TypeSyntax valueType)
    : TypeElementSyntax(SyntaxKind.IndexSignature, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax ParameterName { get; } = parameterName;
    public TypeSyntax KeyType { get; } = keyType;
    public TypeSyntax ValueType { get; } = valueType;
}

public sealed class ConditionalTypeSyntax(SourceText source, TextSpan span, TypeSyntax checkType, TypeSyntax extendsType, TypeSyntax trueType, TypeSyntax falseType)
    : TypeSyntax(SyntaxKind.ConditionalType, source, span)
{
    public TypeSyntax CheckType { get; } = checkType;
    public TypeSyntax ExtendsType { get; } = extendsType;
    public TypeSyntax TrueType { get; } = trueType;
    public TypeSyntax FalseType { get; } = falseType;
}

public sealed class InferTypeSyntax(SourceText source, TextSpan span, IdentifierNameSyntax name, TypeSyntax? constraint)
    : TypeSyntax(SyntaxKind.InferType, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public TypeSyntax? Constraint { get; } = constraint;
}

public sealed class MappedTypeSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IdentifierNameSyntax typeParameterName,
    TypeSyntax constraint,
    TypeSyntax? nameType,
    SyntaxKind? questionToken,
    TypeSyntax? type)
    : TypeSyntax(SyntaxKind.MappedType, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IdentifierNameSyntax TypeParameterName { get; } = typeParameterName;
    public TypeSyntax Constraint { get; } = constraint;
    public TypeSyntax? NameType { get; } = nameType;
    public SyntaxKind? QuestionToken { get; } = questionToken;
    public TypeSyntax? Type { get; } = type;
}

public sealed class IndexedAccessTypeSyntax(SourceText source, TextSpan span, TypeSyntax objectType, TypeSyntax indexType)
    : TypeSyntax(SyntaxKind.IndexedAccessType, source, span)
{
    public TypeSyntax ObjectType { get; } = objectType;
    public TypeSyntax IndexType { get; } = indexType;
}

public sealed class KeyOfTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.KeyOfType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class TypeOperatorSyntax(SourceText source, TextSpan span, SyntaxKind operatorToken, TypeSyntax type)
    : TypeSyntax(SyntaxKind.TypeOperator, source, span)
{
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public TypeSyntax Type { get; } = type;
}

public sealed class TypeQuerySyntax(SourceText source, TextSpan span, IdentifierNameSyntax expressionName)
    : TypeSyntax(SyntaxKind.TypeQuery, source, span)
{
    public IdentifierNameSyntax ExpressionName { get; } = expressionName;
}

public sealed class ThisTypeSyntax(SourceText source, TextSpan span)
    : TypeSyntax(SyntaxKind.ThisType, source, span);

public sealed class FunctionTypeSyntax(
    SourceText source,
    TextSpan span,
    IReadOnlyList<TypeParameterSyntax> typeParameters,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType)
    : TypeSyntax(SyntaxKind.FunctionType, source, span)
{
    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; } = typeParameters;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
}

public sealed class RestTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.RestType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

public sealed class OptionalTypeSyntax(SourceText source, TextSpan span, TypeSyntax type)
    : TypeSyntax(SyntaxKind.OptionalType, source, span)
{
    public TypeSyntax Type { get; } = type;
}

// Expression syntax.

public sealed class IdentifierExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.IdentifierName, source, span)
{
    public string Value => Text;
}

public sealed class LiteralExpressionSyntax(SourceText source, TextSpan span, SyntaxKind kind, string? value = null)
    : ExpressionSyntax(kind, source, span)
{
    public string? Value { get; } = value;
}

public sealed class ThisExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.ThisExpression, source, span);

public sealed class SuperExpressionSyntax(SourceText source, TextSpan span)
    : ExpressionSyntax(SyntaxKind.SuperExpression, source, span);

public abstract class ObjectLiteralElementSyntax(SyntaxKind kind, SourceText source, TextSpan span)
    : SyntaxNode(kind, source, span);

public sealed class PropertyAssignmentSyntax(SourceText source, TextSpan span, IdentifierNameSyntax name, ExpressionSyntax initializer)
    : ObjectLiteralElementSyntax(SyntaxKind.PropertyAssignment, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
    public ExpressionSyntax Initializer { get; } = initializer;
}

public sealed class ShorthandPropertyAssignmentSyntax(SourceText source, TextSpan span, IdentifierNameSyntax name)
    : ObjectLiteralElementSyntax(SyntaxKind.ShorthandPropertyAssignment, source, span)
{
    public IdentifierNameSyntax Name { get; } = name;
}

public sealed class ObjectLiteralExpressionSyntax(SourceText source, TextSpan span, IReadOnlyList<ObjectLiteralElementSyntax> properties)
    : ExpressionSyntax(SyntaxKind.ObjectLiteralExpression, source, span)
{
    public IReadOnlyList<ObjectLiteralElementSyntax> Properties { get; } = properties;
}

public sealed class ArrayLiteralExpressionSyntax(SourceText source, TextSpan span, IReadOnlyList<ExpressionSyntax> elements, bool hasTrailingComma = false)
    : ExpressionSyntax(SyntaxKind.ArrayLiteralExpression, source, span)
{
    public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;
    public bool HasTrailingComma { get; } = hasTrailingComma;
}

public sealed class ParenthesizedExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.ParenthesizedExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class PrefixUnaryExpressionSyntax(SourceText source, TextSpan span, SyntaxKind operatorToken, ExpressionSyntax operand)
    : ExpressionSyntax(SyntaxKind.PrefixUnaryExpression, source, span)
{
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Operand { get; } = operand;
}

public sealed class PostfixUnaryExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax operand, SyntaxKind operatorToken)
    : ExpressionSyntax(SyntaxKind.PostfixUnaryExpression, source, span)
{
    public ExpressionSyntax Operand { get; } = operand;
    public SyntaxKind OperatorToken { get; } = operatorToken;
}

public sealed class BinaryExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax left, SyntaxKind operatorToken, ExpressionSyntax right)
    : ExpressionSyntax(SyntaxKind.BinaryExpression, source, span)
{
    public ExpressionSyntax Left { get; } = left;
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Right { get; } = right;
}

public sealed class ConditionalExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse)
    : ExpressionSyntax(SyntaxKind.ConditionalExpression, source, span)
{
    public ExpressionSyntax Condition { get; } = condition;
    public ExpressionSyntax WhenTrue { get; } = whenTrue;
    public ExpressionSyntax WhenFalse { get; } = whenFalse;
}

public sealed class CallExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IReadOnlyList<TypeSyntax> typeArguments, IReadOnlyList<ExpressionSyntax> arguments)
    : ExpressionSyntax(SyntaxKind.CallExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
}

public sealed class PropertyAccessExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IdentifierNameSyntax name, bool isOptional = false)
    : ExpressionSyntax(SyntaxKind.PropertyAccessExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IdentifierNameSyntax Name { get; } = name;
    public bool IsOptional { get; } = isOptional;
}

public sealed class ElementAccessExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, ExpressionSyntax argumentExpression, bool isOptional = false)
    : ExpressionSyntax(SyntaxKind.ElementAccessExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public ExpressionSyntax ArgumentExpression { get; } = argumentExpression;
    public bool IsOptional { get; } = isOptional;
}

public sealed class NewExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, IReadOnlyList<TypeSyntax> typeArguments, IReadOnlyList<ExpressionSyntax> arguments)
    : ExpressionSyntax(SyntaxKind.NewExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public IReadOnlyList<TypeSyntax> TypeArguments { get; } = typeArguments;
    public IReadOnlyList<ExpressionSyntax> Arguments { get; } = arguments;
}

public sealed class AssignmentExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax left, SyntaxKind operatorToken, ExpressionSyntax right)
    : ExpressionSyntax(SyntaxKind.AssignmentExpression, source, span)
{
    public ExpressionSyntax Left { get; } = left;
    public SyntaxKind OperatorToken { get; } = operatorToken;
    public ExpressionSyntax Right { get; } = right;
}

public sealed class ArrowFunctionSyntax(
    SourceText source,
    TextSpan span,
    SyntaxModifiers modifiers,
    IReadOnlyList<ParameterSyntax> parameters,
    TypeSyntax? returnType,
    SyntaxNode body)
    : ExpressionSyntax(SyntaxKind.ArrowFunction, source, span)
{
    public SyntaxModifiers Modifiers { get; } = modifiers;
    public IReadOnlyList<ParameterSyntax> Parameters { get; } = parameters;
    public TypeSyntax? ReturnType { get; } = returnType;
    public SyntaxNode Body { get; } = body;
}

public sealed class AsExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression, TypeSyntax type, bool isSatisfies = false)
    : ExpressionSyntax(isSatisfies ? SyntaxKind.SatisfiesExpression : SyntaxKind.AsExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
    public TypeSyntax Type { get; } = type;
}

public sealed class NonNullExpressionSyntax(SourceText source, TextSpan span, ExpressionSyntax expression)
    : ExpressionSyntax(SyntaxKind.NonNullExpression, source, span)
{
    public ExpressionSyntax Expression { get; } = expression;
}

public sealed class FunctionExpressionSyntax(SourceText source, TextSpan span, FunctionDeclarationSyntax declaration)
    : ExpressionSyntax(SyntaxKind.FunctionDeclaration, source, span)
{
    public FunctionDeclarationSyntax Declaration { get; } = declaration;
}
