using System.Collections.Generic;
using KitchenCoop;
using UnityEngine;

/// <summary>
/// Host-side AI for a chef whose seat is a bot, or whose person dropped mid-match. It plays by the
/// same rules as people: it walks with <see cref="Player.Move"/> (same collisions, same speed) and
/// uses counters through <see cref="Player.ServerInteract"/> (same range and rate checks).
///
/// Each bot builds one order at a time: take a plate, put it on a free counter, bring every
/// ingredient (cut or fried first when the order needs it), then carry the plate to delivery.
/// It re-reads the kitchen before every step, so people taking its plate or cooking the same
/// order do not confuse it for long.
/// </summary>
public class ChefBot : MonoBehaviour {

    private const float StepTimeout = 14f;
    private const float UseDistance = 2.2f;

    private Player player;
    private KitchenNavGrid grid;

    // Plan
    private RecipeSO targetRecipe;
    private ClearCounter plateCounter;
    private CuttingCounter myCuttingCounter;
    private StoveCounter myStove;

    // Current step
    private BaseCounter stepCounter;
    private bool stepAlternate;
    private float stepStarted;
    private float useDelay;
    private List<Vector3> path;
    private int pathIndex;
    private Vector3 standPoint;

    // Unsticking
    private Vector3 lastProgressPosition;
    private float lastProgressTime;
    private Vector3 sidestep;
    private float sidestepUntil;
    private int sidesteps;

    private bool active;
    private bool waitForStove;

    private void Awake() {
        player = GetComponent<Player>();
    }

    /// <summary>Called by <see cref="Player"/> on the host every frame while the bot drives.</summary>
    public void Tick() {
        if (!active) {
            active = true;
            ClearStep();
        }
        if (KitchenGameManager.Instance == null || !KitchenGameManager.Instance.IsGamePlaying()) {
            player.Move(Vector3.zero);
            return;
        }
        if (grid == null) grid = KitchenNavGrid.Get(player);
        BotBoard.EnsureScene();

        if (stepCounter == null || Time.time - stepStarted > StepTimeout) {
            if (stepCounter != null) GiveUp();
            Decide();
            if (stepCounter == null) {
                player.Move(Vector3.zero);
                return;
            }
        }
        ExecuteStep();
    }

    /// <summary>A person took the chef back: forget plans and reservations.</summary>
    public void Release() {
        if (!active) return;
        active = false;
        BotBoard.ReleaseAll(this);
        targetRecipe = null;
        plateCounter = null;
        myCuttingCounter = null;
        myStove = null;
        ClearStep();
    }

    private void OnDestroy() {
        BotBoard.ReleaseAll(this);
    }

    // ---------------------------------------------------------------- moving and using

    private void SetStep(BaseCounter counter, bool alternate = false) {
        if (counter == null) return;
        if (counter == stepCounter && alternate == stepAlternate) return;
        waitForStove = false;
        stepCounter = counter;
        stepAlternate = alternate;
        stepStarted = Time.time;
        useDelay = 0.12f;
        standPoint = grid.StandPointFor(counter.transform.position);
        path = grid.FindPath(player.transform.position, standPoint);
        pathIndex = 0;
        lastProgressPosition = player.transform.position;
        lastProgressTime = Time.time;
        sidesteps = 0;
    }

    private void ClearStep() {
        stepCounter = null;
        path = null;
    }

    private void ExecuteStep() {
        Vector3 position = player.transform.position;
        Vector3 counterPosition = stepCounter.transform.position;
        float toCounter = Flat(position - counterPosition).magnitude;
        bool atStand = Flat(position - standPoint).magnitude < 0.35f;

        // Close enough to use it (the host allows up to InteractionRules.MaxReach): don't insist on
        // the exact stand point, someone may be standing on it.
        if (atStand || toCounter < UseDistance) {
            player.Face(counterPosition);
            if (waitForStove && myStove != null && myStove.GetState() == StoveCounter.State.Frying) {
                // Waiting for our patty; the timeout restarts while it is still cooking.
                stepStarted = Time.time;
                return;
            }
            useDelay -= Time.deltaTime;
            if (useDelay > 0f) return;

            BaseCounter used = stepCounter;
            bool alternate = stepAlternate;
            ClearStep();
            InteractVerdict verdict = player.ServerInteract(used, alternate);
            if (verdict == InteractVerdict.Ok && used is DeliveryCounter) {
                BotBoard.ForgetTarget(this);
                targetRecipe = null;
            }
            if (verdict == InteractVerdict.TooFar) {
                // Stand point was not close enough; walk straight at the counter next time.
                SetStep(used, alternate);
                standPoint = Vector3.Lerp(standPoint, Flat(counterPosition), 0.35f);
            }
            return;
        }

        Vector3 target = standPoint;
        if (path != null && pathIndex < path.Count) {
            target = path[pathIndex];
            if (Flat(position - target).magnitude < 0.3f) {
                pathIndex++;
                target = pathIndex < path.Count ? path[pathIndex] : standPoint;
            }
        }

        Vector3 dir = Flat(target - position);
        if (Time.time < sidestepUntil) dir = sidestep;
        player.Move(dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector3.zero);

        // Blocked by another chef? Step aside for a moment, then find a new path.
        if ((position - lastProgressPosition).sqrMagnitude > 0.09f) {
            lastProgressPosition = position;
            lastProgressTime = Time.time;
        } else if (Time.time - lastProgressTime > 0.7f) {
            if (++sidesteps >= 4) {
                // Still blocked after a few side steps (a chef parked in a narrow gap): plan again.
                GiveUp();
                return;
            }
            Vector3 forward = dir.sqrMagnitude > 0.0001f ? dir.normalized : player.transform.forward;
            sidestep = Quaternion.Euler(0f, Random.value < 0.5f ? 90f : -90f, 0f) * forward;
            sidestepUntil = Time.time + 0.35f;
            lastProgressTime = Time.time;
            path = grid.FindPath(position + sidestep * 0.6f, standPoint);
            pathIndex = 0;
        }
    }

    private static Vector3 Flat(Vector3 v) {
        v.y = 0f;
        return v;
    }

    // ---------------------------------------------------------------- deciding

    private void GiveUp() {
        ClearStep();
        // Whatever we were doing took too long (someone took our stuff, or a path is blocked).
        if (player.HasKitchenObject() && !HoldingMyPlate()) {
            TrashCounter trash = Nearest<TrashCounter>(BotBoard.Trash);
            if (trash != null) SetStep(trash);
        }
    }

    private void Decide() {
        ValidatePlan();

        KitchenObject held = player.GetKitchenObject();
        if (held != null) {
            DecideWhileHolding(held);
            return;
        }

        // Empty hands. A fried patty of ours comes first: it burns if it waits.
        if (myStove != null && myStove.HasKitchenObject()) {
            StoveCounter.State state = myStove.GetState();
            if (state == StoveCounter.State.Fried || state == StoveCounter.State.Burned) {
                SetStep(myStove);
                return;
            }
        }

        // Something of ours on the cutting board: keep cutting, or pick it up.
        if (myCuttingCounter != null && myCuttingCounter.HasKitchenObject()) {
            SetStep(myCuttingCounter, alternate: myCuttingCounter.CanCut());
            return;
        }

        PlateKitchenObject plate = PlateOnCounter();
        if (targetRecipe == null) {
            targetRecipe = BotBoard.PickRecipe(this, plate);
            if (targetRecipe == null) {
                // No order fits. With a full order board, a plate nobody wants goes to the bin;
                // otherwise wait for the next order.
                if (plate != null && plate.GetKitchenObjectSOList().Count > 0
                    && DeliveryManager.Instance.GetWaitingRecipeSOList().Count >= 4) {
                    SetStep(plateCounter);
                }
                return;
            }
        }
        if (plate == null) {
            PlatesCounter plates = Nearest<PlatesCounter>(BotBoard.Plates);
            if (plates != null && plates.GetPlateCount() > 0) SetStep(plates);
            return;
        }

        KitchenObjectSO missing = NextMissing(plate);
        if (missing == null) {
            // Complete: pick the plate up, delivery comes next.
            SetStep(plateCounter);
            return;
        }

        // Already cooking this one?
        if (myStove != null && myStove.HasKitchenObject() && myStove.GetState() == StoveCounter.State.Frying
            && BotBoard.AnyStove != null && BotBoard.AnyStove.GetInputForOutput(missing) != null) {
            KitchenObjectSO second = NextMissing(plate, skip: missing);
            if (second == null) {
                // Only the patty is left: wait next to the stove.
                SetStep(myStove);
                waitForStove = true;
                return;
            }
            missing = second;
        }

        KitchenObjectSO raw = RawFor(missing);
        ContainerCounter container = ContainerFor(raw);
        if (container != null) SetStep(container);
    }

    private void DecideWhileHolding(KitchenObject held) {
        if (held.TryGetPlate(out PlateKitchenObject plate)) {
            if (targetRecipe == null || !IsCompatible(targetRecipe, plate)) {
                targetRecipe = BotBoard.PickRecipe(this, plate);
            }
            if (targetRecipe == null) {
                SetStep(Nearest<TrashCounter>(BotBoard.Trash));
                return;
            }
            if (DeliveryManager.Matches(targetRecipe, plate.GetKitchenObjectSOList())) {
                SetStep(DeliveryCounter.Instance);
                return;
            }
            // Put it down to fill it.
            if (plateCounter == null || plateCounter.HasKitchenObject()) {
                plateCounter = BotBoard.ReserveFree(this, BotBoard.Clear, player.transform.position);
            }
            if (plateCounter != null) SetStep(plateCounter);
            return;
        }

        KitchenObjectSO so = held.GetKitchenObjectSO();
        PlateKitchenObject myPlate = PlateOnCounter();

        if (myPlate != null && targetRecipe != null && targetRecipe.kitchenObjectSOList.Contains(so) && myPlate.CanAddIngredient(so)) {
            SetStep(plateCounter);
            return;
        }

        if (BotBoard.AnyCutting != null && BotBoard.AnyCutting.HasRecipeWithInput(so) && Needs(BotBoard.AnyCutting.GetOutputForInput(so))) {
            if (myCuttingCounter == null || myCuttingCounter.HasKitchenObject()) {
                if (myCuttingCounter != null) BotBoard.Release(this, myCuttingCounter);
                myCuttingCounter = BotBoard.ReserveFree(this, BotBoard.Cutting, player.transform.position);
            }
            if (myCuttingCounter != null) SetStep(myCuttingCounter);
            return;
        }

        if (BotBoard.AnyStove != null && BotBoard.AnyStove.HasRecipeWithInput(so) && Needs(BotBoard.AnyStove.GetOutputForInput(so))) {
            if (myStove == null || myStove.HasKitchenObject()) {
                if (myStove != null) BotBoard.Release(this, myStove);
                myStove = BotBoard.ReserveFree(this, BotBoard.Stoves, player.transform.position);
            }
            if (myStove != null) SetStep(myStove);
            return;
        }

        // Not useful (burned, or the order went away): bin it.
        SetStep(Nearest<TrashCounter>(BotBoard.Trash));
    }

    /// <summary>Drops plans that the kitchen no longer supports.</summary>
    private void ValidatePlan() {
        if (plateCounter != null && plateCounter.HasKitchenObject() && !plateCounter.GetKitchenObject().TryGetPlate(out _)) {
            BotBoard.Release(this, plateCounter);
            plateCounter = null;
        }
        if (targetRecipe != null && !DeliveryManager.Instance.GetWaitingRecipeSOList().Contains(targetRecipe)) {
            // Someone else served it. Decide() picks another order that fits our plate.
            BotBoard.ForgetTarget(this);
            targetRecipe = null;
        }
        if (myCuttingCounter != null && !myCuttingCounter.HasKitchenObject() && !player.HasKitchenObject()) {
            BotBoard.Release(this, myCuttingCounter);
            myCuttingCounter = null;
        }
        if (myStove != null && !myStove.HasKitchenObject() && !player.HasKitchenObject()) {
            BotBoard.Release(this, myStove);
            myStove = null;
        }
    }

    private bool HoldingMyPlate() {
        return player.HasKitchenObject() && player.GetKitchenObject().TryGetPlate(out _);
    }

    private PlateKitchenObject PlateOnCounter() {
        if (plateCounter == null || !plateCounter.HasKitchenObject()) return null;
        plateCounter.GetKitchenObject().TryGetPlate(out PlateKitchenObject plate);
        return plate;
    }

    private bool Needs(KitchenObjectSO so) {
        if (targetRecipe == null || so == null) return false;
        PlateKitchenObject plate = PlateOnCounter();
        return targetRecipe.kitchenObjectSOList.Contains(so) && (plate == null || plate.CanAddIngredient(so));
    }

    private KitchenObjectSO NextMissing(PlateKitchenObject plate, KitchenObjectSO skip = null) {
        // Slow ingredients first, so the patty fries while we fetch the rest.
        KitchenObjectSO fallback = null;
        foreach (KitchenObjectSO so in targetRecipe.kitchenObjectSOList) {
            if (so == skip || plate.GetKitchenObjectSOList().Contains(so)) continue;
            if (BotBoard.AnyStove != null && BotBoard.AnyStove.GetInputForOutput(so) != null) return so;
            if (fallback == null) fallback = so;
        }
        return fallback;
    }

    private static bool IsCompatible(RecipeSO recipe, PlateKitchenObject plate) {
        foreach (KitchenObjectSO so in plate.GetKitchenObjectSOList()) {
            if (!recipe.kitchenObjectSOList.Contains(so)) return false;
        }
        return true;
    }

    private static KitchenObjectSO RawFor(KitchenObjectSO finalForm) {
        if (BotBoard.AnyCutting != null) {
            KitchenObjectSO cutInput = BotBoard.AnyCutting.GetInputForOutput(finalForm);
            if (cutInput != null) return cutInput;
        }
        if (BotBoard.AnyStove != null) {
            KitchenObjectSO fryInput = BotBoard.AnyStove.GetInputForOutput(finalForm);
            if (fryInput != null) return fryInput;
        }
        return finalForm;
    }

    private ContainerCounter ContainerFor(KitchenObjectSO raw) {
        ContainerCounter best = null;
        float bestDist = float.MaxValue;
        foreach (ContainerCounter c in BotBoard.Containers) {
            if (c.GetKitchenObjectSO() != raw) continue;
            float d = (c.transform.position - player.transform.position).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = c; }
        }
        return best;
    }

    private T Nearest<T>(List<T> list) where T : BaseCounter {
        T best = null;
        float bestDist = float.MaxValue;
        foreach (T c in list) {
            float d = (c.transform.position - player.transform.position).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = c; }
        }
        return best;
    }
}

/// <summary>What the bots share on the host: counter lists, reservations and who cooks which order.</summary>
public static class BotBoard {

    public static readonly List<ContainerCounter> Containers = new List<ContainerCounter>();
    public static readonly List<CuttingCounter> Cutting = new List<CuttingCounter>();
    public static readonly List<StoveCounter> Stoves = new List<StoveCounter>();
    public static readonly List<ClearCounter> Clear = new List<ClearCounter>();
    public static readonly List<PlatesCounter> Plates = new List<PlatesCounter>();
    public static readonly List<TrashCounter> Trash = new List<TrashCounter>();
    public static CuttingCounter AnyCutting => Cutting.Count > 0 ? Cutting[0] : null;
    public static StoveCounter AnyStove => Stoves.Count > 0 ? Stoves[0] : null;

    private static readonly Dictionary<BaseCounter, ChefBot> reservations = new Dictionary<BaseCounter, ChefBot>();
    private static readonly Dictionary<ChefBot, RecipeSO> targets = new Dictionary<ChefBot, RecipeSO>();
    private static int sceneHandle = -1;

    public static void ForgetTarget(ChefBot bot) {
        targets.Remove(bot);
    }

    public static void EnsureScene() {
        int handle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
        if (handle == sceneHandle && Clear.Count > 0) return;
        sceneHandle = handle;
        Containers.Clear(); Cutting.Clear(); Stoves.Clear(); Clear.Clear(); Plates.Clear(); Trash.Clear();
        reservations.Clear();
        targets.Clear();
        foreach (BaseCounter c in Object.FindObjectsByType<BaseCounter>(FindObjectsSortMode.InstanceID)) {
            switch (c) {
                case ContainerCounter x: Containers.Add(x); break;
                case CuttingCounter x: Cutting.Add(x); break;
                case StoveCounter x: Stoves.Add(x); break;
                case ClearCounter x: Clear.Add(x); break;
                case PlatesCounter x: Plates.Add(x); break;
                case TrashCounter x: Trash.Add(x); break;
            }
        }
    }

    public static T ReserveFree<T>(ChefBot bot, List<T> list, Vector3 near) where T : BaseCounter {
        EnsureScene();
        T best = null;
        float bestDist = float.MaxValue;
        foreach (T c in list) {
            if (c.HasKitchenObject()) continue;
            if (reservations.TryGetValue(c, out ChefBot owner) && owner != bot && owner != null) continue;
            // Leave counters a person is standing at to the person.
            if (PersonNear(c)) continue;
            float d = (c.transform.position - near).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = c; }
        }
        if (best != null) reservations[best] = bot;
        return best;
    }

    private static bool PersonNear(BaseCounter counter) {
        foreach (Player p in Player.AllPlayers) {
            if (p.IsBotControlled) continue;
            Vector3 d = p.transform.position - counter.transform.position;
            d.y = 0f;
            if (d.magnitude < 1.6f) return true;
        }
        return false;
    }

    public static void Release(ChefBot bot, BaseCounter counter) {
        if (counter != null && reservations.TryGetValue(counter, out ChefBot owner) && owner == bot) reservations.Remove(counter);
    }

    public static void ReleaseAll(ChefBot bot) {
        var mine = new List<BaseCounter>();
        foreach (var pair in reservations) if (pair.Value == bot) mine.Add(pair.Key);
        foreach (BaseCounter c in mine) reservations.Remove(c);
        targets.Remove(bot);
    }

    /// <summary>
    /// An order nobody else is cooking (each waiting copy of a recipe can have one bot).
    /// With a plate, only orders that plate can still become.
    /// </summary>
    public static RecipeSO PickRecipe(ChefBot bot, PlateKitchenObject plate) {
        EnsureScene();
        targets.Remove(bot);
        List<RecipeSO> waiting = DeliveryManager.Instance.GetWaitingRecipeSOList();
        foreach (RecipeSO recipe in waiting) {
            if (plate != null) {
                bool fits = true;
                foreach (KitchenObjectSO so in plate.GetKitchenObjectSOList()) {
                    if (!recipe.kitchenObjectSOList.Contains(so)) { fits = false; break; }
                }
                if (!fits) continue;
            }
            int copies = 0, taken = 0;
            foreach (RecipeSO r in waiting) if (r == recipe) copies++;
            foreach (var pair in targets) if (pair.Value == recipe) taken++;
            if (taken < copies) {
                targets[bot] = recipe;
                return recipe;
            }
        }
        return null;
    }
}
