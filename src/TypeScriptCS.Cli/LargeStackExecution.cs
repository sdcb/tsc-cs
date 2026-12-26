using System.Runtime.ExceptionServices;

namespace TypeScriptCS;

internal static class LargeStackExecution
{
    private const int CompilationStackBytes = 64 * 1024 * 1024;

    public static T Run<T>(Func<T> action)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = action();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            CompilationStackBytes)
        {
            IsBackground = false,
        };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }
}
