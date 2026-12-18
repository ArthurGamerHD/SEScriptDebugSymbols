using System.Reflection;
using HarmonyLib;
using VRage.Plugins;
using VRage.Utils;

namespace ScriptDebugSymbols
{
    /// <summary>
    /// Turns mod and in-game script compilation into a real debug build: Debug optimization level,
    /// portable PDB with the compiled source embedded, and the PDB actually handed to Assembly.Load.
    /// with Optional remap for MDK usage.
    /// </summary>
    public class Plugin : IPlugin
    {
        public const string Name = "ScriptDebugSymbols";

        public void Init(object gameInstance)
        {
            new Harmony(Name).PatchAll(Assembly.GetExecutingAssembly());
        }

        public void Update() { }

        public void Dispose() { }

        internal static void Log(string message) => MyLog.Default.WriteLine($"[{Name}] {message}");
    }
}
