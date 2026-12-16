using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class SectionsFieldModTests
{
    [Fact]
    public void ValidatesContextApiAndUsesUniqueHelperForLegacyPath() {
        string sourcePath = FindSectionsFieldModSource();
        string source = File.ReadAllText(sourcePath);

        Assert.Contains("if (worldGenSystemContext is not null)", source);
        Assert.Contains("SectionsFieldMod skipped: context APIs already resize and reset section arrays.", source);
        Assert.Contains("class SectionsFieldModHelper", source);
        Assert.Contains("ResetAndResizeLegacy", source);
        Assert.DoesNotContain("class SectionsHelper", source);
        Assert.Contains("UnifiedServerProcess.SectionsHelper", source);
        Assert.Contains("Terraria.WorldGenSystemContext", source);
        Assert.Contains("Terraria.DataStructures.ActiveSectionsSystemContext", source);
        Assert.Contains("Terraria.GameContent.LeashedEntitySystemContext", source);
    }

    private static string FindSectionsFieldModSource() {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory }) {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent) {
                string candidate = Path.Combine(directory.FullName,
                    "src", "OTAPI.UnifiedServerProcess", "Mods", "SectionsFieldMod.cs");
                if (File.Exists(candidate)) {
                    return candidate;
                }
            }
        }

        throw new FileNotFoundException("Could not locate the SectionsFieldMod source for its regression assertion.");
    }
}
