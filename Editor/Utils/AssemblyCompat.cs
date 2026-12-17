using System;
using System.Linq;
using System.Reflection;

namespace UnityMcpPro
{
    /// <summary>
    /// Assembly enumeration/loading that works across Unity versions.
    /// Unity 6000.6 moved the editor to its own assembly-load handling: AppDomain.GetAssemblies()
    /// may return unloaded assemblies (UAC0005), Assembly.Location is "" for stream-loaded
    /// assemblies (UAC0007), and Assembly.Load(byte[]) loads into a non-Unity context (UAC0020).
    /// The replacement APIs only exist from 6000.6, so older versions keep the classic calls.
    /// </summary>
    internal static class AssemblyCompat
    {
        public static Assembly[] GetAssemblies()
        {
#if UNITY_6000_6_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies().ToArray();
#else
            return AppDomain.CurrentDomain.GetAssemblies();
#endif
        }

        /// <summary>File path of a loaded assembly, or "" when it has none (dynamic / in-memory).</summary>
        public static string GetPath(Assembly asm)
        {
            if (asm == null || asm.IsDynamic) return "";
#if UNITY_6000_6_OR_NEWER
            return UnityEngine.AssemblyExtension.GetLoadedAssemblyPath(asm) ?? "";
#else
            return asm.Location ?? "";
#endif
        }

        public static Assembly LoadFromBytes(byte[] rawAssembly)
        {
#if UNITY_6000_6_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(rawAssembly);
#else
            return Assembly.Load(rawAssembly);
#endif
        }
    }
}
