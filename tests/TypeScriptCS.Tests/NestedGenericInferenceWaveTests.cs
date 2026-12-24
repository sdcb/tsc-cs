using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class NestedGenericInferenceWaveTests
{
    [Fact]
    public void ClassFieldMapInitializerInfersNestedMetadataTypeLikeOracle()
    {
        const string source = """
            interface TransformMetadata {
              target: Function;
              propertyName: string;
              options?: { toClassOnly?: boolean; toPlainOnly?: boolean };
            }

            class MetadataStorage {
              private _transformMetadatas = new Map<Function, Map<string, TransformMetadata[]>>();

              private findMetadatas<T extends { target: Function; propertyName: string }>(
                metadatas: Map<Function, Map<string, T[]>>,
                target: Function,
                propertyName: string
              ): T[] {
                const metadataFromTargetMap = metadatas.get(target);
                let metadataFromTarget: T[];
                if (metadataFromTargetMap) {
                  metadataFromTarget = metadataFromTargetMap.get(propertyName);
                }
                return metadataFromTarget || [];
              }

              findTransformMetadatas(target: Function, propertyName: string): TransformMetadata[] {
                return this.findMetadatas(this._transformMetadatas, target, propertyName).filter(metadata => {
                  if (!metadata.options) return true;
                  if (metadata.options.toClassOnly === true && metadata.options.toPlainOnly === true) return true;
                  if (metadata.options.toClassOnly === true) return true;
                  if (metadata.options.toPlainOnly === true) return true;
                  return true;
                });
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ExplicitNestedMapInfersNestedTypeParameter()
    {
        const string source = """
            interface TransformMetadata {
              target: Function;
              propertyName: string;
              options?: { toClassOnly?: boolean; toPlainOnly?: boolean };
            }

            declare function findMetadatas<T extends { target: Function; propertyName: string }>(
              metadatas: Map<Function, Map<string, T[]>>,
              target: Function,
              propertyName: string
            ): T[];

            declare const metadatas: Map<Function, Map<string, TransformMetadata[]>>;
            const result = findMetadatas(metadatas, Object, "value").filter(metadata => {
              if (!metadata.options) return true;
              return metadata.options.toPlainOnly === true;
            });
            const verified: TransformMetadata[] = result;
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NestedGenericRelationsRejectMismatchedInnerArguments()
    {
        const string source = """
            interface Box<T> {
              value: T;
            }

            declare const numberBoxes: Box<Box<number>>;
            const invalidBoxes: Box<Box<string>> = numberBoxes;
            const validBoxes: Box<Box<number>> = numberBoxes;

            declare const nestedNumbers: Map<string, Map<string, number[]>>;
            const invalidMap: Map<string, Map<string, string[]>> = nestedNumbers;
            const validMap: Map<string, Map<string, number[]>> = nestedNumbers;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void NestedMapInferenceRetainsTypeParameterConstraint()
    {
        const string source = """
            declare function takeStrings<T extends string>(
              metadatas: Map<Function, Map<string, T[]>>
            ): T[];

            declare const invalid: Map<Function, Map<string, number[]>>;
            const bad = takeStrings(invalid);

            declare const valid: Map<Function, Map<string, string[]>>;
            const good = takeStrings(valid);
            const verified: string[] = good;

            class Storage {
              invalid = new Map<Function, Map<string, number[]>>();
              valid = new Map<Function, Map<string, string[]>>();

              runInvalid() {
                return takeStrings(this.invalid);
              }

              runValid() {
                return takeStrings(this.valid);
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2345], diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void ClassMapInitializerRetainsNestedArgumentsForNegativeRelations()
    {
        const string source = """
            interface TransformMetadata {
              target: Function;
              propertyName: string;
              options?: { toPlainOnly?: boolean };
            }

            declare function findMetadatas<T extends { target: Function; propertyName: string }>(
              metadatas: Map<Function, Map<string, T[]>>,
              target: Function,
              propertyName: string
            ): T[];

            class Storage {
              private wrongKey = new Map<string, Map<string, TransformMetadata[]>>();
              private wrongValue = new Map<Function, Map<string, TransformMetadata>>();

              checkKey(target: Function, propertyName: string) {
                return findMetadatas(this.wrongKey, target, propertyName);
              }

              checkValue(target: Function, propertyName: string) {
                return findMetadatas(this.wrongValue, target, propertyName);
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2345], diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void WrongNestedMetadataShapeStillFailsItsConstraint()
    {
        const string source = """
            interface TransformMetadata {
              target: Function;
              propertyName: string;
              options?: { toPlainOnly?: boolean };
            }

            interface IncompleteMetadata {
              target: Function;
              options?: { toPlainOnly?: boolean };
            }

            declare function findMetadatas<T extends { target: Function; propertyName: string }>(
              metadatas: Map<Function, Map<string, T[]>>,
              target: Function,
              propertyName: string
            ): T[];

            class Storage {
              metadatas = new Map<Function, Map<string, IncompleteMetadata[]>>();

              find(target: Function, propertyName: string): TransformMetadata[] {
                return findMetadatas(this.metadatas, target, propertyName);
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345], diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2018",
                "lib": ["es2018"],
                "module": "commonjs",
                "moduleResolution": "bundler",
                "strict": false,
                "noEmit": true,
                "skipLibCheck": true,
                "types": []
              },
              "files": ["src/index.ts"]
            }
            """;

        using var project = TemporaryProject.Create(config, ("src/index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose()
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
