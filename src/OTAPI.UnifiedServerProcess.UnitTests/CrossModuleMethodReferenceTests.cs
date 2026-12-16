using Mono.Cecil;
using Mono.Cecil.Cil;
using ModFramework;
using OTAPI.UnifiedServerProcess;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class CrossModuleMethodReferenceTests
{
    [Fact]
    public void UsesValidatedLocalRuntimeDirectoryWhenConfigured() {
        string directory = Path.Combine(Path.GetTempPath(), $"usp-runtime-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try {
            File.WriteAllBytes(Path.Combine(directory, "System.Private.CoreLib.dll"), []);
            File.WriteAllBytes(Path.Combine(directory, "System.Runtime.dll"), []);

            var resolver = PatchExecutor.CreateCoreLibFrameworkResolver(directory, new ThrowingFrameworkResolver());

            Assert.Equal(Path.GetFullPath(directory), resolver.FindFramework());
        }
        finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RejectsMissingConfiguredRuntimeDirectory() {
        string directory = Path.Combine(Path.GetTempPath(), $"usp-runtime-missing-{Guid.NewGuid():N}");

        var resolver = PatchExecutor.CreateCoreLibFrameworkResolver(directory, new ThrowingFrameworkResolver());

        var error = Assert.Throws<DirectoryNotFoundException>(() => resolver.FindFramework());
        Assert.Contains("OTAPI_USP_CORELIB_DIR", error.Message);
    }

    [Theory]
    [InlineData("System.Private.CoreLib.dll")]
    [InlineData("System.Runtime.dll")]
    public void RejectsConfiguredDirectoryMissingRequiredRuntimeAssembly(string missingAssembly) {
        string directory = Path.Combine(Path.GetTempPath(), $"usp-runtime-incomplete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try {
            foreach (string assembly in new[] { "System.Private.CoreLib.dll", "System.Runtime.dll" }) {
                if (assembly != missingAssembly) {
                    File.WriteAllBytes(Path.Combine(directory, assembly), []);
                }
            }

            var resolver = PatchExecutor.CreateCoreLibFrameworkResolver(directory, new ThrowingFrameworkResolver());

            var error = Assert.Throws<FileNotFoundException>(() => resolver.FindFramework());
            Assert.Contains(missingAssembly, error.Message);
            Assert.Contains("OTAPI_USP_CORELIB_DIR", error.Message);
        }
        finally {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DelegatesToOriginalResolverWhenDirectoryIsNotConfigured() {
        var fallback = new FixedFrameworkResolver("default-framework-path");

        var resolver = PatchExecutor.CreateCoreLibFrameworkResolver(null, fallback);

        Assert.Equal("default-framework-path", resolver.FindFramework());
        Assert.Equal(1, fallback.Calls);
    }

    private sealed class FixedFrameworkResolver(string path) : IFrameworkResolver
    {
        public int Calls { get; private set; }

        public string FindFramework() {
            Calls++;
            return path;
        }
    }

    private sealed class ThrowingFrameworkResolver : IFrameworkResolver
    {
        public string FindFramework() => throw new InvalidOperationException("Default resolver must not be used.");
    }

    [Fact]
    public void SubstitutesForeignTypeParameterFromClosedDeclaringTypeContext() {
        using var source = ModuleDefinition.CreateModule("CSharpScript_SocketMod.exe", ModuleKind.Dll);
        var sourcePool = new TypeDefinition("System.Buffers", "ArrayPool`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        var sourceParameter = new GenericParameter("T", sourcePool);
        sourcePool.GenericParameters.Add(sourceParameter);
        source.Types.Add(sourcePool);

        using var target = ModuleDefinition.CreateModule("OTAPI", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);
        var importedPool = target.ImportReference(sourcePool);
        var closedPool = new GenericInstanceType(importedPool);
        closedPool.GenericArguments.Add(target.TypeSystem.Byte);
        Assert.Equal(sourcePool.FullName, importedPool.FullName);
        Assert.Equal(source.Assembly.Name.Name, importedPool.Scope.Name);
        Assert.Equal(GenericParameterType.Type, sourceParameter.Type);
        var rent = new MethodReference("Rent", new ArrayType(sourceParameter), closedPool) {
            HasThis = true
        };
        rent.Parameters.Add(new ParameterDefinition(target.TypeSystem.Int32));
        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        host.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, rent));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalized = Assert.IsType<MethodReference>(caller.Body.Instructions[2].Operand);
        var returnArray = Assert.IsType<ArrayType>(normalized.ReturnType);
        Assert.Same(target.TypeSystem.Byte, returnArray.ElementType);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RebindsForeignTypeParameterToOpenDeclaringTypeContext() {
        using var source = ModuleDefinition.CreateModule("CSharpScript_SocketMod.exe", ModuleKind.Dll);
        var sourcePool = new TypeDefinition("System.Buffers", "ArrayPool`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        var sourceParameter = new GenericParameter("T", sourcePool);
        sourcePool.GenericParameters.Add(sourceParameter);
        source.Types.Add(sourcePool);

        using var target = ModuleDefinition.CreateModule("OTAPI", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);
        var importedPool = target.ImportReference(sourcePool);
        Assert.Equal(sourcePool.FullName, importedPool.FullName);
        Assert.Equal(source.Assembly.Name.Name, importedPool.Scope.Name);
        Assert.Equal(GenericParameterType.Type, sourceParameter.Type);
        var rent = new MethodReference("Rent", new ArrayType(sourceParameter), importedPool) {
            HasThis = true
        };
        rent.Parameters.Add(new ParameterDefinition(target.TypeSystem.Int32));
        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        host.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, rent));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalized = Assert.IsType<MethodReference>(caller.Body.Instructions[2].Operand);
        var returnArray = Assert.IsType<ArrayType>(normalized.ReturnType);
        Assert.Same(importedPool.GenericParameters[0], returnArray.ElementType);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RebindsScriptOwnedArrayPoolParameterToRuntimeScopedOpenDeclaringType() {
        using var source = ModuleDefinition.CreateModule("CSharpScript_SocketMod.exe", ModuleKind.Dll);
        var sourcePool = new TypeDefinition("System.Buffers", "ArrayPool`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        var sourceParameter = new GenericParameter("T", sourcePool);
        sourcePool.GenericParameters.Add(sourceParameter);
        source.Types.Add(sourcePool);

        using var target = ModuleDefinition.CreateModule("OTAPI", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);

        var systemBuffers = new AssemblyNameReference("System.Buffers", new Version(9, 0, 0, 0));
        target.AssemblyReferences.Add(systemBuffers);
        var runtimePool = new TypeReference("System.Buffers", "ArrayPool`1", target, systemBuffers);
        runtimePool.GenericParameters.Add(new GenericParameter("T", runtimePool));
        var rent = new MethodReference("Rent", new ArrayType(sourceParameter), runtimePool) {
            HasThis = true,
        };
        rent.Parameters.Add(new ParameterDefinition(target.TypeSystem.Int32));

        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        host.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_1));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, rent));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        Assert.Same(source, sourceParameter.Module);
        Assert.Equal("System.Buffers.ArrayPool`1", sourceParameter.Owner.ToString());
        Assert.Same(target, rent.Module);

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalized = Assert.IsType<MethodReference>(caller.Body.Instructions[2].Operand);
        var returnArray = Assert.IsType<ArrayType>(normalized.ReturnType);
        var openDeclaringType = Assert.IsType<TypeReference>(normalized.DeclaringType);
        Assert.Same(openDeclaringType.GenericParameters[0], returnArray.ElementType);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RebindsScriptOwnedReadOnlyArrayParameterToTargetAssemblyType() {
        using var source = ModuleDefinition.CreateModule("CSharpScript_TileProviderMod.exe", ModuleKind.Dll);
        var sourceArray = new TypeDefinition("System.Runtime.CompilerServices", "<>z__ReadOnlyArray`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        var sourceParameter = new GenericParameter("T", sourceArray);
        sourceArray.GenericParameters.Add(sourceParameter);
        source.Types.Add(sourceArray);

        using var target = ModuleDefinition.CreateModule("OTAPI", ModuleKind.Dll);
        var targetArray = new TypeDefinition("System.Runtime.CompilerServices", "<>z__ReadOnlyArray`1",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        var targetParameter = new GenericParameter("T", targetArray);
        targetArray.GenericParameters.Add(targetParameter);
        target.Types.Add(targetArray);

        var use = new MethodReference("GetEnumerator", target.TypeSystem.Void, targetArray) {
            HasThis = true,
        };
        use.Parameters.Add(new ParameterDefinition(new ArrayType(sourceParameter)));
        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        targetArray.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Call, use));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        Assert.Same(source, sourceParameter.Module);
        Assert.Same(target, use.Module);
        Assert.Same(target, targetArray.Module);

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalized = Assert.IsType<MethodReference>(caller.Body.Instructions[1].Operand);
        var parameterArray = Assert.IsType<ArrayType>(normalized.Parameters[0].ParameterType);
        Assert.Same(targetParameter, parameterArray.ElementType);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RebindsScriptOwnedFieldTypeParameterUsingImportedDeclaringType() {
        using var source = ModuleDefinition.CreateModule("CSharpScript_TileProviderMod.exe", ModuleKind.Dll);
        var sourceArray = new TypeDefinition("System.Runtime.CompilerServices", "<>z__ReadOnlyArray`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        var sourceParameter = new GenericParameter("T", sourceArray);
        sourceArray.GenericParameters.Add(sourceParameter);
        source.Types.Add(sourceArray);

        using var target = ModuleDefinition.CreateModule("OTAPI", ModuleKind.Dll);
        var targetArray = new TypeDefinition("System.Runtime.CompilerServices", "<>z__ReadOnlyArray`1",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        var targetParameter = new GenericParameter("T", targetArray);
        targetArray.GenericParameters.Add(targetParameter);
        target.Types.Add(targetArray);

        var fieldReference = new FieldReference("items", new ArrayType(sourceParameter), targetArray);
        var caller = new MethodDefinition("ReadField",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        targetArray.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldfld, fieldReference));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        Assert.Same(target, fieldReference.Module);
        Assert.Same(target, fieldReference.DeclaringType.Module);
        Assert.Same(source, sourceParameter.Module);

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalized = Assert.IsType<FieldReference>(caller.Body.Instructions[1].Operand);
        var fieldArray = Assert.IsType<ArrayType>(normalized.FieldType);
        Assert.Same(targetParameter, fieldArray.ElementType);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void ImportsExternalGenericInstanceWithoutLosingLocalMethodParameterContext() {
        using var source = ModuleDefinition.CreateModule("GenericSource", ModuleKind.Dll);
        var externalType = new TypeDefinition("Spec", "ExternalBox`1",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        externalType.GenericParameters.Add(new GenericParameter("T", externalType));
        source.Types.Add(externalType);

        using var target = ModuleDefinition.CreateModule("GenericTarget", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);
        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        var localParameter = new GenericParameter("T", caller);
        caller.GenericParameters.Add(localParameter);
        host.Methods.Add(caller);

        var externalInstance = new GenericInstanceType(externalType);
        externalInstance.GenericArguments.Add(localParameter);
        var methodReference = new MethodReference("Accept", target.TypeSystem.Void, host) {
            HasThis = false
        };
        methodReference.Parameters.Add(new ParameterDefinition(externalInstance));
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Call, methodReference));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        PatchExecutor.ImportCrossModuleReferences(target);

        var normalizedReference = Assert.IsType<MethodReference>(caller.Body.Instructions[1].Operand);
        var normalizedInstance = Assert.IsType<GenericInstanceType>(normalizedReference.Parameters[0].ParameterType);
        Assert.Same(target, normalizedInstance.ElementType.Module);
        Assert.Same(localParameter, normalizedInstance.GenericArguments[0]);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void ImportsNestedSourceTypesFromTargetModuleMethodReferenceSignature() {
        using var source = ModuleDefinition.CreateModule("SourceSignature", ModuleKind.Dll);
        var sourceType = new TypeDefinition("Spec", "SourceType",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        source.Types.Add(sourceType);

        using var target = ModuleDefinition.CreateModule("TargetSignature", ModuleKind.Dll);
        var listType = new TypeDefinition("System.Collections.Generic", "List`1",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        var genericParameter = new GenericParameter("T", listType);
        listType.GenericParameters.Add(genericParameter);
        target.Types.Add(listType);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);

        var listOfSourceType = new GenericInstanceType(listType);
        listOfSourceType.GenericArguments.Add(sourceType);
        var methodReference = new MethodReference("Accept", target.TypeSystem.Void, host) {
            HasThis = false
        };
        methodReference.Parameters.Add(new ParameterDefinition(listOfSourceType));
        Assert.Same(target, methodReference.Module);
        Assert.Same(source, ((GenericInstanceType)methodReference.Parameters[0].ParameterType).GenericArguments[0].Module);

        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        host.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Call, methodReference));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        PatchExecutor.ImportCrossModuleReferences(target);

        using var output = new MemoryStream();
        target.Write(output);
        var normalizedReference = Assert.IsType<MethodReference>(caller.Body.Instructions[1].Operand);
        var normalizedArgument = Assert.IsType<GenericInstanceType>(normalizedReference.Parameters[0].ParameterType);
        Assert.Same(target, normalizedArgument.GenericArguments[0].Module);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RoundTripsForeignTileInLocalMethodAndFieldSignatures() {
        using var source = ModuleDefinition.CreateModule("TileSource", ModuleKind.Dll);
        var tile = new TypeDefinition("Terraria", "ITile",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        source.Types.Add(tile);
        using var target = ModuleDefinition.CreateModule("TileTarget", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host", TypeAttributes.Public, target.TypeSystem.Object);
        target.Types.Add(host);
        var caller = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static,
            target.TypeSystem.Void);
        host.Methods.Add(caller);
        var method = new MethodReference("GetTile", tile, host);
        var array = new GenericInstanceType(target.ImportReference(typeof(List<>)));
        array.GenericArguments.Add(tile);
        var field = new FieldReference("Tiles", new ArrayType(array), host);
        Assert.Same(target, method.Module);
        Assert.Same(target, field.Module);
        var il = caller.Body.GetILProcessor();
        il.Emit(OpCodes.Call, method);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldsfld, field);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);

        PatchExecutor.ImportCrossModuleReferences(target);
        Assert.Equal(0, PatchExecutor.ImportCrossModuleReferences(target));
        using var output = new MemoryStream();
        target.Write(output);
        output.Position = 0;
        using var read = ModuleDefinition.ReadModule(output);
        var body = read.GetType("Spec.Host").Methods.Single().Body.Instructions;
        var returnType = Assert.IsType<MethodReference>(body[0].Operand).ReturnType;
        var fieldType = Assert.IsType<FieldReference>(body[2].Operand).FieldType;
        var list = Assert.IsType<GenericInstanceType>(Assert.IsType<ArrayType>(fieldType).ElementType);
        foreach (var type in new[] { returnType, list.GenericArguments.Single() }) {
            Assert.Same(read, type.Module);
            Assert.Equal("Terraria.ITile", type.FullName);
            Assert.Equal(source.Assembly.Name.Name, type.Scope.Name);
        }
    }

    [Fact]
    public void ReplacesRemovedTileFromNestedMethodAndFieldSignatures() {
        using var target = ModuleDefinition.CreateModule("TileReplacement", ModuleKind.Dll);
        var collection = new TypeDefinition("ModFramework", "ICollection`1",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        collection.GenericParameters.Add(new GenericParameter("T", collection));
        target.Types.Add(collection);
        var oldTile = new TypeDefinition("Terraria", "ITile",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        target.Types.Add(oldTile);
        var newTile = new TypeDefinition("Terraria", "TileData",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(newTile);
        var host = new TypeDefinition("Terraria.WorldBuilding", "GenBase",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);

        var collectionOfOldTile = new GenericInstanceType(collection);
        collectionOfOldTile.GenericArguments.Add(oldTile);
        var getter = new MethodReference("get__tiles", collectionOfOldTile, host);
        var fieldCollectionOfOldTile = new GenericInstanceType(collection);
        fieldCollectionOfOldTile.GenericArguments.Add(oldTile);
        var field = new FieldReference("tiles", fieldCollectionOfOldTile, host);
        var caller = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static,
            target.TypeSystem.Void);
        host.Methods.Add(caller);
        var il = caller.Body.GetILProcessor();
        il.Emit(OpCodes.Call, getter);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldsfld, field);
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ret);

        int replaced = PatchExecutor.ReplaceTypeReferences(target, oldTile, newTile);
        target.Types.Remove(oldTile);

        Assert.Equal(2, replaced);
        using var output = new MemoryStream();
        target.Write(output);
        output.Position = 0;
        using var read = ModuleDefinition.ReadModule(output);
        var instructions = read.GetType("Terraria.WorldBuilding.GenBase").Methods.Single().Body.Instructions;
        var methodType = Assert.IsType<GenericInstanceType>(
            Assert.IsType<MethodReference>(instructions[0].Operand).ReturnType);
        var fieldType = Assert.IsType<GenericInstanceType>(
            Assert.IsType<FieldReference>(instructions[2].Operand).FieldType);
        Assert.Equal("Terraria.TileData", methodType.GenericArguments.Single().FullName);
        Assert.Equal("Terraria.TileData", fieldType.GenericArguments.Single().FullName);
    }

    [Fact]
    public void ReplacesRemovedTileFromFunctionPointerAndCallSiteSignatures() {
        using var target = ModuleDefinition.CreateModule("TileIndirectSignatures", ModuleKind.Dll);
        var oldTile = new TypeDefinition("Terraria", "ITile",
            TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        target.Types.Add(oldTile);
        var newTile = new TypeDefinition("Terraria", "TileData",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(newTile);
        var host = new TypeDefinition("Spec", "Host", TypeAttributes.Public | TypeAttributes.Class,
            target.TypeSystem.Object);
        target.Types.Add(host);
        var caller = new MethodDefinition("Call", MethodAttributes.Public | MethodAttributes.Static,
            target.TypeSystem.Void);
        host.Methods.Add(caller);
        var functionPointer = new FunctionPointerType { ReturnType = oldTile };
        functionPointer.Parameters.Add(new ParameterDefinition(oldTile));
        caller.Parameters.Add(new ParameterDefinition(functionPointer));
        var callSite = new CallSite(target.TypeSystem.Void);
        callSite.Parameters.Add(new ParameterDefinition(oldTile));
        caller.Body.GetILProcessor().Emit(OpCodes.Calli, callSite);
        caller.Body.GetILProcessor().Emit(OpCodes.Pop);
        caller.Body.GetILProcessor().Emit(OpCodes.Ret);

        int replaced = PatchExecutor.ReplaceTypeReferences(target, oldTile, newTile);
        target.Types.Remove(oldTile);

        Assert.Equal(3, replaced);
        Assert.Equal("Terraria.TileData", Assert.IsType<FunctionPointerType>(caller.Parameters[0].ParameterType)
            .ReturnType.FullName);
        Assert.Equal("Terraria.TileData", Assert.IsType<FunctionPointerType>(caller.Parameters[0].ParameterType)
            .Parameters.Single().ParameterType.FullName);
        Assert.Equal("Terraria.TileData", Assert.IsType<CallSite>(caller.Body.Instructions[0].Operand)
            .Parameters.Single().ParameterType.FullName);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void ImportsMethodReferencesFromAnotherModuleBeforeWrite() {
        using var source = ModuleDefinition.CreateModule("Source", ModuleKind.Dll);
        var rootContext = new TypeDefinition("UnifiedServerProcess", "RootContext",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        source.Types.Add(rootContext);
        var objectType = new TypeDefinition("System", "Object",
            TypeAttributes.Public | TypeAttributes.Class, source.TypeSystem.Object);
        source.Types.Add(objectType);
        var sourceMethod = new MethodDefinition("ToString",
            MethodAttributes.Public | MethodAttributes.HideBySig, source.TypeSystem.String);
        sourceMethod.Parameters.Add(new ParameterDefinition(rootContext));
        objectType.Methods.Add(sourceMethod);
        sourceMethod.Body = new MethodBody(sourceMethod);
        sourceMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, ""));
        sourceMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        using var target = ModuleDefinition.CreateModule("Target", ModuleKind.Dll);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, target.TypeSystem.Object);
        target.Types.Add(host);
        var caller = new MethodDefinition("Call",
            MethodAttributes.Public | MethodAttributes.Static, target.TypeSystem.Void);
        host.Methods.Add(caller);
        caller.Body = new MethodBody(caller);
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Call, sourceMethod));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ldtoken, rootContext));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Pop));
        caller.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        int imported = PatchExecutor.ImportCrossModuleReferences(target);

        Assert.Equal(2, imported);
        var methodReference = Assert.IsType<MethodReference>(caller.Body.Instructions[2].Operand);
        Assert.Same(target, methodReference.Module);
        var typeReference = Assert.IsType<TypeReference>(caller.Body.Instructions[4].Operand);
        Assert.Same(target, typeReference.Module);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RepairsFrameworkTypeReferencesScopedToTheCurrentModule() {
        using var target = ModuleDefinition.CreateModule("Target", ModuleKind.Dll);
        var invalidFrameworkType = new TypeReference("System", "Object", target, target);
        var host = new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, invalidFrameworkType);
        target.Types.Add(host);

        int imported = PatchExecutor.ImportCrossModuleReferences(target);

        Assert.Equal(target.TypeSystem.CoreLibrary, invalidFrameworkType.Scope);
        Assert.Equal(1, imported);
        using var output = new MemoryStream();
        target.Write(output);
        Assert.NotEmpty(output.ToArray());
    }

    [Fact]
    public void RepairsFrameworkTypeReferencesAfterModuleWrite() {
        using var source = ModuleDefinition.CreateModule("Source", ModuleKind.Dll);
        var invalidFrameworkType = new TypeReference("System", "Object", source, source);
        source.Types.Add(new TypeDefinition("Spec", "Host",
            TypeAttributes.Public | TypeAttributes.Class, invalidFrameworkType));
        using var original = new MemoryStream();
        source.Write(original);
        original.Position = 0;

        using var written = ModuleDefinition.ReadModule(original);
        var host = written.GetType("Spec.Host");
        Assert.Equal(written, host.BaseType.Scope);
        int normalized = PatchExecutor.NormalizeSelfScopedFrameworkReferences(written);

        Assert.Equal(1, normalized);
        Assert.Equal(written.TypeSystem.CoreLibrary, host.BaseType.Scope);
        using var output = new MemoryStream();
        written.Write(output);
        Assert.NotEmpty(output.ToArray());
    }
}
