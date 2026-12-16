using Mono.Cecil;
using OTAPI.UnifiedServerProcess.Core.Analysis.MethodCallAnalysis;
using OTAPI.UnifiedServerProcess.Core.FunctionalFeatures;
using OTAPI.UnifiedServerProcess.Core.Patching.Framework;
using OTAPI.UnifiedServerProcess.Extensions;
using OTAPI.UnifiedServerProcess.Loggers;
using System.Linq;

namespace OTAPI.UnifiedServerProcess.Core.Patching.SimplePatching
{
    public class SetThreadStatePatcher(ILogger logger, ModuleDefinition module, MethodCallGraph callGraph) : Patcher(logger), IMethodCheckCacheFeature
    {
        public MethodCallGraph MethodCallGraph => callGraph;
        public override string Name => nameof(SetThreadStatePatcher);

        public override void Patch() {
            TypeDefinition main = module.GetType("Terraria.Main");
            MethodDefinition neverSleep = main.Methods.SingleOrDefault(method => method.Name == "mfwh_NeverSleep")
                ?? main.GetMethod("NeverSleep");
            MethodDefinition canSleep = main.Methods.SingleOrDefault(method => method.Name == "mfwh_YouCanSleepNow")
                ?? main.GetMethod("YouCanSleepNow");
            this.ForceOverrideContextBoundCheck(neverSleep, true);
            this.ForceOverrideContextBoundCheck(canSleep, true);
        }
    }
}
