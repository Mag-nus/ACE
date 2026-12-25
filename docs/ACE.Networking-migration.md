# ACE.Networking migration plan

**Superseded: nothing here is to be done.** This was a plan of 2026-11-29 to move
ACE.Server's network code into a library in three PRs. The library was rewritten instead:
[Source/ACE.Networking](../Source/ACE.Networking/README.md) (PR #4608, 2026-12-24). Its
readme says how to use it and how it differs from retail.

| Phase | What became of it |
|---|---|
| 1. Move the files into the library | Built on a branch, never merged. #4580 added the empty project, and #4608 filled it with new code. |
| 2. `NetworkSession` without server types, in the library | Not done. The library's `ServerConnection` is new code and reaches the server through `IServerConnectionHost`. On master, ACE.Server still runs on its own `Network/`. Branch `server-migration` (not merged) moves it onto the library. |
| 3. Client role | In #4608: `Source/ACE.Networking/Client`. |

**Still of use**

- **Adding a project to ACE:** edit `ACE.sln` by hand, copying ACE.Entity's entries.
  `dotnet sln add` adds `Any CPU` and `x86` solution platforms, remaps every project and
  adds a BOM. Add a `COPY` line to the `Dockerfile` too, or `dotnet restore` misses the
  project.
- **Compiled mods:** `server-migration` deletes public types of `ACE.Server.Network` (the
  listener and the packet, fragment and header classes). A mod that uses one will probably
  fail to load it until it is changed and rebuilt. Not tested.

The full plan: `git show e982f54f4:docs/ACE.Networking-migration.md`.
