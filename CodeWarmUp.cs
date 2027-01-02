using System.Reflection;
using System.Runtime.CompilerServices;

namespace Noumenon;

// .NET compiles a plugin's method the first time it is called, on the thread that calls it. Opening a tab for the
// first time needs hundreds of them at once, so compile the window's methods in the background after loading.
// Compiling doesn't run anything, so this never touches the game, Dalamud services, history or ImGui.
internal sealed class CodeWarmUp : IDisposable
{
    private volatile bool stopped;

    private readonly Thread worker;

    internal CodeWarmUp()
    {
        worker = new Thread(CompileMethods)
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Noumenon code warm-up"
        };
        worker.Start();
    }

    private void CompileMethods()
    {
        // Optional dependencies can disappear during a reload. Never let a reflection
        // failure escape a background thread and terminate the host.
        try { PrepareWindow(); }
        catch (Exception) { }
    }

    private void PrepareWindow()
    {
        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var type in typeof(MainWindow).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Prepend(typeof(MainWindow)))
        {
            if (type.ContainsGenericParameters) continue;
            foreach (var method in type.GetMethods(declared).Concat<MethodBase>(type.GetConstructors(declared)))
            {
                if (stopped) return;
                if (method.IsAbstract || method.ContainsGenericParameters) continue;
                try { RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                catch { } // It is compiled when first called instead, as before.
            }
        }
    }

    public void Dispose() => stopped = true;
}
