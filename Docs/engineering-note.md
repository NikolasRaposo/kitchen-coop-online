# Engineering note: rejoining a kitchen that kept cooking

*Kitchen Co-op Online, a remix of Code Monkey's Kitchen Chaos multiplayer course. Nikolas Raposo, November 2026.*

## The problem

The course version refuses every connection once the match has started ("Game has already
started"). That is not just a missing feature: the game state was built in a way that a late
joiner could not receive.

- **Where an ingredient sits** (on which counter, in which chef's hands) was set with a
  ServerRpc that relayed a ClientRpc to everybody. ClientRpcs are messages, not state: a player
  who connects later never gets the ones sent before. A rejoining player would have seen every
  tomato and plate at the world origin, or not at all.
- **The orders, the score, the plates waiting, the cutting progress and the plate contents**
  were kept the same way: each client held its own copy, kept in step by ClientRpcs.
- **The client ran the game rules.** Pressing *Interact* ran the counter logic on the client,
  against its own copy of the kitchen, and only then told the host what to do. Two players
  acting on the same counter in the same moment could both "succeed". Delivery was matched on the
  client, which then sent the *index* of the order it matched; if two plates were delivered at
  once, the second index referred to a list that had already shifted.

To support "reload the tab and keep playing", all of that had to become state the host owns.

## What changed

1. **Replicated state instead of relayed events.** The parent of a kitchen object is a
   `NetworkVariable<NetworkObjectReference>`; plate contents and waiting orders are
   `NetworkList<int>`; score, cutting progress and the plate stack are `NetworkVariable<int>`.
   Only the host writes them. A player who connects mid-match receives the current values with
   the scene. ClientRpcs are left only for sounds and animations, where missing an old one is
   harmless.
2. **The host runs the rules.** The owner of a chef sends *"use this counter"*. The host checks
   the game state, the distance from where *it* sees the chef, a rate limit and a movement guard,
   and then runs the counter logic on its own state, one request after the other.
3. **Seats belong to players, not connections.** A seat is keyed by the Authentication player
   id. When a connection drops, the chef stays in the kitchen with what it holds
   (`DontDestroyWithOwner`) and the host's bot drives it. When the same player id connects again,
   the host gives the chef's ownership to the new connection.

## The part I did not expect: objects before their parents

After the state was replicated, rejoining still had a gap. When a client synchronizes into a
match in progress, it does not get the kitchen objects strictly after the counters and chefs
that hold them. A tomato can arrive pointing at a chef that does not exist on that client yet,
so `NetworkObjectReference.TryGet` fails.

I counted it. On a rejoin of the WebGL build (two tabs and a bot over Unity Relay, mid-match,
with ingredients and plates in hands and on counters), **3 kitchen objects arrived before their
counter or chef**.

The fix is small. A kitchen object whose parent is not there yet stays *pending*: it is hidden,
and it tries to resolve the reference again every frame until the parent spawns. Nothing is
lost, and nothing flashes at the origin for a frame.

```csharp
private void ApplyParent(NetworkObjectReference reference) {
    if (!reference.TryGet(out NetworkObject parentNetworkObject)) {
        parentPending = true;          // retried in Update until the parent exists
        return;
    }
    parentPending = false;
    AttachTo(parentNetworkObject.GetComponent<IKitchenObjectParent>());
    SetVisible(true);
}
```

The same idea applies to everything a late joiner draws from old state (the plate stack, the
stove's sizzle, the order list): their visuals subscribe to events in `Start`, so the first
values are replayed a frame after spawn instead of being fired into nobody.

## A second one: the handover

The chef a player gets back has been driven by the host's bot. The player's tab receives it with
the scene, then the host hands over ownership. In one test, after the handover the guest's chef
stood in one place on the guest's screen and in another on the host's, and stayed that way.

What happened: the guest's copy came from the synchronization, the bot kept moving the chef for
another moment, and then the guest became the authority of its transform with the *old*
position. An owner-authoritative NetworkTransform only sends changes, so nothing was sent until
the guest moved, and the host kept the last position the bot had left.

The fix is one RPC. Right after `ChangeOwnership`, the host sends the new owner the chef's
current position and rotation. Ownership and the RPC travel in order on the same reliable
channel, so the guest is already the authority when it applies them, and the NetworkTransform
sends the corrected pose to everyone. The log of a later rejoin: *"local copy was 2.33 m away
from the host's. Owner True, transform authority True."* Both screens agreed afterwards.

## How long a rejoin takes

Seven timed rejoins of the WebGL build (local static server, Unity Relay): 8.3 s, 9.1 s and
12.8 s in the first runs, 19.2 to 25.4 s in the last four, when the browser window was covered
and the game rendered at 1.5 frames per second. The fastest run, step by step: services
sign-in 3.2 s, Lobby 3.7 s, Relay 4.3 s, match scene 6.5 s, chef back 8.3 s. The waiting is
spread over several services, not one slow call, and anything that needs frames (scene loading,
the synchronization) is where a throttled tab loses time.

## What I would do next

- **Host migration.** The host is a player's browser; if the host leaves, the room ends.
- **Look at the sign-in step.** Services initialization plus anonymous sign-in is the biggest
  single step of a rejoin, before Lobby or Relay are touched. It runs on every page load, so
  starting it while the menu is still loading could hide part of it.
