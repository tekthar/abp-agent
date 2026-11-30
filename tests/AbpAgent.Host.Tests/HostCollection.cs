namespace AbpAgent.Host.Tests;

/// <summary>
/// The host tests, one class at a time: each sets the process's connection string for the sample it builds, so two
/// classes running together would build on each other's database.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HostCollection
{
    public const string Name = "Host";
}
