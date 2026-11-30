using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Remix: the course sent the current frying/burning recipe to clients with ClientRpcs, so a
/// player who joined mid-fry had no recipe. Here every peer derives the recipe from the object on
/// the stove, which is itself replicated state, and all the logic runs on the host.
/// </summary>
public class StoveCounter : BaseCounter, IHasProgress {


    public event EventHandler<IHasProgress.OnProgressChangedEventArgs> OnProgressChanged;
    public event EventHandler<OnStateChangedEventArgs> OnStateChanged;
    public class OnStateChangedEventArgs : EventArgs {
        public State state;
    }


    public enum State {
        Idle,
        Frying,
        Fried,
        Burned,
    }


    [SerializeField] private FryingRecipeSO[] fryingRecipeSOArray;
    [SerializeField] private BurningRecipeSO[] burningRecipeSOArray;


    private readonly NetworkVariable<State> state = new NetworkVariable<State>(State.Idle);
    private readonly NetworkVariable<float> fryingTimer = new NetworkVariable<float>(0f);
    private readonly NetworkVariable<float> burningTimer = new NetworkVariable<float>(0f);


    public override void OnNetworkSpawn() {
        fryingTimer.OnValueChanged += FryingTimer_OnValueChanged;
        burningTimer.OnValueChanged += BurningTimer_OnValueChanged;
        state.OnValueChanged += State_OnValueChanged;
    }

    public override void OnNetworkDespawn() {
        fryingTimer.OnValueChanged -= FryingTimer_OnValueChanged;
        burningTimer.OnValueChanged -= BurningTimer_OnValueChanged;
        state.OnValueChanged -= State_OnValueChanged;
    }

    private int replayFrame = -1;

    private void Start() {
        // A late joiner: start the sizzle and the bar for a stove that is already cooking,
        // a frame later so the visuals have subscribed in their own Start.
        if (state.Value != State.Idle) replayFrame = Time.frameCount + 1;
    }

    private FryingRecipeSO CurrentFryingRecipe => HasKitchenObject() ? GetFryingRecipeSOWithInput(GetKitchenObject().GetKitchenObjectSO()) : null;
    private BurningRecipeSO CurrentBurningRecipe => HasKitchenObject() ? GetBurningRecipeSOWithInput(GetKitchenObject().GetKitchenObjectSO()) : null;

    private void FryingTimer_OnValueChanged(float previousValue, float newValue) {
        FryingRecipeSO recipe = CurrentFryingRecipe;
        if (state.Value != State.Frying || recipe == null) return;
        OnProgressChanged?.Invoke(this, new IHasProgress.OnProgressChangedEventArgs {
            progressNormalized = fryingTimer.Value / recipe.fryingTimerMax
        });
    }

    private void BurningTimer_OnValueChanged(float previousValue, float newValue) {
        BurningRecipeSO recipe = CurrentBurningRecipe;
        if (state.Value != State.Fried || recipe == null) return;
        OnProgressChanged?.Invoke(this, new IHasProgress.OnProgressChangedEventArgs {
            progressNormalized = burningTimer.Value / recipe.burningTimerMax
        });
    }

    private void State_OnValueChanged(State previousState, State newState) {
        OnStateChanged?.Invoke(this, new OnStateChangedEventArgs {
            state = state.Value
        });

        if (state.Value == State.Burned || state.Value == State.Idle) {
            OnProgressChanged?.Invoke(this, new IHasProgress.OnProgressChangedEventArgs {
                progressNormalized = 0f
            });
        }
    }

    private void Update() {
        if (replayFrame >= 0 && Time.frameCount >= replayFrame) {
            replayFrame = -1;
            State_OnValueChanged(State.Idle, state.Value);
        }

        if (!IsServer) {
            return;
        }

        if (!HasKitchenObject()) {
            return;
        }

        switch (state.Value) {
            case State.Idle:
                break;
            case State.Frying: {
                FryingRecipeSO recipe = CurrentFryingRecipe;
                if (recipe == null) {
                    state.Value = State.Idle;
                    break;
                }
                fryingTimer.Value += Time.deltaTime;

                if (fryingTimer.Value > recipe.fryingTimerMax) {
                    // Fried
                    KitchenObject.DestroyKitchenObject(GetKitchenObject());
                    KitchenObject.SpawnKitchenObject(recipe.output, this);

                    burningTimer.Value = 0f;
                    state.Value = State.Fried;
                }
                break;
            }
            case State.Fried: {
                BurningRecipeSO recipe = CurrentBurningRecipe;
                if (recipe == null) {
                    break;
                }
                burningTimer.Value += Time.deltaTime;

                if (burningTimer.Value > recipe.burningTimerMax) {
                    // Burned
                    KitchenObject.DestroyKitchenObject(GetKitchenObject());
                    KitchenObject.SpawnKitchenObject(recipe.output, this);

                    state.Value = State.Burned;
                }
                break;
            }
            case State.Burned:
                break;
        }
    }

    public override void Interact(Player player) {
        if (!HasKitchenObject()) {
            // There is no KitchenObject here
            if (player.HasKitchenObject()) {
                // Player is carrying something
                if (HasRecipeWithInput(player.GetKitchenObject().GetKitchenObjectSO())) {
                    // Player carrying something that can be Fried
                    player.GetKitchenObject().SetKitchenObjectParent(this);

                    fryingTimer.Value = 0f;
                    state.Value = State.Frying;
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

                        state.Value = State.Idle;
                    }
                }
            } else {
                // Player is not carrying anything
                GetKitchenObject().SetKitchenObjectParent(player);

                state.Value = State.Idle;
            }
        }
    }

    public bool HasRecipeWithInput(KitchenObjectSO inputKitchenObjectSO) {
        return GetFryingRecipeSOWithInput(inputKitchenObjectSO) != null;
    }

    public KitchenObjectSO GetOutputForInput(KitchenObjectSO inputKitchenObjectSO) {
        FryingRecipeSO fryingRecipeSO = GetFryingRecipeSOWithInput(inputKitchenObjectSO);
        return fryingRecipeSO != null ? fryingRecipeSO.output : null;
    }

    public KitchenObjectSO GetInputForOutput(KitchenObjectSO outputKitchenObjectSO) {
        foreach (FryingRecipeSO fryingRecipeSO in fryingRecipeSOArray) {
            if (fryingRecipeSO.output == outputKitchenObjectSO) {
                return fryingRecipeSO.input;
            }
        }
        return null;
    }

    private FryingRecipeSO GetFryingRecipeSOWithInput(KitchenObjectSO inputKitchenObjectSO) {
        foreach (FryingRecipeSO fryingRecipeSO in fryingRecipeSOArray) {
            if (fryingRecipeSO.input == inputKitchenObjectSO) {
                return fryingRecipeSO;
            }
        }
        return null;
    }

    private BurningRecipeSO GetBurningRecipeSOWithInput(KitchenObjectSO inputKitchenObjectSO) {
        foreach (BurningRecipeSO burningRecipeSO in burningRecipeSOArray) {
            if (burningRecipeSO.input == inputKitchenObjectSO) {
                return burningRecipeSO;
            }
        }
        return null;
    }

    public bool IsFried() {
        return state.Value == State.Fried;
    }

    public State GetState() {
        return state.Value;
    }

}
