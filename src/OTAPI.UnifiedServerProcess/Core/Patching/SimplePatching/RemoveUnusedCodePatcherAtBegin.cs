using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using OTAPI.UnifiedServerProcess.Core.Analysis.MethodCallAnalysis;
using OTAPI.UnifiedServerProcess.Core.FunctionalFeatures;
using OTAPI.UnifiedServerProcess.Core.Patching.Framework;
using OTAPI.UnifiedServerProcess.Extensions;
using OTAPI.UnifiedServerProcess.Loggers;
using System.Collections.Generic;
using System.Linq;

namespace OTAPI.UnifiedServerProcess.Core.Patching.SimplePatching
{
    /// <summary>
    /// It's probably about removing some useless code logic to avoid unnecessary localization.
    /// </summary>
    /// <param name="logger"></param>
    /// <param name="module"></param>
    public class RemoveUnusedCodePatcherAtBegin(ILogger logger, ModuleDefinition module, MethodCallGraph methodCallGraph) : Patcher(logger), IMethodCheckCacheFeature
    {
        public override string Name => nameof(RemoveUnusedCodePatcherAtBegin);
        public MethodCallGraph MethodCallGraph => methodCallGraph;

        public override void Patch() {
            TypeDefinition? dyeInitializer = module.GetType("Terraria.Initializers.DyeInitializer/<>c");
            if (dyeInitializer is not null) {
                foreach (MethodDefinition method in dyeInitializer.Methods) {
                    if (method.Name.StartsWith("<LoadLegacyHairdyes>")) {
                        ClearMethodBody(method);
                    }
                }
            }
            ClearMethodBodyIfPresent("Terraria.Lang", "InitGlobalSubstitutions");
            ClearMethodBodyIfPresent("Terraria.Graphics.FinalFractalHelper/FinalFractalProfile", "StripDust");
            ClearMethodBodyIfPresent("Microsoft.Xna.Framework.GameWindow", "get_Title");

            TypeDefinition? minecart = module.GetType("Terraria.DelegateMethods/Minecart");
            if (minecart is not null) {
                foreach (MethodDefinition method in minecart.Methods) {
                    if (method.IsConstructor || method.ReturnType.FullName != module.TypeSystem.Void.FullName) {
                        continue;
                    }
                    ClearMethodBody(method);
                }
            }

            ClearMethodBodyIfPresent("Terraria.Mount", "MeowcartLandingSound");
            ClearMethodBodyIfPresent("Terraria.Mount", "MeowcartBumperSound");

            ClearExHandler(FindMethod("Terraria.Localization.LanguageManager", "LoadFromContentSources"));
        }

        internal static void IsolateInitializerValidation(ModuleDefinition module) {
            TypeDefinition? soundStyle = module.GetType("Terraria.Audio.LegacySoundStyle");
            if (module.Assembly.Name.Version != new System.Version(1, 4, 6, 2) || soundStyle is null) {
                return;
            }

            // Sound IDs are created before WorldGen. The general assertion failure path
            // broadcasts through WorldGen, whose secret-seed constructor reads SoundID.
            var soundId = module.GetType("Terraria.ID.SoundID");
            var linearCurve = module.GetType("Terraria.DataStructures.GameDifficultyData/LinearCurve");
            // The immutable curve feeds Projectile's parameterless constructor and
            // must not capture a world merely to report malformed curve keys.
            var assertions = soundStyle.Methods.Where(method => method.IsConstructor)
                .Concat(soundId.Methods.Where(method => method.Name == "CreateTrackable"))
                .Concat(linearCurve.Methods.Where(method => method.IsConstructor && !method.IsStatic))
                .Where(method => method.HasBody)
                .SelectMany(method => method.Body.Instructions)
                .Where(instruction => instruction.OpCode == OpCodes.Call &&
                    instruction.Operand is MethodReference method &&
                    method.FullName == "System.Void Terraria.Testing.Invariant::Assert(System.Boolean,System.String)")
                .ToArray();
            if (assertions.Length != 4) {
                throw new System.InvalidOperationException("Unexpected Terraria 1.4.6.2 initializer assertions.");
            }

            var validate = new MethodDefinition("ValidateInitializerArgument",
                MethodAttributes.Assembly | MethodAttributes.Static, module.TypeSystem.Void);
            validate.Parameters.Add(new ParameterDefinition("condition", ParameterAttributes.None, module.TypeSystem.Boolean));
            validate.Parameters.Add(new ParameterDefinition("message", ParameterAttributes.None, module.TypeSystem.String));
            soundStyle.Methods.Add(validate);
            var il = validate.Body.GetILProcessor();
            var done = il.Create(OpCodes.Ret);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brtrue, done);
            il.Emit(OpCodes.Ldarg_1);
            var exception = new TypeReference("System", "ArgumentException", module, module.TypeSystem.CoreLibrary);
            var constructor = new MethodReference(".ctor", module.TypeSystem.Void, exception) { HasThis = true };
            constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
            il.Emit(OpCodes.Newobj, constructor);
            il.Emit(OpCodes.Throw);
            il.Append(done);

            foreach (Instruction assertion in assertions) {
                assertion.Operand = validate;
            }
        }

        private MethodDefinition? FindMethod(string typeName, string methodName) =>
            module.GetType(typeName)?.Methods.SingleOrDefault(method => method.Name == methodName);

        private void ClearMethodBodyIfPresent(string typeName, string methodName) {
            MethodDefinition? method = FindMethod(typeName, methodName);
            if (method?.HasBody == true) {
                ClearMethodBody(method);
            }
        }

        private void ClearMethodBody(MethodDefinition method) {
            this.ForceOverrideContextBoundCheck(method, false);

            method.Body.Variables.Clear();
            method.Body.Instructions.Clear();
            if (method.ReturnType.FullName != method.Module.TypeSystem.Void.FullName) {
                if (method.ReturnType.IsValueType) {
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Newobj, new MethodReference(".ctor", method.Module.TypeSystem.Void, method.ReturnType)));
                }
                else if (method.ReturnType.FullName == module.TypeSystem.String.FullName) {
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, ""));
                }
                else {
                    method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
                }
            }
            method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        }

        private static void ClearExHandler(MethodDefinition? method) {
            if (method?.HasBody != true) return;

            MethodBody body = method.Body;
            if (!body.HasExceptionHandlers) return;

            body.SimplifyMacros();
            ILProcessor il = body.GetILProcessor();

            static IEnumerable<Instruction> Range(Instruction start, Instruction endExclusive) {
                for (Instruction i = start; i != null && i != endExclusive; i = i.Next)
                    yield return i;
            }

            foreach (ExceptionHandler? eh in body.ExceptionHandlers.ToArray()) {
                if (eh.HandlerType != ExceptionHandlerType.Catch) continue;
                if (eh.HandlerStart == null) continue;

                if (eh.HandlerEnd == null) {
                    Instruction endNop = il.Create(OpCodes.Nop);
                    body.Instructions.Add(endNop);
                    eh.HandlerEnd = endNop;
                }

                var region = Range(eh.HandlerStart, eh.HandlerEnd).ToList();
                if (region.Count == 0) continue;

                Instruction first = region[0];

                bool consumesExceptionObject =
                    first.OpCode.Code is Code.Stloc or Code.Stloc_S or Code.Stloc_0 or Code.Stloc_1 or Code.Stloc_2 or Code.Stloc_3
                    || first.OpCode.Code is Code.Pop;

                if (!consumesExceptionObject) {
                    first.OpCode = OpCodes.Pop;
                    first.Operand = null;
                }
                for (int i = 1; i < region.Count; i++) {
                    region[i].OpCode = OpCodes.Nop;
                    region[i].Operand = null;
                }
                if (region.Count == 1) {
                    il.InsertAfter(first, il.Create(OpCodes.Leave, eh.HandlerEnd));
                }
                else {
                    Instruction last = region[^1];
                    last.OpCode = OpCodes.Leave;
                    last.Operand = eh.HandlerEnd;
                }
            }

            body.OptimizeMacros();
        }
    }
}
