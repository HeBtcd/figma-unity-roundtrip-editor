using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace F2U
{
    static class Kernel
    {
        const string NodeKey = "Roundtrip.Node";
        const string WorkspaceSyncMarker = "$wsSync";

        static string CliKey => "Roundtrip.Cli:" + ProjectRoot;
        static string AdapterKey => "Roundtrip.Adapter:" + ProjectRoot;

        static readonly object SessionLock = new object();
        static int nextReqId;
        static long monotonicEpoch;

        internal static readonly Dictionary<string, int> InProcessCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        internal static readonly Dictionary<string, int> SidecarCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        internal static int SidecarProcessStarts;

        internal static void RecordInProcess(string command)
        {
            lock (SessionLock)
            {
                InProcessCalls.TryGetValue(command, out var c);
                InProcessCalls[command] = c + 1;
            }
        }

        internal static void ResetCallCounts()
        {
            lock (SessionLock)
            {
                InProcessCalls.Clear();
                SidecarCalls.Clear();
                SidecarProcessStarts = 0;
            }
        }

        internal static int SidecarCallCount(params string[] commands)
        {
            lock (SessionLock)
            {
                var total = 0;
                foreach (var cmd in commands)
                    if (SidecarCalls.TryGetValue(cmd, out var n)) total += n;
                return total;
            }
        }

        internal static string CallSummary()
        {
            lock (SessionLock)
            {
                var inProc = string.Join(",", InProcessCalls.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"));
                var side = string.Join(",", SidecarCalls.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"));
                return $"inProcess=[{inProc}] sidecar=[{side}] sidecarStarts={SidecarProcessStarts} " +
                    $"importNorms={InProcess.DesignDocument.ImportNormalizations} " +
                    $"parseMs={InProcess.InProcessKernel.LastParseMs:F1} treeMs={InProcess.InProcessKernel.LastTreeMs:F1} " +
                    $"fieldsMs={InProcess.InProcessKernel.LastFieldsMs:F1} syncMs={InProcess.InProcessKernel.LastSyncMs:F1}";
            }
        }

        public static long Epoch => Interlocked.Read(ref monotonicEpoch);

        [InitializeOnLoadMethod]
        static void HookLifecycle()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= OnShutdownEvent;
            AssemblyReloadEvents.beforeAssemblyReload += OnShutdownEvent;
            EditorApplication.quitting -= OnShutdownEvent;
            EditorApplication.quitting += OnShutdownEvent;
        }

        static void OnShutdownEvent()
        {
            if (InProcessCalls.Count > 0 || SidecarCalls.Count > 0)
                UnityEngine.Debug.Log("F2U Kernel " + CallSummary());
            ClearIrCache();
            InProcess.InProcessKernel.ClearCaches();
        }

        public static string Node
        {
            get => EditorPrefs.GetString(NodeKey, "node");
            set => EditorPrefs.SetString(NodeKey, value);
        }

        public static string Adapter
        {
            get
            {
                var overridePath = EditorPrefs.GetString(AdapterKey, "");
                if (!string.IsNullOrEmpty(overridePath)) return overridePath.Replace('\\', '/');
                var envPath = Environment.GetEnvironmentVariable("F2U_ADAPTER");
                if (!string.IsNullOrWhiteSpace(envPath)) return envPath.Trim().Replace('\\', '/');
                var bundled = Path.GetFullPath(Path.Combine(PackageRoot(), "..", "node_modules", "figma-adapter", "translator", "translator.bundle.mjs")).Replace('\\', '/');
                return File.Exists(bundled) ? bundled : null;
            }
            set
            {
                if (string.IsNullOrWhiteSpace(value)) EditorPrefs.DeleteKey(AdapterKey);
                else EditorPrefs.SetString(AdapterKey, value.Trim().Replace('\\', '/'));
            }
        }

        public static string ProjectRoot => Path.GetDirectoryName(UnityEngine.Application.dataPath).Replace('\\', '/');
        public static string WorkDirectory => ProjectRoot + "/Library/Roundtrip";

        public static string Cli
        {
            get
            {
                var overridePath = EditorPrefs.GetString(CliKey, "");
                if (!string.IsNullOrEmpty(overridePath)) return overridePath.Replace('\\', '/');
                return cli ??= Path.GetFullPath(Path.Combine(PackageRoot(), "..", "render", "figma-render.mjs")).Replace('\\', '/');
            }
        }

        static string cli;

        static string PackageRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
        {
            var host = Path.GetDirectoryName(source);
            if (!string.IsNullOrEmpty(host) && File.Exists(source)) return Path.GetDirectoryName(Path.GetDirectoryName(host));
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Kernel).Assembly);
            return package != null ? package.resolvedPath : ProjectRoot;
        }

        internal static string PackageRootPath => PackageRoot().Replace('\\', '/');

        public static readonly Queue<string> Recent = new Queue<string>();
        static List<((string path, string frame, long stamp, long size) key, Map ir)> frames = new();

        internal static void ClearIrCache() => frames = new();

        internal static void NotifyPathsInvalidated(IEnumerable<string> paths)
        {
            if (paths == null) return;
            InProcess.InProcessKernel.Invalidate(paths);
            lock (SessionLock) ClearIrCache();
        }

        public static Dictionary<string, object> Request(Workspace workspace) =>
            new Dictionary<string, object> { [WorkspaceSyncMarker] = true };

        public static Task<Dictionary<string, object>> RenderIr(string docPath, string frameId)
        {
            if (string.IsNullOrEmpty(docPath) || string.IsNullOrEmpty(frameId)) return Task.FromResult<Map>(null);
            var abs = Path.IsPathRooted(docPath) ? docPath : Path.GetFullPath(Path.Combine(ProjectRoot, docPath));
            abs = abs.Replace('\\', '/');
            var file = new FileInfo(abs);
            if (!file.Exists) return Task.FromResult<Map>(null);
            var key = (abs, frameId, file.LastWriteTimeUtc.Ticks, file.Length);
            var cache = frames;
            var index = cache.FindIndex(item => item.key == key);
            if (index >= 0)
            {
                var hit = cache[index];
                cache.RemoveAt(index);
                cache.Add(hit);
                return Task.FromResult(hit.ir);
            }

            var renderScript = Path.GetFullPath(Path.Combine(PackageRoot(), "..", "render", "figma-render.mjs")).Replace('\\', '/');
            if (!File.Exists(renderScript)) return Task.FromResult<Map>(null);

            var cachedResolved = InProcess.DesignDocument.ResolvedCachePath(abs, WorkDirectory);
            var inputJson = File.Exists(cachedResolved) ? cachedResolved : abs;
            if (!inputJson.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return Task.FromResult<Map>(null);

            var psi = new ProcessStartInfo
            {
                FileName = Node,
                Arguments = KernelArgs.Join(renderScript, inputJson, frameId),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            return Task.Run(() =>
            {
                try
                {
                    using var proc = Process.Start(psi);
                    if (proc == null) return null;
                    var output = proc.StandardOutput.ReadToEnd();
                    var err = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(60000)) { try { proc.Kill(); } catch { } return null; }
                    if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
                    {
                        if (!string.IsNullOrEmpty(err)) UnityEngine.Debug.LogWarning($"F2U RenderIr failed for '{abs}#{frameId}': {err}");
                        return null;
                    }
                    var ir = Json.Parse(output).Obj();
                    if (ir != null)
                    {
                        lock (SessionLock)
                        {
                            cache.Add((key, ir));
                            if (cache.Count > 32) cache.RemoveAt(0);
                        }
                    }
                    return ir;
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogWarning($"F2U RenderIr failed for '{abs}#{frameId}': {ex.Message}");
                    return null;
                }
            });
        }

        public static Task<Dictionary<string, object>> Run(string command, Dictionary<string, object> request, Ticket ticket, int ticketId) =>
            RunCore(command, request, ticket != null ? () => ticket.Current(ticketId) : (Func<bool>)null);

        public static Task<Dictionary<string, object>> Run(string command, Dictionary<string, object> request, Func<bool> wanted = null) =>
            RunCore(command, request, wanted);

        static Task<Dictionary<string, object>> RunCore(string command, Dictionary<string, object> request, Func<bool> wanted)
        {
            if (wanted != null && !wanted()) return Task.FromResult(Superseded());
            var sw = Stopwatch.StartNew();
            var payload = request != null ? new Dictionary<string, object>(request) : new Dictionary<string, object>();
            payload.Remove(WorkspaceSyncMarker);
            var id = Interlocked.Increment(ref nextReqId);
            RecordInProcess(command);
            Map answer;
            switch (command)
            {
                case "status":
                case "tree":
                case "fields":
                case "preview":
                    answer = InProcess.InProcessKernel.Handle(command, payload, Workspace.instance);
                    break;
                case "read-companions":
                case "export-design":
                    answer = InProcess.InProcessExport.Handle(command, payload);
                    break;
                default:
                    answer = new Map { ["ok"] = false, ["error"] = $"unknown in-process command '{command}'" };
                    break;
            }
            Interlocked.Increment(ref monotonicEpoch);
            Recent.Enqueue($"{command}#{id} inproc total={sw.ElapsedMilliseconds}ms");
            while (Recent.Count > 40) Recent.Dequeue();
            return Task.FromResult(wanted != null && !wanted() ? Superseded() : answer);
        }

        internal static void ShutdownSidecar() { }

        static Dictionary<string, object> Superseded() => new Dictionary<string, object>
        {
            ["ok"] = false,
            ["superseded"] = true,
        };
    }
}
