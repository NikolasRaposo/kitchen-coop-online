using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A walkable grid over the kitchen floor, built once on the host from the same colliders the
/// chefs collide with, plus A* on it. Only cells reachable from the chefs' spawn area count, so a
/// bot never targets the far side of a counter.
/// </summary>
public class KitchenNavGrid {

    private const float CellSize = 0.5f;
    private static KitchenNavGrid current;
    private static int currentSceneHandle = -1;

    private readonly float minX, minZ;
    private readonly int width, height;
    private readonly bool[] walkable;

    public static KitchenNavGrid Get(Player reference) {
        int scene = reference.gameObject.scene.handle;
        if (current == null || currentSceneHandle != scene) {
            current = new KitchenNavGrid(reference);
            currentSceneHandle = scene;
        }
        return current;
    }

    private KitchenNavGrid(Player reference) {
        BaseCounter[] counters = Object.FindObjectsByType<BaseCounter>(FindObjectsSortMode.None);
        Bounds bounds = new Bounds(reference.transform.position, Vector3.one);
        foreach (BaseCounter counter in counters) bounds.Encapsulate(counter.transform.position);
        bounds.Expand(new Vector3(3f, 0f, 3f));

        minX = bounds.min.x;
        minZ = bounds.min.z;
        width = Mathf.CeilToInt(bounds.size.x / CellSize);
        height = Mathf.CeilToInt(bounds.size.z / CellSize);

        int staticMask = reference.CollisionsLayerMask & ~(1 << reference.gameObject.layer);
        var blocked = new bool[width * height];
        for (int z = 0; z < height; z++) {
            for (int x = 0; x < width; x++) {
                Vector3 center = CellCenter(x, z) + Vector3.up * 0.6f;
                blocked[z * width + x] = Physics.CheckBox(center, new Vector3(0.6f, 0.5f, 0.6f), Quaternion.identity,
                    staticMask, QueryTriggerInteraction.Ignore);
            }
        }

        // Keep only the floor connected to where the chefs start.
        walkable = new bool[width * height];
        int start = NearestOpen(reference.transform.position, blocked);
        if (start < 0) return;
        var queue = new Queue<int>();
        queue.Enqueue(start);
        walkable[start] = true;
        while (queue.Count > 0) {
            int c = queue.Dequeue();
            int cx = c % width, cz = c / width;
            for (int dz = -1; dz <= 1; dz++) {
                for (int dx = -1; dx <= 1; dx++) {
                    if ((dx == 0) == (dz == 0)) continue; // 4-neighbours for the flood
                    int nx = cx + dx, nz = cz + dz;
                    if (nx < 0 || nz < 0 || nx >= width || nz >= height) continue;
                    int n = nz * width + nx;
                    if (walkable[n] || blocked[n]) continue;
                    walkable[n] = true;
                    queue.Enqueue(n);
                }
            }
        }
    }

    private Vector3 CellCenter(int x, int z) => new Vector3(minX + (x + 0.5f) * CellSize, 0f, minZ + (z + 0.5f) * CellSize);

    private int CellOf(Vector3 p) {
        int x = Mathf.Clamp(Mathf.FloorToInt((p.x - minX) / CellSize), 0, width - 1);
        int z = Mathf.Clamp(Mathf.FloorToInt((p.z - minZ) / CellSize), 0, height - 1);
        return z * width + x;
    }

    private int NearestOpen(Vector3 p, bool[] blocked) {
        int best = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < blocked.Length; i++) {
            if (blocked[i]) continue;
            float d = (CellCenter(i % width, i / width) - new Vector3(p.x, 0f, p.z)).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    /// <summary>The reachable floor point closest to a counter: where a chef stands to use it.</summary>
    public Vector3 StandPointFor(Vector3 counterPosition) {
        int best = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < walkable.Length; i++) {
            if (!walkable[i]) continue;
            Vector3 c = CellCenter(i % width, i / width);
            float d = (c - new Vector3(counterPosition.x, 0f, counterPosition.z)).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best >= 0 ? CellCenter(best % width, best / width) : counterPosition;
    }

    /// <summary>A* from one point to another. Returns waypoints (cell centres), or null.</summary>
    public List<Vector3> FindPath(Vector3 from, Vector3 to) {
        int start = NearestWalkable(CellOf(from));
        int goal = NearestWalkable(CellOf(to));
        if (start < 0 || goal < 0) return null;

        var open = new List<int> { start };
        var cameFrom = new Dictionary<int, int>();
        var g = new Dictionary<int, float> { [start] = 0f };
        var closed = new HashSet<int>();

        while (open.Count > 0) {
            int current = open[0];
            float bestF = float.MaxValue;
            foreach (int o in open) {
                float f = g[o] + Heuristic(o, goal);
                if (f < bestF) { bestF = f; current = o; }
            }
            if (current == goal) return Rebuild(cameFrom, current, to);

            open.Remove(current);
            closed.Add(current);
            int cx = current % width, cz = current / width;
            for (int dz = -1; dz <= 1; dz++) {
                for (int dx = -1; dx <= 1; dx++) {
                    if (dx == 0 && dz == 0) continue;
                    int nx = cx + dx, nz = cz + dz;
                    if (nx < 0 || nz < 0 || nx >= width || nz >= height) continue;
                    int n = nz * width + nx;
                    if (!walkable[n] || closed.Contains(n)) continue;
                    // No corner cutting on diagonals.
                    if (dx != 0 && dz != 0 && (!walkable[cz * width + nx] || !walkable[nz * width + cx])) continue;
                    float cost = g[current] + (dx != 0 && dz != 0 ? 1.4142f : 1f);
                    if (g.TryGetValue(n, out float old) && old <= cost) continue;
                    g[n] = cost;
                    cameFrom[n] = current;
                    if (!open.Contains(n)) open.Add(n);
                }
            }
        }
        return null;
    }

    private int NearestWalkable(int cell) {
        if (walkable[cell]) return cell;
        Vector3 p = CellCenter(cell % width, cell / width);
        int best = -1;
        float bestDist = float.MaxValue;
        for (int i = 0; i < walkable.Length; i++) {
            if (!walkable[i]) continue;
            float d = (CellCenter(i % width, i / width) - p).sqrMagnitude;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    private float Heuristic(int a, int b) {
        int ax = a % width, az = a / width, bx = b % width, bz = b / width;
        return Mathf.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
    }

    private List<Vector3> Rebuild(Dictionary<int, int> cameFrom, int current, Vector3 to) {
        var path = new List<Vector3>();
        while (cameFrom.TryGetValue(current, out int prev)) {
            path.Add(CellCenter(current % width, current / width));
            current = prev;
        }
        path.Reverse();
        if (path.Count > 0) path[path.Count - 1] = new Vector3(to.x, 0f, to.z);
        return path;
    }
}
