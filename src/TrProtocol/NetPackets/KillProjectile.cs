using TrProtocol.Models.Interfaces;

using Microsoft.Xna.Framework;


namespace TrProtocol.NetPackets;

public partial struct KillProjectile : INetPacket
{
    public readonly MessageID Type => MessageID.KillProjectile;
    public int PackedKey; // Terraria 329: spawner, index and generation share one Int32.
    public Vector2 FinalPosition;
}
