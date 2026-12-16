using ModFramework;
using ModFramework.Relinker;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OTAPI.UnifiedServerProcess.Core;
using OTAPI.UnifiedServerProcess.Extensions;
using OTAPI.UnifiedServerProcess.Loggers;
using OTAPI.UnifiedServerProcess.Loggers.Implements;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace OTAPI.UnifiedServerProcess
{
    public class PatchExecutor
    {
        static PatchExecutor() => PatchMonoMod();
        /// <summary>
        /// Current MonoMod is outdated, and the new reorg is not ready yet, however we need v25 RD for NET9, yet Patcher v22 is the latest, and is not compatible with v25.
        /// Ultimately the problem is OTAPI using both relinker+rd at once.
        /// For now, the intention is to replace the entire both with "return new string[0];" to prevent the GAC IL from being used (which it isn't anyway)
        /// </summary>
        public static void PatchMonoMod() {
            byte[] bin = File.ReadAllBytes("MonoMod.dll");
            using MemoryStream ms = new(bin);
            var asm = AssemblyDefinition.ReadAssembly(ms);
            var modder = asm.MainModule.Types.Single(x => x.FullName == "MonoMod.MonoModder");
            var gacPaths = modder.Methods.Single(m => m.Name == "get_GACPaths");
            var il = gacPaths.Body.GetILProcessor();
            if (il.Body.Instructions.Count != 3) {
                il.Body.Instructions.Clear();
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Newarr, asm.MainModule.ImportReference(typeof(string)));
                il.Emit(OpCodes.Ret);

                // clear MonoModder.MatchingConditionals(cap, asmName), with "return false;"
                var mc = modder.Methods.Single(m => m.Name == "MatchingConditionals" && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.Name == "AssemblyNameReference");
                il = mc.Body.GetILProcessor();
                mc.Body.Instructions.Clear();
                mc.Body.Variables.Clear();
                mc.Body.ExceptionHandlers.Clear();
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);

                var writerParams = modder.Methods.Single(m => m.Name == "get_WriterParameters");
                il = writerParams.Body.GetILProcessor();
                var get_Current = writerParams.Body.Instructions.Single(x => x.Operand is MethodReference mref && mref.Name == "get_Current");
                // replace get_Current with a number, and remove the bitwise checks
                il.Remove(get_Current.Next);
                il.Remove(get_Current.Next);
                il.Replace(get_Current, Instruction.Create(
                    OpCodes.Ldc_I4, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? 37 : 0
                ));

                asm.Write("MonoMod.dll");
            }
        }

        public bool Patch(DirectoryInfo outputDir, string? inputAssemblyPath = null) {
            outputDir.Create();
            string output = Path.Combine(outputDir.FullName, "OTAPI.dll");
            string hookOutput = Path.Combine(outputDir.FullName, "OTAPI.Runtime.dll");

            string input = inputAssemblyPath ?? typeof(Terraria.Main).Assembly.Location;
            string version = FileVersionInfo.GetVersionInfo(input).ProductVersion
                ?? throw new InvalidOperationException($"Missing product version for {input}.");
            string otapiVersion;
            using (var inputModule = ModuleDefinition.ReadModule(input)) {
                if (inputModule.GetType("HookEvents.HookDelegate") is null) {
                    throw new InvalidOperationException($"The input must be a patched OTAPI server assembly: {input}");
                }
                otapiVersion = (string)inputModule.Assembly.CustomAttributes
                    .Single(attribute => attribute.AttributeType.FullName == typeof(AssemblyInformationalVersionAttribute).FullName)
                    .ConstructorArguments[0].Value;
            }

            var modcontext = new ModContext("Terraria");
            modcontext.ReferenceFiles.AddRange(
            [
                "ModFramework.dll",
                "MonoMod.dll",
                "MonoMod.Utils.dll",
                "MonoMod.RuntimeDetour.dll",
                "Mono.Cecil.dll",
                "Mono.Cecil.Rocks.dll",
                "Newtonsoft.Json.dll",
                "Steamworks.NET.dll",
                "OTAPI.dll",
                typeof(Program).Assembly.Location,
            ]);

            using ModFwModder mm = new(modcontext) {
                InputPath = input,
                OutputPath = output,
                MissingDependencyThrow = false,
                PublicEverything = false,
                LogVerboseEnabled = true,
                GACPaths = [], // avoid MonoMod looking up the GAC, which causes an exception on .netcore
            };

            List<MethodDefinition> virtualMaked = [];

            string embeddedResources = modcontext.ExtractResources(input);

            string pluginsPath = Path.Combine(modcontext.BaseDirectory, "modifications");
            Directory.CreateDirectory(pluginsPath);
            modcontext.PluginLoader.AddFromFolder(pluginsPath);

            var logger = new DefaultLogger(Logger.DEBUG);

            new ModAssemblyMerger(typeof(TrProtocol.MessageID).Assembly)
                .Attach(modcontext);

            modcontext.OnApply += (modType, modder) => {

                if (modder is not null) {
                    if (modType == ModType.PreRead) {
                        modder.AssemblyResolver.AddSearchDirectory(embeddedResources);
                        string xnaGacRoot = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                            "Microsoft.NET", "assembly", "GAC_32");
                        if (Directory.Exists(xnaGacRoot)) {
                            foreach (string assemblyDirectory in Directory.EnumerateDirectories(
                                xnaGacRoot, "Microsoft.Xna.Framework*", SearchOption.TopDirectoryOnly)) {
                                foreach (string versionDirectory in Directory.EnumerateDirectories(assemblyDirectory)) {
                                    modder.AssemblyResolver.AddSearchDirectory(versionDirectory);
                                }
                            }
                        }
                        var coreLibRelinker = new UspCoreLibRelinker(modder) {
                            FrameworkResolver = CreateCoreLibFrameworkResolver(
                                Environment.GetEnvironmentVariable("OTAPI_USP_CORELIB_DIR"))
                        };
                        modder.AddTask(coreLibRelinker);
                    }
                    else if (modType == ModType.Read) {
                    }
                    else if (modType == ModType.PreWrite) {
                        PatchingLogic.Patch(logger, modder.Module);
                        modder.ModContext.TargetAssemblyName = "OTAPI";
                        modder.AddMetadata("USPBuildVersion", typeof(PatchExecutor).Assembly.GetName().Version!.ToString());
                        modder.AddEnvMetadata();
                    }
                    else if (modType == ModType.Write) {
                        modder.ModContext = new("OTAPI.Runtime");
                        modder.CreateRuntimeHooks(hookOutput);
                    }
                }

                return ModContext.EApplyResult.Continue;
            };

            string status = "OTAPI";

            mm.Read();
            mm.MapDependencies();
            mm.AutoPatch();

            Console.WriteLine($"[OTAPI-ProC] Writing: {status}, Path={new Uri(Environment.CurrentDirectory).MakeRelativeUri(new(mm.OutputPath))}");

            mm.Write();

            int normalizedFrameworkReferences = NormalizeSelfScopedFrameworkReferences(output);
            Console.WriteLine($"Normalized self-scoped framework references: {normalizedFrameworkReferences}");
            if (mm.Module.AssemblyReferences.Any(reference => reference.Name == "OpenNAT")) {
                string openNatPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(input))!, "OpenNAT.dll");
                File.Copy(openNatPath, Path.Combine(outputDir.FullName, "OpenNAT.dll"), overwrite: true);
            }
            new NugetPackageBuilder("OTAPI.USP", Path.Combine(AppContext.BaseDirectory, "package"))
                .Build(mm, version, otapiVersion, outputDir);

            return true;
        }

        internal static int NormalizeSelfScopedFrameworkReferences(string assemblyPath) {
            int normalized;
            using (ModuleDefinition module = ModuleDefinition.ReadModule(assemblyPath)) {
                normalized = NormalizeSelfScopedFrameworkReferences(module);
                if (normalized == 0) {
                    return 0;
                }
                string normalizedPath = assemblyPath + ".normalized";
                module.Write(normalizedPath);
            }
            if (normalized > 0) {
                string normalizedPath = assemblyPath + ".normalized";
                File.Move(normalizedPath, assemblyPath, overwrite: true);
            }
            return normalized;
        }

        internal static int NormalizeSelfScopedFrameworkReferences(ModuleDefinition module) {
            var localTypeNames = new HashSet<string>(EnumerateTypes(module.Types).Select(type => type.FullName),
                StringComparer.Ordinal);
            int normalized = TileScratchReferences.Normalize(module);
            foreach (TypeReference reference in module.GetTypeReferences()) {
                if (reference.Scope is ModuleDefinition scope
                    && scope == module
                    && reference.Namespace.StartsWith("System", StringComparison.Ordinal)
                    && !localTypeNames.Contains(reference.FullName)) {
                    // TileData's scratch buffers use ThreadLocal<T>, exported by
                    // System.Threading on net9, not the System.Runtime facade.
                    reference.Scope = reference.FullName == "System.Threading.ThreadLocal`1"
                        ? TileScratchReferences.ThreadingScope(module)
                        : module.TypeSystem.CoreLibrary;
                    normalized++;
                }
            }
            return normalized;

            static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types) {
                foreach (TypeDefinition type in types) {
                    yield return type;
                    foreach (TypeDefinition nested in EnumerateTypes(type.NestedTypes)) {
                        yield return nested;
                    }
                }
            }
        }

        internal static IFrameworkResolver CreateCoreLibFrameworkResolver(
            string? directory,
            IFrameworkResolver? defaultResolver = null) =>
            new CoreLibFrameworkResolver(directory, defaultResolver ?? new DefaultFrameworkResolver());

        private sealed class UspCoreLibRelinker : CoreLibRelinker
        {
            public UspCoreLibRelinker(ModFwModder modder) : base(modder) { }
        }

        private sealed class CoreLibFrameworkResolver : IFrameworkResolver
        {
            private readonly string? directory;
            private readonly IFrameworkResolver defaultResolver;

            public CoreLibFrameworkResolver(string? directory, IFrameworkResolver defaultResolver) {
                this.directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
                this.defaultResolver = defaultResolver;
            }

            public string FindFramework() {
                if (directory is null) {
                    return defaultResolver.FindFramework();
                }

                string fullPath = Path.GetFullPath(directory);
                if (!Directory.Exists(fullPath)) {
                    throw new DirectoryNotFoundException(
                        $"OTAPI_USP_CORELIB_DIR points to a missing .NET runtime directory: {fullPath}");
                }

                foreach (string assembly in new[] { "System.Private.CoreLib.dll", "System.Runtime.dll" }) {
                    if (!File.Exists(Path.Combine(fullPath, assembly))) {
                        throw new FileNotFoundException(
                            $"OTAPI_USP_CORELIB_DIR must point to a .NET runtime shared framework directory containing {assembly}: {fullPath}",
                            Path.Combine(fullPath, assembly));
                    }
                }

                return fullPath;
            }
        }

        public static int ImportCrossModuleReferences(ModuleDefinition module) {
            int imported = 0;
            foreach (TypeDefinition type in EnumerateTypes(module.Types)) {
                if (type.BaseType is not null) {
                    type.BaseType = Import(type.BaseType);
                }
                foreach (InterfaceImplementation implementation in type.Interfaces) {
                    implementation.InterfaceType = Import(implementation.InterfaceType);
                }
                foreach (GenericParameter parameter in type.GenericParameters) {
                    foreach (GenericParameterConstraint constraint in parameter.Constraints) {
                        constraint.ConstraintType = Import(constraint.ConstraintType);
                    }
                }
                foreach (FieldDefinition field in type.Fields) {
                    field.FieldType = Import(field.FieldType);
                }
                foreach (PropertyDefinition property in type.Properties) {
                    property.PropertyType = Import(property.PropertyType);
                }
                foreach (EventDefinition eventDefinition in type.Events) {
                    eventDefinition.EventType = Import(eventDefinition.EventType);
                }
                foreach (MethodDefinition method in type.Methods) {
                    ImportSignature(method, method);
                    foreach (GenericParameter parameter in method.GenericParameters) {
                        foreach (GenericParameterConstraint constraint in parameter.Constraints) {
                            constraint.ConstraintType = Import(constraint.ConstraintType);
                        }
                    }
                    for (int i = 0; i < method.Overrides.Count; i++) {
                        method.Overrides[i] = ImportMethod(method.Overrides[i]);
                    }
                    if (!method.HasBody) {
                        continue;
                    }
                    foreach (VariableDefinition variable in method.Body.Variables) {
                        variable.VariableType = Import(variable.VariableType);
                    }
                    foreach (ExceptionHandler handler in method.Body.ExceptionHandlers) {
                        if (handler.CatchType is not null) {
                            handler.CatchType = Import(handler.CatchType);
                        }
                    }
                    foreach (Instruction instruction in method.Body.Instructions) {
                        if (instruction.Operand is MethodReference methodReference) {
                            instruction.Operand = ImportMethod(methodReference);
                        }
                        else if (instruction.Operand is FieldReference fieldReference) {
                            if (fieldReference.Module is { } fieldModule && fieldModule != module) {
                                instruction.Operand = module.ImportReference(fieldReference);
                                imported++;
                            }
                            else if (fieldReference is not FieldDefinition) {
                                TypeReference? declaringTypeContext = null;
                                if (fieldReference.DeclaringType is { } declaringType) {
                                    fieldReference.DeclaringType = Import(declaringType);
                                    declaringTypeContext = fieldReference.DeclaringType;
                                }
                                fieldReference.FieldType = Import(fieldReference.FieldType,
                                    declaringTypeContext: declaringTypeContext);
                            }
                        }
                        else if (instruction.Operand is TypeReference typeReference) {
                            instruction.Operand = Import(typeReference);
                        }
                        else if (instruction.Operand is Mono.Cecil.CallSite site) {
                            ImportSignature(site);
                        }
                    }
                }
            }
            return imported;

            MethodReference ImportMethod(MethodReference reference) {
                if (reference.Module is { } owner && owner != module) {
                    imported++;
                    return module.ImportReference(reference);
                }
                // A MemberRef gets its Module from its declaring type, not its signature.
                if (reference is GenericInstanceMethod instance) {
                    ImportArguments(instance, reference);
                    ImportMethod(instance.ElementMethod);
                }
                else if (reference is not MethodDefinition) {
                    if (reference.DeclaringType is { } declaringType) {
                        reference.DeclaringType = Import(declaringType, reference);
                    }
                    ImportSignature(reference, reference);
                }
                return reference;
            }

            void ImportSignature(IMethodSignature signature, MethodReference? context = null) {
                signature.ReturnType = Import(signature.ReturnType, context);
                foreach (ParameterDefinition parameter in signature.Parameters) {
                    parameter.ParameterType = Import(parameter.ParameterType, context);
                }
            }

            void ImportArguments(IGenericInstance instance, MethodReference? context = null) {
                var arguments = instance.GenericArguments;
                for (int i = 0; i < arguments.Count; i++) {
                    arguments[i] = Import(arguments[i], context);
                }
            }

            TypeReference Import(TypeReference reference, MethodReference? context = null,
                TypeReference? declaringTypeContext = null) {
                if (reference is not TypeSpecification
                    && reference.Scope is ModuleDefinition scopedModule
                    && scopedModule == module
                    && reference.Namespace.StartsWith("System", StringComparison.Ordinal)
                    && !EnumerateTypes(module.Types).Any(type => type.FullName == reference.FullName)) {
                    reference.Scope = module.TypeSystem.CoreLibrary;
                    imported++;
                    return reference;
                }
                if (reference is GenericParameter genericParameter) {
                    if (genericParameter.Module == module) {
                        return reference;
                    }
                    if (genericParameter.Type == GenericParameterType.Type
                        && genericParameter.Owner is TypeReference parameterOwner
                        && (context?.DeclaringType ?? declaringTypeContext) is { } contextDeclaringType) {
                        TypeReference contextElementType = contextDeclaringType is GenericInstanceType contextInstance
                            ? contextInstance.ElementType
                            : contextDeclaringType;
                        bool matchesDeclaringType = SameTypeDefinition(parameterOwner, contextElementType)
                            || (parameterOwner.Module?.Name.StartsWith("CSharpScript_", StringComparison.Ordinal) == true
                                && IsTargetAssemblyScope(contextElementType.Scope, module)
                                && SameGenericTypeShape(parameterOwner, contextElementType));
                        if (matchesDeclaringType) {
                            if (contextDeclaringType is GenericInstanceType closedContext
                                && genericParameter.Position < closedContext.GenericArguments.Count) {
                                return Import(closedContext.GenericArguments[genericParameter.Position], context,
                                    declaringTypeContext);
                            }
                            if (genericParameter.Position < contextElementType.GenericParameters.Count) {
                                return contextElementType.GenericParameters[genericParameter.Position];
                            }
                        }
                    }
                    if (genericParameter.Type == GenericParameterType.Method
                        && genericParameter.Owner is MethodReference parameterMethod
                        && context is { } contextMethod
                        && SameMethodDefinition(parameterMethod, contextMethod)
                        && genericParameter.Position < contextMethod.GenericParameters.Count) {
                        return contextMethod.GenericParameters[genericParameter.Position];
                    }
                    throw new InvalidOperationException(
                        $"Cannot map generic parameter {genericParameter.FullName} owned by {genericParameter.Owner} from module {genericParameter.Module?.Name ?? "<none>"} into {module.Name}.");
                }
                if (reference is FunctionPointerType pointer) {
                    pointer.ReturnType = Import(pointer.ReturnType, context, declaringTypeContext);
                    foreach (ParameterDefinition parameter in pointer.Parameters) {
                        parameter.ParameterType = Import(parameter.ParameterType, context, declaringTypeContext);
                    }
                    return pointer;
                }
                if (reference is GenericInstanceType instance) {
                    TypeReference elementType = Import(instance.ElementType, context, declaringTypeContext);
                    var normalized = new GenericInstanceType(elementType);
                    foreach (TypeReference argument in instance.GenericArguments) {
                        normalized.GenericArguments.Add(Import(argument, context, declaringTypeContext));
                    }
                    return normalized;
                }
                if (reference is ArrayType array) {
                    var normalized = new ArrayType(Import(array.ElementType, context, declaringTypeContext), array.Rank);
                    for (int i = 0; i < array.Dimensions.Count; i++) {
                        normalized.Dimensions[i] = array.Dimensions[i];
                    }
                    return normalized;
                }
                if (reference is ByReferenceType byReference) {
                    return new ByReferenceType(Import(byReference.ElementType, context, declaringTypeContext));
                }
                if (reference is PointerType pointerType) {
                    return new PointerType(Import(pointerType.ElementType, context, declaringTypeContext));
                }
                if (reference is PinnedType pinned) {
                    return new PinnedType(Import(pinned.ElementType, context, declaringTypeContext));
                }
                if (reference is SentinelType sentinel) {
                    return new SentinelType(Import(sentinel.ElementType, context, declaringTypeContext));
                }
                if (reference is RequiredModifierType required) {
                    return new RequiredModifierType(Import(required.ModifierType, context, declaringTypeContext),
                        Import(required.ElementType, context, declaringTypeContext));
                }
                if (reference is OptionalModifierType optional) {
                    return new OptionalModifierType(Import(optional.ModifierType, context, declaringTypeContext),
                        Import(optional.ElementType, context, declaringTypeContext));
                }
                if (reference.Module is { } owner && owner != module) {
                    imported++;
                    return module.ImportReference(reference);
                }
                if (reference is TypeSpecification specification) {
                    throw new InvalidOperationException(
                        $"Unsupported type specification {specification.GetType().FullName} in {module.Name}.");
                }
                return reference;
            }

            static bool SameTypeDefinition(TypeReference left, TypeReference right) =>
                left.FullName == right.FullName
                && GetScopeAssemblyName(left.Scope) == GetScopeAssemblyName(right.Scope);

            static bool SameGenericTypeShape(TypeReference left, TypeReference right) =>
                left.FullName == right.FullName
                && left.GenericParameters.Count == right.GenericParameters.Count;

            static bool IsTargetAssemblyScope(IMetadataScope? scope, ModuleDefinition targetModule) => scope switch {
                ModuleDefinition definition => definition == targetModule,
                AssemblyNameReference => true,
                _ => false
            };

            static string? GetScopeAssemblyName(IMetadataScope? scope) => scope switch {
                AssemblyNameReference assembly => assembly.Name,
                ModuleDefinition definition => definition.Assembly?.Name.Name
                    ?? Path.GetFileNameWithoutExtension(definition.Name),
                ModuleReference reference => Path.GetFileNameWithoutExtension(reference.Name),
                _ => scope?.Name
            };

            static bool SameMethodDefinition(MethodReference left, MethodReference right) =>
                left.Name == right.Name
                && left.DeclaringType.FullName == right.DeclaringType.FullName
                && left.GenericParameters.Count == right.GenericParameters.Count
                && left.Parameters.Count == right.Parameters.Count;

            static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types) {
                foreach (TypeDefinition type in types) {
                    yield return type;
                    foreach (TypeDefinition nested in EnumerateTypes(type.NestedTypes)) {
                        yield return nested;
                    }
                }
            }
        }

        public static int ReplaceTypeReferences(ModuleDefinition module, TypeReference sourceType,
            TypeReference replacementType) {
            int replaced = 0;
            foreach (TypeDefinition type in EnumerateTypes(module.Types)) {
                type.BaseType = type.BaseType is null ? null : Replace(type.BaseType);
                foreach (InterfaceImplementation implementation in type.Interfaces) {
                    implementation.InterfaceType = Replace(implementation.InterfaceType);
                }
                foreach (GenericParameter parameter in type.GenericParameters) {
                    foreach (GenericParameterConstraint constraint in parameter.Constraints) {
                        constraint.ConstraintType = Replace(constraint.ConstraintType);
                    }
                }
                foreach (FieldDefinition field in type.Fields) {
                    field.FieldType = Replace(field.FieldType);
                }
                foreach (PropertyDefinition property in type.Properties) {
                    property.PropertyType = Replace(property.PropertyType);
                }
                foreach (EventDefinition eventDefinition in type.Events) {
                    eventDefinition.EventType = Replace(eventDefinition.EventType);
                }
                foreach (MethodDefinition method in type.Methods) {
                    ReplaceSignature(method);
                    foreach (GenericParameter parameter in method.GenericParameters) {
                        foreach (GenericParameterConstraint constraint in parameter.Constraints) {
                            constraint.ConstraintType = Replace(constraint.ConstraintType);
                        }
                    }
                    for (int i = 0; i < method.Overrides.Count; i++) {
                        method.Overrides[i] = ReplaceMethod(method.Overrides[i]);
                    }
                    if (!method.HasBody) {
                        continue;
                    }
                    foreach (VariableDefinition variable in method.Body.Variables) {
                        variable.VariableType = Replace(variable.VariableType);
                    }
                    foreach (Instruction instruction in method.Body.Instructions) {
                        if (instruction.Operand is MethodReference methodReference) {
                            instruction.Operand = ReplaceMethod(methodReference);
                        }
                        else if (instruction.Operand is FieldReference fieldReference) {
                            fieldReference.DeclaringType = Replace(fieldReference.DeclaringType);
                            fieldReference.FieldType = Replace(fieldReference.FieldType);
                        }
                        else if (instruction.Operand is TypeReference typeReference) {
                            instruction.Operand = Replace(typeReference);
                        }
                        else if (instruction.Operand is Mono.Cecil.CallSite callSite) {
                            ReplaceSignature(callSite);
                        }
                    }
                }
            }
            return replaced;

            TypeReference Replace(TypeReference reference) {
                if (ReferenceEquals(reference, sourceType)) {
                    replaced++;
                    return replacementType;
                }
                if (reference is GenericInstanceType instance) {
                    var replacement = new GenericInstanceType(Replace(instance.ElementType));
                    for (int i = 0; i < instance.GenericArguments.Count; i++) {
                        replacement.GenericArguments.Add(Replace(instance.GenericArguments[i]));
                    }
                    return replacement;
                }
                if (reference is ArrayType array) {
                    var replacement = new ArrayType(Replace(array.ElementType), array.Rank);
                    for (int i = 0; i < array.Dimensions.Count; i++) {
                        replacement.Dimensions[i] = array.Dimensions[i];
                    }
                    return replacement;
                }
                if (reference is ByReferenceType byReference) {
                    return new ByReferenceType(Replace(byReference.ElementType));
                }
                if (reference is PointerType pointer) {
                    return new PointerType(Replace(pointer.ElementType));
                }
                if (reference is PinnedType pinned) {
                    return new PinnedType(Replace(pinned.ElementType));
                }
                if (reference is SentinelType sentinel) {
                    return new SentinelType(Replace(sentinel.ElementType));
                }
                if (reference is RequiredModifierType required) {
                    return new RequiredModifierType(Replace(required.ModifierType), Replace(required.ElementType));
                }
                if (reference is OptionalModifierType optional) {
                    return new OptionalModifierType(Replace(optional.ModifierType), Replace(optional.ElementType));
                }
                if (reference is FunctionPointerType functionPointer) {
                    var replacement = new FunctionPointerType {
                        CallingConvention = functionPointer.CallingConvention,
                        HasThis = functionPointer.HasThis,
                        ExplicitThis = functionPointer.ExplicitThis,
                        ReturnType = Replace(functionPointer.ReturnType)
                    };
                    foreach (ParameterDefinition parameter in functionPointer.Parameters) {
                        replacement.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes,
                            Replace(parameter.ParameterType)));
                    }
                    foreach (GenericParameter parameter in functionPointer.GenericParameters) {
                        replacement.GenericParameters.Add(parameter);
                    }
                    return replacement;
                }
                return reference;
            }

            void ReplaceSignature(IMethodSignature signature) {
                signature.ReturnType = Replace(signature.ReturnType);
                foreach (ParameterDefinition parameter in signature.Parameters) {
                    parameter.ParameterType = Replace(parameter.ParameterType);
                }
            }

            MethodReference ReplaceMethod(MethodReference reference) {
                if (reference is GenericInstanceMethod instance) {
                    var replacement = new GenericInstanceMethod(ReplaceMethod(instance.ElementMethod));
                    foreach (TypeReference argument in instance.GenericArguments) {
                        replacement.GenericArguments.Add(Replace(argument));
                    }
                    return replacement;
                }
                reference.DeclaringType = Replace(reference.DeclaringType);
                ReplaceSignature(reference);
                return reference;
            }

            static IEnumerable<TypeDefinition> EnumerateTypes(IEnumerable<TypeDefinition> types) {
                foreach (TypeDefinition type in types) {
                    yield return type;
                    foreach (TypeDefinition nested in EnumerateTypes(type.NestedTypes)) {
                        yield return nested;
                    }
                }
            }
        }
    }
}
