using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: <see cref="Interact"/> and <see cref="InteractAlternate"/> run on the host only, after
/// <see cref="Player"/> has validated the request (range, rate, game state). In the course they ran
/// on the client that pressed the key, against that client's possibly stale copy of the kitchen.
/// </summary>
public class BaseCounter : NetworkBehaviour, IKitchenObjectParent {


    public static event EventHandler OnAnyObjectPlacedHere;

    public static void ResetStaticData() {
        OnAnyObjectPlacedHere = null;
    }


    [SerializeField] private Transform counterTopPoint;


    private KitchenObject kitchenObject;


    /// <summary>Host only.</summary>
    public virtual void Interact(Player player) {
        Debug.LogError("BaseCounter.Interact();");
    }

    /// <summary>Host only.</summary>
    public virtual void InteractAlternate(Player player) {
    }


    public Transform GetKitchenObjectFollowTransform() {
        return counterTopPoint;
    }

    public void SetKitchenObject(KitchenObject kitchenObject) {
        this.kitchenObject = kitchenObject;

        if (kitchenObject != null) {
            OnAnyObjectPlacedHere?.Invoke(this, EventArgs.Empty);
        }
    }

    public KitchenObject GetKitchenObject() {
        return kitchenObject;
    }

    public void ClearKitchenObject() {
        kitchenObject = null;
    }

    public bool HasKitchenObject() {
        return kitchenObject != null;
    }

    public NetworkObject GetNetworkObject() {
        return NetworkObject;
    }

    /// <summary>Where a chef stands to use this counter (used by the bots).</summary>
    public Vector3 GetInteractPosition() {
        return transform.position + transform.forward * 1.25f;
    }

}
