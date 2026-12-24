using System.Globalization;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit;

// JSX emission mirrors the pinned typescript-go transform pipeline
// (89d5d5b2849a0db0957065889ca58536fa6d2e4a):
//   internal/transformers/jsxtransforms/jsx.go  (JSX transform)
//   internal/compiler/emitter.go                (JSX transform gating)
//   internal/ast/utilities.go                   (GetJSXImplicitImportBase / GetJSXRuntimeImport)
//   internal/printer/printer.go                 (preserve-mode JSX printing)
public sealed partial class JavaScriptEmitter
{
    private enum JsxImportGroup
    {
        CreateElementBase,
        Runtime,
    }

    private sealed record JsxChildWriter(Action Write, bool IsJsxElement, bool IsSpread);

    private sealed record JsxPropsSegment(
        bool IsObjectChunk,
        List<Action>? ObjectProperties,
        Action? WriteExpression,
        bool ExpressionIsObjectLiteral);

    private bool _jsxTransformEnabled;
    private bool _jsxAutomaticMode;
    private bool _jsxDevMode;
    private bool _jsxAutoImport;
    private bool _jsxUsesJsx;
    private bool _jsxUsesJsxs;
    private bool _jsxUsesJsxDev;
    private bool _jsxUsesFragment;
    private bool _jsxUsesCreateElement;
    private bool _jsxUsesFileName;
    private bool _jsxCjsModuleAutomatic;
    private string? _jsxCjsBaseTempName;
    private string? _jsxCjsRuntimeTempName;
    private string _jsxFactoryEntity = "React.createElement";
    private string _jsxFragmentFactoryEntity = "React.Fragment";
    private string _jsxImportBase = "react";
    private string _jsxRuntimePath = "react/jsx-runtime";
    private List<JsxImportGroup>? _jsxImportGroupOrderStorage;
    private List<JsxImportGroup> _jsxImportGroupOrder => _jsxImportGroupOrderStorage ??= [];

    private void PrepareJsxFeatures(SourceFileSyntax sourceFile)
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
        _jsxImportGroupOrder.Clear();

        var mode = _jsxMode;
        // GetJSXTransformEnabled: only react / react-jsx / react-jsxdev transform JSX;
        // preserve and react-native leave the JSX syntax untouched.
        _jsxTransformEnabled = mode is "react" or "react-jsx" or "react-jsxdev";
        if (!_jsxTransformEnabled)
        {
            return;
        }

        _jsxDevMode = mode == "react-jsxdev";
        var pragmas = JsxEmitHelpers.ParsePragmas(sourceFile.Source);

        // GetJSXImplicitImportBase: @jsxRuntime classic/automatic, react-jsx/react-jsxdev,
        // jsxImportSource (option or pragma) select the automatic runtime.
        bool automatic;
        if (pragmas.JsxRuntime == "classic")
        {
            automatic = false;
        }
        else if (mode is "react-jsx" or "react-jsxdev")
        {
            automatic = true;
        }
        else if (pragmas.JsxRuntime == "automatic" || !string.IsNullOrEmpty(pragmas.JsxImportSource))
        {
            automatic = true;
        }
        else if (!string.IsNullOrEmpty(_options.JsxImportSource) &&
                 !string.Equals(_options.JsxImportSource, "react", StringComparison.OrdinalIgnoreCase))
        {
            // JavaScriptEmitOptions defaults JsxImportSource to "react"; treat a non-default value
            // as an explicit jsxImportSource option. (An explicit "react" value with jsx=react is
            // indistinguishable until the option default is aligned with the oracle's empty string.)
            automatic = true;
        }
        else
        {
            automatic = false;
        }

        _jsxAutomaticMode = automatic;

        var importBase = pragmas.JsxImportSource;
        if (string.IsNullOrEmpty(importBase)) importBase = _options.JsxImportSource;
        if (string.IsNullOrEmpty(importBase)) importBase = "react";
        _jsxImportBase = importBase;
        _jsxRuntimePath = importBase + (_jsxDevMode ? "/jsx-dev-runtime" : "/jsx-runtime");

        var defaultReactNamespace = string.IsNullOrEmpty(_options.ReactNamespace) ? "React" : _options.ReactNamespace;

        var factoryOption = _options.JsxFactory;
        if (pragmas.Jsx is not null && JsxEmitHelpers.TryParseEntityName(pragmas.Jsx, out var pragmaFactory))
        {
            _jsxFactoryEntity = pragmaFactory;
        }
        else if (JsxEmitHelpers.TryParseEntityName(factoryOption, out var optionFactory))
        {
            _jsxFactoryEntity = optionFactory;
        }
        else
        {
            _jsxFactoryEntity = defaultReactNamespace + ".createElement";
        }

        if (pragmas.JsxFrag is not null)
        {
            _jsxFragmentFactoryEntity = JsxEmitHelpers.TryParseEntityName(pragmas.JsxFrag, out var pragmaFragment)
                ? pragmaFragment
                : defaultReactNamespace + ".Fragment";
        }
        else
        {
            var fragmentOption = _options.JsxFragmentFactory;
            _jsxFragmentFactoryEntity = JsxEmitHelpers.TryParseEntityName(fragmentOption, out var optionFragment)
                ? optionFragment
                : defaultReactNamespace + ".Fragment";
        }

        ScanJsxNode(sourceFile);
        if (!automatic)
        {
            return;
        }

        _jsxAutoImport = _jsxUsesJsx || _jsxUsesJsxs || _jsxUsesJsxDev || _jsxUsesFragment || _jsxUsesCreateElement;
        _jsxUsesFileName = _jsxUsesJsxDev;
        if (_jsxAutoImport && _isCommonJs && sourceFile.IsExternalModule)
        {
            // CommonJS emit replaces the synthetic JSX runtime import with require bindings and
            // (0, runtime.helper)(...) calls, as the module transformer does for the oracle's
            // synthetic JSX import declarations.
            _jsxCjsModuleAutomatic = true;
            for (var i = _jsxImportGroupOrder.Count - 1; i >= 0; i--)
            {
                if (_jsxImportGroupOrder[i] == JsxImportGroup.CreateElementBase)
                {
                    _jsxCjsBaseTempName = AllocateModuleTempName(_jsxImportBase);
                }
                else
                {
                    _jsxCjsRuntimeTempName = AllocateModuleTempName(_jsxRuntimePath);
                }
            }
        }
    }

    private void RecordJsxImportGroup(JsxImportGroup group)
    {
        if (!_jsxImportGroupOrder.Contains(group))
        {
            _jsxImportGroupOrder.Add(group);
        }
    }

    private void ScanJsxNode(SyntaxNode? node)
    {
        if (node is null) return;
        if (node.HasDecorators)
        {
            foreach (var decorator in node.Decorators)
            {
                ScanJsxNode(decorator.Expression);
            }
        }

        switch (node)
        {
            case SourceFileSyntax sourceFile:
                foreach (var statement in sourceFile.Statements) ScanJsxNode(statement);
                break;
            case BlockSyntax block:
                foreach (var statement in block.Statements) ScanJsxNode(statement);
                break;
            case ModuleDeclarationSyntax module:
                ScanJsxNode(module.Body);
                break;
            case ModuleBlockSyntax moduleBlock:
                foreach (var statement in moduleBlock.Statements) ScanJsxNode(statement);
                break;
            case VariableStatementSyntax variable:
                ScanJsxNode(variable.DeclarationList);
                break;
            case VariableDeclarationListSyntax list:
                foreach (var declaration in list.Declarations) ScanJsxNode(declaration);
                break;
            case VariableDeclarationSyntax declaration:
                ScanJsxBindingName(declaration.Name);
                ScanJsxNode(declaration.Initializer);
                break;
            case FunctionDeclarationSyntax function:
                ScanJsxParameters(function.Parameters);
                ScanJsxNode(function.Body);
                break;
            case ExpressionStatementSyntax expressionStatement:
                ScanJsxNode(expressionStatement.Expression);
                break;
            case ReturnStatementSyntax returnStatement:
                ScanJsxNode(returnStatement.Expression);
                break;
            case IfStatementSyntax ifStatement:
                ScanJsxNode(ifStatement.Condition);
                ScanJsxNode(ifStatement.ThenStatement);
                ScanJsxNode(ifStatement.ElseStatement);
                break;
            case WhileStatementSyntax whileStatement:
                ScanJsxNode(whileStatement.Condition);
                ScanJsxNode(whileStatement.Statement);
                break;
            case ForStatementSyntax forStatement:
                ScanJsxNode(forStatement.InitializerDeclaration);
                ScanJsxNode(forStatement.InitializerExpression);
                ScanJsxNode(forStatement.Condition);
                ScanJsxNode(forStatement.Incrementor);
                ScanJsxNode(forStatement.Statement);
                break;
            case ForInStatementSyntax forIn:
                ScanJsxNode(forIn.InitializerDeclaration);
                ScanJsxNode(forIn.InitializerExpression);
                ScanJsxNode(forIn.Expression);
                ScanJsxNode(forIn.Statement);
                break;
            case ForOfStatementSyntax forOf:
                ScanJsxNode(forOf.InitializerDeclaration);
                ScanJsxNode(forOf.InitializerExpression);
                ScanJsxNode(forOf.Expression);
                ScanJsxNode(forOf.Statement);
                break;
            case DoStatementSyntax doStatement:
                ScanJsxNode(doStatement.Statement);
                ScanJsxNode(doStatement.Condition);
                break;
            case ThrowStatementSyntax throwStatement:
                ScanJsxNode(throwStatement.Expression);
                break;
            case LabeledStatementSyntax labeledStatement:
                ScanJsxNode(labeledStatement.Statement);
                break;
            case WithStatementSyntax withStatement:
                ScanJsxNode(withStatement.Expression);
                ScanJsxNode(withStatement.Statement);
                break;
            case SwitchStatementSyntax switchStatement:
                ScanJsxNode(switchStatement.Expression);
                ScanJsxNode(switchStatement.CaseBlock);
                break;
            case CaseBlockSyntax caseBlock:
                foreach (var clause in caseBlock.Clauses) ScanJsxNode(clause);
                break;
            case CaseClauseSyntax caseClause:
                ScanJsxNode(caseClause.Expression);
                foreach (var statement in caseClause.Statements) ScanJsxNode(statement);
                break;
            case DefaultClauseSyntax defaultClause:
                foreach (var statement in defaultClause.Statements) ScanJsxNode(statement);
                break;
            case TryStatementSyntax tryStatement:
                ScanJsxNode(tryStatement.TryBlock);
                ScanJsxNode(tryStatement.CatchClause);
                ScanJsxNode(tryStatement.FinallyBlock);
                break;
            case CatchClauseSyntax catchClause:
                ScanJsxNode(catchClause.VariableDeclaration);
                ScanJsxNode(catchClause.Block);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members) ScanJsxNode(member.Initializer);
                break;
            case ExportAssignmentSyntax exportAssignment:
                ScanJsxNode(exportAssignment.Expression);
                break;
            case ImportEqualsDeclarationSyntax importEquals:
                if (importEquals.ModuleReference is ExternalModuleReferenceSyntax externalModuleReference)
                {
                    ScanJsxNode(externalModuleReference.Expression);
                }

                break;
            case ClassDeclarationSyntax classDeclaration:
                ScanJsxHeritage(classDeclaration.HeritageClauses);
                foreach (var member in classDeclaration.Members) ScanJsxNode(member);
                break;
            case ClassExpressionSyntax classExpression:
                ScanJsxHeritage(classExpression.HeritageClauses);
                foreach (var member in classExpression.Members) ScanJsxNode(member);
                break;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                ScanJsxNode(staticBlock.Body);
                break;
            case ConstructorDeclarationSyntax constructor:
                ScanJsxParameters(constructor.Parameters);
                ScanJsxNode(constructor.Body);
                break;
            case PropertyDeclarationSyntax propertyDeclaration:
                ScanJsxName(propertyDeclaration.Name);
                ScanJsxNode(propertyDeclaration.Initializer);
                break;
            case MethodDeclarationSyntax methodDeclaration:
                ScanJsxName(methodDeclaration.Name);
                ScanJsxParameters(methodDeclaration.Parameters);
                ScanJsxNode(methodDeclaration.Body);
                break;
            case GetAccessorDeclarationSyntax getAccessor:
                ScanJsxName(getAccessor.Name);
                ScanJsxParameters(getAccessor.Parameters);
                ScanJsxNode(getAccessor.Body);
                break;
            case SetAccessorDeclarationSyntax setAccessor:
                ScanJsxName(setAccessor.Name);
                ScanJsxParameters(setAccessor.Parameters);
                ScanJsxNode(setAccessor.Body);
                break;
            case ParameterSyntax parameter:
                ScanJsxBindingName(parameter.Name);
                ScanJsxNode(parameter.Initializer);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties) ScanJsxNode(property);
                break;
            case PropertyAssignmentSyntax propertyAssignment:
                ScanJsxName(propertyAssignment.Name);
                ScanJsxNode(propertyAssignment.Initializer);
                break;
            case ShorthandPropertyAssignmentSyntax shorthand:
                ScanJsxNode(shorthand.Initializer);
                break;
            case SpreadAssignmentSyntax spreadAssignment:
                ScanJsxNode(spreadAssignment.Expression);
                break;
            case SpreadElementSyntax spreadElement:
                ScanJsxNode(spreadElement.Expression);
                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements) ScanJsxNode(element);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                ScanJsxNode(parenthesized.Expression);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                ScanJsxNode(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                ScanJsxNode(postfix.Operand);
                break;
            case BinaryExpressionSyntax binary:
                ScanJsxNode(binary.Left);
                ScanJsxNode(binary.Right);
                break;
            case AssignmentExpressionSyntax assignment:
                ScanJsxNode(assignment.Left);
                ScanJsxNode(assignment.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                ScanJsxNode(conditional.Condition);
                ScanJsxNode(conditional.WhenTrue);
                ScanJsxNode(conditional.WhenFalse);
                break;
            case CallExpressionSyntax call:
                ScanJsxNode(call.Expression);
                foreach (var argument in call.Arguments) ScanJsxNode(argument);
                break;
            case NewExpressionSyntax newExpression:
                ScanJsxNode(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) ScanJsxNode(argument);
                break;
            case PropertyAccessExpressionSyntax propertyAccess:
                ScanJsxNode(propertyAccess.Expression);
                break;
            case ElementAccessExpressionSyntax elementAccess:
                ScanJsxNode(elementAccess.Expression);
                ScanJsxNode(elementAccess.ArgumentExpression);
                break;
            case ArrowFunctionSyntax arrow:
                ScanJsxParameters(arrow.Parameters);
                ScanJsxNode(arrow.Body);
                break;
            case FunctionExpressionSyntax functionExpression:
                ScanJsxNode(functionExpression.Declaration);
                break;
            case AsExpressionSyntax asExpression:
                ScanJsxNode(asExpression.Expression);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                ScanJsxNode(typeAssertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                ScanJsxNode(nonNull.Expression);
                break;
            case YieldExpressionSyntax yieldExpression:
                ScanJsxNode(yieldExpression.Expression);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) ScanJsxNode(span.Expression);
                break;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                ScanJsxNode(taggedTemplate.Tag);
                ScanJsxNode(taggedTemplate.Template);
                break;
            case JsxElementSyntax element:
                ScanAutomaticJsxElement(element.OpeningElement.Attributes, element.Children, isFragment: false);
                break;
            case JsxSelfClosingElementSyntax selfClosing:
                ScanAutomaticJsxElement(selfClosing.Attributes, [], isFragment: false);
                break;
            case JsxFragmentSyntax fragment:
                ScanAutomaticJsxElement(null, fragment.Children, isFragment: true);
                break;
            case JsxExpressionSyntax jsxExpression:
                ScanJsxNode(jsxExpression.Expression);
                break;
            case JsxAttributeSyntax jsxAttribute:
                ScanJsxNode(jsxAttribute.Initializer);
                break;
            case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                ScanJsxNode(jsxSpreadAttribute.Expression);
                break;
        }
    }

    private void ScanJsxParameters(IReadOnlyList<ParameterSyntax> parameters)
    {
        foreach (var parameter in parameters) ScanJsxNode(parameter);
    }

    private void ScanJsxHeritage(IReadOnlyList<HeritageClauseSyntax> clauses)
    {
        foreach (var clause in clauses)
        {
            foreach (var type in clause.Types) ScanJsxNode(type.Expression);
        }
    }

    private void ScanJsxName(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            ScanJsxNode(computed.Expression);
        }
    }

    private void ScanJsxBindingName(NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    ScanJsxBindingName(element.Name);
                    ScanJsxNode(element.Initializer);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    ScanJsxBindingName(element.Name);
                    ScanJsxNode(element.Initializer);
                }

                break;
        }
    }

    private void ScanJsxAttributes(JsxAttributesSyntax attributes)
    {
        foreach (var property in attributes.Properties)
        {
            switch (property)
            {
                case JsxAttributeSyntax attribute:
                    ScanJsxNode(attribute.Initializer);
                    break;
                case JsxSpreadAttributeSyntax spread:
                    ScanJsxNode(spread.Expression);
                    break;
            }
        }
    }

    private void ScanJsxChildrenForJsx(IReadOnlyList<ExpressionSyntax> children)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxTextSyntax:
                    break;
                case JsxExpressionSyntax expression:
                    ScanJsxNode(expression.Expression);
                    break;
                default:
                    ScanJsxNode(child);
                    break;
            }
        }
    }

    private void ScanAutomaticJsxElement(JsxAttributesSyntax? attributes, IReadOnlyList<ExpressionSyntax> children, bool isFragment)
    {
        if (!isFragment && attributes is not null && HasKeyAfterPropsSpread(attributes))
        {
            // visitJsxOpeningLikeElementCreateElement transforms attributes first, then requests
            // the createElement import, then transforms children.
            ScanJsxAttributes(attributes);
            RecordJsxImportGroup(JsxImportGroup.CreateElementBase);
            _jsxUsesCreateElement = true;
            ScanJsxChildrenForJsx(children);
            return;
        }

        // visitJsxOpeningLikeElementJSX converts children before attributes and selects the
        // jsx/jsxs/jsxDEV callee afterwards.
        ScanJsxChildrenForJsx(children);
        if (attributes is not null) ScanJsxAttributes(attributes);

        if (isFragment)
        {
            _jsxUsesFragment = true;
        }

        var childWriters = BuildJsxChildWriters(children);
        var isStaticChildren = IsStaticJsxChildren(childWriters);
        if (_jsxDevMode)
        {
            _jsxUsesJsxDev = true;
        }
        else if (isStaticChildren)
        {
            _jsxUsesJsxs = true;
        }
        else
        {
            _jsxUsesJsx = true;
        }

        RecordJsxImportGroup(JsxImportGroup.Runtime);
    }

    private static List<ExpressionSyntax> GetSemanticJsxChildren(IReadOnlyList<ExpressionSyntax> children)
    {
        var semantic = new List<ExpressionSyntax>(children.Count);
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxExpressionSyntax expression:
                    if (expression.Expression is not null) semantic.Add(child);
                    break;
                case JsxTextSyntax text:
                    if (!text.ContainsOnlyTriviaWhiteSpaces) semantic.Add(child);
                    break;
                default:
                    semantic.Add(child);
                    break;
            }
        }

        return semantic;
    }

    private static bool IsStaticJsxChildren(IReadOnlyList<JsxChildWriter> childWriters) =>
        childWriters.Count > 1 || (childWriters.Count == 1 && childWriters[0].IsSpread);

    private static bool HasKeyAfterPropsSpread(JsxAttributesSyntax attributes)
    {
        var spread = false;
        foreach (var property in attributes.Properties)
        {
            if (property is JsxSpreadAttributeSyntax spreadAttribute)
            {
                if (spreadAttribute.Expression is not ObjectLiteralExpressionSyntax literal ||
                    literal.Properties.Any(static property => property is SpreadAssignmentSyntax))
                {
                    spread = true;
                }
            }
            else if (spread &&
                     property is JsxAttributeSyntax { Name: IdentifierNameSyntax identifier } &&
                     identifier.Value == "key")
            {
                return true;
            }
        }

        return false;
    }

    private static int FindJsxKeyAttributeIndex(JsxAttributesSyntax attributes)
    {
        for (var i = 0; i < attributes.Properties.Count; i++)
        {
            if (attributes.Properties[i] is JsxAttributeSyntax { Name: IdentifierNameSyntax identifier } &&
                identifier.Value == "key")
            {
                return i;
            }
        }

        return -1;
    }

    private void EmitJsxRuntimeImportIfNeeded()
    {
        if (!_jsxAutoImport || _isCommonJs)
        {
            return;
        }

        for (var i = _jsxImportGroupOrder.Count - 1; i >= 0; i--)
        {
            var group = _jsxImportGroupOrder[i];
            if (group == JsxImportGroup.CreateElementBase)
            {
                _writer.Write("import { createElement as _createElement } from ");
                _writer.Write(JsxEmitHelpers.QuoteStringLiteral(_jsxImportBase));
                _writer.WriteLine(";");
            }
            else
            {
                _writer.Write("import { ");
                _writer.Write(BuildRuntimeImportSpecifiers(" as "));
                _writer.Write(" } from ");
                _writer.Write(JsxEmitHelpers.QuoteStringLiteral(_jsxRuntimePath));
                _writer.WriteLine(";");
            }
        }

        if (_jsxUsesFileName)
        {
            EmitJsxFileNameDeclaration();
        }
    }

    private void EmitJsxRuntimeRequireIfNeeded()
    {
        if (!_jsxAutoImport || !_isCommonJs || !_jsxCjsModuleAutomatic)
        {
            return;
        }

        for (var i = _jsxImportGroupOrder.Count - 1; i >= 0; i--)
        {
            var group = _jsxImportGroupOrder[i];
            if (group == JsxImportGroup.CreateElementBase)
            {
                _writer.Write("const ");
                _writer.Write(_jsxCjsBaseTempName!);
                _writer.Write(" = require(");
                _writer.Write(JsxEmitHelpers.QuoteStringLiteral(_jsxImportBase));
                _writer.WriteLine(");");
            }
            else
            {
                _writer.Write("const ");
                _writer.Write(_jsxCjsRuntimeTempName!);
                _writer.Write(" = require(");
                _writer.Write(JsxEmitHelpers.QuoteStringLiteral(_jsxRuntimePath));
                _writer.WriteLine(");");
            }
        }

        if (_jsxUsesFileName)
        {
            EmitJsxFileNameDeclaration();
        }
    }

    private void EmitJsxFileNameDeclaration()
    {
        _writer.Write("const _jsxFileName = ");
        var fileName = _sourceFile is null ? string.Empty : JsxEmitHelpers.NormalizeFileName(_sourceFile.Source.FilePath);
        _writer.Write(JsxEmitHelpers.QuoteStringLiteral(fileName));
        _writer.WriteLine(";");
    }

    private string BuildRuntimeImportSpecifiers(string aliasSeparator)
    {
        var specifiers = new List<string>(4);
        // Sorted by imported name to match getSortedSpecifiers in jsxtransforms/jsx.go:
        // Fragment < jsx < jsxDEV < jsxs.
        if (_jsxUsesFragment) specifiers.Add("Fragment" + aliasSeparator + "_Fragment");
        if (_jsxUsesJsx) specifiers.Add("jsx" + aliasSeparator + "_jsx");
        if (_jsxUsesJsxDev) specifiers.Add("jsxDEV" + aliasSeparator + "_jsxDEV");
        if (_jsxUsesJsxs) specifiers.Add("jsxs" + aliasSeparator + "_jsxs");
        return string.Join(", ", specifiers);
    }

    private void WriteJsxElement(JsxElementSyntax element)
    {
        if (!_jsxTransformEnabled)
        {
            WriteJsxPreservedOpening(element.OpeningElement);
            WriteJsxPreservedChildren(element.Children);
            WriteJsxClosing(element.ClosingElement.TagName);
            return;
        }

        if (_jsxAutomaticMode)
        {
            if (HasKeyAfterPropsSpread(element.OpeningElement.Attributes))
            {
                WriteJsxCreateElement(element.OpeningElement.TagName, element.OpeningElement.Attributes, element.Children, isFragment: false, automaticFallback: true);
            }
            else
            {
                WriteJsxAutomaticElement(element.OpeningElement.TagName, element.OpeningElement.Attributes, element.Children, element.Span.Start, isFragment: false);
            }
        }
        else
        {
            WriteJsxCreateElement(element.OpeningElement.TagName, element.OpeningElement.Attributes, element.Children, isFragment: false, automaticFallback: false);
        }
    }

    private void WriteJsxSelfClosing(JsxSelfClosingElementSyntax element)
    {
        if (!_jsxTransformEnabled)
        {
            WriteJsxPreservedTag(element.TagName, element.Attributes);
            if (element.Attributes.Properties.Count == 0)
            {
                _writer.Write(' ');
            }

            _writer.Write("/>");
            return;
        }

        if (_jsxAutomaticMode)
        {
            if (HasKeyAfterPropsSpread(element.Attributes))
            {
                WriteJsxCreateElement(element.TagName, element.Attributes, [], isFragment: false, automaticFallback: true);
            }
            else
            {
                WriteJsxAutomaticElement(element.TagName, element.Attributes, [], element.Span.Start, isFragment: false);
            }
        }
        else
        {
            WriteJsxCreateElement(element.TagName, element.Attributes, [], isFragment: false, automaticFallback: false);
        }
    }

    private void WriteJsxFragment(JsxFragmentSyntax fragment)
    {
        if (!_jsxTransformEnabled)
        {
            _writer.Write("<>");
            WriteJsxPreservedChildren(fragment.Children);
            _writer.Write("</>");
            return;
        }

        if (_jsxAutomaticMode)
        {
            WriteJsxAutomaticFragment(fragment.Children, fragment.Span.Start);
        }
        else
        {
            WriteJsxCreateElement(tagName: null, attributes: null, fragment.Children, isFragment: true, automaticFallback: false);
        }
    }

    private void WriteJsxPreservedOpening(JsxOpeningElementSyntax opening)
    {
        WriteJsxPreservedTag(opening.TagName, opening.Attributes);
        _writer.Write('>');
    }

    private void WriteJsxPreservedTag(ExpressionSyntax tagName, JsxAttributesSyntax attributes)
    {
        _writer.Write('<');
        WriteJsxPreservedTagName(tagName);
        foreach (var property in attributes.Properties)
        {
            _writer.Write(' ');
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
    }

    private void WriteJsxPreservedAttributeValue(ExpressionSyntax value)
    {
        if (value is JsxExpressionSyntax expression)
        {
            WriteJsxPreservedExpression(expression);
            return;
        }

        if (value is LiteralExpressionSyntax literal)
        {
            _writer.WriteUtf8(literal.Source.Slice(literal.Span));
            return;
        }

        WriteExpression(value);
    }

    private void WriteJsxPreservedExpression(JsxExpressionSyntax expression)
    {
        if (expression.Expression is null)
        {
            // Mirrors emitJsxExpression: empty JSX expressions are dropped unless they carry
            // comments, in which case the comment-preserving form is emitted.
            if (JsxExpressionHasComments(expression))
            {
                _writer.WriteUtf8(expression.Source.Slice(expression.Span));
            }

            return;
        }

        _writer.Write('{');
        if (expression.IsSpread)
        {
            _writer.Write("...");
        }

        WriteExpression(expression.Expression);
        _writer.Write('}');
    }

    private static bool JsxExpressionHasComments(JsxExpressionSyntax expression)
    {
        var raw = expression.Source.ToString(expression.Span);
        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            raw = raw[1..^1];
        }
        else if (raw.StartsWith('{'))
        {
            raw = raw[1..];
        }

        return raw.AsSpan().Trim().Length > 0;
    }

    private void WriteJsxPreservedChildren(IReadOnlyList<ExpressionSyntax> children)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxTextSyntax text:
                    _writer.WriteUtf8(text.Source.Slice(text.Span));
                    break;
                case JsxExpressionSyntax expression:
                    WriteJsxPreservedExpression(expression);
                    break;
                default:
                    WriteExpression(child);
                    break;
            }
        }
    }

    private void WriteJsxClosing(ExpressionSyntax tagName)
    {
        _writer.Write("</");
        WriteJsxPreservedTagName(tagName);
        _writer.Write('>');
    }

    private void WriteJsxPreservedTagName(ExpressionSyntax tagName)
    {
        switch (tagName)
        {
            case IdentifierNameSyntax identifier:
                WriteJsxIdentifierReference(identifier);
                break;
            case PropertyAccessExpressionSyntax access:
                WriteJsxPreservedTagName(access.Expression);
                _writer.Write('.');
                _writer.WriteUtf8(access.Name.Source.Slice(access.Name.Span));
                break;
            default:
                _writer.WriteUtf8(tagName.Source.Slice(tagName.Span));
                break;
        }
    }

    private void WriteJsxRuntimeTag(ExpressionSyntax tagName)
    {
        EnterNode(tagName);
        WriteJsxRuntimeTagCore(tagName);
        ExitNode(tagName);
    }

    private void WriteJsxRuntimeTagCore(ExpressionSyntax tagName)
    {
        switch (tagName)
        {
            case JsxNamespacedNameSyntax namespaced:
                _writer.Write(JsxEmitHelpers.QuoteStringLiteral(namespaced.Namespace.Value + ":" + namespaced.Name.Value));
                break;
            case IdentifierNameSyntax identifier:
                if (JsxEmitHelpers.IsIntrinsicJsxName(identifier.Value))
                {
                    _writer.Write(JsxEmitHelpers.QuoteStringLiteral(identifier.Value));
                }
                else
                {
                    WriteJsxIdentifierReference(identifier);
                }

                break;
            case ThisExpressionSyntax:
                WriteThisExpression();
                break;
            case PropertyAccessExpressionSyntax access:
                WriteJsxRuntimeTagCore(access.Expression);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                break;
            default:
                WriteExpression(tagName);
                break;
        }
    }

    private void WriteJsxIdentifierReference(IdentifierNameSyntax identifier)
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

        _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
    }

    private void WriteJsxEntityName(string entity)
    {
        var dot = entity.IndexOf('.');
        var root = dot < 0 ? entity : entity[..dot];
        if (!TryWriteCjsMappedIdentifier(root))
        {
            _writer.Write(root);
        }

        if (dot >= 0)
        {
            _writer.Write(entity.AsSpan(dot));
        }
    }

    private void WriteJsxClassicFactoryCallee()
    {
        var entity = _jsxFactoryEntity;
        var dot = entity.IndexOf('.');
        var root = dot < 0 ? entity : entity[..dot];
        if (dot < 0 && TryGetJsxCjsMappedIdentifier(root, out var replacement))
        {
            _writer.Write("(0, ");
            _writer.Write(replacement);
            _writer.Write(')');
            return;
        }

        WriteJsxEntityName(entity);
    }

    private void WriteJsxAutomaticCallee(string helperName)
    {
        if (_jsxCjsModuleAutomatic)
        {
            _writer.Write("(0, ");
            _writer.Write(_jsxCjsRuntimeTempName!);
            _writer.Write('.');
            _writer.Write(helperName);
            _writer.Write(')');
        }
        else
        {
            _writer.Write('_');
            _writer.Write(helperName);
        }
    }

    private void WriteJsxAutomaticCreateElementCallee()
    {
        if (_jsxCjsModuleAutomatic)
        {
            _writer.Write("(0, ");
            _writer.Write(_jsxCjsBaseTempName!);
            _writer.Write(".createElement)");
        }
        else
        {
            _writer.Write("_createElement");
        }
    }

    private void WriteJsxFragmentReference()
    {
        if (_jsxCjsModuleAutomatic)
        {
            _writer.Write(_jsxCjsRuntimeTempName!);
            _writer.Write(".Fragment");
        }
        else
        {
            _writer.Write("_Fragment");
        }
    }

    private bool TryGetJsxCjsMappedIdentifier(string name, out string replacement)
    {
        if (_cjsPlan?.IsActive == true &&
            !IsCjsShadowed(name) &&
            _cjsPlan.IdentifierReplacements.TryGetValue(name, out replacement!))
        {
            return true;
        }

        replacement = string.Empty;
        return false;
    }

    private void WriteJsxCreateElement(
        ExpressionSyntax? tagName,
        JsxAttributesSyntax? attributes,
        IReadOnlyList<ExpressionSyntax> children,
        bool isFragment,
        bool automaticFallback)
    {
        if (automaticFallback)
        {
            WriteJsxAutomaticCreateElementCallee();
        }
        else
        {
            WriteJsxClassicFactoryCallee();
        }

        _writer.Write('(');
        if (isFragment)
        {
            WriteJsxEntityName(_jsxFragmentFactoryEntity);
        }
        else
        {
            WriteJsxRuntimeTag(tagName!);
        }

        _writer.Write(", ");
        if (attributes is null || attributes.Properties.Count == 0)
        {
            _writer.Write("null");
        }
        else
        {
            WriteJsxAttributesAsValue(attributes.Properties, [], includeChildrenProperty: false, automatic: false);
        }

        var childWriters = BuildJsxChildWriters(children);
        if (childWriters.Count > 0)
        {
            _writer.Write(',');
            if (childWriters.Count == 1 && !childWriters[0].IsJsxElement)
            {
                _writer.Write(' ');
                childWriters[0].Write();
            }
            else
            {
                _writer.Indent();
                for (var i = 0; i < childWriters.Count; i++)
                {
                    _writer.WriteLine();
                    childWriters[i].Write();
                    if (i + 1 < childWriters.Count) _writer.Write(',');
                }

                _writer.Unindent();
            }
        }

        _writer.Write(')');
    }

    private void WriteJsxAutomaticElement(
        ExpressionSyntax tagName,
        JsxAttributesSyntax attributes,
        IReadOnlyList<ExpressionSyntax> children,
        int locationStart,
        bool isFragment)
    {
        var keyIndex = FindJsxKeyAttributeIndex(attributes);
        var childWriters = BuildJsxChildWriters(children);
        var isStaticChildren = IsStaticJsxChildren(childWriters);
        WriteJsxAutomaticCallee(_jsxDevMode ? "jsxDEV" : isStaticChildren ? "jsxs" : "jsx");
        _writer.Write('(');
        WriteJsxRuntimeTag(tagName);
        _writer.Write(", ");

        if (keyIndex >= 0)
        {
            var remaining = new List<ObjectLiteralElementSyntax>(attributes.Properties.Count - 1);
            for (var i = 0; i < attributes.Properties.Count; i++)
            {
                if (i != keyIndex) remaining.Add(attributes.Properties[i]);
            }

            WriteJsxAttributesAsValue(remaining, childWriters, includeChildrenProperty: true, automatic: true);
        }
        else
        {
            WriteJsxAttributesAsValue(attributes.Properties, childWriters, includeChildrenProperty: true, automatic: true);
        }

        if (_jsxDevMode)
        {
            _writer.Write(", ");
            if (keyIndex >= 0)
            {
                WriteJsxAttributeInitializerValue(((JsxAttributeSyntax)attributes.Properties[keyIndex]).Initializer);
            }
            else
            {
                _writer.Write("void 0");
            }

            _writer.Write(isStaticChildren ? ", true, " : ", false, ");
            WriteJsxDevSourceObject(locationStart);
            _writer.Write(", this");
        }
        else if (keyIndex >= 0)
        {
            _writer.Write(", ");
            WriteJsxAttributeInitializerValue(((JsxAttributeSyntax)attributes.Properties[keyIndex]).Initializer);
        }

        _writer.Write(')');
    }

    private void WriteJsxAutomaticFragment(IReadOnlyList<ExpressionSyntax> children, int locationStart)
    {
        var childWriters = BuildJsxChildWriters(children);
        var isStaticChildren = IsStaticJsxChildren(childWriters);
        WriteJsxAutomaticCallee(_jsxDevMode ? "jsxDEV" : isStaticChildren ? "jsxs" : "jsx");
        _writer.Write('(');
        WriteJsxFragmentReference();
        _writer.Write(", ");
        if (childWriters.Count == 0)
        {
            _writer.Write("{}");
        }
        else
        {
            _writer.Write("{ children: ");
            _writer.Indent();
            WriteJsxChildrenPropValue(childWriters);
            _writer.Unindent();
            _writer.Write(" }");
        }

        if (_jsxDevMode)
        {
            _writer.Write(isStaticChildren ? ", void 0, true, " : ", void 0, false, ");
            WriteJsxDevSourceObject(locationStart);
            _writer.Write(", this");
        }

        _writer.Write(')');
    }

    private void WriteJsxDevSourceObject(int locationStart)
    {
        var linePosition = _sourceFile is null
            ? new LinePosition(0, 0)
            : _sourceFile.Source.GetLinePosition(locationStart);
        _writer.Write("{ fileName: _jsxFileName, lineNumber: ");
        _writer.Write((linePosition.Line + 1).ToString(CultureInfo.InvariantCulture));
        _writer.Write(", columnNumber: ");
        _writer.Write((linePosition.Character + 1).ToString(CultureInfo.InvariantCulture));
        _writer.Write(" }");
    }

    private void WriteJsxChildrenPropValue(IReadOnlyList<JsxChildWriter> childWriters)
    {
        if (childWriters.Count == 1 && !childWriters[0].IsSpread)
        {
            childWriters[0].Write();
            return;
        }

        _writer.Write('[');
        // LFArrayLiteralExpressionElements carries LFIndented in the oracle printer, even
        // when the array itself is emitted on a single line.
        _writer.Indent();
        for (var i = 0; i < childWriters.Count; i++)
        {
            if (i > 0) _writer.Write(", ");
            childWriters[i].Write();
        }

        _writer.Unindent();
        _writer.Write(']');
    }

    private void WriteJsxAttributesAsValue(
        IReadOnlyList<ObjectLiteralElementSyntax> properties,
        IReadOnlyList<JsxChildWriter> childWriters,
        bool includeChildrenProperty,
        bool automatic)
    {
        var hasChildren = includeChildrenProperty && childWriters.Count > 0;
        var hasAnyProperties = properties.Count > 0 || hasChildren;

        if (properties.Count == 0)
        {
            // visitJsxOpeningLikeElementJSX builds the object literal directly when there are no
            // attributes left after key extraction; it never consults the object-spread target.
            if (automatic)
            {
                if (hasChildren)
                {
                    _writer.Write("{ children: ");
                    // LFObjectLiteralExpressionProperties carries LFIndented in the oracle
                    // printer, so nested multiline values see one extra level.
                    _writer.Indent();
                    WriteJsxChildrenPropValue(childWriters);
                    _writer.Unindent();
                    _writer.Write(" }");
                }
                else
                {
                    _writer.Write("{}");
                }
            }
            else
            {
                _writer.Write("null");
            }

            return;
        }

        if (IsTargetAtLeast(2018))
        {
            if (!hasAnyProperties)
            {
                _writer.Write(automatic ? "{}" : "null");
                return;
            }

            var first = true;
            ObjectLiteralElementSyntax? previousProperty = null;
            _writer.Write("{ ");
            // LFObjectLiteralExpressionProperties carries LFIndented in the oracle printer,
            // even when the synthesized JSX props object is emitted on a single line.
            _writer.Indent();
            foreach (var property in properties)
            {
                if (!first)
                {
                    _writer.Write(", ");
                    if (previousProperty is not null)
                    {
                        EmitJsxPropertyGapComments(previousProperty, property);
                    }
                }

                if (property is JsxSpreadAttributeSyntax spread)
                {
                    if (spread.Expression is ObjectLiteralExpressionSyntax literal && !HasJsxProtoProperty(literal))
                    {
                        var wroteSpreadMember = false;
                        foreach (var member in literal.Properties)
                        {
                            if (wroteSpreadMember) _writer.Write(", ");
                            WriteJsxObjectLiteralMember(member);
                            wroteSpreadMember = true;
                            first = false;
                        }
                    }
                    else
                    {
                        _writer.Write("...");
                        WriteJsxExpressionValue(spread.Expression);
                        first = false;
                    }
                }
                else if (property is JsxAttributeSyntax attribute)
                {
                    WriteJsxAttributeProperty(attribute);
                    first = false;
                }

                previousProperty = property;
            }

            if (hasChildren)
            {
                if (!first) _writer.Write(", ");
                _writer.Write("children: ");
                WriteJsxChildrenPropValue(childWriters);
                first = false;
            }

            _writer.Unindent();
            _writer.Write(first ? "}" : " }");
            return;
        }

        // transformJsxAttributesToExpression for targets without object spread.
        var segments = new List<JsxPropsSegment>();
        var pending = new List<Action>();

        void FlushPending()
        {
            if (pending.Count == 0) return;
            segments.Add(new JsxPropsSegment(true, pending, null, false));
            pending = [];
        }

        foreach (var property in properties)
        {
            if (property is JsxSpreadAttributeSyntax spread)
            {
                if (spread.Expression is ObjectLiteralExpressionSyntax literal && !HasJsxProtoProperty(literal))
                {
                    foreach (var member in literal.Properties)
                    {
                        if (member is SpreadAssignmentSyntax innerSpread)
                        {
                            FlushPending();
                            var innerExpression = innerSpread.Expression;
                            segments.Add(new JsxPropsSegment(
                                false,
                                null,
                                () => WriteJsxExpressionValue(innerExpression),
                                ExpressionIsObjectLiteral: innerExpression is ObjectLiteralExpressionSyntax));
                        }
                        else
                        {
                            var captured = member;
                            pending.Add(() => WriteJsxObjectLiteralMember(captured));
                        }
                    }

                    continue;
                }

                FlushPending();
                var spreadExpression = spread.Expression;
                segments.Add(new JsxPropsSegment(
                    false,
                    null,
                    () => WriteJsxExpressionValue(spreadExpression),
                    ExpressionIsObjectLiteral: spreadExpression is ObjectLiteralExpressionSyntax));
                continue;
            }

            if (property is JsxAttributeSyntax attribute)
            {
                var captured = attribute;
                pending.Add(() => WriteJsxAttributeProperty(captured));
            }
        }

        if (hasChildren)
        {
            pending.Add(() =>
            {
                _writer.Write("children: ");
                WriteJsxChildrenPropValue(childWriters);
            });
        }

        FlushPending();

        var firstIsObjectLike = segments.Count > 0 &&
            (segments[0].IsObjectChunk || segments[0].ExpressionIsObjectLiteral);
        if (segments.Count > 0 && !firstIsObjectLike)
        {
            segments.Insert(0, new JsxPropsSegment(true, [], null, false));
        }

        if (segments.Count == 0)
        {
            // Matches NewAssignHelper(empty) from transformJsxAttributesToExpression.
            _writer.Write("Object.assign()");
        }
        else if (segments.Count == 1)
        {
            WriteJsxPropsSegment(segments[0]);
        }
        else
        {
            _writer.Write("Object.assign(");
            for (var i = 0; i < segments.Count; i++)
            {
                if (i > 0) _writer.Write(", ");
                WriteJsxPropsSegment(segments[i]);
            }

            _writer.Write(')');
        }
    }

    private void EmitJsxPropertyGapComments(
        ObjectLiteralElementSyntax previous,
        ObjectLiteralElementSyntax current)
    {
        var start = previous.Span.End;
        var end = current.Span.Start;
        if (end <= start)
        {
            return;
        }

        var wroteComment = EmitCommentsInRange(
            previous.Source,
            start,
            end,
            pendingBlockSpace: false,
            spaceBeforeInlineComment: false);
        if (wroteComment && !_writer.IsAtStartOfLine)
        {
            _writer.Write(' ');
        }
    }

    private void WriteJsxPropsSegment(JsxPropsSegment segment)
    {
        if (segment.IsObjectChunk)
        {
            WriteJsxObjectChunk(segment.ObjectProperties!);
        }
        else
        {
            segment.WriteExpression!();
        }
    }

    private void WriteJsxObjectChunk(IReadOnlyList<Action> properties)
    {
        if (properties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        _writer.Indent();
        for (var i = 0; i < properties.Count; i++)
        {
            if (i > 0) _writer.Write(", ");
            properties[i]();
        }

        _writer.Unindent();
        _writer.Write(" }");
    }

    private void WriteJsxAttributeProperty(JsxAttributeSyntax attribute)
    {
        WriteJsxAttributeName(attribute.Name);
        _writer.Write(": ");
        WriteJsxAttributeInitializerValue(attribute.Initializer);
    }

    private void WriteJsxAttributeInitializerValue(ExpressionSyntax? initializer)
    {
        if (initializer is null)
        {
            _writer.Write("true");
            return;
        }

        switch (initializer)
        {
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.StringLiteralExpression:
                _writer.Write(JsxEmitHelpers.QuoteAttributeLiteral(literal.Source, literal.Span));
                break;
            case JsxExpressionSyntax expression:
                if (expression.Expression is null)
                {
                    _writer.Write("true");
                }
                else
                {
                    WriteJsxExpressionValue(expression.Expression);
                }

                break;
            case JsxElementSyntax or JsxSelfClosingElementSyntax or JsxFragmentSyntax:
                WriteExpression(initializer);
                break;
            default:
                WriteJsxExpressionValue(initializer);
                break;
        }
    }

    private void WriteJsxExpressionValue(ExpressionSyntax expression)
    {
        if (expression is ConditionalExpressionSyntax conditional)
        {
            WriteJsxConditionalExpression(conditional);
            return;
        }

        if (!IsTargetAtLeast(2018) &&
            expression is ObjectLiteralExpressionSyntax literal &&
            HasJsxSpreadAssignment(literal))
        {
            EnterNode(literal);
            WriteJsxLoweredObjectLiteral(literal);
            ExitNode(literal);
            return;
        }

        WriteExpression(expression);
    }

    private void WriteJsxConditionalExpression(ConditionalExpressionSyntax conditional)
    {
        // Mirrors printer.emitConditionalExpression's line-preserving layout, because the
        // oracle applies it to conditional JSX children such as the nested ternary in
        // tsxReactEmitNesting.tsx.
        var conditionEnd = SourceMapRanges.GetEnd(conditional.Condition);
        var questionPos = SourceMapRanges.FindToken(
            conditional.Source,
            conditionEnd,
            conditional.WhenTrue.Span.Start,
            "?");
        var whenTrueEnd = SourceMapRanges.GetEnd(conditional.WhenTrue);
        var colonPos = SourceMapRanges.FindToken(
            conditional.Source,
            whenTrueEnd,
            conditional.WhenFalse.Span.Start,
            ":");
        var source = conditional.Source;
        var conditionEndLine = source.GetLinePosition(conditionEnd).Line;
        var questionLine = source.GetLinePosition(questionPos >= 0 ? questionPos : conditional.WhenTrue.Span.Start).Line;
        var whenTrueStartLine = source.GetLinePosition(conditional.WhenTrue.Span.Start).Line;
        var whenTrueEndLine = source.GetLinePosition(whenTrueEnd).Line;
        var colonLine = source.GetLinePosition(colonPos >= 0 ? colonPos : conditional.WhenFalse.Span.Start).Line;
        var whenFalseStartLine = source.GetLinePosition(conditional.WhenFalse.Span.Start).Line;

        var linesBeforeQuestion = conditionEndLine != questionLine ? 1 : 0;
        var linesAfterQuestion = questionLine != whenTrueStartLine ? 1 : 0;
        var linesBeforeColon = whenTrueEndLine != colonLine ? 1 : 0;
        var linesAfterColon = colonLine != whenFalseStartLine ? 1 : 0;

        WriteJsxExpressionValue(conditional.Condition);
        WriteJsxConditionalLinesAndIndent(linesBeforeQuestion, writeSpaceIfNone: true);
        _writer.Write('?');
        WriteJsxConditionalLinesAndIndent(linesAfterQuestion, writeSpaceIfNone: true);
        WriteJsxExpressionValue(conditional.WhenTrue);
        if (linesAfterQuestion > 0) _writer.Unindent();
        if (linesBeforeQuestion > 0) _writer.Unindent();
        WriteJsxConditionalLinesAndIndent(linesBeforeColon, writeSpaceIfNone: true);
        _writer.Write(':');
        WriteJsxConditionalLinesAndIndent(linesAfterColon, writeSpaceIfNone: true);
        WriteJsxExpressionValue(conditional.WhenFalse);
        if (linesAfterColon > 0) _writer.Unindent();
        if (linesBeforeColon > 0) _writer.Unindent();
    }

    private void WriteJsxConditionalLinesAndIndent(int lineCount, bool writeSpaceIfNone)
    {
        if (lineCount > 0)
        {
            _writer.Indent();
            for (var i = 0; i < lineCount; i++)
            {
                _writer.WriteLine();
            }
        }
        else if (writeSpaceIfNone)
        {
            _writer.Write(' ');
        }
    }

    private void WriteJsxObjectLiteralMember(ObjectLiteralElementSyntax member)
    {
        switch (member)
        {
            case PropertyAssignmentSyntax assignment:
                WritePropertyName(assignment.Name);
                _writer.Write(": ");
                WriteJsxExpressionValue(assignment.Initializer);
                break;
            case ShorthandPropertyAssignmentSyntax shorthand:
                if (_cjsPlan?.IsActive == true &&
                    !IsCjsShadowed(shorthand.Name.Value) &&
                    _cjsPlan.IdentifierReplacements.TryGetValue(shorthand.Name.Value, out var replacement))
                {
                    _writer.Write(shorthand.Name.Value);
                    _writer.Write(": ");
                    _writer.Write(replacement);
                }
                else
                {
                    WriteIdentifier(shorthand.Name);
                }

                if (shorthand.Initializer is not null)
                {
                    _writer.Write(" = ");
                    WriteJsxExpressionValue(shorthand.Initializer);
                }

                break;
            case SpreadAssignmentSyntax spread:
                _writer.Write("...");
                WriteJsxExpressionValue(spread.Expression);
                break;
            case MethodDeclarationSyntax method:
                WriteMemberModifiers(method, method.Modifiers);
                if (method.IsGenerator) _writer.Write('*');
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
    }

    private static bool HasJsxProtoProperty(ObjectLiteralExpressionSyntax literal)
    {
        foreach (var property in literal.Properties)
        {
            if (property is not PropertyAssignmentSyntax assignment) continue;
            if (assignment.Name is IdentifierNameSyntax identifier && identifier.Value == "__proto__") return true;
            if (assignment.Name is LiteralNameSyntax literalName &&
                literalName.Kind == SyntaxKind.StringLiteral &&
                UnquoteString(literalName.Value) == "__proto__")
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasJsxSpreadAssignment(ObjectLiteralExpressionSyntax literal) =>
        literal.Properties.Any(static property => property is SpreadAssignmentSyntax);

    private void WriteJsxLoweredObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        // Mirrors objectRestSpreadTransformer.visitObjectLiteralExpression for nested object
        // literals that flow through JSX spread props on targets below ES2018.
        var segments = new List<JsxPropsSegment>();
        var pending = new List<Action>();

        void FlushPending()
        {
            if (pending.Count == 0) return;
            segments.Add(new JsxPropsSegment(true, pending, null, false));
            pending = [];
        }

        foreach (var property in literal.Properties)
        {
            if (property is SpreadAssignmentSyntax spread)
            {
                FlushPending();
                var expression = spread.Expression;
                segments.Add(new JsxPropsSegment(
                    false,
                    null,
                    () => WriteJsxExpressionValue(expression),
                    ExpressionIsObjectLiteral: expression is ObjectLiteralExpressionSyntax target && !HasJsxSpreadAssignment(target)));
            }
            else
            {
                var captured = property;
                pending.Add(() => WriteJsxObjectLiteralMember(captured));
            }
        }

        FlushPending();

        var firstIsObjectLike = segments.Count > 0 &&
            (segments[0].IsObjectChunk || segments[0].ExpressionIsObjectLiteral);
        if (segments.Count > 0 && !firstIsObjectLike)
        {
            segments.Insert(0, new JsxPropsSegment(true, [], null, false));
        }

        if (segments.Count == 0)
        {
            _writer.Write("Object.assign()");
        }
        else if (segments.Count == 1)
        {
            _writer.Write("Object.assign(");
            WriteJsxPropsSegment(segments[0]);
            _writer.Write(')');
        }
        else
        {
            WriteJsxAssignFold(segments, segments.Count - 1);
        }
    }

    private void WriteJsxAssignFold(IReadOnlyList<JsxPropsSegment> segments, int index)
    {
        if (index == 0)
        {
            WriteJsxPropsSegment(segments[0]);
            return;
        }

        _writer.Write("Object.assign(");
        WriteJsxAssignFold(segments, index - 1);
        _writer.Write(", ");
        WriteJsxPropsSegment(segments[index]);
        _writer.Write(')');
    }

    private void WriteJsxAttributeName(NameSyntax name)
    {
        if (name is JsxNamespacedNameSyntax namespaced)
        {
            _writer.Write(JsxEmitHelpers.QuoteStringLiteral(namespaced.Namespace.Value + ":" + namespaced.Name.Value));
        }
        else if (name is IdentifierNameSyntax identifier && JsxEmitHelpers.IsValidIdentifierText(identifier.Value))
        {
            _writer.Write(identifier.Value);
        }
        else
        {
            _writer.Write(JsxEmitHelpers.QuoteStringLiteral(UnquoteString(name.Text)));
        }
    }

    private List<JsxChildWriter> BuildJsxChildWriters(IReadOnlyList<ExpressionSyntax> children)
    {
        var writers = new List<JsxChildWriter>();
        foreach (var child in GetSemanticJsxChildren(children))
        {
            switch (child)
            {
                case JsxTextSyntax text:
                    var fixedText = JsxEmitHelpers.FixupJsxText(text.Value);
                    if (fixedText.Length > 0)
                    {
                        var literal = JsxEmitHelpers.QuoteStringLiteral(fixedText);
                        writers.Add(new JsxChildWriter(() => _writer.Write(literal), IsJsxElement: false, IsSpread: false));
                    }

                    break;
                case JsxExpressionSyntax expression:
                    if (expression.Expression is not null)
                    {
                        var childExpression = expression.Expression;
                        if (expression.IsSpread)
                        {
                            writers.Add(new JsxChildWriter(
                                () =>
                                {
                                    _writer.Write("...");
                                    WriteJsxExpressionValue(childExpression);
                                },
                                IsJsxElement: false,
                                IsSpread: true));
                        }
                        else
                        {
                            writers.Add(new JsxChildWriter(
                                () => WriteJsxExpressionValue(childExpression),
                                IsJsxElement: false,
                                IsSpread: false));
                        }
                    }

                    break;
                case JsxElementSyntax or JsxSelfClosingElementSyntax or JsxFragmentSyntax:
                    var childNode = child;
                    writers.Add(new JsxChildWriter(() => WriteExpression(childNode), IsJsxElement: true, IsSpread: false));
                    break;
            }
        }

        return writers;
    }
}
