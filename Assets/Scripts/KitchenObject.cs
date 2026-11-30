using Unity.Netcode;
using UnityEngine;

/// <summary>
/// An ingredient or plate. Remix: where it sits (its parent counter or chef) is a
/// NetworkVariable written only by the host, instead of a ServerRpc-to-ClientRpc relay any client
/// could trigger. A player who joins or reconnects mid-match receives the current parent of
/// every object with the scene, and two chefs grabbing the same tomato in the same frame can no
/// longer both "win" (the host applies one request after the other on its own state).
/// </summary>
public class KitchenObject : NetworkBehaviour {


    [SerializeField] private KitchenObjectSO kitchenObjectSO;


    private readonly NetworkVariable<NetworkObjectReference> parentReference = new NetworkVariable<NetworkObjectReference>();

    private IKitchenObjectParent kitchenObjectParent;
    private FollowTransform followTransform;
    private bool parentPending;
    private Renderer[] renderers;


    protected virtual void Awake() {
        followTransform = GetComponent<FollowTransform>();
        renderers = GetComponentsInChildren<Renderer>(true);
    }

    public override void OnNetworkSpawn() {
        parentReference.OnValueChanged += ParentReference_OnValueChanged;
        if (!IsServer) {
            // Hidden until we know where it is, so it never flashes at the world origin.
            SetVisible(false);
            ApplyParent(parentReference.Value);
        }
    }

    public override void OnNetworkDespawn() {
        parentReference.OnValueChanged -= ParentReference_OnValueChanged;
        if (kitchenObjectParent != null && kitchenObjectParent.GetKitchenObject() == this) {
            kitchenObjectParent.ClearKitchenObject();
        }
        kitchenObjectParent = null;
    }

    private void ParentReference_OnValueChanged(NetworkObjectReference previous, NetworkObjectReference current) {
        if (!IsServer) ApplyParent(current);
    }

    protected virtual void Update() {
        // A late joiner can receive this object before its parent counter or chef exists.
        if (parentPending) ApplyParent(parentReference.Value);
    }

    public KitchenObjectSO GetKitchenObjectSO() {
        return kitchenObjectSO;
    }

    /// <summary>Host only. Takes effect immediately on the host and is replicated to everyone.</summary>
    public void SetKitchenObjectParent(IKitchenObjectParent kitchenObjectParent) {
        if (!IsServer) {
            Debug.LogError("Only the host moves kitchen objects.");
            return;
        }
        AttachTo(kitchenObjectParent);
        parentReference.Value = kitchenObjectParent.GetNetworkObject();
    }

    /// <summary>Objects this peer received before the counter or chef holding them (late join / rejoin).</summary>
    public static int ArrivedBeforeParent;
    private bool countedEarly;

    private void ApplyParent(NetworkObjectReference reference) {
        if (!reference.TryGet(out NetworkObject parentNetworkObject)) {
            if (reference.NetworkObjectId != 0 && !countedEarly) {
                countedEarly = true;
                ArrivedBeforeParent++;
            }
            parentPending = true;
            return;
        }
        parentPending = false;
        IKitchenObjectParent parent = parentNetworkObject.GetComponent<IKitchenObjectParent>();
        if (parent != null) AttachTo(parent);
        SetVisible(true);
    }

    private void AttachTo(IKitchenObjectParent parent) {
        if (kitchenObjectParent == parent) return;

        if (kitchenObjectParent != null && kitchenObjectParent.GetKitchenObject() == this) {
            kitchenObjectParent.ClearKitchenObject();
        }

        kitchenObjectParent = parent;

        if (parent.HasKitchenObject() && parent.GetKitchenObject() != this) {
            // Only possible on a client that is one update behind; the host's order wins.
            parent.GetKitchenObject().kitchenObjectParent = null;
        }

        parent.SetKitchenObject(this);

        followTransform.SetTargetTransform(parent.GetKitchenObjectFollowTransform());
    }

    private void SetVisible(bool visible) {
        foreach (Renderer r in renderers) {
            if (r != null) r.enabled = visible;
        }
    }

    public IKitchenObjectParent GetKitchenObjectParent() {
        return kitchenObjectParent;
    }

    public void ClearKitchenObjectOnParent() {
        if (kitchenObjectParent != null && kitchenObjectParent.GetKitchenObject() == this) {
            kitchenObjectParent.ClearKitchenObject();
        }
        kitchenObjectParent = null;
    }

    public bool TryGetPlate(out PlateKitchenObject plateKitchenObject) {
        if (this is PlateKitchenObject) {
            plateKitchenObject = this as PlateKitchenObject;
            return true;
        } else {
            plateKitchenObject = null;
            return false;
        }
    }



    /// <summary>Host only.</summary>
    public static KitchenObject SpawnKitchenObject(KitchenObjectSO kitchenObjectSO, IKitchenObjectParent kitchenObjectParent) {
        return KitchenGameMultiplayer.Instance.SpawnKitchenObject(kitchenObjectSO, kitchenObjectParent);
    }

    /// <summary>Host only.</summary>
    public static void DestroyKitchenObject(KitchenObject kitchenObject) {
        KitchenGameMultiplayer.Instance.DestroyKitchenObject(kitchenObject);
    }

}
