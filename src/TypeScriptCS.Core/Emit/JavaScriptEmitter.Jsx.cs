using System.Text;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record JsxChildWriter(Action Write, bool IsJsxElement);

    private bool _jsxAutoImport;
    private bool _jsxUsesJsx;
    private bool _jsxUsesJsxs;
    private bool _jsxUsesFragment;

    private bool IsReactJsxMode => string.Equals(_options.Jsx, "react", StringComparison.OrdinalIgnoreCase);

    private bool IsAutomaticJsxMode => string.Equals(_options.Jsx, "react-jsx", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(_options.Jsx, "react-jsxdev", StringComparison.OrdinalIgnoreCase);

    private void PrepareJsxFeatures(SourceFileSyntax sourceFile)
    {
        _jsxAutoImport = false;
        _jsxUsesJsx = false;
        _jsxUsesJsxs = false;
        _jsxUsesFragment = false;
        if (!IsAutomaticJsxMode)
        {
            return;
        }

        ScanJsxNode(sourceFile);
        _jsxAutoImport = _jsxUsesJsx || _jsxUsesJsxs || _jsxUsesFragment;
    }

    private void ScanJsxNode(SyntaxNode node)
    {
        switch (node)
        {
            case JsxElementSyntax element:
                MarkJsxElementChildren(element.Children);
                ScanExpressionForJsx(element.OpeningElement);
                break;
            case JsxSelfClosingElementSyntax:
                _jsxUsesJsx = true;
                break;
            case JsxFragmentSyntax fragment:
                _jsxUsesFragment = true;
                MarkJsxElementChildren(fragment.Children);
                break;
            case SourceFileSyntax sourceFile:
                foreach (var statement in sourceFile.Statements) ScanJsxNode(statement);
                break;
            case ModuleDeclarationSyntax { Body: not null } module:
                ScanJsxNode(module.Body);
                break;
            case ModuleBlockSyntax block:
                foreach (var statement in block.Statements) ScanJsxNode(statement);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null) ScanJsxNode(declaration.Initializer);
                }

                break;
            case FunctionDeclarationSyntax function:
                if (function.Body is not null) ScanJsxNode(function.Body);
                break;
            case BlockSyntax block:
                foreach (var statement in block.Statements) ScanJsxNode(statement);
                break;
            case ExpressionStatementSyntax expression:
                ScanJsxNode(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                ScanJsxNode(returnStatement.Expression);
                break;
            case CallExpressionSyntax call:
                ScanJsxNode(call.Expression);
                foreach (var argument in call.Arguments) ScanJsxNode(argument);
                break;
            case NewExpressionSyntax newExpression:
                ScanJsxNode(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) ScanJsxNode(argument);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) ScanJsxNode(element);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            ScanJsxNode(assignment.Initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            ScanJsxNode(spread.Expression);
                            break;
                        case MethodDeclarationSyntax { Body: not null } method:
                            ScanJsxNode(method.Body);
                            break;
                    }
                }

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
            case ParenthesizedExpressionSyntax parenthesized:
                ScanJsxNode(parenthesized.Expression);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                ScanJsxNode(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                ScanJsxNode(postfix.Operand);
                break;
            case PropertyAccessExpressionSyntax access:
                ScanJsxNode(access.Expression);
                break;
            case ElementAccessExpressionSyntax element:
                ScanJsxNode(element.Expression);
                ScanJsxNode(element.ArgumentExpression);
                break;
            case SpreadElementSyntax spread:
                ScanJsxNode(spread.Expression);
                break;
            case AsExpressionSyntax asExpression:
                ScanJsxNode(asExpression.Expression);
                break;
            case TypeAssertionExpressionSyntax assertion:
                ScanJsxNode(assertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                ScanJsxNode(nonNull.Expression);
                break;
            case ArrowFunctionSyntax arrow:
                ScanJsxNode(arrow.Body);
                break;
            case FunctionExpressionSyntax { Declaration.Body: not null } function:
                ScanJsxNode(function.Declaration.Body);
                break;
            case ClassDeclarationSyntax classDeclaration:
                foreach (var member in classDeclaration.Members) ScanJsxNode(member);
                break;
            case MethodDeclarationSyntax { Body: not null } method:
                ScanJsxNode(method.Body);
                break;
            case ConstructorDeclarationSyntax { Body: not null } constructor:
                ScanJsxNode(constructor.Body);
                break;
            case PropertyDeclarationSyntax { Initializer: not null } property:
                ScanJsxNode(property.Initializer);
                break;
            case IfStatementSyntax ifStatement:
                ScanJsxNode(ifStatement.Condition);
                ScanJsxNode(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null) ScanJsxNode(ifStatement.ElseStatement);
                break;
            case ForStatementSyntax forStatement:
                ScanJsxNode(forStatement.Statement);
                break;
            case ForOfStatementSyntax forOf:
                ScanJsxNode(forOf.Expression);
                ScanJsxNode(forOf.Statement);
                break;
            case ForInStatementSyntax forIn:
                ScanJsxNode(forIn.Expression);
                ScanJsxNode(forIn.Statement);
                break;
            case WhileStatementSyntax whileStatement:
                ScanJsxNode(whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                ScanJsxNode(doStatement.Statement);
                break;
            case TryStatementSyntax tryStatement:
                ScanJsxNode(tryStatement.TryBlock);
                if (tryStatement.CatchClause is not null) ScanJsxNode(tryStatement.CatchClause.Block);
                if (tryStatement.FinallyBlock is not null) ScanJsxNode(tryStatement.FinallyBlock);
                break;
            case ThrowStatementSyntax throwStatement:
                ScanJsxNode(throwStatement.Expression);
                break;
            case ExportAssignmentSyntax assignment:
                ScanJsxNode(assignment.Expression);
                break;
            case JsxOpeningElementSyntax opening:
                foreach (var property in opening.Attributes.Properties) ScanJsxNode(property);
                break;
            case JsxAttributeSyntax { Initializer: not null } attribute:
                ScanJsxNode(attribute.Initializer);
                break;
            case JsxExpressionSyntax { Expression: not null } expression:
                ScanJsxNode(expression.Expression);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) ScanJsxNode(span.Expression);
                break;
        }
    }

    private void MarkJsxElementChildren(IReadOnlyList<ExpressionSyntax> children)
    {
        var count = 0;
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxTextSyntax text:
                    if (FixupJsxText(text.Value).Length > 0) count++;
                    break;
                case JsxExpressionSyntax expression:
                    if (expression.Expression is not null)
                    {
                        count++;
                        ScanExpressionForJsx(expression);
                    }

                    break;
                case JsxElementSyntax or JsxSelfClosingElementSyntax or JsxFragmentSyntax:
                    count++;
                    ScanJsxNode(child);
                    break;
            }
        }

        if (count > 1)
        {
            _jsxUsesJsxs = true;
        }
        else
        {
            _jsxUsesJsx = true;
        }
    }

    private void ScanExpressionForJsx(ExpressionSyntax expression)
    {
        ScanJsxNode(expression);
    }

    private void EmitJsxRuntimeImportIfNeeded()
    {
        if (!_jsxAutoImport || _options.IsCommonJs)
        {
            return;
        }

        var specifiers = new List<string>();
        if (_jsxUsesFragment) specifiers.Add("Fragment as _Fragment");
        if (_jsxUsesJsx || !_jsxUsesJsxs) specifiers.Add("jsx as _jsx");
        if (_jsxUsesJsxs) specifiers.Add("jsxs as _jsxs");
        _writer.Write("import { ");
        _writer.Write(string.Join(", ", specifiers));
        _writer.Write(" } from \"");
        _writer.Write(_options.JsxImportSource.TrimEnd('/'));
        _writer.WriteLine("/jsx-runtime\";");
    }

    private void WriteJsxElement(JsxElementSyntax element)
    {
        if (IsAutomaticJsxMode)
        {
            WriteJsxAutomaticElement(element.OpeningElement.TagName, element.OpeningElement.Attributes, element.Children, isFragment: false);
        }
        else if (IsReactJsxMode)
        {
            WriteJsxCreateElement(element.OpeningElement.TagName, element.OpeningElement.Attributes, element.Children, isFragment: false);
        }
        else
        {
            WriteJsxPreservedOpening(element.OpeningElement);
            WriteJsxPreservedChildren(element.Children);
            WriteJsxClosing(element.ClosingElement.TagName);
        }
    }

    private void WriteJsxSelfClosing(JsxSelfClosingElementSyntax element)
    {
        if (IsAutomaticJsxMode)
        {
            WriteJsxAutomaticElement(element.TagName, element.Attributes, [], isFragment: false);
        }
        else if (IsReactJsxMode)
        {
            WriteJsxCreateElement(element.TagName, element.Attributes, [], isFragment: false);
        }
        else
        {
            WriteJsxPreservedTag(element.TagName, element.Attributes, selfClosing: true);
            _writer.Write("/>");
        }
    }

    private void WriteJsxFragment(JsxFragmentSyntax fragment)
    {
        if (IsAutomaticJsxMode)
        {
            WriteJsxAutomaticFragment(fragment.Children);
        }
        else if (IsReactJsxMode)
        {
            WriteJsxCreateElement(tagName: null, attributes: null, fragment.Children, isFragment: true);
        }
        else
        {
            _writer.Write("<>");
            WriteJsxPreservedChildren(fragment.Children);
            _writer.Write("</>");
        }
    }

    private void WriteJsxPreservedOpening(JsxOpeningElementSyntax opening)
    {
        WriteJsxPreservedTag(opening.TagName, opening.Attributes, selfClosing: false);
        _writer.Write('>');
    }

    private void WriteJsxPreservedTag(ExpressionSyntax tagName, JsxAttributesSyntax attributes, bool selfClosing)
    {
        _writer.Write('<');
        WriteJsxTagName(tagName, preserve: true);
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
            _writer.WriteUtf8(expression.Source.Slice(expression.Span));
            return;
        }

        _writer.Write('{');
        WriteExpression(expression.Expression);
        _writer.Write('}');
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
        WriteJsxTagName(tagName, preserve: true);
        _writer.Write('>');
    }

    private void WriteJsxTagName(ExpressionSyntax tagName, bool preserve)
    {
        _writer.WriteUtf8(tagName.Source.Slice(tagName.Span));
    }

    private void WriteJsxCreateElement(
        ExpressionSyntax? tagName,
        JsxAttributesSyntax? attributes,
        IReadOnlyList<ExpressionSyntax> children,
        bool isFragment)
    {
        _writer.Write(_options.JsxFactory);
        _writer.Write('(');
        if (isFragment)
        {
            _writer.Write(_options.JsxFragmentFactory);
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
            WriteJsxPropsObject(attributes, includeChildrenProperty: false, children, automatic: false);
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
        bool isFragment)
    {
        var childWriters = BuildJsxChildWriters(children);
        var callee = childWriters.Count > 1 ? "_jsxs" : "_jsx";
        var keyWriter = ExtractJsxKeyAttribute(attributes);
        _writer.Write(callee);
        _writer.Write('(');
        if (isFragment)
        {
            _writer.Write("_Fragment");
        }
        else
        {
            WriteJsxRuntimeTag(tagName);
        }

        _writer.Write(", ");
        WriteJsxPropsObject(attributes, includeChildrenProperty: true, children, automatic: true);
        if (keyWriter is not null)
        {
            _writer.Write(", ");
            keyWriter();
        }

        _writer.Write(')');
    }

    private void WriteJsxAutomaticFragment(IReadOnlyList<ExpressionSyntax> children)
    {
        var childWriters = BuildJsxChildWriters(children);
        _writer.Write(childWriters.Count > 1 ? "_jsxs(_Fragment, { " : "_jsx(_Fragment, { ");
        if (childWriters.Count > 0)
        {
            _writer.Write("children: ");
            if (childWriters.Count == 1)
            {
                childWriters[0].Write();
            }
            else
            {
                _writer.Write('[');
                for (var i = 0; i < childWriters.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    childWriters[i].Write();
                }

                _writer.Write(']');
            }
        }

        _writer.Write(" })");
    }

    private void WriteJsxPropsObject(
        JsxAttributesSyntax attributes,
        bool includeChildrenProperty,
        IReadOnlyList<ExpressionSyntax> children,
        bool automatic)
    {
        var properties = attributes.Properties.Where(property => !(automatic && property is JsxAttributeSyntax attribute && attribute.Name is IdentifierNameSyntax identifier && identifier.Value == "key")).ToArray();
        var childWriters = BuildJsxChildWriters(children);
        if (properties.Length == 0 && (!includeChildrenProperty || childWriters.Count == 0))
        {
            _writer.Write(automatic ? "{}" : "null");
            return;
        }

        _writer.Write("{ ");
        var wroteAny = false;
        foreach (var property in properties)
        {
            if (wroteAny) _writer.Write(", ");
            WriteJsxProperty(property);
            wroteAny = true;
        }

        if (includeChildrenProperty && childWriters.Count > 0)
        {
            if (wroteAny) _writer.Write(", ");
            _writer.Write("children: ");
            if (childWriters.Count == 1)
            {
                childWriters[0].Write();
            }
            else
            {
                _writer.Write('[');
                for (var i = 0; i < childWriters.Count; i++)
                {
                    if (i > 0) _writer.Write(", ");
                    childWriters[i].Write();
                }

                _writer.Write(']');
            }
        }

        _writer.Write(" }");
    }

    private void WriteJsxProperty(ObjectLiteralElementSyntax property)
    {
        switch (property)
        {
            case JsxAttributeSyntax attribute:
                WriteJsxAttributeName(attribute.Name);
                _writer.Write(": ");
                if (attribute.Initializer is null)
                {
                    _writer.Write("true");
                }
                else if (attribute.Initializer is JsxExpressionSyntax expression)
                {
                    if (expression.Expression is not null) WriteExpression(expression.Expression);
                    else _writer.Write("undefined");
                }
                else if (attribute.Initializer is LiteralExpressionSyntax literal)
                {
                    _writer.WriteUtf8(literal.Source.Slice(literal.Span));
                }
                else
                {
                    WriteExpression(attribute.Initializer);
                }

                break;
            case JsxSpreadAttributeSyntax spread:
                _writer.Write("...");
                WriteExpression(spread.Expression);
                break;
        }
    }

    private void WriteJsxAttributeName(NameSyntax name)
    {
        if (name is JsxNamespacedNameSyntax namespaced)
        {
            _writer.Write(QuoteJavaScriptStringStatic(namespaced.Namespace.Value + ":" + namespaced.Name.Value));
        }
        else if (name is IdentifierNameSyntax identifier && IsValidIdentifierText(identifier.Value))
        {
            _writer.Write(identifier.Value);
        }
        else
        {
            _writer.Write(QuoteJavaScriptStringStatic(UnquoteString(name.Text)));
        }
    }

    private Action? ExtractJsxKeyAttribute(JsxAttributesSyntax attributes)
    {
        foreach (var property in attributes.Properties)
        {
            if (property is JsxAttributeSyntax { Name: IdentifierNameSyntax identifier } attribute && identifier.Value == "key")
            {
                var initializer = attribute.Initializer;
                if (initializer is JsxExpressionSyntax expression && expression.Expression is not null)
                {
                    var keyExpression = expression.Expression;
                    return () => WriteExpression(keyExpression);
                }

                if (initializer is LiteralExpressionSyntax literal)
                {
                    return () => _writer.WriteUtf8(literal.Source.Slice(literal.Span));
                }
            }
        }

        return null;
    }

    private void WriteJsxRuntimeTag(ExpressionSyntax tagName)
    {
        if (tagName is JsxNamespacedNameSyntax namespaced)
        {
            _writer.Write(QuoteJavaScriptStringStatic(namespaced.Namespace.Value + ":" + namespaced.Name.Value));
            return;
        }

        if (tagName is IdentifierNameSyntax identifier && (identifier.Value.Length == 0 || char.IsLower(identifier.Value[0])))
        {
            _writer.Write(QuoteJavaScriptStringStatic(identifier.Value));
            return;
        }

        WriteExpression(tagName);
    }

    private List<JsxChildWriter> BuildJsxChildWriters(IReadOnlyList<ExpressionSyntax> children)
    {
        var writers = new List<JsxChildWriter>();
        foreach (var child in children)
        {
            switch (child)
            {
                case JsxTextSyntax text:
                    var fixedText = FixupJsxText(text.Value);
                    if (fixedText.Length > 0)
                    {
                        var literal = QuoteJavaScriptStringStatic(fixedText);
                        writers.Add(new JsxChildWriter(() => _writer.Write(literal), IsJsxElement: false));
                    }

                    break;
                case JsxExpressionSyntax expression:
                    if (expression.Expression is not null)
                    {
                        var childExpression = expression.Expression;
                        writers.Add(new JsxChildWriter(() => WriteExpression(childExpression), IsJsxElement: false));
                    }

                    break;
                case JsxElementSyntax or JsxSelfClosingElementSyntax or JsxFragmentSyntax:
                    var childNode = child;
                    writers.Add(new JsxChildWriter(() => WriteExpression(childNode), IsJsxElement: true));
                    break;
            }
        }

        return writers;
    }

    private string FixupJsxText(string text)
    {
        var builder = new StringBuilder();
        var initial = true;
        var firstNonWhitespace = 0;
        var lastNonWhitespaceEnd = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (IsJsxLineBreak(character))
            {
                if (firstNonWhitespace != -1 && lastNonWhitespaceEnd != -1)
                {
                    AddJsxTextLine(builder, text[firstNonWhitespace..(lastNonWhitespaceEnd + 1)], ref initial);
                }

                firstNonWhitespace = -1;
            }
            else if (!char.IsWhiteSpace(character))
            {
                lastNonWhitespaceEnd = i;
                if (firstNonWhitespace == -1) firstNonWhitespace = i;
            }
        }

        if (firstNonWhitespace != -1)
        {
            AddJsxTextLine(builder, text[firstNonWhitespace..], ref initial);
        }

        return builder.ToString();
    }

    private static bool IsJsxLineBreak(char character) => character is '\r' or '\n' or '\u2028' or '\u2029';

    private static void AddJsxTextLine(StringBuilder builder, string line, ref bool initial)
    {
        if (!initial) builder.Append(' ');
        builder.Append(DecodeJsxEntities(line));
        initial = false;
    }

    private static string DecodeJsxEntities(string text)
    {
        var ampersand = text.IndexOf('&');
        if (ampersand < 0) return text;
        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var start = text.IndexOf('&', index);
            if (start < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            builder.Append(text, index, start - index);
            var semicolon = text.IndexOf(';', start + 1);
            if (semicolon < 0)
            {
                builder.Append(text, start, text.Length - start);
                break;
            }

            var entity = text[(start + 1)..semicolon];
            if (TryDecodeJsxEntity(entity, out var decoded))
            {
                builder.Append(decoded);
                index = semicolon + 1;
            }
            else
            {
                builder.Append(text, start, semicolon - start + 1);
                index = semicolon + 1;
            }
        }

        return builder.ToString();
    }

    private static bool TryDecodeJsxEntity(string entity, out string decoded)
    {
        if (entity.StartsWith('#'))
        {
            var value = entity.AsSpan(1);
            var radix = 10;
            if (value.Length > 0 && (value[0] == 'x' || value[0] == 'X'))
            {
                radix = 16;
                value = value[1..];
            }

            if (value.Length > 0)
            {
                try
                {
                    var codePoint = Convert.ToInt32(value.ToString(), radix);
                    if (codePoint >= 0 && codePoint <= 0x10FFFF && !(codePoint is >= 0xD800 and <= 0xDFFF))
                    {
                        decoded = char.ConvertFromUtf32(codePoint);
                        return true;
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        decoded = entity switch
        {
            "quot" => "\"",
            "amp" => "&",
            "apos" => "'",
            "lt" => "<",
            "gt" => ">",
            "nbsp" => "\u00A0",
            "copy" => "\u00A9",
            "reg" => "\u00AE",
            "mdash" => "\u2014",
            "ndash" => "\u2013",
            "hellip" => "\u2026",
            "lsquo" => "\u2018",
            "rsquo" => "\u2019",
            "ldquo" => "\u201C",
            "rdquo" => "\u201D",
            _ => string.Empty,
        };
        return decoded.Length > 0;
    }

    private void EmitJsxRuntimeRequireIfNeeded()
    {
        if (!_jsxAutoImport || !_options.IsCommonJs)
        {
            return;
        }

        var bindings = new List<string>();
        if (_jsxUsesFragment) bindings.Add("Fragment: _Fragment");
        if (_jsxUsesJsx || !_jsxUsesJsxs) bindings.Add("jsx: _jsx");
        if (_jsxUsesJsxs) bindings.Add("jsxs: _jsxs");
        _writer.Write("const { ");
        _writer.Write(string.Join(", ", bindings));
        _writer.Write(" } = require(\"");
        _writer.Write(_options.JsxImportSource.TrimEnd('/'));
        _writer.WriteLine("/jsx-runtime\");");
    }
}
