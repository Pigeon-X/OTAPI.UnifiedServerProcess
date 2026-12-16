using System.IO;

namespace OTAPI.UnifiedServerProcess
{
    internal class Program
    {
        static void Main(string[] args) {
            string? inputAssemblyPath = args.Length == 0 ? null : Path.GetFullPath(args[0]);
            DirectoryInfo outputDir = args.Length < 2
                ? new DirectoryInfo(Path.Combine(Directory.GetCurrentDirectory(), "output"))
                : new DirectoryInfo(Path.GetFullPath(args[1]));
            new PatchExecutor().Patch(outputDir, inputAssemblyPath);
        }
    }
}
