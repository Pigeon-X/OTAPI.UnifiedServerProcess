using Mono.Cecil;
using System.Linq;

namespace OTAPI.UnifiedServerProcess;

internal static class TileScratchReferences
{
    internal static AssemblyNameReference ThreadingScope(ModuleDefinition module)
    {
        var scope = module.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Threading");
        if (scope is not null) return scope;
        // System.Threading and System.Runtime use the same .NET reference assembly key.
        var runtime = module.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Runtime");
        scope = new AssemblyNameReference("System.Threading", runtime?.Version ?? new System.Version(9, 0, 0, 0))
        {
            PublicKeyToken = runtime?.PublicKeyToken ?? new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }
        };
        module.AssemblyReferences.Add(scope);
        return scope;
    }

    // ECMA-335 member signatures refer to !0 even on a closed TypeSpec.
    // Emitting TileData in the signature makes the CLR look for a different
    // constructor, value accessor or field when either scratch getter is JITed.
    internal static int Normalize(ModuleDefinition module)
    {
        int changed = 0;
        foreach (var type in module.GetTypeReferences())
        {
            if (type.FullName == "System.Threading.ThreadLocal`1" && type.Scope.Name == "System.Runtime")
            {
                type.Scope = ThreadingScope(module);
                changed++;
            }
        }
        foreach (var member in module.GetMemberReferences())
        {
            if (member.DeclaringType is not GenericInstanceType owner ||
                owner.GenericArguments.Count != 1 || owner.ElementType.GenericParameters.Count != 1)
                continue;
            bool box = owner.FullName == "Terraria.Ref`1<Terraria.TileData>";
            bool local = owner.FullName == "System.Threading.ThreadLocal`1<Terraria.Ref`1<Terraria.TileData>>";
            if (!box && !local) continue;
            var formal = owner.ElementType.GenericParameters[0];
            var actual = owner.GenericArguments[0].FullName;
            if (box && member is FieldReference { Name: "Value" } field && field.FieldType.FullName == actual)
            {
                field.FieldType = formal;
                changed++;
            }
            if (member is not MethodReference method) continue;
            if (method.Name == (box ? ".ctor" : "set_Value") && method.Parameters.Count == 1 &&
                method.Parameters[0].ParameterType.FullName == actual)
            {
                method.Parameters[0].ParameterType = formal;
                changed++;
            }
            if (local && method.Name == "get_Value" && method.Parameters.Count == 0 &&
                method.ReturnType.FullName == actual)
            {
                method.ReturnType = formal;
                changed++;
            }
        }
        return changed;
    }
}
