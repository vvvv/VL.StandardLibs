using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Stride.Core.CodeEditorSupport;
using Stride.Core.CodeEditorSupport.VisualStudio;

namespace VL.Stride.Core
{
    /// <summary>
    /// Stride.Core.Design's <see cref="VisualStudioVersions"/> asks Visual Studio's setup COM object which versions are
    /// installed, for the module initializer of Stride.Assets (it registers the Android and iOS solution platforms). Where the
    /// COM activation is refused (an AppContainer sandbox, a locked-down account) that throws an UnauthorizedAccessException,
    /// which Stride does not catch: Stride.Assets fails to initialize and every Stride node fails with a TypeInitializationException.
    /// Before Stride.Assets is touched, this replaces the Lazy that holds the answer with one that answers "no Visual Studio" then.
    /// Remove it once the Stride vvvv uses catches the failure in VisualStudioVersions.BuildIDEInfos itself.
    /// </summary>
    static class VisualStudioQueryGuard
    {
        [ModuleInitializer]
        internal static void Install()
        {
            if (!OperatingSystem.IsWindows())
                return;

            var type = typeof(VisualStudioVersions);
            var field = type.GetField("IDEInfos", BindingFlags.NonPublic | BindingFlags.Static);
            var build = type.GetMethod("BuildIDEInfos", BindingFlags.NonPublic | BindingFlags.Static, Type.EmptyTypes);
            if (field is null || field.FieldType != typeof(Lazy<List<IDEInfo>>) || build is null || build.ReturnType != typeof(List<IDEInfo>))
                return; // Stride changed: nothing to guard

            var guarded = new Lazy<List<IDEInfo>>(() =>
            {
                try
                {
                    return (List<IDEInfo>)build.Invoke(null, null)!;
                }
                catch (TargetInvocationException)
                {
                    return new List<IDEInfo>();
                }
            });

            // The field is static readonly, which FieldInfo.SetValue refuses to change on .NET; a store in IL may.
            var store = new DynamicMethod("SetIDEInfos", null, [field.FieldType], type, skipVisibility: true);
            var il = store.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Stsfld, field);
            il.Emit(OpCodes.Ret);
            store.Invoke(null, [guarded]);
        }
    }
}
