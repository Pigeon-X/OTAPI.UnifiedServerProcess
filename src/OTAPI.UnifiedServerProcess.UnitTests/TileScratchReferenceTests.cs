using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class TileScratchReferenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RepairsClosedMembersAndPreservesOtherTypes(bool hasThreadingReference)
    {
        using var source = ModuleDefinition.CreateModule("Scratch", ModuleKind.Dll);
        var runtime = new AssemblyNameReference("System.Runtime", new Version(9, 0, 0, 0));
        source.AssemblyReferences.Add(runtime);
        if (hasThreadingReference)
            source.AssemblyReferences.Add(new AssemblyNameReference("System.Threading", runtime.Version));

        var tile = new TypeDefinition("Terraria", "TileData", TypeAttributes.Public, source.TypeSystem.Object);
        var boxType = new TypeDefinition("Terraria", "Ref`1", TypeAttributes.Public, source.TypeSystem.Object);
        boxType.GenericParameters.Add(new GenericParameter("T", boxType));
        source.Types.Add(tile);
        source.Types.Add(boxType);
        var box = new GenericInstanceType(boxType);
        box.GenericArguments.Add(tile);
        var localType = new TypeReference("System.Threading", "ThreadLocal`1", source,
            hasThreadingReference ? runtime : source);
        localType.GenericParameters.Add(new GenericParameter("T", localType));
        var local = new GenericInstanceType(localType);
        local.GenericArguments.Add(box);

        var method = new MethodDefinition("Probe", MethodAttributes.Static, source.TypeSystem.Void);
        tile.Methods.Add(method);
        var il = method.Body.GetILProcessor();
        void Record(MemberReference member)
        {
            if (member is MethodReference m) il.Emit(OpCodes.Ldtoken, m);
            else il.Emit(OpCodes.Ldtoken, (FieldReference)member);
            il.Emit(OpCodes.Pop);
        }
        var ctor = new MethodReference(".ctor", source.TypeSystem.Void, box) { HasThis = true };
        ctor.Parameters.Add(new ParameterDefinition(tile));
        var setter = new MethodReference("set_Value", source.TypeSystem.Void, local) { HasThis = true };
        setter.Parameters.Add(new ParameterDefinition(box));
        Record(ctor);
        Record(new FieldReference("Value", tile, box));
        Record(setter);
        Record(new MethodReference("get_Value", box, local) { HasThis = true });
        Record(new FieldReference("Other", tile, box));
        il.Emit(OpCodes.Ret);

        using var original = new MemoryStream();
        source.Write(original);
        original.Position = 0;
        using var written = ModuleDefinition.ReadModule(original);
        _ = written.GetType("Terraria.TileData").Methods[0].Body.Instructions;
        Assert.Equal(5, PatchExecutor.NormalizeSelfScopedFrameworkReferences(written));
        using var output = new MemoryStream();
        written.Write(output);
        output.Position = 0;
        using var fixedModule = ModuleDefinition.ReadModule(output);
        Assert.Equal(0, PatchExecutor.NormalizeSelfScopedFrameworkReferences(fixedModule));
        Assert.Single(fixedModule.AssemblyReferences, r => r.Name == "System.Threading");
        Assert.Equal("System.Threading", fixedModule.GetTypeReferences().Single(t => t.Name == "ThreadLocal`1").Scope.Name);
        var refs = fixedModule.GetMemberReferences().ToDictionary(m => m.Name);
        Assert.Equal("!0", ((MethodReference)refs["set_Value"]).Parameters[0].ParameterType.FullName);
        Assert.Equal("!0", ((MethodReference)refs["get_Value"]).ReturnType.FullName);
        Assert.Equal("T", ((MethodReference)refs[".ctor"]).Parameters[0].ParameterType.FullName);
        Assert.Equal("T", ((FieldReference)refs["Value"]).FieldType.FullName);
        Assert.Equal("Terraria.TileData", ((FieldReference)refs["Other"]).FieldType.FullName);
    }
}
