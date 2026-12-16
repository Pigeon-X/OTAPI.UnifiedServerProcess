using Mono.Cecil;
using Mono.Cecil.Cil;
using OTAPI.UnifiedServerProcess.Core.Patching.DataModels;
using OTAPI.UnifiedServerProcess.Core.Patching.GeneralPatching;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public sealed class ContextInstantiationOrderPatcherTests
{
    [Fact]
    public void DetermineInstantiationOrder_CyclesDoNotSilentlyDropContexts() {
        using var module = ModuleDefinition.CreateModule("USP.ContextInstantiationCycle", ModuleKind.Dll);
        var rootType = new TypeDefinition("Fixture", "RootContext",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(rootType);

        var first = CreateContextTypeData(module, rootType, "First");
        var second = CreateContextTypeData(module, rootType, "Second");
        var dependencies = new Dictionary<ContextTypeData, ContextTypeData[]> {
            [first] = [second],
            [second] = [first]
        };
        var patcher = new ContextInstantiationOrderPatcher(
            new OTAPI.UnifiedServerProcess.Loggers.Implements.DefaultLogger(0),
            null!, null!);

        var exception = Assert.Throws<InvalidOperationException>(
            () => patcher.DetermineInstantiationOrder(dependencies));

        Assert.Contains("Fixture.FirstSystemContext", exception.Message);
        Assert.Contains("Fixture.SecondSystemContext", exception.Message);
        Assert.Contains("->", exception.Message);
    }

    [Fact]
    public void DetermineInstantiationOrder_IgnoresSelfDependency() {
        using var module = ModuleDefinition.CreateModule("USP.ContextInstantiationSelfDependency", ModuleKind.Dll);
        var rootType = new TypeDefinition("Fixture", "RootContext",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(rootType);

        var context = CreateContextTypeData(module, rootType, "SelfReferencing");
        var dependencies = new Dictionary<ContextTypeData, ContextTypeData[]> {
            [context] = [context]
        };
        var patcher = new ContextInstantiationOrderPatcher(
            new OTAPI.UnifiedServerProcess.Loggers.Implements.DefaultLogger(0),
            null!, null!);

        var order = patcher.DetermineInstantiationOrder(dependencies);

        Assert.Single(order);
        Assert.Same(context, order[0]);
    }

    [Fact]
    public void DirectConstructorCalls_AreAvailableForDependencyTraversal() {
        using var module = ModuleDefinition.CreateModule("USP.ContextConstructorTraversal", ModuleKind.Dll);
        var dependencyType = new TypeDefinition("Fixture", "Dependency",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var dependencyConstructor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        dependencyType.Methods.Add(dependencyConstructor);
        dependencyConstructor.Body = new MethodBody(dependencyConstructor);
        dependencyConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        dependencyConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Call,
            module.ImportReference(typeof(object).GetConstructor(Type.EmptyTypes)!)));
        dependencyConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        var ownerType = new TypeDefinition("Fixture", "Owner",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var ownerConstructor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        ownerType.Methods.Add(ownerConstructor);
        ownerConstructor.Body = new MethodBody(ownerConstructor);
        ownerConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        ownerConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Call,
            module.ImportReference(typeof(object).GetConstructor(Type.EmptyTypes)!)));
        ownerConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, dependencyConstructor));
        ownerConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        ownerConstructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        module.Types.Add(dependencyType);
        module.Types.Add(ownerType);

        var constructors = ContextInstantiationOrderPatcher.FindDirectConstructors(ownerConstructor.Body);

        Assert.Contains(dependencyConstructor, constructors);
    }

    [Fact]
    public void BuildContextReferenceLookup_IndexesConvertedContextTypeName() {
        using var module = ModuleDefinition.CreateModule("USP.ContextInstantiationOrder", ModuleKind.Dll);
        var rootType = new TypeDefinition("UnifiedServerProcess", "RootContext",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var originalType = new TypeDefinition("Terraria", "SoundID",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var convertedType = new TypeDefinition("Terraria", "SoundIDSystemContext",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var rootField = new FieldDefinition("root", FieldAttributes.Public, rootType);
        convertedType.Fields.Add(rootField);

        var constructor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        convertedType.Methods.Add(constructor);
        constructor.Body = new MethodBody(constructor);
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Call,
            module.ImportReference(typeof(object).GetConstructor(Type.EmptyTypes)!)));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Stfld, rootField));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        var nestedField = new FieldDefinition("SoundID", FieldAttributes.Public, convertedType);
        rootType.Fields.Add(nestedField);
        module.Types.Add(rootType);
        module.Types.Add(originalType);
        module.Types.Add(convertedType);

        var data = ContextTypeData.Predefine(originalType, convertedType, [nestedField]);
        var contexts = new Dictionary<string, ContextTypeData> { [originalType.FullName] = data };

        var lookup = ContextInstantiationOrderPatcher.BuildContextReferenceLookup(contexts);

        Assert.Same(data, lookup[convertedType.FullName]);
    }

    private static ContextTypeData CreateContextTypeData(
        ModuleDefinition module,
        TypeDefinition rootType,
        string name) {
        var originalType = new TypeDefinition("Fixture", name,
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var convertedType = new TypeDefinition("Fixture", $"{name}SystemContext",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var rootField = new FieldDefinition("root", FieldAttributes.Public, rootType);
        convertedType.Fields.Add(rootField);

        var constructor = new MethodDefinition(".ctor",
            MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            module.TypeSystem.Void);
        constructor.Parameters.Add(new ParameterDefinition("root", ParameterAttributes.None, rootType));
        convertedType.Methods.Add(constructor);
        constructor.Body = new MethodBody(constructor);
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Call,
            module.ImportReference(typeof(object).GetConstructor(Type.EmptyTypes)!)));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Stfld, rootField));
        constructor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        var rootContextField = new FieldDefinition(name, FieldAttributes.Public, convertedType);
        rootType.Fields.Add(rootContextField);
        module.Types.Add(originalType);
        module.Types.Add(convertedType);

        return ContextTypeData.Predefine(originalType, convertedType, [rootContextField]);
    }
}
