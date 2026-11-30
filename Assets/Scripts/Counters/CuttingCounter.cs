using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: the cutting progress is a NetworkVariable owned by the host. In the course every client
/// counted cuts locally from ClientRpcs, and the "done?" check ran in a second ServerRpc that could
/// arrive before the cut it was checking; a late joiner started from zero.
/// </summary>
public class CuttingCounter : BaseCounter, IHasProgress {


    public static event EventHandler OnAnyCut;

    new public static void ResetStaticData() {
        OnAnyCut = null;
    }


    public event EventHandler<IHasProgress.OnProgressChangedEventArgs> OnProgressChanged;
    public event EventHandler OnCut;


    [SerializeField] private CuttingRecipeSO[] cuttingRecipeSOArray;


    private readonly NetworkVariable<int> cuttingProgress = new NetworkVariable<int>(0);


    public override void OnNetworkSpawn() {
        cuttingProgress.OnValueChanged += CuttingProgress_OnValueChanged;
    }

    public override void OnNetworkDespawn() {
        cuttingProgress.OnValueChanged -= CuttingProgress_OnValueChanged;
    }

    private void CuttingProgress_OnValueChanged(int previous, int current) {
        if (current > previous) {
            OnCut?.Invoke(this, EventArgs.Empty);
            OnAnyCut?.Invoke(this, EventArgs.Empty);
        }

        float max = 1f;
        if (HasKitchenObject()) {
            CuttingRecipeSO recipe = GetCuttingRecipeSOWithInput(GetKitchenObject().GetKitchenObjectSO());
            if (recipe != null) max = recipe.cuttingProgressMax;
        }
        OnProgressChanged?.Invoke(this, new IHasProgress.OnProgressChangedEventArgs {
            progressNormalized = current == 0 ? 0f : Mathf.Clamp01(current / max)
        });
    }

    public override void Interact(Player player) {
        if (!HasKitchenObject()) {
            // There is no KitchenObject here
            if (player.HasKitchenObject()) {
                // Player is carrying something
                if (HasRecipeWithInput(player.GetKitchenObject().GetKitchenObjectSO())) {
                    // Player carrying something that can be Cut
                    player.GetKitchenObject().SetKitchenObjectParent(this);
                    cuttingProgress.Value = 0;
                }
            }
        } else {
            // There is a KitchenObject here
            if (player.HasKitchenObject()) {
                // Player is carrying something
                if (player.GetKitchenObject().TryGetPlate(out PlateKitchenObject plateKitchenObject)) {
                    // Player is holding a Plate
                    if (plateKitchenObject.TryAddIngredient(GetKitchenObject().GetKitchenObjectSO())) {
                        KitchenObject.DestroyKitchenObject(GetKitchenObject());
                        cuttingProgress.Value = 0;
                    }
                }
            } else {
                // Player is not carrying anything
                GetKitchenObject().SetKitchenObjectParent(player);
                cuttingProgress.Value = 0;
            }
        }
    }

    public override void InteractAlternate(Player player) {
        if (!HasKitchenObject()) return;
        CuttingRecipeSO cuttingRecipeSO = GetCuttingRecipeSOWithInput(GetKitchenObject().GetKitchenObjectSO());
        if (cuttingRecipeSO == null) return;

        // One cut, and the "is it done?" check, in the same host step.
        cuttingProgress.Value++;

        if (cuttingProgress.Value >= cuttingRecipeSO.cuttingProgressMax) {
            KitchenObject.DestroyKitchenObject(GetKitchenObject());
            KitchenObject.SpawnKitchenObject(cuttingRecipeSO.output, this);
        }
    }

    /// <summary>The object here can still be cut (used by the bots).</summary>
    public bool CanCut() {
        return HasKitchenObject() && HasRecipeWithInput(GetKitchenObject().GetKitchenObjectSO());
    }

    public bool HasRecipeWithInput(KitchenObjectSO inputKitchenObjectSO) {
        return GetCuttingRecipeSOWithInput(inputKitchenObjectSO) != null;
    }

    public KitchenObjectSO GetOutputForInput(KitchenObjectSO inputKitchenObjectSO) {
        CuttingRecipeSO cuttingRecipeSO = GetCuttingRecipeSOWithInput(inputKitchenObjectSO);
        return cuttingRecipeSO != null ? cuttingRecipeSO.output : null;
    }

    public KitchenObjectSO GetInputForOutput(KitchenObjectSO outputKitchenObjectSO) {
        foreach (CuttingRecipeSO cuttingRecipeSO in cuttingRecipeSOArray) {
            if (cuttingRecipeSO.output == outputKitchenObjectSO) {
                return cuttingRecipeSO.input;
            }
        }
        return null;
    }

    private CuttingRecipeSO GetCuttingRecipeSOWithInput(KitchenObjectSO inputKitchenObjectSO) {
        foreach (CuttingRecipeSO cuttingRecipeSO in cuttingRecipeSOArray) {
            if (cuttingRecipeSO.input == inputKitchenObjectSO) {
                return cuttingRecipeSO;
            }
        }
        return null;
    }
}
