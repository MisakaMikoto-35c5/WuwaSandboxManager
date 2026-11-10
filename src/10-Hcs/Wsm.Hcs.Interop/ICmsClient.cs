namespace Wsm.Hcs.Interop;

public interface ICmsClient
{
    ICmsContainerSession Start(CmsStartOptions options, TimeSpan timeout, CancellationToken cancellationToken = default);
}

public interface ICmsContainerSession : IDisposable
{
    string ContainerId { get; }
}

public sealed record CmsStartOptions(string ContainerId, uint MemoryMb, bool NetworkingEnabled);
