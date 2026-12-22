using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed class DeclarationEmitter
{
    private readonly CodeWriter _writer = new();
    private readonly TypePrinter _typePrinter;

    public DeclarationEmitter()
    {
        _typePrinter = new TypePrinter(_writer);
    }

    public string Emit(SourceFileSyntax sourceFile)
    {
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    EmitInterface(interfaceDeclaration);
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    EmitTypeAlias(typeAlias);
                    break;
                case VariableStatementSyntax variable when ShouldEmitValueDeclaration(variable.Modifiers, sourceFile):
                    EmitVariable(variable);
                    break;
                case FunctionDeclarationSyntax function when ShouldEmitValueDeclaration(function.Modifiers, sourceFile):
                    EmitFunction(function);
                    break;
                case ClassDeclarationSyntax classDeclaration when ShouldEmitValueDeclaration(classDeclaration.Modifiers, sourceFile):
                    EmitClass(classDeclaration);
                    break;
                case EnumDeclarationSyntax enumDeclaration when ShouldEmitValueDeclaration(enumDeclaration.Modifiers, sourceFile):
                    EmitEnum(enumDeclaration);
                    break;
                case ModuleDeclarationSyntax moduleDeclaration when ShouldEmitValueDeclaration(moduleDeclaration.Modifiers, sourceFile):
                    EmitModule(moduleDeclaration);
                    break;
                case ImportEqualsDeclarationSyntax importEquals when !importEquals.IsTypeOnly:
                    EmitImportEquals(importEquals);
                    break;
                case ImportDeclarationSyntax import:
                    EmitImport(import);
                    break;
                case ExportDeclarationSyntax export when !export.IsTypeOnly:
                    EmitExport(export);
                    break;
                case ExportAssignmentSyntax assignment:
                    EmitExportAssignment(assignment);
                    break;
            }
        }

        return _writer.ToString();
    }

    private void EmitInterface(InterfaceDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("interface ");
        WriteIdentifier(declaration.Name);
        _typePrinter.PrintTypeParameters(declaration.TypeParameters);
        if (declaration.Extends.Count > 0)
        {
            _writer.Write(" extends ");
            for (var i = 0; i < declaration.Extends.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                _typePrinter.Print(declaration.Extends[i]);
            }
        }

        _writer.WriteLine(" {");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            _typePrinter.PrintTypeElement(member);
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitTypeAlias(TypeAliasDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("type ");
        WriteIdentifier(declaration.Name);
        _typePrinter.PrintTypeParameters(declaration.TypeParameters);
        _writer.Write(" = ");
        _typePrinter.Print(declaration.Type);
        _writer.WriteLine(";");
    }

    private void EmitVariable(VariableStatementSyntax statement)
    {
        EmitExport(statement.Modifiers);
        _writer.Write("declare ");
        _writer.Write(statement.DeclarationList.DeclarationKind.GetText());
        _writer.Write(" ");
        for (var i = 0; i < statement.DeclarationList.Declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var declaration = statement.DeclarationList.Declarations[i];
            WriteIdentifier(declaration.Name);
            if (declaration.Type is not null)
            {
                _writer.Write(": ");
                _typePrinter.Print(declaration.Type);
            }
        }

        _writer.WriteLine(";");
    }

    private void EmitFunction(FunctionDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("declare ");
        if ((declaration.Modifiers & SyntaxModifiers.Async) != 0)
        {
            _writer.Write("async ");
        }

        _writer.Write("function ");
        WriteIdentifier(declaration.Name);
        _typePrinter.PrintTypeParameters(declaration.TypeParameters);
        _writer.Write('(');
        for (var i = 0; i < declaration.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            _typePrinter.PrintParameter(declaration.Parameters[i]);
        }

        _writer.Write(')');
        if (declaration.ReturnType is not null)
        {
            _writer.Write(": ");
            _typePrinter.Print(declaration.ReturnType);
        }

        _writer.WriteLine(";");
    }

    private void EmitTypeElement(TypeElementSyntax member)
    {
        switch (member)
        {
            case PropertySignatureSyntax property:
                if ((property.Modifiers & SyntaxModifiers.Readonly) != 0)
                {
                    _writer.Write("readonly ");
                }

                WriteIdentifier(property.Name);
                if (property.IsOptional)
                {
                    _writer.Write('?');
                }

                if (property.Type is not null)
                {
                    _writer.Write(": ");
                    _typePrinter.Print(property.Type);
                }

                _writer.Write(';');
                break;
            case IndexSignatureSyntax index:
                if ((index.Modifiers & SyntaxModifiers.Readonly) != 0)
                {
                    _writer.Write("readonly ");
                }

                _writer.Write('[');
                WriteIdentifier(index.ParameterName);
                _writer.Write(": ");
                _typePrinter.Print(index.KeyType);
                _writer.Write("]: ");
                _typePrinter.Print(index.ValueType);
                _writer.Write(';');
                break;
        }
    }

    private void EmitImport(ImportDeclarationSyntax import)
    {
        var hasTypes = import.IsTypeOnly || import.DefaultImport is not null || import.NamespaceImport is not null || import.NamedImports.Count > 0;
        if (!hasTypes)
        {
            return;
        }

        _writer.Write("import ");
        if (import.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        var wrote = false;
        if (import.DefaultImport is not null)
        {
            _writer.Write("type ");
            WriteIdentifier(import.DefaultImport);
            wrote = true;
        }

        if (import.NamespaceImport is not null)
        {
            if (wrote)
            {
                _writer.Write(", ");
            }

            _writer.Write("* as ");
            WriteIdentifier(import.NamespaceImport);
            wrote = true;
        }

        if (import.NamedImports.Count > 0)
        {
            if (wrote)
            {
                _writer.Write(", ");
            }

            _writer.Write("{ ");
            for (var i = 0; i < import.NamedImports.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                var item = import.NamedImports[i];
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
            }

            _writer.Write(" }");
        }

        _writer.Write(" from ");
        _writer.Write(import.ModuleSpecifier);
        _writer.WriteLine(";");
    }

    private void EmitExport(ExportDeclarationSyntax export)
    {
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

    private static bool ShouldEmitValueDeclaration(SyntaxModifiers modifiers, SourceFileSyntax sourceFile) =>
        (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Declare)) != 0 || !sourceFile.IsExternalModule;

    private void EmitClass(ClassDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("declare ");
        if ((declaration.Modifiers & SyntaxModifiers.Abstract) != 0)
        {
            _writer.Write("abstract ");
        }

        _writer.Write("class");
        if (declaration.Name is not null)
        {
            _writer.Write(' ');
            WriteIdentifier(declaration.Name);
        }

        _typePrinter.PrintTypeParameters(declaration.TypeParameters);
        PrintHeritage(declaration.HeritageClauses);
        _writer.WriteLine(" {");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            EmitClassMember(member);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void PrintHeritage(IReadOnlyList<HeritageClauseSyntax> clauses)
    {
        foreach (var clause in clauses)
        {
            if (clause.Token == SyntaxKind.ExtendsKeyword)
            {
                _writer.Write(" extends ");
            }
            else if (clause.Token == SyntaxKind.ImplementsKeyword)
            {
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

                PrintExpressionWithTypeArguments(clause.Types[i]);
            }
        }
    }

    private void PrintExpressionWithTypeArguments(ExpressionWithTypeArgumentsSyntax expression)
    {
        _writer.WriteUtf8(expression.Expression.Source.Slice(expression.Expression.Span));
        _typePrinter.PrintTypeArguments(expression.TypeArguments);
    }

    private void EmitClassMember(ClassElementSyntax member)
    {
        switch (member)
        {
            case PropertyDeclarationSyntax property:
                EmitMemberModifiers(property.Modifiers);
                PrintName(property.Name);
                if (property.IsOptional)
                {
                    _writer.Write('?');
                }

                if (property.Type is not null)
                {
                    _writer.Write(": ");
                    _typePrinter.Print(property.Type);
                }

                _writer.WriteLine(";");
                break;
            case ConstructorDeclarationSyntax constructor:
                EmitMethodModifiers(constructor.Modifiers);
                _writer.Write("constructor(");
                PrintParameters(constructor.Parameters, includeParameterProperties: true);
                _writer.WriteLine(");");
                break;
            case MethodDeclarationSyntax method:
                EmitMethodModifiers(method.Modifiers);
                PrintName(method.Name);
                if (method.IsOptional)
                {
                    _writer.Write('?');
                }

                _typePrinter.PrintTypeParameters(method.TypeParameters);
                _writer.Write('(');
                PrintParameters(method.Parameters, includeParameterProperties: false);
                _writer.Write(')');
                if (method.ReturnType is not null)
                {
                    _writer.Write(": ");
                    _typePrinter.Print(method.ReturnType);
                }

                _writer.WriteLine(";");
                break;
            case GetAccessorDeclarationSyntax getter:
                EmitMethodModifiers(getter.Modifiers);
                _writer.Write("get ");
                PrintName(getter.Name);
                _writer.Write('(');
                PrintParameters(getter.Parameters, includeParameterProperties: false);
                _writer.Write(')');
                if (getter.ReturnType is not null)
                {
                    _writer.Write(": ");
                    _typePrinter.Print(getter.ReturnType);
                }

                _writer.WriteLine(";");
                break;
            case SetAccessorDeclarationSyntax setter:
                EmitMethodModifiers(setter.Modifiers);
                _writer.Write("set ");
                PrintName(setter.Name);
                _writer.Write('(');
                PrintParameters(setter.Parameters, includeParameterProperties: false);
                _writer.WriteLine(");");
                break;
            case ClassIndexSignatureSyntax index:
                EmitMemberModifiers(index.Modifiers);
                _writer.Write('[');
                WriteIdentifier(index.ParameterName);
                _writer.Write(": ");
                _typePrinter.Print(index.KeyType);
                _writer.Write("]: ");
                _typePrinter.Print(index.ValueType);
                _writer.WriteLine(";");
                break;
        }
    }

    private void EmitMemberModifiers(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) _writer.Write("public ");
        if ((modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((modifiers & SyntaxModifiers.Static) != 0) _writer.Write("static ");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) _writer.Write("abstract ");
        if ((modifiers & SyntaxModifiers.Readonly) != 0) _writer.Write("readonly ");
    }

    private void EmitMethodModifiers(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Public) != 0) _writer.Write("public ");
        if ((modifiers & SyntaxModifiers.Private) != 0) _writer.Write("private ");
        if ((modifiers & SyntaxModifiers.Protected) != 0) _writer.Write("protected ");
        if ((modifiers & SyntaxModifiers.Static) != 0) _writer.Write("static ");
        if ((modifiers & SyntaxModifiers.Abstract) != 0) _writer.Write("abstract ");
    }

    private void PrintParameters(IReadOnlyList<ParameterSyntax> parameters, bool includeParameterProperties)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            _typePrinter.PrintParameter(parameters[i], includeParameterProperties);
        }
    }

    private void EmitEnum(EnumDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("declare enum ");
        WriteIdentifier(declaration.Name);
        _writer.WriteLine(" {");
        _writer.Indent();
        foreach (var member in declaration.Members)
        {
            PrintName(member.Name);
            if (member.Initializer is not null)
            {
                _writer.Write(" = ");
                _writer.WriteUtf8(member.Initializer.Source.Slice(member.Initializer.Span));
            }

            _writer.WriteLine(",");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitModule(ModuleDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("declare ");
        _writer.Write(declaration.Keyword == SyntaxKind.NamespaceKeyword ? "namespace " : declaration.Keyword == SyntaxKind.GlobalKeyword ? "global" : "module ");
        if (declaration.Keyword != SyntaxKind.GlobalKeyword)
        {
            _writer.WriteUtf8(declaration.Name.Source.Slice(declaration.Name.Span));
        }

        if (declaration.Body is ModuleBlockSyntax block)
        {
            _writer.WriteLine(" {");
            _writer.Indent();
            foreach (var statement in block.Statements)
            {
                EmitNestedStatement(statement);
            }

            _writer.Unindent();
            _writer.WriteLine("}");
        }
        else if (declaration.Body is ModuleDeclarationSyntax nested)
        {
            _writer.Write('.');
            _writer.WriteUtf8(nested.Name.Source.Slice(nested.Name.Span));
            EmitModuleBody(nested);
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void EmitModuleBody(ModuleDeclarationSyntax declaration)
    {
        if (declaration.Body is ModuleBlockSyntax block)
        {
            _writer.WriteLine(" {");
            _writer.Indent();
            foreach (var statement in block.Statements)
            {
                EmitNestedStatement(statement);
            }

            _writer.Unindent();
            _writer.WriteLine("}");
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void EmitNestedStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case VariableStatementSyntax variable:
                EmitVariable(variable);
                break;
            case FunctionDeclarationSyntax function:
                EmitFunction(function);
                break;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                EmitInterface(interfaceDeclaration);
                break;
            case TypeAliasDeclarationSyntax alias:
                EmitTypeAlias(alias);
                break;
            case ClassDeclarationSyntax classDeclaration:
                EmitClass(classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                EmitEnum(enumDeclaration);
                break;
            case ModuleDeclarationSyntax module:
                EmitModule(module);
                break;
        }
    }

    private void EmitImportEquals(ImportEqualsDeclarationSyntax declaration)
    {
        EmitExport(declaration.Modifiers);
        _writer.Write("import ");
        if (declaration.IsTypeOnly)
        {
            _writer.Write("type ");
        }

        WriteIdentifier(declaration.Name);
        _writer.Write(" = ");
        _writer.WriteUtf8(declaration.ModuleReference.Source.Slice(declaration.ModuleReference.Span));
        _writer.WriteLine(";");
    }

    private void EmitExportAssignment(ExportAssignmentSyntax assignment)
    {
        _writer.Write(assignment.IsExportEquals ? "export = " : "export default ");
        _writer.WriteUtf8(assignment.Expression.Source.Slice(assignment.Expression.Span));
        _writer.WriteLine(";");
    }

    private void PrintName(NameSyntax name) => _writer.WriteUtf8(name.Source.Slice(name.Span));

    private void WriteIdentifier(SyntaxNode identifier) => _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
}
