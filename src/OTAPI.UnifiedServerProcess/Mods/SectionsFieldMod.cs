using ModFramework;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OTAPI.UnifiedServerProcess.Commons;
using OTAPI.UnifiedServerProcess.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;

[Modification(ModType.PostMerge, "Reset Sections aware array when reset world size", ModPriority.Early)]
[MonoMod.MonoModIgnore]
void PatchSectionsAwareFields(ModFwModder modder) {
    ModuleDefinition module = modder.Module;

    TypeDefinition? worldGenSystemContext = module.GetType("Terraria.WorldGenSystemContext");
    if (worldGenSystemContext is not null) {
        TypeDefinition activeSectionsSystemContext = module.GetType("Terraria.DataStructures.ActiveSectionsSystemContext");
        TypeDefinition leashedEntitySystemContext = module.GetType("Terraria.GameContent.LeashedEntitySystemContext");
        TypeDefinition sectionsHelper = module.GetType("UnifiedServerProcess.SectionsHelper");

        RequireCall(activeSectionsSystemContext, "Reset", sectionsHelper, "ResetAndResize");
        RequireCall(leashedEntitySystemContext, "Clear", sectionsHelper, "ResetAndResize");
        RequireCall(worldGenSystemContext, "mfwh_setWorldSize", activeSectionsSystemContext, "Reset");
        RequireCall(worldGenSystemContext, "mfwh_clearWorld", activeSectionsSystemContext, "Reset");
        RequireCall(worldGenSystemContext, "mfwh_clearWorld", leashedEntitySystemContext, "Clear");
        Console.WriteLine("SectionsFieldMod skipped: context APIs already resize and reset section arrays.");
        return;
    }

    MethodDefinition resetAndResize = module
        .GetType("UnifiedServerProcess.SectionsFieldModHelper")
        .Methods
        .Single(method => method.Name == "ResetAndResizeLegacy");

    TypeDefinition worldGen = module.GetType("Terraria.WorldGen");
    MethodDefinition setWorldSize = worldGen.Methods.SingleOrDefault(method => method.Name == "mfwh_setWorldSize")
        ?? worldGen.GetMethod("setWorldSize");

    Instruction ret = setWorldSize.Body.Instructions.Single(i => i.OpCode.Code is Code.Ret);

    MethodDefinition activeSectionsReset = module
        .GetType("Terraria.DataStructures.ActiveSections")
        .GetMethod("Reset");
    Process(activeSectionsReset, "LastActiveTime");
    setWorldSize.Body.GetILProcessor()
        .InsertBefore(ret, Instruction.Create(OpCodes.Call, MonoModCommon.Structure.CreateMethodReference(activeSectionsReset, activeSectionsReset)));

    MethodDefinition leashedEntityClear = module
        .GetType("Terraria.GameContent.LeashedEntity")
        .GetMethod("Clear");
    Process(leashedEntityClear, "BySection");


    void Process(MethodDefinition method, string fieldName) {
        foreach (Instruction? inst in method.Body.Instructions) {
            if (inst is not Instruction { OpCode.Code: Code.Call, Operand: MethodReference { DeclaringType.FullName: "System.Array", Name: "Clear" } }) {
                continue;
            }

            Dictionary<Instruction, List<Instruction>> jumpSites = MonoModCommon.Stack.BuildJumpSitesMap(method);

            MonoModCommon.Stack.FlowPath<MonoModCommon.Stack.ParameterSource>[] paths = MonoModCommon.Stack.AnalyzeParametersSources(method, inst, jumpSites);

            if (paths is not [var path] ||
                path.ParametersSources[0].Instructions is not [var ldsfld] ||
                ldsfld is not Instruction { OpCode.Code: Code.Ldsfld, Operand: FieldReference fr } ||
                fr.Name != fieldName ||
                fr.FieldType is not ArrayType array ||
                array.Rank != 2) {
                continue;
            }

            FieldDefinition field = fr.Resolve();
            field.IsInitOnly = false;

            ldsfld.OpCode = OpCodes.Ldsflda;

            var mr = new GenericInstanceMethod(MonoModCommon.Structure.CreateMethodReference(resetAndResize, resetAndResize));
            mr.GenericArguments.Add(array.ElementType);

            inst.Operand = mr;
        }
    }

    void RequireCall(TypeDefinition owner, string methodName, TypeDefinition target, string targetMethodName) {
        MethodDefinition method = owner.Methods.Single(candidate => candidate.Name == methodName);
        bool callsTarget = method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference reference &&
            reference.DeclaringType.FullName == target.FullName &&
            reference.Name == targetMethodName);

        if (!callsTarget) {
            throw new InvalidOperationException($"Expected {method.FullName} to call {target.FullName}::{targetMethodName}.");
        }
    }
}

namespace UnifiedServerProcess
{
    public static class SectionsFieldModHelper
    {
        public static void ResetAndResizeLegacy<T>(ref T[,] field, int s, int l) {
            var width = Main.maxTilesX / Main.sectionWidth + 1;
            var height = Main.maxTilesY / Main.sectionHeight + 1;
            if (field.GetLength(0) != width || field.GetLength(1) != height) {
                field = new T[width, height];
            }
            else {
                Array.Clear(field, 0, field.Length);
            }
        }
    }
}
