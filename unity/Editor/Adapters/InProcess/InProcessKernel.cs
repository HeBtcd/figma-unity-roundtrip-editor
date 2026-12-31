using System.Collections.Generic;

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

        internal static StatusResult GetStatus(Workspace ws, bool refresh = false) =>
            InProcessSession.GetStatus(ws, refresh);

        internal static TreeResult GetTree(Workspace ws, bool refresh = false, bool includeInternal = false) =>
            InProcessSession.GetTree(ws, refresh, includeInternal);

        internal static FieldsResult GetFields(Workspace ws, string nodeId, bool sourceOnly = false, bool refresh = false) =>
            InProcessSession.GetFields(ws, nodeId, sourceOnly, refresh);

        internal static PreviewResult GetPreview(Workspace ws, string nodeId, bool refresh = false) =>
            InProcessTarget.GetPreview(ws, nodeId, refresh);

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
