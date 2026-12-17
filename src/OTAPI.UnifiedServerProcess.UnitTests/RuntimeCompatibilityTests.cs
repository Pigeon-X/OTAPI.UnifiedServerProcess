using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class RuntimeCompatibilityTests
{
    public static string? GetAddress(string? socket) => socket == "closed" ? null : socket;
    public static string? Socket(string? input) => input;

    [Fact]
    public void KickLoggingHandlesMissingEndpointsAndContinues()
    {
        using var m = ModuleDefinition.CreateModule("EndpointFixture", ModuleKind.Dll);
        var t = new TypeDefinition("Offline", "Log", TypeAttributes.Public, m.TypeSystem.Object);
        m.Types.Add(t);
        var get = new MethodDefinition("get_Socket", MethodAttributes.Public | MethodAttributes.Static, m.TypeSystem.String);
        var addr = new MethodDefinition("GetRemoteAddress", get.Attributes, m.TypeSystem.String);
        foreach (var method in new[] {get, addr}) {
            t.Methods.Add(method);
            method.Parameters.Add(new ParameterDefinition(m.TypeSystem.String));
            var body = method.Body.GetILProcessor();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Call, m.ImportReference(typeof(RuntimeCompatibilityTests).GetMethod(method == get ? nameof(Socket) : nameof(GetAddress))!));
            body.Emit(OpCodes.Ret);
        }
        var log = new MethodDefinition("Send", get.Attributes, m.TypeSystem.String);
        t.Methods.Add(log);
        log.Parameters.Add(new ParameterDefinition(m.TypeSystem.String));
        var il = log.Body.GetILProcessor();
        il.Emit(OpCodes.Ldstr, "CLI.ClientWasBooted");
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, get);
        il.Emit(OpCodes.Call, addr);
        il.Emit(OpCodes.Callvirt, m.ImportReference(typeof(object).GetMethod(nameof(ToString))!));
        il.Emit(OpCodes.Call, m.ImportReference(typeof(string).GetMethod("Concat", [typeof(string),typeof(string)])!));
        il.Emit(OpCodes.Ret);
        RuntimeCompatibility.GuardKickAddress(log);
        using var bytes = new MemoryStream();
        m.Write(bytes);
        var compiled = System.Reflection.Assembly.Load(bytes.ToArray()).GetType("Offline.Log")!
            .GetMethod("Send")!.CreateDelegate<Func<string?,string>>();
        Assert.Equal("CLI.ClientWasBootedpeer", compiled("peer"));
        Assert.Equal("CLI.ClientWasBooted(disconnected)", compiled("closed"));
        Assert.Equal("CLI.ClientWasBooted(disconnected)", compiled(null));
    }

    [Fact]
    public void HashWorldUsesTheFieldStorageType()
    {
        using var m = ModuleDefinition.CreateModule("Tiles", ModuleKind.Dll);
        var method = new MethodDefinition("Hash", MethodAttributes.Static, m.TypeSystem.Void);
        var fieldType = new TypeDefinition("Terraria", "TileCollection", TypeAttributes.Public);
        var tile = new TypeDefinition("Terraria", "TileData", TypeAttributes.Public);
        method.Body.Variables.Add(new VariableDefinition(new ArrayType(tile, 2)));
        method.Body.Variables.Add(new VariableDefinition(m.TypeSystem.Int32));
        RuntimeCompatibility.FixHashLocal(method, fieldType);
        Assert.Same(fieldType, method.Body.Variables[0].VariableType);
        Assert.Equal("System.Int32", method.Body.Variables[1].VariableType.FullName);
    }
}