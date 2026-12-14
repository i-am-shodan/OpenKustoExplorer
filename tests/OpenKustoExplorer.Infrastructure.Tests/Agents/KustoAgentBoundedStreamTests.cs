using OpenKustoExplorer.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies external bytes are limited before parsing across synchronous and async consumers.</summary>
public sealed class KustoAgentBoundedStreamTests
{
    /// <summary>Verifies the exact limit remains readable while additional bytes are rejected immediately.</summary>
    /// <returns>A task that completes after the boundary is checked.</returns>
    [Fact]
    public async Task AsyncInputLimitIsEnforcedBeforeMaterialization()
    {
        using KustoAgentBoundedStream stream = new(new MemoryStream(new byte[1_000]), 20);
        byte[] bytes = new byte[20];
        await stream.ReadExactlyAsync(bytes.AsMemory());
        Assert.Equal(20, stream.Position);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await stream.ReadExactlyAsync(bytes.AsMemory()));
    }

    /// <summary>Verifies synchronous SDK consumers cannot bypass the same input boundary.</summary>
    [Fact]
    public void SynchronousInputLimitIsEnforcedBeforeMaterialization()
    {
        using KustoAgentBoundedStream stream = new(new MemoryStream(new byte[1_000]), 20);
        Assert.Equal(20, stream.Read(new byte[20]));
        Assert.Throws<InvalidDataException>(() => stream.Read(new byte[20]));
    }

    /// <summary>Verifies exact EOF is not confused with oversize or empty data.</summary>
    [Fact]
    public void ExactLimitCanEndNormally()
    {
        using KustoAgentBoundedStream stream = new(new MemoryStream(new byte[20]), 20);
        Assert.Equal(20, stream.Read(new byte[100]));
        Assert.Equal(0, stream.Read(new byte[100]));
        Assert.False(stream.CanSeek);
        Assert.False(stream.CanWrite);
    }
}
