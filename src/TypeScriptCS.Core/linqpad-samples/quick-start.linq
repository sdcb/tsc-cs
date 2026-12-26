<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.IO</Namespace>
  <Namespace>System.Linq</Namespace>
  <Namespace>TypeScriptCS.Compilation</Namespace>
  <Namespace>TypeScriptCS.Project</Namespace>
</Query>

// Quick start: build a tiny TypeScript project in a temporary folder, then load, check and emit it
// with the Core API. Edit the TypeScript and tsconfig strings below, then press Run again.
void Main()
{
	string root = Path.Combine(Path.GetTempPath(), "tscs-linqpad-quick-start-" + Guid.NewGuid().ToString("N"));
	Directory.CreateDirectory(Path.Combine(root, "src"));
	try
	{
		File.WriteAllText(Path.Combine(root, "tsconfig.json"), """
			{
			  "compilerOptions": {
			    "target": "es2022",
			    "module": "esnext",
			    "strict": true,
			    "declaration": true,
			    "sourceMap": true,
			    "rootDir": "src",
			    "outDir": "dist",
			    "skipLibCheck": true
			  },
			  "include": ["src/**/*.ts"]
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "math.ts"), """
			export function add(left: number, right: number): number {
			    return left + right;
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "index.ts"), """
			import { add } from "./math";
			export const total: number = add(20, 22);
			""");

		var project = ProjectLoader.Load(Path.Combine(root, "tsconfig.json"));
		var result = Compiler.CompileProject(project, emit: true, out var timings);

		result.Diagnostics
			.Select(d => new { d.Code, d.Severity, Location = Relative(root, d.FilePath), d.Message })
			.Dump("Diagnostics");

		result.EmittedFiles
			.Select(path => new { File = Relative(root, path), Content = File.ReadAllText(path) })
			.Dump("Emitted files");

		timings.Format().Dump("Timing");
	}
	finally
	{
		Directory.Delete(root, recursive: true);
	}
}

static string Relative(string root, string path) =>
	Path.GetRelativePath(root, path).Replace('\\', '/');
