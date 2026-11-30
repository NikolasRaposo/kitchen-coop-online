using System;
using Unity.Collections;
using Unity.Netcode;

/// <summary>
/// One seat as every peer sees it (mirrored by the host from <see cref="KitchenCoop.SeatTable"/>).
/// Remix: seats are keyed by Authentication player id, can be bots, and survive a disconnect
/// during the match (<see cref="isConnected"/> goes false and the host's bot drives the chef).
/// </summary>
public struct PlayerData : IEquatable<PlayerData>, INetworkSerializable {

    public ulong clientId;
    public int colorId;
    public FixedString64Bytes playerName;
    public FixedString64Bytes playerId;
    public bool isBot;
    public bool isConnected;
    public bool isReady;

    /// <summary>The host's AI is driving this chef right now.</summary>
    public bool IsBotControlled => isBot || !isConnected;

    public bool Equals(PlayerData other) {
        return
            clientId == other.clientId &&
            colorId == other.colorId &&
            playerName == other.playerName &&
            playerId == other.playerId &&
            isBot == other.isBot &&
            isConnected == other.isConnected &&
            isReady == other.isReady;
    }

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter {
        serializer.SerializeValue(ref clientId);
        serializer.SerializeValue(ref colorId);
        serializer.SerializeValue(ref playerName);
        serializer.SerializeValue(ref playerId);
        serializer.SerializeValue(ref isBot);
        serializer.SerializeValue(ref isConnected);
        serializer.SerializeValue(ref isReady);
    }

}
