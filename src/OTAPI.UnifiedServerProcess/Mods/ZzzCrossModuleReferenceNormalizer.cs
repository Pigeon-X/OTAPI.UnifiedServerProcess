#pragma warning disable CS8321 // Local function is declared but never used
#pragma warning disable CS0436 // Type conflicts with imported type
using ModFramework;
using OTAPI.UnifiedServerProcess;
using System;
using System.Collections.Generic;
using System.Linq;

[Modification(ModType.PreWrite, "Import cross-module references", ModPriority.Early)]
[MonoMod.MonoModIgnore]
void ImportCrossModuleReferences(ModFwModder modder) {
    RuntimeCompatibility.Apply(modder.Module);
    int imported = PatchExecutor.ImportCrossModuleReferences(modder.Module);
    Console.WriteLine($"Imported {imported} cross-module references");
    var detachedSignatures = new HashSet<string>(StringComparer.Ordinal);
    foreach (var type in EnumerateTypes(modder.Module.Types)) {
        foreach (var method in type.Methods) {
            if (!method.HasBody) {
                continue;
            }
            foreach (var instruction in method.Body.Instructions) {
                if (instruction.Operand is Mono.Cecil.MethodReference reference) {
                    foreach (var detachedType in new[] { reference.ReturnType }
                        .Concat(reference.Parameters.Select(parameter => parameter.ParameterType))
                        .SelectMany(EnumerateTypeReferences)
                        .OfType<Mono.Cecil.TypeDefinition>()
                        .Where(candidate => candidate.Module is null)) {
                        detachedSignatures.Add($"caller={method.FullName} target={reference.FullName} type={detachedType.FullName}");
                    }
                }
                else if (instruction.Operand is Mono.Cecil.FieldReference field) {
                    foreach (var detachedType in EnumerateTypeReferences(field.FieldType)
                        .OfType<Mono.Cecil.TypeDefinition>()
                        .Where(candidate => candidate.Module is null)) {
                        detachedSignatures.Add($"caller={method.FullName} target={field.FullName} type={detachedType.FullName}");
                    }
                }
            }
        }
    }
    Console.WriteLine($"Detached signature references: {detachedSignatures.Count}");
    foreach (string signature in detachedSignatures) {
        Console.WriteLine($"DETACHED_SIGNATURE {signature}");
    }
}

System.Collections.Generic.IEnumerable<Mono.Cecil.TypeDefinition> EnumerateTypes(
    System.Collections.Generic.IEnumerable<Mono.Cecil.TypeDefinition> types) {
    foreach (var type in types) {
        yield return type;
        foreach (var nested in EnumerateTypes(type.NestedTypes)) {
            yield return nested;
        }
    }
}

System.Collections.Generic.IEnumerable<Mono.Cecil.TypeReference> EnumerateTypeReferences(Mono.Cecil.TypeReference type) {
    yield return type;
    if (type is Mono.Cecil.TypeSpecification specification) {
        foreach (var nested in EnumerateTypeReferences(specification.ElementType)) {
            yield return nested;
        }
    }
    if (type is Mono.Cecil.GenericInstanceType instance) {
        foreach (var argument in instance.GenericArguments) {
            foreach (var nested in EnumerateTypeReferences(argument)) {
                yield return nested;
            }
        }
    }
}
