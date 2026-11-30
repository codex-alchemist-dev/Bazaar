using System.Text.Json.Nodes;

namespace Bazaar.Setup.Naming.Tests;

public class BazaarSetupFileMigrationTests
{
    [Fact]
    public void Plan_moves_firstRun_and_database_gcPartitionCount_under_extensions()
    {
        var json = """{"name":"x","firstRun":{"a":1},"database":{"host":"h","gcPartitionCount":32}}""";

        var root = JsonNode.Parse(BazaarSetupFileMigration.UpgradeSetupFile(json))!.AsObject();

        Assert.False(root.ContainsKey("firstRun"));
        Assert.Equal("x", (string?)root["name"]);
        Assert.Equal(1, (int?)root["extensions"]!["firstRun"]!["a"]);
        Assert.Equal(32, (int?)root["extensions"]!["gcPartitionCount"]);
        Assert.Equal("h", (string?)root["database"]!["host"]);
        Assert.False(root["database"]!.AsObject().ContainsKey("gcPartitionCount"));
    }

    [Fact]
    public void Template_moves_gcTypes_and_kanbanColumns_under_extensions()
    {
        var json = """{"id":"t","gcTypes":["dm"],"kanbanColumns":["Backlog"],"other":true}""";

        var root = JsonNode.Parse(BazaarSetupFileMigration.UpgradeTemplateFile(json))!.AsObject();

        Assert.False(root.ContainsKey("gcTypes"));
        Assert.False(root.ContainsKey("kanbanColumns"));
        Assert.Equal("dm", (string?)root["extensions"]!["gcTypes"]![0]);
        Assert.Equal("Backlog", (string?)root["extensions"]!["kanbanColumns"]![0]);
        Assert.True((bool?)root["other"]);
    }

    [Fact]
    public void Already_migrated_files_are_unchanged()
    {
        var plan = """{"extensions":{"firstRun":{"a":1},"gcPartitionCount":16}}""";
        var template = """{"extensions":{"gcTypes":["dm"]}}""";

        Assert.Equal(plan, BazaarSetupFileMigration.UpgradeSetupFile(plan));
        Assert.Equal(template, BazaarSetupFileMigration.UpgradeTemplateFile(template));

        var once = BazaarSetupFileMigration.UpgradeSetupFile("""{"firstRun":{"a":1}}""");
        Assert.Equal(once, BazaarSetupFileMigration.UpgradeSetupFile(once));
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("42")]
    [InlineData("not json")]
    public void Non_object_input_is_returned_unchanged(string input)
    {
        Assert.Equal(input, BazaarSetupFileMigration.UpgradeSetupFile(input));
        Assert.Equal(input, BazaarSetupFileMigration.UpgradeTemplateFile(input));
    }

    [Fact]
    public void Existing_extensions_firstRun_is_not_overwritten()
    {
        var json = """{"firstRun":{"a":"old"},"extensions":{"firstRun":{"a":"new"}}}""";

        var root = JsonNode.Parse(BazaarSetupFileMigration.UpgradeSetupFile(json))!.AsObject();

        Assert.False(root.ContainsKey("firstRun"));
        Assert.Equal("new", (string?)root["extensions"]!["firstRun"]!["a"]);
    }
}
