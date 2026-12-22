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
                case InterfaceDeclarationSyntax interfaceDeclaration when ShouldEmitTopLevelDeclaration(interfaceDeclaration.Modifiers, sourceFile):
                    EmitInterface(interfaceDeclaration);
                    break;
                case TypeAliasDeclarationSyntax typeAlias when ShouldEmitTopLevelDeclaration(typeAlias.Modifiers, sourceFile):
                    EmitTypeAlias(typeAlias);
                    break;
                case VariableStatementSyntax variable when ShouldEmitTopLevelDeclaration(variable.Modifiers, sourceFile):
                    EmitVariable(variable);
                    break;
                case FunctionDeclarationSyntax function when ShouldEmitTopLevelDeclaration(function.Modifiers, sourceFile):
                    EmitFunction(function);
                    break;
                case ImportDeclarationSyntax import:
                    EmitImport(import);
                    break;
                case ExportDeclarationSyntax export when !export.IsTypeOnly:
                    EmitExport(export);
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
            EmitTypeElement(member);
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

    private static bool ShouldEmitTopLevelDeclaration(SyntaxModifiers modifiers, SourceFileSyntax sourceFile) =>
        (modifiers & (SyntaxModifiers.Export | SyntaxModifiers.Declare)) != 0;

    private void WriteIdentifier(SyntaxNode identifier) => _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
}
