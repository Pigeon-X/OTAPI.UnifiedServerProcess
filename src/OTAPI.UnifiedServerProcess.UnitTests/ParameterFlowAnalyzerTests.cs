using Mono.Cecil;
using Mono.Cecil.Cil;
using OTAPI.UnifiedServerProcess.Core.Analysis;
using OTAPI.UnifiedServerProcess.Core.Analysis.DataModels.MemberAccess;
using OTAPI.UnifiedServerProcess.Core.Analysis.ParameterFlowAnalysis;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public sealed class ParameterFlowAnalyzerTests
{
    [Fact]
    public void CollectionOutParameterIndex_NormalizesPeekAndPreservesTryGetValueOutIndex() {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        using var module = ModuleDefinition.CreateModule("USP.ParameterFlow.CollectionIndexes", new ModuleParameters {
            Kind = ModuleKind.Dll,
            AssemblyResolver = resolver,
        });

        var readResult = new TypeDefinition("Terraria.Social.WeGame", "ReadResult",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(readResult);
        var railId = new TypeDefinition("rail", "RailID",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);

        var queueType = new GenericInstanceType(module.ImportReference(typeof(Queue<>)));
        queueType.GenericArguments.Add(readResult);
        var queueDefinition = queueType.ElementType.Resolve();
        var peekDefinition = Assert.Single(queueDefinition.Methods, candidate => candidate.Name == "Peek");
        var peek = CreateMethodReference(peekDefinition, queueType);

        var dictionaryType = new GenericInstanceType(module.ImportReference(typeof(Dictionary<,>)));
        dictionaryType.GenericArguments.Add(railId);
        dictionaryType.GenericArguments.Add(queueType);
        var dictionaryDefinition = dictionaryType.ElementType.Resolve();
        var tryGetValueDefinition = Assert.Single(dictionaryDefinition.Methods,
            candidate => candidate.Name == "TryGetValue" && candidate.Parameters.Count == 2);
        var tryGetValue = CreateMethodReference(tryGetValueDefinition, dictionaryType);

        var host = new TypeDefinition("Terraria.Social.WeGame", "WeGameP2PReader",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(host);
        var caller = new MethodDefinition("IsDataAvailable",
            MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        host.Methods.Add(caller);

        var typeInheritance = new TypeInheritanceGraph(module);
        var peekCall = Instruction.Create(OpCodes.Callvirt, peek);
        Assert.True(CollectionElementLayer.IsLoadElementMethod(typeInheritance, caller, peekCall, out int peekReportedIndex));
        Assert.Equal(0, peekReportedIndex);
        Assert.Empty(peekDefinition.Parameters);
        Assert.Equal(-1, ParameterFlowAnalyzer.NormalizeCollectionOutParameterIndex(peekDefinition, peekReportedIndex));

        var tryGetValueCall = Instruction.Create(OpCodes.Callvirt, tryGetValue);
        Assert.True(CollectionElementLayer.IsLoadElementMethod(typeInheritance, caller, tryGetValueCall, out int tryGetReportedIndex));
        Assert.Equal(1, tryGetReportedIndex);
        Assert.IsType<ByReferenceType>(tryGetValueDefinition.Parameters[1].ParameterType);
        Assert.Equal(1, ParameterFlowAnalyzer.NormalizeCollectionOutParameterIndex(tryGetValueDefinition, tryGetReportedIndex));
    }

    private static MethodReference CreateMethodReference(MethodDefinition definition, TypeReference declaringType) {
        var method = new MethodReference(definition.Name, definition.ReturnType, declaringType) {
            HasThis = definition.HasThis,
            CallingConvention = definition.CallingConvention,
        };
        foreach (var parameter in definition.Parameters) {
            method.Parameters.Add(new ParameterDefinition(parameter.ParameterType));
        }
        return method;
    }
}
