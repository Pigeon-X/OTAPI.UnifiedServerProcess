using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class MessageBufferModTests
{
    [Fact]
    public void SelectsTheRawThreeParameterGetDataMethod() {
        string inputPath = Path.Combine(AppContext.BaseDirectory, "OTAPI.dll");
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(inputPath);
        ModuleDefinition module = assembly.MainModule;
        TypeDefinition messageBuffer = Assert.IsType<TypeDefinition>(module.GetType("Terraria.MessageBuffer"));
        MethodDefinition getData = Assert.Single(messageBuffer.Methods.Where(method => method.Name == "GetData"));

        Assert.Equal("1.4.6.2", assembly.Name.Version.ToString());
        Assert.Equal(3, getData.Parameters.Count);
        Assert.Equal("System.Int32", getData.Parameters[0].ParameterType.FullName);
        Assert.Equal("System.Int32", getData.Parameters[1].ParameterType.FullName);
        Assert.Equal("System.Int32&", getData.Parameters[2].ParameterType.FullName);
        Assert.Contains(getData.Body.Instructions, instruction =>
            instruction.Operand is MethodReference reference &&
            reference.DeclaringType.FullName == "Terraria.MessageBuffer" &&
            reference.Name == "ResetReader" &&
            reference.Parameters.Count == 0);

        string source = File.ReadAllText(FindMessageBufferModSource());
        Assert.Contains("method.Name == \"GetData\" && method.Parameters.Count == 3", source);
    }

    private static string FindMessageBufferModSource() {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent) {
                string candidate = Path.Combine(directory.FullName,
                    "src", "OTAPI.UnifiedServerProcess", "Mods", "MessageBufferMod.cs");
                if (File.Exists(candidate)) {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException("Could not locate the MessageBufferMod source for its regression assertion.");
    }
}
