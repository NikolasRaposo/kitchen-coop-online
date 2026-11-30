# Kitchen Co-op Online

Online co-op cooking for **2 to 4 chefs, in the browser**. Create a room, send the code (or the
invite link) to friends, and cook together. Empty seats can be filled with **bot chefs**, and a
player whose connection drops, or who reloads the page, **gets their chef back mid-match**. While
they are away, a bot keeps cooking with their chef.

![Two browser tabs in one kitchen: a guest drops, a bot cooks for them, the guest comes back](Docs/two-tabs.gif)

## Started from Code Monkey's course; my changes

The first commit in this repository (`First Commit`) is the final project of Code Monkey's
*Learn How to Make Multiplayer Games* course: Kitchen Chaos with Netcode for GameObjects, Lobby
and Relay, in Unity 2022.2. Everything after it is mine:

- **Playable in the browser.** Relay over secure WebSockets, so the game runs as a WebGL build.
  The Lobby code is the room code, and a `?room=CODE` link joins directly. Each tab signs in with
  its own Authentication profile, so two tabs are two players.
- **Reconnect in the middle of the match.** The course refused every connection after the start.
  Here a seat belongs to the player's Authentication id, not to the connection. A reload, or a
  dropped connection, rejoins the same room and gets the same chef back, still holding what it
  held.
- **Bots that fill the table.** The host can add bot chefs to empty seats; solo play opens the
  same chef select, where bots are optional (0 to 3). When a person drops, a bot takes over their chef until they return. Bots walk with
  the same movement code and collisions as people, and use counters through the same
  host-validated path. Each bot builds one order at a time: plate, cut, fry, assemble, deliver.
- **Host authority.** In the course, pressing *Interact* ran the counter logic on the client, and
  clients sent the host what to spawn, destroy or move. Here the owner only sends *"use this
  counter"*. The host checks the game state, the distance from where the host sees the chef, a
  rate limit and a movement guard (a chef that moved faster than possible cannot interact for a
  moment), and runs the logic on its own state.
- **State instead of messages.** Where each ingredient sits, plate contents, orders, score,
  cutting progress and the plate stack are now NetworkVariables and NetworkLists written only by
  the host. In the course they were kept in step with ClientRpcs, which a late joiner never
  receives.
- **Fixed two races of the original.** Two players acting on the same counter at once could both
  succeed, and a simultaneous delivery could remove the wrong order (it sent a list *index*
  matched on the client). Both now happen on the host, one request after the other.
- **Online pause is local.** It opens your menu without freezing everybody else; it still pauses
  for real when you are the only person in the kitchen.
- **Readable failures.** "This room is full (4 chefs)", "This kitchen is already cooking",
  "Your last room has closed" instead of "Failed to join".
- **14 EditMode tests** for seats (approval, bot replacement, reconnect, stale connections,
  colors, ready) and the host-side guards (movement, rate limit, interaction verdicts).
- Upgraded from Unity 2022.2.7f1 to **6000.3.9f1**, Netcode for GameObjects 1.2 to 2.14, and the
  separate Lobby and Relay packages to Multiplayer Services 2.5.

Engineering note on the problem this surfaced: [Rejoining a kitchen that kept cooking](Docs/engineering-note.md).

## How it works

```
 Browser tab (guest)                      Browser tab (host)
 ───────────────────                      ──────────────────
 input ─► own chef moves (predicted)      KitchenGameMultiplayer   seats by player id (SeatTable)
 "use counter X" ───── Relay (wss) ─────► Player.ServerInteract    state? distance? rate? guard?
                                          counter logic            runs on the host only
 draws replicated state ◄──────────────── RoomState, KitchenObject parent, plate contents,
                                          orders, score, progress  (NetworkVariable / NetworkList)
                                          ChefBot                  drives bot seats and dropped players
```

| Piece | Role |
|---|---|
| `SeatTable` (pure C#, tested) | Who sits where, by Authentication player id. Approves or refuses connections with a reason. |
| `RoomState` | The seats as a NetworkList, spawned once and kept across scenes, so a rejoining player gets them. |
| `KitchenGameLobby` | Lobby + Relay. Keeps the joined Lobby id in the tab's `sessionStorage` and rejoins with `ReconnectToLobbyAsync` after a reload. |
| `Player` | Owner sends interaction requests; host validates with `MovementGuard`, `RateLimiter` and `InteractionRules`. |
| `ChefBot` + `KitchenNavGrid` | Host-side bot: A* over a grid built from the chefs' own colliders, and a small order planner. |
| `OfflineTransport` | Solo play needs no services: the host runs on a transport that connects nobody. |

## Verified in the WebGL build

Two players in one browser (`Tools/side-by-side.html`, one iframe per player) over Unity Relay:

| Check | Result |
|---|---|
| Create a room, join by code or by `?room=CODE` link | Works; both see each other in the chef select, colors sync |
| Host adds a bot, everyone ready | Match starts with the bot as a third chef |
| Client picks up an ingredient | Requested by the client, done by the host, visible on both sides |
| Solo with 2 bots | Bots plate, cut, fry and deliver; first delivery about 20 s into the match |
| Guest closes the tab mid-match | Host marks the chef "(away, bot cooking)" and the bot takes it over; in one test the bot delivered an order meanwhile |
| Guest reloads or reopens mid-match | Rejoins the same room and gets the same chef back, still holding what it held; the score includes what the bot delivered |
| Guest moves after rejoining | Moves, and both screens agree on where the chef is (see "Handover" below) |
| A new player opens the link mid-match | Refused: "This kitchen is already cooking. Ask for a new room code." |
| Rejoin after the host left | "Your last room has closed." |

**Rejoin time** (reload of the guest tab until it controls its chef again; local static server,
Unity Relay, 7 timed rejoins over a few hours on one shared dev machine): **8.3 s, 9.1 s and
12.8 s** in the earlier runs, **19.2 to 25.4 s** in the last four. During the last runs the two
game iframes were rendering at **1.5 frames per second** (measured with `requestAnimationFrame`;
the browser window was covered by other windows), which slows every step that needs frames, so
treat those as an upper bound. The fastest run broke down as: services sign-in 3.2 s, Lobby
3.7 s, Relay 4.3 s, match scene synchronized 6.5 s, chef handed back 8.3 s (the timeline is
logged to the browser console on every rejoin).

**Handover.** A rejoining guest receives the chef from the scene synchronization, then the host
gives it ownership. In between, the bot may still have moved it: in one measured rejoin the
guest's copy was **2.33 m** from the host's. The guest became the authority with that stale
position and sends nothing until it moves, so the two screens disagreed. Now the host sends
the chef's real position to the new owner right after the ownership change.

Not verified in the final build: reloading *after* game over opens the menu instead of trying
to rejoin (the code path is in `GameOverUI`; the last match was still running at 1.5 fps when
testing stopped).

### Limits (on purpose, for a demo)

- The host is a player's browser (Relay, no dedicated server). **If the host leaves, the room
  ends.** Host migration is out of scope.
- Movement is predicted by the owning client so it feels instant over Relay. The host does not
  correct positions; it refuses interactions from a chef that moved impossibly fast.
- The bots are decent kitchen help, not great chefs: one order at a time, and they can still burn
  a patty.

## Run it

- Unity **6000.3.9f1**, with the Web Build Support module.
- Online play needs the project linked to a Unity Cloud project with **Lobby** and **Relay**
  (Edit > Project Settings > Services). *Singleplayer* (alone, or with 1 to 3 bots) works offline.
- Open `Assets/Scenes/MainMenuScene.unity` and press Play.
- Two players: build WebGL, serve `Builds/WebGL` from any static server, copy
  `Tools/side-by-side.html` next to `index.html` and open it.
- Tests: Window > General > Test Runner > EditMode.
- Build: menu **Kitchen Co-op > Build WebGL** (output in `Builds/WebGL`, Brotli with
  decompression fallback). **Kitchen Co-op > Apply remix setup** re-applies the scene and prefab
  changes from code.

## Credits

- Base project, art, sounds and the original game: [Code Monkey](https://unitycodemonkey.com/),
  *Learn How to Make Multiplayer Games* course.
- Remix (networking, reconnection, bots, host authority, WebGL, tests): Nikolas Raposo.
