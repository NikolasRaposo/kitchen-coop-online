using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: the waiting orders are a NetworkList and the score a NetworkVariable, both written only
/// by the host, and the plate is matched on the host.
///
/// The course matched the plate on the client that delivered it and sent the *index* of the
/// order it matched. If two players delivered in the same moment, the second index referred to a
/// list that had already shifted on the host, and the wrong order could be removed for everyone.
/// Each client also kept its own copy of the list and the score,
/// so a late joiner saw no orders and a score of zero.
/// </summary>
public class DeliveryManager : NetworkBehaviour {


    public event EventHandler OnRecipeSpawned;
    public event EventHandler OnRecipeCompleted;
    public event EventHandler OnRecipeSuccess;
    public event EventHandler OnRecipeFailed;


    public static DeliveryManager Instance { get; private set; }


    [SerializeField] private RecipeListSO recipeListSO;


    private NetworkList<int> waitingRecipeIndexes;
    private readonly NetworkVariable<int> successfulRecipesAmount = new NetworkVariable<int>(0);
    private readonly List<RecipeSO> waitingRecipeSOList = new List<RecipeSO>();
    private float spawnRecipeTimer = 4f;
    private float spawnRecipeTimerMax = 4f;
    private int waitingRecipesMax = 4;
    private int replayFrame = -1;


    private void Awake() {
        Instance = this;

        waitingRecipeIndexes = new NetworkList<int>();
    }

    public override void OnNetworkSpawn() {
        waitingRecipeIndexes.OnListChanged += WaitingRecipeIndexes_OnListChanged;
        RebuildLocalList();
        // UI subscribes in Start; show orders that existed before we joined a frame later.
        replayFrame = Time.frameCount + 1;
    }

    public override void OnNetworkDespawn() {
        waitingRecipeIndexes.OnListChanged -= WaitingRecipeIndexes_OnListChanged;
    }

    private void WaitingRecipeIndexes_OnListChanged(NetworkListEvent<int> changeEvent) {
        RebuildLocalList();
        if (changeEvent.Type == NetworkListEvent<int>.EventType.Add) {
            OnRecipeSpawned?.Invoke(this, EventArgs.Empty);
        } else {
            OnRecipeCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RebuildLocalList() {
        waitingRecipeSOList.Clear();
        foreach (int index in waitingRecipeIndexes) {
            if (index >= 0 && index < recipeListSO.recipeSOList.Count) {
                waitingRecipeSOList.Add(recipeListSO.recipeSOList[index]);
            }
        }
    }

    private void Update() {
        if (replayFrame >= 0 && Time.frameCount >= replayFrame) {
            replayFrame = -1;
            OnRecipeSpawned?.Invoke(this, EventArgs.Empty);
        }

        if (!IsServer) {
            return;
        }

        spawnRecipeTimer -= Time.deltaTime;
        if (spawnRecipeTimer <= 0f) {
            spawnRecipeTimer = spawnRecipeTimerMax;

            if (KitchenGameManager.Instance.IsGamePlaying() && waitingRecipeIndexes.Count < waitingRecipesMax) {
                waitingRecipeIndexes.Add(UnityEngine.Random.Range(0, recipeListSO.recipeSOList.Count));
            }
        }
    }

    /// <summary>Host only: matches the plate against the host's own list of orders.</summary>
    public void DeliverRecipe(PlateKitchenObject plateKitchenObject) {
        if (!IsServer) return;

        int match = FindMatchingRecipe(plateKitchenObject.GetKitchenObjectSOList());
        if (match >= 0) {
            // Player delivered the correct recipe!
            waitingRecipeIndexes.RemoveAt(match);
            successfulRecipesAmount.Value++;
            DeliveryResultRpc(true);
        } else {
            // Player did not deliver a correct recipe
            DeliveryResultRpc(false);
        }
    }

    /// <summary>Index of the first waiting order with exactly these ingredients, or -1.</summary>
    public int FindMatchingRecipe(List<KitchenObjectSO> plateContents) {
        for (int i = 0; i < waitingRecipeSOList.Count; i++) {
            if (Matches(waitingRecipeSOList[i], plateContents)) return i;
        }
        return -1;
    }

    public static bool Matches(RecipeSO recipeSO, List<KitchenObjectSO> plateContents) {
        if (recipeSO.kitchenObjectSOList.Count != plateContents.Count) return false;
        foreach (KitchenObjectSO ingredient in recipeSO.kitchenObjectSOList) {
            if (!plateContents.Contains(ingredient)) return false;
        }
        return true;
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void DeliveryResultRpc(bool success) {
        if (success) {
            OnRecipeSuccess?.Invoke(this, EventArgs.Empty);
        } else {
            OnRecipeFailed?.Invoke(this, EventArgs.Empty);
        }
    }

    public List<RecipeSO> GetWaitingRecipeSOList() {
        return waitingRecipeSOList;
    }

    public List<RecipeSO> GetAllRecipes() {
        return recipeListSO.recipeSOList;
    }

    public int GetSuccessfulRecipesAmount() {
        return successfulRecipesAmount.Value;
    }

}
