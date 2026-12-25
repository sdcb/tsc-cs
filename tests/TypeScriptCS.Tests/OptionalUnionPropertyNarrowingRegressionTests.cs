namespace TypeScriptCS.Tests;

public sealed class OptionalUnionPropertyNarrowingRegressionTests
{
    [Fact]
    public void TypeofOptionalPropertyNarrowsContextualConditional()
    {
        const string source = """
            namespace errorUtil {
              export type ErrMessage = string | { message?: string | undefined };
              export const errToObj = (message?: ErrMessage): { message?: string | undefined } =>
                typeof message === "string" ? { message } : message || {};
            }

            type Check =
              | { kind: "min"; message?: string | undefined }
              | { kind: "datetime"; precision: number | null; offset: boolean; local: boolean; message?: string | undefined }
              | { kind: "time"; precision: number | null; message?: string | undefined };

            class Schema {
              add(check: Check) { return check; }

              datetime(options?: string | {
                message?: string | undefined;
                precision?: number | null;
                offset?: boolean;
                local?: boolean;
              }) {
                if (typeof options === "string") {
                  return this.add({ kind: "datetime", precision: null, offset: false, local: false, message: options });
                }
                return this.add({
                  kind: "datetime",
                  precision: typeof options?.precision === "undefined" ? null : options?.precision,
                  offset: options?.offset ?? false,
                  local: options?.local ?? false,
                  ...errorUtil.errToObj(options?.message),
                });
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(
            source,
            target: "es2022",
            strict: true,
            exactOptionalPropertyTypes: true));
    }
}
