using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: the number of plates waiting is a NetworkVariable. In the course each client counted
/// plates from ClientRpcs, so a late joiner saw an empty plate stack while the host had four.
/// </summary>
public class PlatesCounter : BaseCounter {


    public event EventHandler OnPlateSpawned;
    public event EventHandler OnPlateRemoved;


    [SerializeField] private KitchenObjectSO plateKitchenObjectSO;


    private float spawnPlateTimer;
    private float spawnPlateTimerMax = 4f;
    private readonly NetworkVariable<int> platesSpawnedAmount = new NetworkVariable<int>(0);
    private int platesSpawnedAmountMax = 4;
    private int shownPlates;


    public override void OnNetworkSpawn() {
        platesSpawnedAmount.OnValueChanged += (_, _) => SyncVisuals();
    }

    private int replayFrame = -1;

    private void Start() {
        // Show plates that existed before we joined, a frame later so the visual has subscribed.
        replayFrame = Time.frameCount + 1;
    }

    private void SyncVisuals() {
        while (shownPlates < platesSpawnedAmount.Value) {
            shownPlates++;
            OnPlateSpawned?.Invoke(this, EventArgs.Empty);
        }
        while (shownPlates > platesSpawnedAmount.Value) {
            shownPlates--;
            OnPlateRemoved?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Update() {
        if (replayFrame >= 0 && Time.frameCount >= replayFrame) {
            replayFrame = -1;
            SyncVisuals();
        }

        if (!IsServer) {
            return;
        }

        spawnPlateTimer += Time.deltaTime;
        if (spawnPlateTimer > spawnPlateTimerMax) {
            spawnPlateTimer = 0f;

            if (KitchenGameManager.Instance.IsGamePlaying() && platesSpawnedAmount.Value < platesSpawnedAmountMax) {
                platesSpawnedAmount.Value++;
            }
        }
    }

    public int GetPlateCount() {
        return platesSpawnedAmount.Value;
    }

    public override void Interact(Player player) {
        if (!player.HasKitchenObject()) {
            // Player is empty handed
            if (platesSpawnedAmount.Value > 0) {
                // There's at least one plate here
                if (KitchenObject.SpawnKitchenObject(plateKitchenObjectSO, player) != null) {
                    platesSpawnedAmount.Value--;
                }
            }
        }
    }

}
