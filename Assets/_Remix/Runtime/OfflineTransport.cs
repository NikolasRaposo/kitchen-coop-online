using System;
using Unity.Netcode;

/// <summary>
/// A transport that connects nobody. Solo play (alone or with bots) runs the same host code as an
/// online match, but a browser cannot open a listening socket, so the host uses this instead of
/// Unity Transport and needs no Unity Gaming Services at all.
/// </summary>
public class OfflineTransport : NetworkTransport {

    public override ulong ServerClientId => 0;

    public override void Initialize(NetworkManager networkManager = null) { }

    public override bool StartServer() => true;

    public override bool StartClient() => false;

    public override void Send(ulong clientId, ArraySegment<byte> payload, NetworkDelivery networkDelivery) { }

    public override NetworkEvent PollEvent(out ulong clientId, out ArraySegment<byte> payload, out float receiveTime) {
        clientId = 0;
        payload = default;
        receiveTime = 0f;
        return NetworkEvent.Nothing;
    }

    public override void DisconnectRemoteClient(ulong clientId) { }

    public override void DisconnectLocalClient() { }

    public override ulong GetCurrentRtt(ulong clientId) => 0;

    public override void Shutdown() { }
}
