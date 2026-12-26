<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.Collections</Namespace>
  <Namespace>System.Collections.Generic</Namespace>
  <Namespace>System.Linq</Namespace>
  <Namespace>System.Reflection</Namespace>
  <Namespace>TypeScriptCS.Diagnostics</Namespace>
  <Namespace>TypeScriptCS.Syntax</Namespace>
  <Namespace>TypeScriptCS.Text</Namespace>
</Query>

// Parse a TypeScript snippet directly from text, inspect its syntax tree, and see how parser
// diagnostics report source positions. Edit either snippet below and rerun the query.
const string GoodSource = """
	interface Order { id: number; total?: number; }
	function receipt(order: Order) {
	    const label = `Order ${order.id}`;
	    return label + (order.total ?? 0);
	}
	""";

const string BrokenSource = """
	function broken( {
	    return 1;
	}
	""";

void Main()
{
	Inspect("Valid snippet", GoodSource);
	Inspect("Broken snippet", BrokenSource);
}

static void Inspect(string title, string code)
{
	var diagnostics = new DiagnosticBag();
	var source = SourceText.FromString(code, "playground.ts");
	var file = Parser.ParseSourceFile(source, diagnostics);
	var nodes = Walk(file).ToList();

	new { Title = title, source.LineCount, Nodes = nodes.Count, Errors = diagnostics.Count }
		.Dump(title);

	nodes
		.Select(node => new
		{
			Kind = node.Kind.ToString(),
			Start = node.Span.Start,
			Length = node.Span.Length,
			Text = Preview(node.Text, 48),
		})
		.Dump($"{title}: syntax nodes");

	diagnostics.Diagnostics
		.Select(d =>
		{
			var position = source.GetLinePosition(d.Span.Start);
			return new
			{
				d.Code,
				Line = position.Line + 1,
				Column = position.Character + 1,
				d.Severity,
				At = source.ToString(d.Span),
				d.Message,
			};
		})
		.Dump($"{title}: diagnostics");
}

static IEnumerable<SyntaxNode> Walk(SyntaxNode root)
{
	var seen = new HashSet<SyntaxNode>();
	var stack = new Stack<SyntaxNode>();
	stack.Push(root);
	while (stack.Count > 0)
	{
		var node = stack.Pop();
		if (!seen.Add(node)) continue;
		yield return node;
		foreach (var child in ChildNodes(node).Reverse())
		{
			stack.Push(child);
		}
	}
}

static IEnumerable<SyntaxNode> ChildNodes(SyntaxNode node)
{
	foreach (var property in node.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
	{
		if (property.GetIndexParameters().Length != 0 || property.Name == "Source") continue;
		var value = property.GetValue(node);
		if (value is SyntaxNode child)
		{
			yield return child;
		}
		else if (value is IEnumerable sequence && value is not string)
		{
			foreach (var item in sequence)
			{
				if (item is SyntaxNode nested) yield return nested;
			}
		}
	}
}

static string Preview(string text, int maxLength)
{
	string singleLine = text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
	return singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength] + "…";
}
