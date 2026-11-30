using System;
using System.Collections.Generic;
using KitchenCoop;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A chef. Remix changes from the course version:
/// - A chef belongs to a seat (<see cref="seatIndex"/>), not to a connection. It is driven by
///   local input when its seat's person is on this machine, and by <see cref="ChefBot"/> on the
///   host when the seat is a bot or its person has dropped. The prefab has
///   DontDestroyWithOwner, so a dropped player's chef stays in the kitchen with what it holds.
/// - Interactions are requests: the owner sends "use this counter" and the host checks the game
///   state, the distance from where the host sees the chef, a rate limit and a movement guard
///   before running the counter logic on its own state.
/// </summary>
public class Player : NetworkBehaviour, IKitchenObjectParent {


    public static event EventHandler OnAnyPlayerSpawned;
    public static event EventHandler OnAnyPickedSomething;


    public static void ResetStaticData() {
        OnAnyPlayerSpawned = null;
        OnAnyPickedSomething = null;
        AllPlayers.Clear();
    }


    public static Player LocalInstance { get; private set; }
    public static readonly List<Player> AllPlayers = new List<Player>();



    public event EventHandler OnPickedSomething;
    public event EventHandler<OnSelectedCounterChangedEventArgs> OnSelectedCounterChanged;
    public class OnSelectedCounterChangedEventArgs : EventArgs {
        public BaseCounter selectedCounter;
    }


    [SerializeField] private float moveSpeed = 7f;
    [SerializeField] private LayerMask countersLayerMask;
    [SerializeField] private LayerMask collisionsLayerMask;
    [SerializeField] private Transform kitchenObjectHoldPoint;
    [SerializeField] private List<Vector3> spawnPositionList;
    [SerializeField] private PlayerVisual playerVisual;


    private readonly NetworkVariable<int> seatIndex = new NetworkVariable<int>(-1);
    private readonly NetworkVariable<bool> isWalkingNetwork = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private bool isWalking;
    private Vector3 lastInteractDir;
    private BaseCounter selectedCounter;
    private KitchenObject kitchenObject;
    private int appliedColorId = -1;
    private ChefBot bot;
    private ChefNameTag nameTag;
    private bool loggedFirstMove;

    // Host-side checks on what the owning client claims.
    private MovementGuard movementGuard;
    private readonly RateLimiter interactLimiter = new RateLimiter(6f, 4f);
    private readonly RateLimiter alternateLimiter = new RateLimiter(12f, 6f);
    public int RejectedInteractions { get; private set; }


    public int SeatIndex => seatIndex.Value;
    public float MoveSpeed => moveSpeed;
    public LayerMask CollisionsLayerMask => collisionsLayerMask;

    public PlayerData Seat {
        get {
            if (RoomState.Instance == null || seatIndex.Value < 0 || seatIndex.Value >= RoomState.Instance.SeatCount) return default;
            return RoomState.Instance.GetSeat(seatIndex.Value);
        }
    }

    /// <summary>The seat is a bot, or its person is not connected: the host's bot drives.</summary>
    public bool IsBotControlled {
        get {
            if (RoomState.Instance == null || seatIndex.Value < 0 || seatIndex.Value >= RoomState.Instance.SeatCount) return false;
            return RoomState.Instance.GetSeat(seatIndex.Value).IsBotControlled;
        }
    }

    private bool IsLocalHuman {
        get {
            if (!IsSpawned || !IsOwner || IsBotControlled) return false;
            PlayerData seat = Seat;
            return seat.isConnected && seat.clientId == NetworkManager.LocalClientId;
        }
    }


    /// <summary>Host only, before Spawn: which seat this chef belongs to.</summary>
    public void SetSeat(int index) {
        seatIndex.Value = index;
        transform.position = spawnPositionList[Mathf.Clamp(index, 0, spawnPositionList.Count - 1)];
    }

    private void Awake() {
        bot = GetComponent<ChefBot>();
        if (bot == null) bot = gameObject.AddComponent<ChefBot>();
        nameTag = ChefNameTag.Create(this);
    }

    private void Start() {
        GameInput.Instance.OnInteractAction += GameInput_OnInteractAction;
        GameInput.Instance.OnInteractAlternateAction += GameInput_OnInteractAlternateAction;
    }

    public override void OnNetworkSpawn() {
        AllPlayers.Add(this);
        // Generous slack: the host sees an interpolated position that can catch up after a lag spike.
        movementGuard = new MovementGuard(moveSpeed, slack: 1.5f);
        movementGuard.Reset(transform.position.x, transform.position.z, Time.time);

        RefreshLocalInstance();
        OnAnyPlayerSpawned?.Invoke(this, EventArgs.Empty);
    }

    public override void OnNetworkDespawn() {
        AllPlayers.Remove(this);
        if (LocalInstance == this) LocalInstance = null;
    }

    public override void OnGainedOwnership() {
        RefreshLocalInstance();
    }

    public override void OnLostOwnership() {
        if (LocalInstance == this) {
            LocalInstance = null;
            SetSelectedCounter(null);
        }
        if (IsServer && movementGuard != null) {
            // The host just took the chef over: whatever the old owner claimed no longer matters.
            movementGuard.Reset(transform.position.x, transform.position.z, Time.time);
        }
    }

    private void RefreshLocalInstance() {
        if (IsLocalHuman && LocalInstance != this) {
            LocalInstance = this;
            loggedFirstMove = false;
            OnAnyPlayerSpawned?.Invoke(this, EventArgs.Empty);
            if (!IsServer && KitchenGameManager.Instance != null && !KitchenGameManager.Instance.IsWaitingToStart()) {
                // We joined a match already under way: this was a reconnect.
                ReconnectBanner.ReportBackInControl(afterReload: true);
            }
        } else if (!IsLocalHuman && LocalInstance == this) {
            LocalInstance = null;
            SetSelectedCounter(null);
        }
    }

    public override void OnDestroy() {
        if (GameInput.Instance != null) {
            GameInput.Instance.OnInteractAction -= GameInput_OnInteractAction;
            GameInput.Instance.OnInteractAlternateAction -= GameInput_OnInteractAlternateAction;
        }
        base.OnDestroy();
    }

    private void GameInput_OnInteractAlternateAction(object sender, EventArgs e) {
        if (LocalInstance != this || !KitchenGameManager.Instance.IsGamePlaying()) return;

        if (selectedCounter != null) {
            InteractRpc(selectedCounter.NetworkObject, true);
        }
    }

    private void GameInput_OnInteractAction(object sender, System.EventArgs e) {
        if (LocalInstance != this || !KitchenGameManager.Instance.IsGamePlaying()) return;

        if (selectedCounter != null) {
            InteractRpc(selectedCounter.NetworkObject, false);
        }
    }


    // ---------------------------------------------------------------- ownership handover

    /// <summary>Host only, right after ChangeOwnership: sends the new owner the chef's real pose.</summary>
    public void HandOverTo(ulong clientId) {
        HandOverRpc(transform.position, transform.rotation, RpcTarget.Single(clientId, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void HandOverRpc(Vector3 position, Quaternion rotation, RpcParams rpcParams = default) {
        // Sent after the ownership change on the same reliable channel, so we are the authority now:
        // moving the transform here is what the NetworkTransform sends to everybody next.
        Vector3 before = transform.position;
        transform.SetPositionAndRotation(position, rotation);
        var networkTransform = GetComponent<Unity.Netcode.Components.NetworkTransform>();
        Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "[Remix] Took the chef over: local copy was {0:0.00} m away from the host's. Owner {1}, transform authority {2}.",
            Vector3.Distance(before, position), IsOwner, networkTransform != null && networkTransform.CanCommitToTransform));
    }


    // ---------------------------------------------------------------- host-validated interaction

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void InteractRpc(NetworkObjectReference counterReference, bool alternate) {
        counterReference.TryGet(out NetworkObject counterObject);
        BaseCounter counter = counterObject != null ? counterObject.GetComponent<BaseCounter>() : null;
        ServerInteract(counter, alternate);
    }

    /// <summary>Host only. Used by the RPC above and directly by the bot.</summary>
    public InteractVerdict ServerInteract(BaseCounter counter, bool alternate) {
        float now = Time.time;
        float distance = counter != null ? HorizontalDistance(transform.position, counter.transform.position) : float.MaxValue;
        bool rateOk = (alternate ? alternateLimiter : interactLimiter).TryTake(now);
        bool flagged = !IsBotControlled && movementGuard.IsFlagged(now);

        InteractVerdict verdict = InteractionRules.Check(
            KitchenGameManager.Instance.IsGamePlaying(), counter != null, distance, rateOk, flagged);

        if (verdict != InteractVerdict.Ok) {
            RejectedInteractions++;
            if (verdict != InteractVerdict.TooFast) {
                Debug.Log($"[Host] Rejected interaction from seat {seatIndex.Value}: {verdict} ({distance:0.0} m)");
            }
            return verdict;
        }

        if (alternate) {
            counter.InteractAlternate(this);
        } else {
            counter.Interact(this);
        }
        return verdict;
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b) {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }


    // ---------------------------------------------------------------- update

    private void Update() {
        if (!IsSpawned) return;

        RefreshLocalInstance();
        UpdateColor();

        if (IsServer) {
            // Watch the position the owner reports. Bots are the host's own code.
            if (!IsOwner && !IsBotControlled) {
                movementGuard.Sample(transform.position.x, transform.position.z, Time.time);
            } else {
                movementGuard.Reset(transform.position.x, transform.position.z, Time.time);
            }

            if (IsOwner && IsBotControlled) {
                bot.Tick();
                isWalkingNetwork.Value = isWalking;
                return;
            }
            if (!IsBotControlled) bot.Release();
        }

        if (LocalInstance == this) {
            Vector2 inputVector = GameInput.Instance.GetMovementVectorNormalized();
            Vector3 before = transform.position;
            Move(new Vector3(inputVector.x, 0f, inputVector.y));
            if (!loggedFirstMove && inputVector != Vector2.zero) {
                loggedFirstMove = true;
                Debug.Log($"[Remix] Seat {seatIndex.Value}: local input moved the chef {(transform.position - before).magnitude:0.000} m this frame.");
            }
            HandleInteractions();
            isWalkingNetwork.Value = isWalking;
        }
    }

    private void UpdateColor() {
        if (RoomState.Instance == null || seatIndex.Value < 0 || seatIndex.Value >= RoomState.Instance.SeatCount) return;
        PlayerData seat = RoomState.Instance.GetSeat(seatIndex.Value);
        if (seat.colorId != appliedColorId) {
            appliedColorId = seat.colorId;
            playerVisual.SetPlayerColor(KitchenGameMultiplayer.Instance.GetPlayerColor(seat.colorId));
        }
        nameTag.SetSeat(seat);
    }

    public bool IsWalking() {
        return IsOwner ? isWalking : isWalkingNetwork.Value;
    }

    private void HandleInteractions() {
        Vector2 inputVector = GameInput.Instance.GetMovementVectorNormalized();

        Vector3 moveDir = new Vector3(inputVector.x, 0f, inputVector.y);

        if (moveDir != Vector3.zero) {
            lastInteractDir = moveDir;
        }

        float interactDistance = 2f;
        if (Physics.Raycast(transform.position, lastInteractDir, out RaycastHit raycastHit, interactDistance, countersLayerMask)) {
            if (raycastHit.transform.TryGetComponent(out BaseCounter baseCounter)) {
                // Has ClearCounter
                if (baseCounter != selectedCounter) {
                    SetSelectedCounter(baseCounter);
                }
            } else {
                SetSelectedCounter(null);

            }
        } else {
            SetSelectedCounter(null);
        }
    }

    /// <summary>
    /// The course's movement, unchanged, so people and bots obey the same collisions.
    /// Moves along <paramref name="moveDir"/> (length 0..1) and turns to face it.
    /// </summary>
    public void Move(Vector3 moveDir) {
        float moveDistance = moveSpeed * Time.deltaTime;
        float playerRadius = .6f;
        bool canMove = !Physics.BoxCast(transform.position, Vector3.one * playerRadius, moveDir, Quaternion.identity, moveDistance, collisionsLayerMask);

        if (!canMove) {
            // Cannot move towards moveDir

            // Attempt only X movement
            Vector3 moveDirX = new Vector3(moveDir.x, 0, 0).normalized;
            canMove = (moveDir.x < -.5f || moveDir.x > +.5f) && !Physics.BoxCast(transform.position, Vector3.one * playerRadius, moveDirX, Quaternion.identity, moveDistance, collisionsLayerMask);

            if (canMove) {
                // Can move only on the X
                moveDir = moveDirX;
            } else {
                // Cannot move only on the X

                // Attempt only Z movement
                Vector3 moveDirZ = new Vector3(0, 0, moveDir.z).normalized;
                canMove = (moveDir.z < -.5f || moveDir.z > +.5f) && !Physics.BoxCast(transform.position, Vector3.one * playerRadius, moveDirZ, Quaternion.identity, moveDistance, collisionsLayerMask);

                if (canMove) {
                    // Can move only on the Z
                    moveDir = moveDirZ;
                } else {
                    // Cannot move in any direction
                }
            }
        }

        if (canMove) {
            transform.position += moveDir * moveDistance;
        }

        isWalking = canMove && moveDir != Vector3.zero;

        if (moveDir != Vector3.zero) {
            float rotateSpeed = 10f;
            transform.forward = Vector3.Slerp(transform.forward, moveDir, Time.deltaTime * rotateSpeed);
        }
    }

    /// <summary>Turns towards a point without moving (bots, before using a counter).</summary>
    public void Face(Vector3 point) {
        Vector3 dir = point - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.0001f) {
            transform.forward = Vector3.Slerp(transform.forward, dir.normalized, Time.deltaTime * 12f);
        }
        isWalking = false;
    }

    private void SetSelectedCounter(BaseCounter selectedCounter) {
        if (this.selectedCounter == selectedCounter) return;
        this.selectedCounter = selectedCounter;

        OnSelectedCounterChanged?.Invoke(this, new OnSelectedCounterChangedEventArgs {
            selectedCounter = selectedCounter
        });
    }

    public Transform GetKitchenObjectFollowTransform() {
        return kitchenObjectHoldPoint;
    }

    public void SetKitchenObject(KitchenObject kitchenObject) {
        this.kitchenObject = kitchenObject;

        if (kitchenObject != null) {
            OnPickedSomething?.Invoke(this, EventArgs.Empty);
            OnAnyPickedSomething?.Invoke(this, EventArgs.Empty);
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

}
