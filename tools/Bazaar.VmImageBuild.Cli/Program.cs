using Bazaar.Server.VmImageBuild;
using Microsoft.Extensions.Configuration;

// Settings come from the environment (Bazaar__VmImageBuild__QemuImgPath and so on), the same keys as the host's Bazaar:VmImageBuild section.
var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

try
{
    return await ImageBuildCommandLine.RunAsync(args, ImageBuildCommandLine.CreateLinuxBuilder(configuration), Console.Out, Console.Error, cancel.Token);
}
catch (ArgumentException ex)
{
    await Console.Error.WriteLineAsync(ex.Message);
    return 2;
}
catch (OperationCanceledException)
{
    await Console.Error.WriteLineAsync("Cancelled.");
    return 130;
}
