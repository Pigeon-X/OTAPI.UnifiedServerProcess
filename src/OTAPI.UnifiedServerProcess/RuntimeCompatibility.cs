using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
using System.Linq;

namespace OTAPI.UnifiedServerProcess;

/// <summary>Fix the post-rewrite contracts of the pinned 1.4.6.2 server.</summary>
public static class RuntimeCompatibility
{
    public static void Apply(ModuleDefinition module)
    {
        var generator = module.GetType("Terraria.WorldBuilding.WorldGenerator");
        var hash = generator.NestedTypes.SelectMany(t => t.Methods)
            .Single(m => m.Name.Contains("<HashWorld>") && m.HasBody);
        var storage = hash.Body.Instructions.Select(i => i.Operand).OfType<FieldReference>()
            .Single(f => f.Name == "tile" && f.FieldType.FullName == "Terraria.TileCollection");
        FixHashLocal(hash, storage.FieldType);

        var send = module.GetType("Terraria.NetMessageSystemContext").Methods
            .Single(m => m.Name == "mfwh_orig_SendData");
        GuardKickAddress(send);
        Console.WriteLine("Validated world hash tile storage and disconnect logging.");
    }

    public static void FixHashLocal(MethodDefinition hash, TypeReference collection)
    {
        // The upstream callback caches Main.tile in a legacy rank-two array
        // local. The field and indexer now use TileCollection. Keeping the
        // wrong local type can crash optimized parallel hashing in the JIT.
        var local = hash.Body.Variables.Single(v =>
            v.VariableType.FullName is "Terraria.TileData[,]" or "Terraria.TileCollection");
        local.VariableType = collection;
    }

    public static void GuardKickAddress(MethodDefinition send)
    {
        // The address is used only for the console. A peer may already have
        // closed. Preserve packet serialization and the termination request.
        var key = send.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr &&
            (string)i.Operand == "CLI.ClientWasBooted");
        var getter = send.Body.Instructions.SkipWhile(i => i != key).Take(12)
            .First(i => i.Operand is MethodReference { Name: "get_Socket" });
        var address = getter.Next;
        var format = address.Next;
        if (address.Operand is not MethodReference { Name: "GetRemoteAddress" } ||
            format.Operand is not MethodReference { Name: "ToString" })
            throw new InvalidOperationException("Unknown OTAPI disconnect address expression.");
        var il = send.Body.GetILProcessor();
        var end = format.Next;
        foreach (var target in new[] { address, format })
        {
            il.InsertBefore(target, il.Create(OpCodes.Dup));
            il.InsertBefore(target, il.Create(OpCodes.Brtrue, target));
            il.InsertBefore(target, il.Create(OpCodes.Pop));
            il.InsertBefore(target, il.Create(OpCodes.Ldstr, "(disconnected)"));
            il.InsertBefore(target, il.Create(OpCodes.Br, end));
        }
    }
}