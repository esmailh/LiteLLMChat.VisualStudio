using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace LiteLLM.Core;

/// <summary>Validated, immutable task data; a role is not a grant of tool permissions.</summary>
public sealed class DelegationTask
{
    internal DelegationTask(string id, string title, string description, string role,
        IEnumerable<string> dependencies, IEnumerable<string> acceptanceCriteria)
    {
        Id = id;
        Title = title;
        Description = description;
        Role = role;
        Dependencies = new ReadOnlyCollection<string>(dependencies.ToList());
        AcceptanceCriteria = new ReadOnlyCollection<string>(acceptanceCriteria.ToList());
    }

    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public string Role { get; }
    public IReadOnlyList<string> Dependencies { get; }
    public IReadOnlyList<string> AcceptanceCriteria { get; }
}
