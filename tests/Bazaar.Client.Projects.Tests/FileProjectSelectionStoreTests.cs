using Bazaar.Client.Projects;

namespace Bazaar.Client.Projects.Tests;

public class FileProjectSelectionStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bazaar-projects-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Nothing to clean up.
        }
    }

    [Fact]
    public void A_saved_project_is_loaded_back_by_a_new_store()
    {
        var path = Path.Combine(_directory, "project-selection.json");
        var id = Guid.NewGuid();

        Assert.True(new FileProjectSelectionStore(path).Save(id));

        Assert.Equal(id, new FileProjectSelectionStore(path).Load());
    }

    [Fact]
    public void A_missing_file_reads_as_nothing_remembered()
    {
        Assert.Null(new FileProjectSelectionStore(Path.Combine(_directory, "absent.json")).Load());
    }

    [Fact]
    public void A_corrupt_file_reads_as_nothing_remembered()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "project-selection.json");
        File.WriteAllText(path, "{ not json");

        Assert.Null(new FileProjectSelectionStore(path).Load());
    }

    [Fact]
    public void An_empty_guid_reads_as_nothing_remembered()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "project-selection.json");
        File.WriteAllText(path, """{"ProjectId":"00000000-0000-0000-0000-000000000000"}""");

        Assert.Null(new FileProjectSelectionStore(path).Load());
    }

    [Fact]
    public void A_store_that_cannot_write_returns_false_instead_of_throwing()
    {
        Directory.CreateDirectory(_directory);
        // A directory at the target path makes the final move fail.
        var path = Path.Combine(_directory, "project-selection.json");
        Directory.CreateDirectory(path);

        Assert.False(new FileProjectSelectionStore(path).Save(Guid.NewGuid()));
    }
}
