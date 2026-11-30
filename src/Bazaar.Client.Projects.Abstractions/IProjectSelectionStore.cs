namespace Bazaar.Client.Projects;

/// <summary>Remembers the project the person picked last on this device. Remembering is a convenience: a store never throws from either method.</summary>
public interface IProjectSelectionStore
{
    /// <summary>The remembered project, or null when none is remembered or the store cannot be read.</summary>
    Guid? Load();

    /// <summary>Remembers the project. Returns false when the store cannot be written.</summary>
    bool Save(Guid projectId);
}
