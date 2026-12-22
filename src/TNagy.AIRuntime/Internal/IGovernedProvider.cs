namespace TNagy.AIRuntime.Internal;

/// <summary>A provider that charges its model loads and downloads to the shared <see cref="ResourceGovernor"/> of its runtime.</summary>
internal interface IGovernedProvider
{
    /// <summary>Connects the provider to the runtime's governor. <paramref name="ownerId"/> names the provider in the ledger.</summary>
    void AttachGovernor(ResourceGovernor governor, string ownerId);

    /// <summary>Brings the ledger up to date with what the platform reports as loaded. Providers that cannot unload by themselves do nothing.</summary>
    Task SyncWithGovernorAsync(CancellationToken cancellationToken);
}
