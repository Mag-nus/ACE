# ACE.Physics migration plan

**Superseded: nothing here is to be done.** This was a plan of 2026-12-06 to move
ACE.Server's physics into a library in three PRs. The library was rewritten instead:
[Source/ACE.Physics](../Source/ACE.Physics/README.md) (PR #4607, 2026-12-24). Its readme
says how to use it and how it differs from retail.

| Phase | What became of it |
|---|---|
| 1. Move the code into the library | Not done. The library is new code. On master, ACE.Server still runs on its own `Physics/` folder. Branch `server-migration` (not merged) moves it onto the library and deletes the folder. |
| 2. Tests, and flags for server and client | In #4607: `Source/ACE.Server.Tests/Physics/Library` compares the library with today's physics (`Source/ACE.Physics.Tests` is still empty). A world is made for one role (`PhysicsRole`). |
| 3. Client role | In #4607: the client's world and `Source/ACE.Physics/Client`. |

**Still of use**

- **Compiled mods:** a mod built against `ACE.Server.Physics.*` will not find its types once
  `server-migration` is merged. It has to be changed to the library's names and rebuilt. Not
  tested.
- **Log filters:** the physics classes log under their type names, which change with it.
- **A test nobody has done:** a retail capture holds both sides, so what the server sent for
  the player's character and the moves the client sent can be replayed, and the client role's
  positions compared with those that the retail client reported.

The full plan: `git show e982f54f4:docs/ACE.Physics-migration.md`.
