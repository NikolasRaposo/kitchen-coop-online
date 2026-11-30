using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: the ingredients are a NetworkList the host writes, instead of a local list kept in step by
/// ClientRpcs. A late joiner gets the plate's contents with the plate; with the course version a
/// reconnecting player saw empty plates.
/// </summary>
public class PlateKitchenObject : KitchenObject {


    public event EventHandler<OnIngredientAddedEventArgs> OnIngredientAdded;
    public class OnIngredientAddedEventArgs : EventArgs {
        public KitchenObjectSO kitchenObjectSO;
    }


    [SerializeField] private List<KitchenObjectSO> validKitchenObjectSOList;


    private NetworkList<int> ingredientIndexes;
    private readonly List<KitchenObjectSO> kitchenObjectSOList = new List<KitchenObjectSO>();
    private int replayFrame = -1;


    protected override void Awake() {
        base.Awake();
        ingredientIndexes = new NetworkList<int>();
    }

    public override void OnNetworkSpawn() {
        base.OnNetworkSpawn();
        ingredientIndexes.OnListChanged += IngredientIndexes_OnListChanged;
        if (!IsServer && ingredientIndexes.Count > 0) {
            // Visuals subscribe in Start; tell them about existing ingredients a frame later.
            replayFrame = Time.frameCount + 1;
        }
    }

    public override void OnNetworkDespawn() {
        base.OnNetworkDespawn();
        ingredientIndexes.OnListChanged -= IngredientIndexes_OnListChanged;
    }

    protected override void Update() {
        base.Update();
        if (replayFrame >= 0 && Time.frameCount >= replayFrame) {
            replayFrame = -1;
            kitchenObjectSOList.Clear();
            foreach (int index in ingredientIndexes) Added(index);
        }
    }

    private void IngredientIndexes_OnListChanged(NetworkListEvent<int> changeEvent) {
        if (changeEvent.Type == NetworkListEvent<int>.EventType.Add && replayFrame < 0) {
            Added(changeEvent.Value);
        }
    }

    private void Added(int index) {
        KitchenObjectSO kitchenObjectSO = KitchenGameMultiplayer.Instance.GetKitchenObjectSOFromIndex(index);
        if (kitchenObjectSO == null || kitchenObjectSOList.Contains(kitchenObjectSO)) return;
        kitchenObjectSOList.Add(kitchenObjectSO);

        OnIngredientAdded?.Invoke(this, new OnIngredientAddedEventArgs {
            kitchenObjectSO = kitchenObjectSO
        });
    }

    public bool CanAddIngredient(KitchenObjectSO kitchenObjectSO) {
        return validKitchenObjectSOList.Contains(kitchenObjectSO) && !kitchenObjectSOList.Contains(kitchenObjectSO);
    }

    /// <summary>Host only.</summary>
    public bool TryAddIngredient(KitchenObjectSO kitchenObjectSO) {
        if (!IsServer || !CanAddIngredient(kitchenObjectSO)) {
            return false;
        }
        int index = KitchenGameMultiplayer.Instance.GetKitchenObjectSOIndex(kitchenObjectSO);
        Added(index);
        ingredientIndexes.Add(index);
        return true;
    }

    public List<KitchenObjectSO> GetKitchenObjectSOList() {
        return kitchenObjectSOList;
    }

    public List<KitchenObjectSO> GetValidKitchenObjectSOList() {
        return validKitchenObjectSOList;
    }
}
