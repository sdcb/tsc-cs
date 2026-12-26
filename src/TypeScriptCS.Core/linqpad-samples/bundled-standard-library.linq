<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.Linq</Namespace>
  <Namespace>TypeScriptCS.Bundled</Namespace>
  <Namespace>TypeScriptCS.Text</Namespace>
</Query>

// The Core package embeds the pinned TypeScript standard-library declaration files, so checking a
// project requires no Node.js installation or separate TypeScript package. Browse the catalog and
// inspect one declaration file without touching disk.
void Main()
{
	const string PreviewName = "lib.es2025.promise.d.ts";
	SourceText source = BundledLibs.GetSourceText(PreviewName);
	byte[] bytes = BundledLibs.GetBytes(PreviewName);

	new
	{
		BundledLibs.Count,
		Preview = PreviewName,
		Contains = BundledLibs.Contains(PreviewName),
		Bytes = bytes.Length,
		Lines = source.LineCount,
	}.Dump("Bundled standard library");

	BundledLibs.Names.Dump("Available lib.*.d.ts files");

	string preview = source.ToString(new TextSpan(0, Math.Min(source.Length, 2400)));
	preview.Dump(PreviewName);
}
