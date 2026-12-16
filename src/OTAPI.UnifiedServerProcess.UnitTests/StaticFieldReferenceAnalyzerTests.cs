using Mono.Cecil;
using Mono.Cecil.Cil;
using OTAPI.UnifiedServerProcess.Commons;
using OTAPI.UnifiedServerProcess.Core.Analysis;
using OTAPI.UnifiedServerProcess.Core.Analysis.DataModels.MemberAccess;
using OTAPI.UnifiedServerProcess.Core.Analysis.StaticFieldReferenceAnalysis;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public sealed class StaticFieldReferenceAnalyzerTests
{
    [Fact]
    public void QueueDequeueReturnValue_DoesNotAddressMissingOutArgument() {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(AppContext.BaseDirectory);
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
        using var module = ModuleDefinition.CreateModule("USP.StaticFieldReference.QueueDequeue", new ModuleParameters {
            Kind = ModuleKind.Dll,
            AssemblyResolver = resolver,
        });

        var queueType = new GenericInstanceType(module.ImportReference(typeof(Queue<>)));
        queueType.GenericArguments.Add(module.ImportReference(typeof(Action)));
        var queueDefinition = queueType.ElementType.Resolve();
        var dequeueDefinition = Assert.Single(queueDefinition.Methods, candidate => candidate.Name == "Dequeue");
        var dequeue = CreateMethodReference(dequeueDefinition, queueType);
        var railId = new TypeDefinition("rail", "RailID",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var dictionaryType = new GenericInstanceType(module.ImportReference(typeof(Dictionary<,>)));
        dictionaryType.GenericArguments.Add(railId);
        dictionaryType.GenericArguments.Add(queueType);
        var dictionaryDefinition = dictionaryType.ElementType.Resolve();
        var tryGetValueDefinition = Assert.Single(dictionaryDefinition.Methods,
            candidate => candidate.Name == "TryGetValue" && candidate.Parameters.Count == 2);
        var tryGetValue = CreateMethodReference(tryGetValueDefinition, dictionaryType);

        var host = new TypeDefinition("Terraria", "TimeLogger",
            TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
        var queueField = new FieldDefinition("_onNextFrame",
            FieldAttributes.Public | FieldAttributes.Static, queueType);
        host.Fields.Add(queueField);
        module.Types.Add(host);

        var method = new MethodDefinition("StartNextFrame",
            MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
        host.Methods.Add(method);
        method.Body = new MethodBody(method);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldsfld, queueField));
        var dequeueCall = Instruction.Create(OpCodes.Callvirt, dequeue);
        method.Body.Instructions.Add(dequeueCall);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt,
            module.ImportReference(typeof(Action).GetMethod(nameof(Action.Invoke))!)));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

        var typeInheritance = new TypeInheritanceGraph(module);
        Assert.True(CollectionElementLayer.IsLoadElementMethod(typeInheritance, method, dequeueCall, out int reportedOutIndex));
        Assert.Equal(0, reportedOutIndex);
        Assert.Empty(dequeueDefinition.Parameters);
        Assert.Equal(-1, StaticFieldReferenceAnalyzer.NormalizeCollectionOutParameterIndex(dequeueDefinition, reportedOutIndex));

        var argumentPath = Assert.Single(MonoModCommon.Stack.AnalyzeParametersSources(method, dequeueCall));
        Assert.Single(argumentPath.ParametersSources);

        var tryGetCall = Instruction.Create(OpCodes.Callvirt, tryGetValue);
        Assert.True(CollectionElementLayer.IsLoadElementMethod(typeInheritance, method, tryGetCall, out int tryGetReportedIndex));
        Assert.Equal(1, tryGetReportedIndex);
        Assert.IsType<ByReferenceType>(tryGetValueDefinition.Parameters[1].ParameterType);
        Assert.Equal(1, StaticFieldReferenceAnalyzer.NormalizeCollectionOutParameterIndex(tryGetValueDefinition, tryGetReportedIndex));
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
