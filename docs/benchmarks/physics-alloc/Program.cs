using System.Globalization;
using System.Runtime.Loader;
using System.Text;

// usage: physrig <ACE build dir> fetch <spawn file>                               (working directory: a folder with the server's Config.js)
//        physrig <ACE build dir> transit <dat dir> <spawn file> <out file> [rounds = 40]
//        physrig <ACE build dir> move <dat dir> <spawn file> <out file> [seconds = 60]
//        physrig <ACE build dir> sizes
// Compiled against one build of ACE.Server, it loads the ACE assemblies of the folder given first, so one binary
// runs against master's build and a branch's. transit and move write what happened to <out file>: two builds whose
// physics does the same write the same file. Both print the bytes their moves allocated.
// RIG_PLAYERS=n (transit) gives every n-th object a player's guid. RIG_MAX=n (move) takes the first n spawn points.
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var dir = args[0];
AssemblyLoadContext.Default.Resolving += (ctx, name) => { var p = Path.Combine(dir, name.Name + ".dll"); return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null; };
switch (args[1])
{
    case "fetch": Transit.Fetch(args[2]); break;
    case "transit": Transit.Run(args[2], args[3], args[4], args.Length > 5 ? int.Parse(args[5]) : 40); break;
    case "move": Move.Run(args[2], args[3], args[4], args.Length > 5 ? double.Parse(args[5], CultureInfo.InvariantCulture) : 60); break;
    case "sizes": Sizes.Run(); break;
    default: Console.WriteLine("modes: fetch, transit, move, sizes"); break;
}
