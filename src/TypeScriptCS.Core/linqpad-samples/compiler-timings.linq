<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.IO</Namespace>
  <Namespace>System.Linq</Namespace>
  <Namespace>TypeScriptCS.Compilation</Namespace>
  <Namespace>TypeScriptCS.Project</Namespace>
</Query>

// Compile a generated 16-module chain plus an entry module and inspect Compiler.CompileProject's
// phase timings and work metrics. These numbers are a diagnostic view inside this process, not a
// benchmark: LINQPad, JIT warm-up and the synthetic input all affect the values.
void Main()
{
	string root = Path.Combine(Path.GetTempPath(), "tscs-linqpad-timings-" + Guid.NewGuid().ToString("N"));
	Directory.CreateDirectory(Path.Combine(root, "src"));
	try
	{
		string configPath = Path.Combine(root, "tsconfig.json");
		File.WriteAllText(configPath, """
			{
			  "compilerOptions": {
			    "target": "es2022",
			    "module": "esnext",
			    "strict": true,
			    "declaration": true,
			    "rootDir": "src",
			    "outDir": "dist",
			    "skipLibCheck": true
			  },
			  "include": ["src/**/*.ts"]
			}
			""");

		const int ModuleCount = 16;
		File.WriteAllText(Path.Combine(root, "src", "module0.ts"), """
			export interface Record0 {
			    id: number;
			    values: readonly number[];
			}

			export function compute0(input: Record0): number {
			    return input.values.reduce((sum, value) => sum + value, input.id);
			}
			""");
		for (int i = 1; i < ModuleCount; i++)
		{
			int previous = i - 1;
			File.WriteAllText(Path.Combine(root, "src", $"module{i}.ts"), $$"""
				import { compute{{previous}}, type Record{{previous}} } from "./module{{previous}}";

				export interface Record{{i}} extends Record{{previous}} {
				    label: string;
				}

				export function compute{{i}}(input: Record{{i}}): number {
				    return compute{{previous}}(input) + input.label.length;
				}
				""");
		}
		File.WriteAllText(Path.Combine(root, "src", "index.ts"), $$"""
			import { compute{{ModuleCount - 1}}, type Record{{ModuleCount - 1}} } from "./module{{ModuleCount - 1}}";

			export const seed: Record{{ModuleCount - 1}} = {
			    id: 1,
			    label: "tscs",
			    values: [1, 2, 3],
			};
			export const value = compute{{ModuleCount - 1}}(seed);
			""");

		// Warm up JIT and embedded-library loading, then compile a fresh project for the displayed numbers.
		Compiler.CompileProject(ProjectLoader.Load(configPath), emit: true, out _);
		var result = Compiler.CompileProject(ProjectLoader.Load(configPath), emit: true, out var timings);

		(string Phase, TimeSpan Elapsed)[] phases =
		[
			("validate options", timings.ValidateOptions),
			("build module graph", timings.BuildModuleGraph),
			("resolve libraries", timings.ResolveLibraries),
			("bind modules", timings.BindModules),
			("check modules", timings.CheckModules),
			("emit", timings.Emit),
			("total", timings.Total),
		];
		phases
			.Select(row => new { row.Phase, Milliseconds = Math.Round(row.Elapsed.TotalMilliseconds, 3) })
			.Dump("Phase timings");

		CompilationWorkMetrics.FromResult(result).Format().Dump("Work metrics");
		timings.Format().Dump("Formatted timings");
	}
	finally
	{
		Directory.Delete(root, recursive: true);
	}
}
