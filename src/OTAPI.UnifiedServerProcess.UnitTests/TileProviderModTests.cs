using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class TileProviderModTests
{
    [Fact]
    public void SkipsLegacyRewriteOnlyForCompleteTileDataContractAndPreservesLegacyPath() {
        string source = File.ReadAllText(FindTileProviderModSource());

        Assert.Contains("modder.Module.GetType(\"Terraria.ITile\") is null", source);
        Assert.Contains("HasCurrentTileContract(modder.Module)", source);
        Assert.Contains("Terraria.TileData", source);
        Assert.Contains("Terraria.RefTileData", source);
        Assert.Contains("Terraria.TileCollection", source);
        Assert.Contains("Terraria.MainSystemContext", source);
        Assert.Contains("module.GetTypeReferences().Any(type => type.FullName == \"Terraria.ITile\")", source);
        Assert.Contains("new TileSystemPatchLogic(modder).Patch();", source);
        Assert.Contains("Terraria.ITile is absent and the current TileData/RefTileData/TileCollection contract is incomplete.", source);
    }

    private static string FindTileProviderModSource() {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent) {
                string candidate = Path.Combine(directory.FullName,
                    "src", "OTAPI.UnifiedServerProcess", "Mods", "TileProviderMod.cs");
                if (File.Exists(candidate)) {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException("Could not locate the TileProviderMod source for its regression assertion.");
    }
}
