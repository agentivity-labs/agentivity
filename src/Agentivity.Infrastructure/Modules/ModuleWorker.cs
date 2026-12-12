using System.Reflection;

namespace Agentivity.Infrastructure.Modules;

/// <summary>
/// A process of its own that a module starts beside the server, from the same program: <c>module-worker &lt;assembly&gt; &lt;type&gt;</c>.
/// Only that assembly is loaded, and its type's <c>static Task&lt;int&gt; RunAsync(string[] args)</c> run, with none of the server
/// (no modules, no executions): what the module needs, it is given in the environment of the process. A module that works apart from the
/// server (the monitoring) keeps its load off the server this way.
/// </summary>
public static class ModuleWorker
{
    public const string Command = "module-worker";

    /// <summary>The arguments that start <paramref name="type"/> as a worker, after the program itself.</summary>
    public static IReadOnlyList<string> ArgumentsFor(Type type) => [Command, type.Assembly.Location, type.FullName!];

    /// <summary>Runs the worker named by the arguments that follow <see cref="Command"/>; returns the code the process ends with.</summary>
    public static async Task<int> RunAsync(string assemblyPath, string typeName, string[] args)
    {
        if (!assemblyPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || !File.Exists(assemblyPath))
        {
            await Console.Error.WriteLineAsync($"No module at {assemblyPath}.").ConfigureAwait(false);
            return 2;
        }

        var type = Assembly.LoadFrom(Path.GetFullPath(assemblyPath)).GetType(typeName, throwOnError: false);
        var run = type?.GetMethod("RunAsync", BindingFlags.Public | BindingFlags.Static, [typeof(string[])]);
        if (run is null || run.ReturnType != typeof(Task<int>))
        {
            await Console.Error.WriteLineAsync($"{typeName} is not a worker (static Task<int> RunAsync(string[])).").ConfigureAwait(false);
            return 2;
        }

        return await ((Task<int>)run.Invoke(null, [args])!).ConfigureAwait(false);
    }
}
