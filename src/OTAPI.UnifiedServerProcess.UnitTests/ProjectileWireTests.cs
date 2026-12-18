using TrProtocol;
using TrProtocol.NetPackets;
using Xunit;

namespace OTAPI.UnifiedServerProcess.UnitTests;

public class ProjectileWireTests
{
    [Fact]
    public void KillIncludesPackedGenerationAndFinalPosition() =>
        RoundTrip<KillProjectile>([29, 4, 8, 12, 16, 0, 0, 192, 255, 0, 0, 192, 255]);

    [Fact]
    public void SyncIncludesKeyAndOptionalAiAfterDamage() {
        byte[] basic = [27, 4, 8, 12, 16, 0, 0, 128, 63, 0, 0, 0, 64, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0];
        RoundTrip<SyncProjectile>(basic);
        basic[^1] = 0x14;
        RoundTrip<SyncProjectile>([.. basic, 1, 20, 0, 0, 0, 128, 63]);
    }

    private static unsafe void RoundTrip<T>(byte[] expected) where T : unmanaged, INetPacket {
        T packet = default;
        byte* source = stackalloc byte[128];
        expected.AsSpan().CopyTo(new Span<byte>(source, 128));
        void* cursor = source + 1;
        packet.ReadContent(ref cursor);
        Assert.Equal(expected.Length, (int)((byte*)cursor - source));
        byte* destination = stackalloc byte[128];
        cursor = destination;
        packet.WriteContent(ref cursor);
        Assert.Equal(expected, new ReadOnlySpan<byte>(destination, (int)((byte*)cursor - destination)).ToArray());
    }
}