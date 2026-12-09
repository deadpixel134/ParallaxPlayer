using System.Reflection;
using System.Runtime.Loader;

namespace ParallaxPlayer;

internal static class ComfortPlugin
{
    // An integration assembly can P/Invoke its pinned native C ABI. Load
    // only the explicit local argument, using the host's contract identity.
    public static IPlayerComfort? Load(string? path,Action<string,object> log,bool trace=false)
    {
        try
        {
            if(path==null)
            {
                var native=new NativeComfort(trace?log:null);
                log("comfort-available",new{type="D3D11 whole-eye convergence",library="parallax_comfort.dll"});
                return native;
            }
            var assembly=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
            var type=assembly.GetExportedTypes().Single(t=>!t.IsAbstract && typeof(IComfortEstimator).IsAssignableFrom(t));
            var estimator=(IComfortEstimator)Activator.CreateInstance(type)!;
            log("comfort-available",new{type=type.FullName});
            return new ComfortPipeline(estimator);
        }
        catch(Exception e) when(e is IOException or BadImageFormatException or TypeLoadException or
            ReflectionTypeLoadException or InvalidOperationException or MissingMethodException or TargetInvocationException
            or ArgumentException or InvalidCastException or DllNotFoundException or EntryPointNotFoundException
            or System.Runtime.InteropServices.COMException or OutOfMemoryException or NotImplementedException or NotSupportedException)
        {
            log("comfort-unavailable",new{error=e.GetBaseException().Message});
            return null;
        }
    }
}
