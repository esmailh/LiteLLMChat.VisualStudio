using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LiteLLM.Core.Orchestration;

/// <summary>Plain local JSON, not a credential store. The host chooses a private application-data directory.
/// Loading never starts work; in-flight work becomes interrupted and requires explicit user-authorized Resume.</summary>
public sealed partial class WorkflowStore
{
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxFiles = 128;
    private readonly string _directory;
    private readonly object _sync = new object();
    private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
    {
        TypeNameHandling = TypeNameHandling.None,
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        MaxDepth = 32,
        MissingMemberHandling = MissingMemberHandling.Error
    };

    public WorkflowStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("A workflow store directory is required.");
        _directory = Path.GetFullPath(directory);
    }

    public void Save(WorkflowSnapshot snapshot)
    {
        SaveCore(snapshot, null);
    }

    /// <summary>Compare-and-swap a complete snapshot. Callers must retain the returned revision.</summary>
    public WorkflowSnapshot SaveVersioned(WorkflowSnapshot snapshot)
    {
        return SaveCore(snapshot, snapshot.Revision);
    }

    private WorkflowSnapshot SaveCore(WorkflowSnapshot snapshot, long? expectedRevision)
    {
        snapshot = WorkflowSnapshot.Copy(snapshot);
        snapshot.Validate();
        var path = FilePath(snapshot.Definition.Id);
        lock (_sync)
        {
            Directory.CreateDirectory(_directory);
            RefuseReparsePoint(_directory);
            RefuseReparsePoint(path + ".write-lock");
            using (var writeLock = new FileStream(path + ".write-lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
            RefuseReparsePoint(path + ".write-lock");
            var previous = File.Exists(path) ? ReadSnapshot(path, snapshot.Definition.Id) : null;
            if (previous != null && previous.Version == 2 && expectedRevision == null)
                throw new InvalidOperationException("Versioned workflows require a revision-checked save.");
            if (expectedRevision.HasValue && expectedRevision.Value != (previous?.Revision ?? 0))
                throw new InvalidOperationException("Workflow revision conflict; reload before updating.");
            if (previous != null && previous.Version == 2)
                WorkflowStateAuthorization.ValidateCommittedChange(previous, snapshot);
            if (expectedRevision.HasValue)
            {
                snapshot.Version = 2;
                snapshot.Revision = checked((previous?.Revision ?? 0) + 1);
            }
            var bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(snapshot, Settings));
            if (bytes.Length > MaxFileBytes) throw new InvalidDataException("Workflow exceeds the store's 16 MiB limit.");
            if (!File.Exists(path) && Directory.EnumerateFiles(_directory, "*.json").Take(MaxFiles).Count() >= MaxFiles)
                throw new InvalidDataException("Workflow store is full; remove a saved workflow before saving another.");
            RefuseReparsePoint(path);
            RefuseReparsePoint(path + ".bak");
            AtomicFile.WriteAllBytes(path, bytes, path + ".bak", staged => ReadSnapshot(staged, snapshot.Definition.Id));
            return snapshot;
            }
        }
    }

    /// <summary>Held for an entire scheduling run, not merely a write. Another IDE cannot resume this workflow.</summary>
    public IDisposable AcquireExecutionLease(string id)
    {
        var path = FilePath(id) + ".execution-lock";
        Directory.CreateDirectory(_directory);
        RefuseReparsePoint(_directory);
        RefuseReparsePoint(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public WorkflowSnapshot LoadLastValid(string id, out bool usedBackup)
    {
        usedBackup = false;
        var path = FilePath(id);
        RefuseReparsePoint(_directory);
        try { return ReadSnapshot(path, id); }
        catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException)
        {
            var backup = ReadSnapshot(path + ".bak", id);
            usedBackup = true;
            return backup;
        }
    }

    public string[] ListIds()
    {
        if (!Directory.Exists(_directory)) return Array.Empty<string>();
        RefuseReparsePoint(_directory);
        return Directory.EnumerateFiles(_directory, "*.json")
            .Select(p => Path.GetFileNameWithoutExtension(p)).ToArray();
    }

    /// <summary>An immutable, validated whole-workflow checkpoint. Orphans after a crash are inspection-only.</summary>
    public string CreateCheckpoint(WorkflowSnapshot snapshot)
    {
        snapshot.Validate();
        var directory = FilePath(snapshot.Definition.Id) + ".checkpoints";
        RefuseReparsePoint(_directory);
        RefuseReparsePoint(directory);
        Directory.CreateDirectory(directory);
        if (Directory.EnumerateFiles(directory, "*.json").Take(2048).Count() >= 2048)
            throw new InvalidDataException("Checkpoint limit reached; execution was not advanced.");
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, id + ".json");
        var payload = JsonConvert.SerializeObject(snapshot, Settings);
        var record = new WorkflowCheckpoint { Id = id, WorkflowId = snapshot.Definition.Id, Payload = payload, Digest = Digest(payload) };
        var bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(record, Settings));
        if (bytes.Length > MaxFileBytes) throw new InvalidDataException("Checkpoint exceeds size limit.");
        AtomicFile.WriteAllBytes(path, bytes);
        LoadCheckpoint(snapshot.Definition.Id, id);
        return id;
    }

    public WorkflowSnapshot LoadCheckpoint(string workflowId, string checkpointId)
    {
        if (!Guid.TryParseExact(checkpointId, "N", out _)) throw new ArgumentException("Invalid checkpoint identity.");
        var path = Path.Combine(FilePath(workflowId) + ".checkpoints", checkpointId + ".json");
        RefuseReparsePoint(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length > MaxFileBytes) throw new InvalidDataException("Checkpoint exceeds size limit.");
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            using (var json = new JsonTextReader(reader) { MaxDepth = 32 })
            {
                try
                {
                    var document = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (json.Read()) throw new InvalidDataException("Trailing checkpoint data.");
                    var record = document.ToObject<WorkflowCheckpoint>(JsonSerializer.Create(Settings));
                    if (record == null || record.Version != 1 || record.Id != checkpointId || record.WorkflowId != workflowId ||
                        record.Payload == null || record.Digest != Digest(record.Payload)) throw new InvalidDataException("Invalid checkpoint integrity or identity.");
                    var snapshot = JsonConvert.DeserializeObject<WorkflowSnapshot>(record.Payload, Settings);
                    if (snapshot == null || snapshot.Definition?.Id != workflowId) throw new InvalidDataException("Checkpoint workflow mismatch.");
                    snapshot.Validate();
                    return snapshot;
                }
                catch (JsonException ex) { throw new InvalidDataException("Invalid checkpoint JSON.", ex); }
                catch (ArgumentException ex) { throw new InvalidDataException("Invalid checkpoint state.", ex); }
            }
        }
    }

    private static string Digest(string payload)
    {
        using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>Inspection only: an orphan checkpoint does not authorize replay or override a committed snapshot.</summary>
    public WorkflowSnapshot? LatestValidCheckpoint(string workflowId)
    {
        var directory = FilePath(workflowId) + ".checkpoints";
        RefuseReparsePoint(directory);
        if (!Directory.Exists(directory)) return null;
        WorkflowSnapshot? latest = null;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Take(2048))
        {
            try
            {
                var candidate = LoadCheckpoint(workflowId, Path.GetFileNameWithoutExtension(path));
                if (latest == null || candidate.Revision > latest.Revision ||
                    (candidate.Revision == latest.Revision && candidate.UpdatedUtc > latest.UpdatedUtc)) latest = candidate;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is ArgumentException) { }
        }
        return latest;
    }

    private static WorkflowSnapshot ReadSnapshot(string path, string id)
    {
        RefuseReparsePoint(path);
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaxFileBytes) throw new InvalidDataException("Saved workflow exceeds the 16 MiB limit.");
                using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
                using (var json = new JsonTextReader(reader) { MaxDepth = 32, DateParseHandling = DateParseHandling.None })
                {
                    var document = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    if (document.DescendantsAndSelf().Any(t => t.Type == JTokenType.Comment)) throw new InvalidDataException("Comments are not workflow data.");
                    if (json.Read()) throw new InvalidDataException("Trailing workflow data.");
                    var snapshot = document.ToObject<WorkflowSnapshot>(JsonSerializer.Create(Settings));
                    if (snapshot == null || snapshot.Definition?.Id != id) throw new InvalidDataException("Workflow identity mismatch.");
                    snapshot.Validate();
                    return snapshot;
                }
            }
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid workflow JSON.", ex); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid workflow state.", ex); }
    }

    public WorkflowSnapshot? Load(string id)
    {
        var path = FilePath(id);
        lock (_sync)
        {
            if (!File.Exists(path)) return null;
            RefuseReparsePoint(_directory);
            RefuseReparsePoint(path);
            try
            {
                var snapshot = ReadSnapshot(path, id);
                if (snapshot.State == WorkflowState.Running || snapshot.State == WorkflowState.Paused)
                    WorkflowTransitions.Move(snapshot, WorkflowState.Interrupted);
                foreach (var task in snapshot.Tasks.Where(t => t.State == WorkflowTaskState.Running))
                {
                    foreach (var attempt in task.History.Where(a => a.State == WorkflowAttemptState.Running))
                    {
                        WorkflowTransitions.Finish(attempt, WorkflowAttemptState.Interrupted);
                    }
                    WorkflowTransitions.Move(snapshot, task, WorkflowTaskState.Interrupted);
                    task.Result = TaskExecutionResult.Failure(TaskFailureKind.Interrupted,
                        "Execution was interrupted; its side effects are unknown. Explicit resume is required before rerunning.");
                    if (snapshot.State != WorkflowState.Interrupted) WorkflowTransitions.Move(snapshot, WorkflowState.Interrupted);
                }
                snapshot.Validate();
                return snapshot;
            }
            catch (JsonException ex) { throw new InvalidDataException("Saved workflow is not valid workflow JSON.", ex); }
            catch (ArgumentException ex) { throw new InvalidDataException("Saved workflow failed validation.", ex); }
        }
    }

    private string FilePath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 || id.Any(c => !((c >= 'a' && c <= 'z') ||
            (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_')))
            throw new ArgumentException("Workflow storage ids contain only ASCII letters, digits, hyphens and underscores.");
        return Path.Combine(_directory, id + ".json");
    }

    private static void RefuseReparsePoint(string path)
    {
        // Check every existing ancestor; a safe filename alone does not confine a junction-backed directory.
        for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Workflow storage does not follow reparse points.");
    }
}
