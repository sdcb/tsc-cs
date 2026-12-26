<Query Kind="Program">
  <NuGetReference Prerelease="true">Sdcb.TypeScriptCS.Core</NuGetReference>
  <Namespace>System.IO</Namespace>
  <Namespace>System.Linq</Namespace>
  <Namespace>TypeScriptCS.Compilation</Namespace>
  <Namespace>TypeScriptCS.Project</Namespace>
</Query>

// Compile one small module graph twice: modern ESM with declarations and source maps, then an
// ES2017 CommonJS build. Compare the emitted files and inspect the TypeScript-only constructs
// disappearing from the JavaScript output.
void Main()
{
	string root = Path.Combine(Path.GetTempPath(), "tscs-linqpad-emit-" + Guid.NewGuid().ToString("N"));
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
			    "sourceMap": true,
			    "rootDir": "src",
			    "outDir": "dist-esm",
			    "skipLibCheck": true
			  },
			  "include": ["src/**/*.ts"]
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "models.ts"), """
			export interface Product {
			    id: number;
			    name: string;
			    price: number;
			}

			export class Cart {
			    constructor(private readonly items: Product[] = []) {}

			    add(item: Product): this {
			        this.items.push(item);
			        return this;
			    }

			    total(): number {
			        return this.items.reduce((sum, item) => sum + item.price, 0);
			    }
			}
			""");
		File.WriteAllText(Path.Combine(root, "src", "index.ts"), """
			import { Cart, type Product } from "./models";

			const product: Product = { id: 1, name: "Notebook", price: 19.5 };
			export const cart = new Cart([product]);
			export const total = cart.total();
			""");

		var esm = Compiler.CompileProject(ProjectLoader.Load(configPath), emit: true);
		var cjsProject = ProjectLoader.Load(configPath, options =>
		{
			options.Target = "es2017";
			options.Module = "commonjs";
			options.OutDir = Path.Combine(root, "dist-cjs");
			options.Declaration = false;
			options.SourceMap = false;
		});
		var cjs = Compiler.CompileProject(cjsProject, emit: true);

		esm.Diagnostics.Concat(cjs.Diagnostics)
			.Select(d => new { d.Code, d.Severity, Location = Relative(root, d.FilePath), d.Message })
			.Dump("Diagnostics");

		esm.EmittedFiles.Concat(cjs.EmittedFiles)
			.Select(path => new { File = Relative(root, path), Bytes = new FileInfo(path).Length })
			.Dump("Emitted files");

		string[] previews =
		[
			"dist-esm/index.js",
			"dist-esm/models.d.ts",
			"dist-esm/index.js.map",
			"dist-cjs/index.js",
			"dist-cjs/models.js",
		];
		foreach (string relative in previews)
		{
			File.ReadAllText(Path.Combine(root, relative)).Dump(relative);
		}
	}
	finally
	{
		Directory.Delete(root, recursive: true);
	}
}

static string Relative(string root, string path) =>
	Path.GetRelativePath(root, path).Replace('\\', '/');
