namespace Bazaar.Kodo.Sentinel.Tests;

public sealed class DirectorySentinelFileStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void A_missing_root_file_reads_as_null()
    {
        Assert.Null(new DirectorySentinelFileStore(_dir.Path).ReadRootFile("kodo.pointer.json"));
    }

    [Fact]
    public void Replace_writes_the_bytes_leaves_no_temp_file_and_replaces_an_existing_file()
    {
        var store = new DirectorySentinelFileStore(_dir.Path);

        store.ReplaceRootFile("kodo.pointer.json", "one"u8.ToArray());
        store.ReplaceRootFile("kodo.pointer.json", "two"u8.ToArray());

        Assert.Equal("two"u8.ToArray(), store.ReadRootFile("kodo.pointer.json"));
        Assert.Equal(["kodo.pointer.json"], Directory.EnumerateFiles(_dir.Path).Select(System.IO.Path.GetFileName));
    }

    [Fact]
    public void Delete_removes_a_root_file_and_ignores_a_missing_one()
    {
        var store = new DirectorySentinelFileStore(_dir.Path);
        store.ReplaceRootFile("kodo.probation.pending", "slot-b"u8.ToArray());

        store.DeleteRootFile("kodo.probation.pending");
        store.DeleteRootFile("kodo.probation.pending");

        Assert.Null(store.ReadRootFile("kodo.probation.pending"));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("sub/file")]
    [InlineData("..")]
    [InlineData("")]
    public void A_name_that_is_not_a_plain_file_name_is_refused(string name)
    {
        var store = new DirectorySentinelFileStore(_dir.Path);

        Assert.Throws<ArgumentException>(() => store.ReadRootFile(name));
        Assert.Throws<ArgumentException>(() => store.ReplaceRootFile(name, new byte[1]));
        Assert.Throws<ArgumentException>(() => store.DeleteRootFile(name));
    }

    [Fact]
    public void A_slot_is_read_with_forward_slash_relative_paths()
    {
        Directory.CreateDirectory(_dir.Combine("slot-a", "probes"));
        File.WriteAllText(_dir.Combine("slot-a", "kodo.dll"), "binary");
        File.WriteAllText(_dir.Combine("slot-a", "probes", "catalogue.json"), "{}");

        var files = new DirectorySentinelFileStore(_dir.Path).ReadSlot("slot-a");

        Assert.Equal(["kodo.dll", "probes/catalogue.json"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("binary"u8.ToArray(), files["kodo.dll"].ToArray());
    }

    [Fact]
    public void A_missing_slot_is_an_error_and_a_bad_slot_id_is_refused()
    {
        var store = new DirectorySentinelFileStore(_dir.Path);

        Assert.Throws<DirectoryNotFoundException>(() => store.ReadSlot("slot-a"));
        Assert.Throws<ArgumentException>(() => store.ReadSlot("../slot-a"));
    }

    [Fact]
    public void A_link_inside_a_slot_is_never_followed()
    {
        Directory.CreateDirectory(_dir.Combine("slot-a"));
        string outside = _dir.Combine("secret.txt");
        File.WriteAllText(outside, "secret");
        try
        {
            File.CreateSymbolicLink(_dir.Combine("slot-a", "link.txt"), outside);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Creating a link needs a privilege this machine does not grant; nothing to prove here.
        }

        var files = new DirectorySentinelFileStore(_dir.Path).ReadSlot("slot-a");

        Assert.DoesNotContain("link.txt", files.Keys);
    }
}
