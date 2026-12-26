<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.IO</Namespace>
  <Namespace>System.Linq</Namespace>
  <Namespace>TypeScriptCS.Diagnostics</Namespace>
  <Namespace>TypeScriptCS.Project</Namespace>
</Query>

// Inspect what tsconfig inheritance, comments, include/exclude and path mapping produce after
// ProjectLoader has resolved them. The temporary sample project is deleted when the query ends.
void Main()
{
	string root = Path.Combine(Path.GetTempPath(), "tscs-linqpad-tsconfig-" + Guid.NewGuid().ToString("N"));
	Directory.CreateDirectory(Path.Combine(root, "src", "generated"));
	Directory.CreateDirectory(Path.Combine(root, "scripts"));
	try
	{
		File.WriteAllText(Path.Combine(root, "tsconfig.base.json"), """
			{
			  "compilerOptions": {
			    "target": "es2022",
			    "module": "esnext",
			    "strict": true,
			    "noUncheckedIndexedAccess": true,
			    "skipLibCheck": true
			  }
			}
			""");
		File.WriteAllText(Path.Combine(root, "tsconfig.json"), """
			{
			  // Comments and trailing commas are valid tsconfig syntax.
			  "extends": "./tsconfig.base.json",
			  "compilerOptions": {
			    "rootDir": "src",
			    "outDir": "dist",
			    "declaration": true,
			    "sourceMap": true,
			    "baseUrl": ".",
			    "paths": { "@/*": ["src/*"] },
			  },
			  "files": ["src/manual.ts"],
			  "include": ["src/**/*.ts", "scripts/**/*.ts"],
			  "exclude": ["src/generated/**"],
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "format.ts"), """
			export function format(value: string): string {
			    return `[${value}]`;
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "index.ts"), """
			import { format } from "@/format";
			export const message = format("tscs");
			""");
		File.WriteAllText(Path.Combine(root, "src", "generated", "skip.ts"), """
			export const generated = true;
			""");
		File.WriteAllText(Path.Combine(root, "src", "manual.ts"), """
			export const manual = true;
			""");
		File.WriteAllText(Path.Combine(root, "scripts", "check.ts"), """
			import { format } from "../src/format";
			export const checked = format("script");
			""");

		var project = ProjectLoader.Load(Path.Combine(root, "tsconfig.json"));
		var options = project.Options;

		new
		{
			project.ConfigPath,
			project.Directory,
			SourceCount = project.SourceFiles.Count,
			TypeDirectiveCount = project.TypeDirectiveFiles.Count,
			ConfigErrors = project.ConfigDiagnostics.Count(d => d.Severity == DiagnosticSeverity.Error),
			options.Target,
			options.HasExplicitTarget,
			options.Module,
			options.HasExplicitModule,
			options.EffectiveModuleResolutionKind,
			options.EffectiveStrict,
			options.EffectiveNoUncheckedIndexedAccess,
			options.Declaration,
			options.SourceMap,
			options.RootDir,
			options.OutDir,
			options.BaseUrl,
		}.Dump("Effective project");

		project.SourceFiles
			.Select(path => new
			{
				File = Relative(root, path),
			})
			.Dump("Root files");

		project.FileInclusionReasons
			.Select(pair => new { File = Relative(root, pair.Key), pair.Value })
			.Dump("Explicit 'files' inclusion reasons");

		project.ConfigDiagnostics
			.Select(d => new { d.Code, d.Severity, Location = Relative(root, d.FilePath), d.Message })
			.Dump("Config diagnostics");
	}
	finally
	{
		Directory.Delete(root, recursive: true);
	}
}

static string Relative(string root, string path) =>
	Path.GetRelativePath(root, path).Replace('\\', '/');
