using System;
using System.IO;
using System.Text;
using System.Linq;
using Newtonsoft.Json;

namespace LiteLLM.Core.Orchestration;

public sealed partial class WorkflowStore
{
    public const int InlineResultChars = 16000;

    /// <summary>Publish immutable output before referring to it. Unpublished .tmp files never authorize recovery.</summary>
    public TaskExecutionResult PersistResult(string workflowId, TaskExecutionResult result)
    {
        result.Validate();
        if (result.ArtifactId.Length != 0) throw new InvalidDataException("Executor cannot supply a persisted artifact reference.");
        var json = JsonConvert.SerializeObject(result, Settings);
        if (json.Length <= InlineResultChars) return WorkflowSnapshot.Copy(result);
        var directory = FilePath(workflowId) + ".artifacts";
        RefuseReparsePoint(directory); Directory.CreateDirectory(directory);
        // Never reclaim uncertain output automatically. Refuse rather than grow without a stated bound.
        if (Directory.EnumerateFiles(directory).Take(2048).Count() >= 2048)
            throw new InvalidDataException("Artifact limit reached (2048 files); execution was not advanced. Retain referenced artifacts and inspect orphan output before cleanup.");
        var bytes = new UTF8Encoding(false).GetBytes(json);
        if (bytes.Length > MaxFileBytes) throw new InvalidDataException("Execution artifact exceeds 16 MiB.");
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, id + ".json");
        AtomicFile.WriteAllBytes(path, bytes);
        var compact = new TaskExecutionResult { Status = result.Status, FailureKind = result.FailureKind, Verified = result.Verified,
            Summary = result.Summary.Length <= 2000 ? result.Summary : result.Summary.Substring(0, 2000) + "\n[Shortened; full result in artifact " + id + "]",
            ArtifactId = id, ArtifactDigest = Digest(json) };
        // Verification evidence must remain available without opening the full output.
        foreach (var item in result.Evidence) compact.Evidence.Add(item);
        foreach (var finding in result.Findings) compact.Findings.Add(WorkflowSnapshot.Copy(finding));
        return compact;
    }

    public TaskExecutionResult ReadResult(string workflowId, TaskExecutionResult result)
    {
        if (result.ArtifactId.Length == 0) return WorkflowSnapshot.Copy(result);
        if (!Guid.TryParseExact(result.ArtifactId, "N", out _)) throw new InvalidDataException("Invalid artifact identity.");
        var path = Path.Combine(FilePath(workflowId) + ".artifacts", result.ArtifactId + ".json");
        RefuseReparsePoint(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (stream.Length > MaxFileBytes) throw new InvalidDataException("Artifact exceeds size bound.");
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
            {
                var json = reader.ReadToEnd();
                if (Digest(json) != result.ArtifactDigest) throw new InvalidDataException("Artifact integrity mismatch.");
                var restored = JsonConvert.DeserializeObject<TaskExecutionResult>(json, Settings) ?? throw new InvalidDataException("Missing artifact result.");
                restored.Validate();
                if (restored.ArtifactId.Length != 0 || restored.Status != result.Status || restored.FailureKind != result.FailureKind || restored.Verified != result.Verified)
                    throw new InvalidDataException("Artifact result does not match workflow reference.");
                return restored;
            }
        }
    }
}
