using System;
using System.Runtime.InteropServices;
using Godot;
using Godot.Bridge;
using Godot.NativeInterop;

namespace GodotPlugins.Game
{
    /// <summary>
    /// 原生 Godot 入口桥接。完全对齐 DamageMeter 的实现，仅保持命名空间/类名不变。
    /// </summary>
    internal static class Main
    {
        [UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
        private static godot_bool InitializeFromGameProject(
            IntPtr godotDllHandle,
            IntPtr outManagedCallbacks,
            IntPtr unmanagedCallbacks,
            int unmanagedCallbacksSize)
        {
            try
            {
                var resolver = new DllImportResolver(
                    new GodotDllImportResolver(godotDllHandle).OnResolveDllImport);

                NativeLibrary.SetDllImportResolver(typeof(GodotObject).Assembly, resolver);
                NativeFuncs.Initialize(unmanagedCallbacks, unmanagedCallbacksSize);
                ManagedCallbacks.Create(outManagedCallbacks);
                ScriptManagerBridge.LookupScriptsInAssembly(typeof(Main).Assembly);

                return (godot_bool)1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return GodotBoolExtensions.ToGodotBool(false);
            }
        }
    }
}


