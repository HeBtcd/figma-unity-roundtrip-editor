using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U.InProcess
{
    static class InProcessKernel
    {
        internal static double LastParseMs => InProcessSource.LastParseMs;
        internal static double LastTreeMs => InProcessSession.LastTreeMs;
        internal static double LastFieldsMs => InProcessSession.LastFieldsMs;
        internal static double LastSyncMs => InProcessSession.LastSyncMs;

        internal static void ClearCaches() => InProcessSession.ClearCaches();
        internal static void Invalidate(IEnumerable<string> paths) => InProcessSession.Invalidate(paths);

        public static Map Handle(string command, Map req, Workspace ws) => InProcessSession.Handle(command, req, ws);

        internal static List<(string Key, List<string> Types)> ComponentRules(
            Workspace ws, IEnumerable<(string NodeId, string Key)> selection) =>
            InProcessSession.ComponentRules(ws, selection);

        internal static SyncPlanResult PlanSync(
            Workspace ws, bool fresh = false, string componentRoot = null, string refreshMaster = null,
            List<string> componentSlots = null, List<string> additiveTypes = null) =>
            InProcessSession.PlanSync(ws, fresh, componentRoot, refreshMaster, componentSlots, additiveTypes);

        internal static ComponentPlanResult PlanComponents(
            Workspace ws, string nodeId, IEnumerable<string> explicitComponents, IEnumerable<string> expandedKeys,
            List<string> additiveTypes = null) =>
            InProcessTarget.PlanComponents(ws, nodeId, explicitComponents, expandedKeys, additiveTypes);

        internal static StructurePlanResult PlanStructures(
            Workspace ws, IReadOnlyList<string> structureKeys, bool mastersOnly,
            Dictionary<string, string> masterFingerprints, List<string> additiveTypes) =>
            InProcessTarget.PlanStructures(ws, structureKeys, mastersOnly, masterFingerprints, additiveTypes);

        internal static AddPlan PlanAdd(
            Workspace ws, string nodeId, string into, bool refresh = false,
            string componentRoot = null, string refreshMaster = null, bool planMaster = false,
            List<string> additiveTypes = null, List<string> componentSlots = null) =>
            InProcessTarget.PlanAdd(ws, nodeId, into, refresh, componentRoot, refreshMaster, planMaster, additiveTypes, componentSlots);
    }
}
