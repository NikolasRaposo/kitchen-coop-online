using System;
using Unity.Netcode;
using UnityEngine;

public class ContainerCounter : BaseCounter {


    public event EventHandler OnPlayerGrabbedObject;


    [SerializeField] private KitchenObjectSO kitchenObjectSO;


    public KitchenObjectSO GetKitchenObjectSO() {
        return kitchenObjectSO;
    }

    public override void Interact(Player player) {
        if (!player.HasKitchenObject()) {
            // Player is not carrying anything
            if (KitchenObject.SpawnKitchenObject(kitchenObjectSO, player) != null) {
                GrabbedRpc();
            }
        }
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void GrabbedRpc() {
        OnPlayerGrabbedObject?.Invoke(this, EventArgs.Empty);
    }

}
