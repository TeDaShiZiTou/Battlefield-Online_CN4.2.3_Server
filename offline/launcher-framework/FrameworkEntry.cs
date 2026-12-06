using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace BfoOffline;

// Register before the application entrypoint is JIT compiled; dependencies are
// small managed libraries embedded in this EXE, not a copied CLR/runtime.
internal static class FrameworkEntry
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return Run(args);
    }
    private static Assembly? Resolve(object sender, ResolveEventArgs args)
    {
        string? name = new AssemblyName(args.Name).Name;
        if (name == null || name.EndsWith(".resources", StringComparison.Ordinal)) return null;
        using var resource = typeof(FrameworkEntry).Assembly.GetManifestResourceStream("Dependency." + name + ".dll");
        if (resource == null) return null;
        using var compressed = new GZipStream(resource, CompressionMode.Decompress);
        using var memory = new MemoryStream(); compressed.CopyTo(memory);
        return Assembly.Load(memory.ToArray());
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args) => Program.Main(args);
}
